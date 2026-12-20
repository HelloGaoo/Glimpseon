// Glimpseon
// Copyright (C) 2026 HelloGaoo
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

// ComponentPreviewRenderer
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Glimpseon.Core;

namespace Glimpseon.UI;

/// <summary>离屏组件缩略图</summary>
internal sealed class ComponentPreviewRenderer : IDisposable
{
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static ThemeVariant? _cacheTheme;
    private static int _generation;
    private Window? _host;
    private Canvas? _stage;
    private bool _disposed;

    public async Task<Bitmap?> GetAsync(ComponentDefinition definition, bool useDiskCache = true)
    {
        if (_disposed)
        {
            return null;
        }
        var theme = Application.Current?.ActualThemeVariant;
        if (theme != _cacheTheme)
        {
            Clear();
            _cacheTheme = theme;
        }
        if (Cache.TryGetValue(definition.Id, out var cached))
        {
            return cached;
        }
        var generation = _generation;
        // 磁盘预览缓存
        if (useDiskCache)
        {
            var diskPath = ResolveDiskPreview(definition);
            if (diskPath is not null)
            {
                try
                {
                    var diskBitmap = await Task.Run(() =>
                    {
                        using var stream = File.OpenRead(diskPath);
                        return new Bitmap(stream);
                    });
                    if (_disposed || generation != _generation)
                    {
                        diskBitmap.Dispose();
                        return null;
                    }
                    Cache[definition.Id] = diskBitmap;
                    return diskBitmap;
                }
                catch (Exception e)
                {
                    Log.Debug($"[组件库] 磁盘预览读取失败 {definition.Id}: {e.Message}");
                }
            }
        }
        RenderTargetBitmap? bitmap = null;
        Control? widget = null;
        using var preview = PreviewSamples.Begin();
        try
        {
            var width = Math.Max(1, definition.DefaultWidth);
            var height = Math.Max(1, definition.DefaultHeight);
            EnsureHost();
            widget = Build(definition);
            widget.Width = width;
            widget.Height = height;
            _stage!.Children.Add(widget);
            widget.Measure(new Size(width, height));
            widget.Arrange(new Rect(0, 0, width, height));
            ClearTransitions(widget);
            // 等布局稳定
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (_disposed || generation != _generation)
            {
                return null;
            }
            widget.Measure(new Size(width, height));
            widget.Arrange(new Rect(0, 0, width, height));
            bitmap = new RenderTargetBitmap(
                new PixelSize(Math.Max(1, (int)Math.Ceiling(width)), Math.Max(1, (int)Math.Ceiling(height))),
                new Vector(96, 96));
            bitmap.Render(widget);
        }
        catch (Exception e)
        {
            bitmap?.Dispose();
            bitmap = null;
            Log.Warning($"[组件库] 缩略图生成失败 {definition.Id}: {e.Message}");
        }
        finally
        {
            if (widget is not null)
            {
                _stage?.Children.Remove(widget);
            }
        }
        if (_disposed || generation != _generation)
        {
            bitmap?.Dispose();
            return null;
        }
        Cache[definition.Id] = bitmap;
        return bitmap;
    }

    private static readonly string DiskPreviewRoot =
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GLIMPSEON_DUMP_PREVIEWS"))
            ? Path.Combine(AppContext.BaseDirectory, "obj", "preview-new")
            : Environment.GetEnvironmentVariable("GLIMPSEON_DUMP_PREVIEWS")!;

    private static Dictionary<string, string>? _diskHashCache;
    private static string _diskHashVariant = "";

    // 磁盘缓存路径
    private static string? ResolveDiskPreview(ComponentDefinition definition)
    {
        try
        {
            var variantKey = PreviewVariantKey();
            var cachePath = Path.Combine(CacheDirectory(DiskPreviewRoot, variantKey), definition.Id + ".png");
            if (!IsUsableFile(cachePath))
            {
                return null;
            }
            if (_diskHashCache is null || _diskHashVariant != variantKey)
            {
                var manifest = LoadDumpManifest(Path.Combine(DiskPreviewRoot, DumpManifestFile));
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (manifest.Variants.TryGetValue(variantKey, out var variant))
                {
                    foreach (var (id, entry) in variant.Entries)
                    {
                        map[id] = entry.Hash;
                    }
                }
                _diskHashCache = map;
                _diskHashVariant = variantKey;
            }
            return _diskHashCache.TryGetValue(definition.Id, out var hash)
                && string.Equals(hash, PreviewFingerprint(definition), StringComparison.Ordinal)
                ? cachePath
                : null;
        }
        catch (Exception e)
        {
            Log.Debug($"[组件库] 磁盘缓存检查失败: {e.Message}");
            return null;
        }
    }

    public void Clear()
    {
        _generation++;
        foreach (var bitmap in Cache.Values)
        {
            bitmap?.Dispose();
        }
        Cache.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _stage?.Children.Clear();
        _stage = null;
        _host?.Close();
        _host = null;
    }

    // 预览主题分档
    private static string PreviewVariantKey() =>
        Application.Current?.ActualThemeVariant == ThemeVariant.Dark ? "dark" : "light";

    private static string CacheDirectory(string dir, string variantKey) =>
        Path.Combine(dir, ".preview-cache", variantKey);

    // 预览增量缓存
    internal static async Task<(int Exported, int Skipped)> DumpAllAsync(
        string dir, IEnumerable<ComponentDefinition> defs, bool force = false,
        Func<int, int, Task>? progress = null, CancellationToken token = default)
    {
        Directory.CreateDirectory(dir);
        var variantKey = PreviewVariantKey();
        var cacheDir = CacheDirectory(dir, variantKey);
        Directory.CreateDirectory(cacheDir);
        var defList = defs.ToList();
        var manifestPath = Path.Combine(dir, DumpManifestFile);
        var manifest = LoadDumpManifest(manifestPath);
        if (!manifest.Variants.TryGetValue(variantKey, out var variantManifest))
        {
            variantManifest = new DumpManifestVariant();
            manifest.Variants[variantKey] = variantManifest;
        }
        if (force)
        {
            variantManifest.Entries.Clear();
        }
        var exported = 0;
        var skipped = 0;
        ComponentPreviewRenderer? renderer = null;
        async Task ProcessAsync(ComponentDefinition def)
        {
            var pngPath = Path.Combine(dir, def.Id + ".png");
            var cachePath = Path.Combine(cacheDir, def.Id + ".png");
            var hash = PreviewFingerprint(def);
            var publishedKey = variantKey + ":" + hash;
            try
            {
                var cacheReady = !force
                    && variantManifest.Entries.TryGetValue(def.Id, out var known)
                    && string.Equals(known.Hash, hash, StringComparison.Ordinal)
                    && IsUsableFile(cachePath);
                var publishedReady = manifest.Published.TryGetValue(def.Id, out var published)
                    && string.Equals(published, publishedKey, StringComparison.Ordinal)
                    && IsUsableFile(pngPath);
                if (cacheReady)
                {
                    // 复用主题缓存
                    if (!publishedReady)
                    {
                        File.Copy(cachePath, pngPath, true);
                        manifest.Published[def.Id] = publishedKey;
                    }
                    skipped++;
                    return;
                }
                renderer ??= new ComponentPreviewRenderer();
                var bitmap = await renderer.GetAsync(def, useDiskCache: !force);
                if (bitmap is null)
                {
                    return;
                }
                using (var stream = File.Create(cachePath))
                {
                    bitmap.Save(stream, new PngBitmapEncoderOptions());
                }
                File.Copy(cachePath, pngPath, true);
                manifest.Published[def.Id] = publishedKey;
                variantManifest.Entries[def.Id] = new DumpManifestEntry
                {
                    Hash = hash,
                    ExportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                };
                exported++;
            }
            catch (Exception e)
            {
                Log.Warning($"[PREVIEW] 导出失败 {def.Id}: {e.Message}");
            }
        }
        try
        {
            for (var i = 0; i < defList.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                await ProcessAsync(defList[i]);
                if (progress is not null)
                {
                    await progress(i + 1, defList.Count);
                }
            }
        }
        finally
        {
            renderer?.Dispose();
            // 保留已完成项
            SaveDumpManifest(manifestPath, manifest);
            _diskHashCache = null;
            _diskHashVariant = "";
        }
        return (exported, skipped);
    }

    // 统计待导出项
    internal static int CountPending(string dir, IEnumerable<ComponentDefinition> defs, bool force = false)
    {
        var variantKey = PreviewVariantKey();
        var cacheDir = CacheDirectory(dir, variantKey);
        var manifest = LoadDumpManifest(Path.Combine(dir, DumpManifestFile));
        manifest.Variants.TryGetValue(variantKey, out var variantManifest);
        var pending = 0;
        foreach (var def in defs)
        {
            var pngPath = Path.Combine(dir, def.Id + ".png");
            var cachePath = Path.Combine(cacheDir, def.Id + ".png");
            var hash = PreviewFingerprint(def);
            var publishedKey = variantKey + ":" + hash;
            var cacheReady = !force
                && variantManifest is not null
                && variantManifest.Entries.TryGetValue(def.Id, out var known)
                && string.Equals(known.Hash, hash, StringComparison.Ordinal)
                && IsUsableFile(cachePath);
            var publishedReady = manifest.Published.TryGetValue(def.Id, out var published)
                && string.Equals(published, publishedKey, StringComparison.Ordinal)
                && IsUsableFile(pngPath);
            if (!cacheReady || !publishedReady)
            {
                pending++;
            }
        }
        return pending;
    }

    // 渲染变更递增
    private const int DumpRenderRevision = 3;
    private const int DumpManifestVersion = 2;
    private const string DumpManifestFile = ".preview-manifest.json";

    private static bool IsUsableFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static string PreviewFingerprint(ComponentDefinition definition)
    {
        var sb = new StringBuilder();
        sb.Append("rev=").Append(DumpRenderRevision).Append('\n');
        sb.Append("theme=").Append(PreviewVariantKey()).Append('\n');
        sb.Append("accent=").Append(Config.ThemeColor.Value).Append('\n');
        sb.Append("lang=").Append(AppUtils.CurrentLanguageCode).Append('\n');
        sb.Append("card=")
            .Append(Config.ComponentCardOpacity.Value).Append('/')
            .Append(Config.ComponentCardRadius.Value).Append('/')
            .Append(Config.ComponentCardBorder.Value).Append('/')
            .Append(Config.ComponentCardShadow.Value).Append('/')
            .Append(Config.ComponentCardBlur.Value).Append('/')
            .Append(Config.ComponentCardMaterial.Value).Append('/')
            .Append(Config.GlassScrimMode.Value).Append('/')
            .Append(Config.GlassScrimStrength.Value).Append('\n');
        sb.Append("id=").Append(definition.Id).Append('\n');
        sb.Append("name=").Append(definition.DisplayName).Append('\n');
        sb.Append("category=").Append(definition.Category).Append('\n');
        sb.Append("icon=").Append(definition.Icon).Append('\n');
        sb.Append("desc=").Append(definition.Description).Append('\n');
        sb.Append("size=")
            .Append(definition.DefaultWidth.ToString("R", CultureInfo.InvariantCulture))
            .Append('x')
            .Append(definition.DefaultHeight.ToString("R", CultureInfo.InvariantCulture))
            .Append('\n');
        sb.Append("cells=").Append(definition.MinWidthCells).Append('x').Append(definition.MinHeightCells)
            .Append('/').Append(definition.DefaultWidthCells).Append('x').Append(definition.DefaultHeightCells)
            .Append('/').Append(definition.DefaultWidthPx).Append('x').Append(definition.DefaultHeightPx)
            .Append('\n');
        sb.Append("resize=").Append((int)definition.ResizeMode).Append('\n');
        sb.Append("config=").Append(definition.DefaultConfig?.GetRawText() ?? "").Append('\n');
        // 示例版本校验
        sb.Append("sampleRev=").Append(PreviewSamples.Revision).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private sealed class DumpManifest
    {
        public int Version { get; set; } = DumpManifestVersion;
        public Dictionary<string, DumpManifestVariant> Variants { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        // 输出指纹映射
        public Dictionary<string, string> Published { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class DumpManifestVariant
    {
        public Dictionary<string, DumpManifestEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class DumpManifestEntry
    {
        public string Hash { get; set; } = "";
        public string ExportedAt { get; set; } = "";
    }

    private static DumpManifest LoadDumpManifest(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new DumpManifest();
            }
            var manifest = JsonSerializer.Deserialize<DumpManifest>(File.ReadAllText(path));
            if (manifest is null || manifest.Version != DumpManifestVersion)
            {
                return new DumpManifest();
            }
            // 统一忽略大小写
            manifest.Variants = new Dictionary<string, DumpManifestVariant>(
                manifest.Variants ?? new Dictionary<string, DumpManifestVariant>(), StringComparer.OrdinalIgnoreCase);
            foreach (var variant in manifest.Variants.Values)
            {
                variant.Entries = new Dictionary<string, DumpManifestEntry>(
                    variant.Entries ?? new Dictionary<string, DumpManifestEntry>(), StringComparer.OrdinalIgnoreCase);
            }
            manifest.Published = new Dictionary<string, string>(
                manifest.Published ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            return manifest;
        }
        catch (Exception e)
        {
            Log.Warning($"[PREVIEW] 缓存清单读取失败 按全量处理: {e.Message}");
            return new DumpManifest();
        }
    }

    private static void SaveDumpManifest(string path, DumpManifest manifest)
    {
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, true);
        }
        catch (Exception e)
        {
            Log.Warning($"[PREVIEW] 缓存清单写入失败: {e.Message}");
        }
    }

    private static void ClearTransitions(Control root)
    {
        root.Transitions = null;
        foreach (var visual in root.GetVisualDescendants().OfType<Control>())
        {
            visual.Transitions = null;
        }
    }

    private void EnsureHost()
    {
        if (_host is not null)
        {
            return;
        }
        _stage = new Canvas();
        _host = new Window
        {
            // 统一字族
            FontFamily = Common.AppFontFamily,
            Width = 1,
            Height = 1,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowDecorations = WindowDecorations.None,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(-32000, -32000),
            Opacity = 0.01,
            Background = Brushes.Transparent,
            Content = _stage,
        };
        _host.Show();
    }

    private static Control Build(ComponentDefinition definition)
    {
        try
        {
            var config = PreviewSamples.ConfigFor(definition.Id) ?? definition.DefaultConfig;
            return StyleWidgetFactory.Create(definition.Id, definition, config)
                   ?? new PlaceholderWidget(definition, config);
        }
        catch (Exception e)
        {
            Log.Warning($"[组件库] 预览创建失败 {definition.Id}: {e.Message}");
        }

        var icon = FAIcons.IconByName(definition.Icon, 24);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.Foreground = new SolidColorBrush(Colors.White, 0.7);
        return new Border
        {
            Background = new SolidColorBrush(Color.Parse("#232C39")),
            Child = new StackPanel
            {
                Spacing = WidgetSpace.GapXs,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    icon,
                    new TextBlock
                    {
                        Text = definition.DisplayName,
                        FontSize = WidgetType.Label,
                        Foreground = new SolidColorBrush(Colors.White, 0.8),
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                },
            },
        };
    }
}
