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

// 壁纸取色 (参考 ClassIsland)
using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Threading;
using Glimpseon.Core.Services;
using Glimpseon.UI;
using SkiaSharp;

namespace Glimpseon.Core;

public sealed record ThemeColorExtraction(DateTime At, long DurationMs, string WallpaperKey, int ColorCount, string? Error);

public static class ThemeColorService
{
    public const string SourceCustom = "custom";
    public const string SourceWallpaper = "wallpaper";

    private const int MaxPalette = 5;
    private const int MaxLeaves = 16;
    private const int MaxSamplesPerAxis = 256;
    private const double TargetLightValue = 0.6;
    private const string AlgorithmVersion = "wallpaper-octree-v1";

    private static readonly object InitLock = new();
    private static bool _initialized;
    private static bool _suppressApply;
    private static int _requestVersion;

    public static ThemeColorExtraction? LastExtraction { get; private set; }

    public static bool IsWallpaperSource =>
        string.Equals(Config.ThemeColorSource.Value, SourceWallpaper, StringComparison.OrdinalIgnoreCase);

    public static void Initialize()
    {
        lock (InitLock)
        {
            if (_initialized)
            {
                return;
            }
            _initialized = true;
        }
        Config.ThemeColorSource.ValueChanged += OnSourceChanged;
        Config.ThemeColorPalette.ValueChanged += OnPaletteChanged;
        Config.ThemeColorPaletteIndex.ValueChanged += OnPaletteIndexChanged;
        Log.Debug($"[主题色] 服务就绪 来源={Config.ThemeColorSource.Value}");
    }

    /// <summary>启动应用主题色</summary>
    public static async Task EnsureStartupAsync()
    {
        if (!IsWallpaperSource)
        {
            ApplyCurrentColor();
            return;
        }
        var path = WallpaperService.GetActivePath();
        if (path is null)
        {
            Log.Warning("[主题色] 未找到可用壁纸 保留当前强调色");
            ApplyCurrentColor();
            return;
        }
        await ApplyFromWallpaperAsync(path);
    }

    /// <summary>重新取色</summary>
    public static async Task RefreshAsync()
    {
        if (!IsWallpaperSource)
        {
            return;
        }
        var path = WallpaperService.GetActivePath();
        if (path is null)
        {
            return;
        }
        await ApplyFromWallpaperAsync(path, force: true);
    }

    public static async Task ApplyFromWallpaperAsync(string? path, bool force = false)
    {
        if (!IsWallpaperSource || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }
        var version = Interlocked.Increment(ref _requestVersion);
        var key = BuildKey(path);
        if (!force && string.Equals(key, Config.ThemeColorWallpaperKey.Value, StringComparison.Ordinal))
        {
            var cached = GetPalette();
            if (cached.Count > 0)
            {
                var index = Math.Clamp(Config.ThemeColorPaletteIndex.Value, 0, cached.Count - 1);
                if (index != Config.ThemeColorPaletteIndex.Value)
                {
                    Config.ThemeColorPaletteIndex.Value = index;
                }
                var hex = ToHex(cached[index]);
                if (!string.Equals(Config.ThemeColor.Value, hex, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Info($"[主题色] 复用调色板 {cached.Count} 色 选中 {hex}");
                    ApplyPaletteSelection(cached);
                }
                return;
            }
        }

        Log.Info($"[主题色] 开始提取: {path}");
        var watch = Stopwatch.StartNew();
        List<Color> palette;
        try
        {
            palette = await Task.Run(() => ExtractPalette(path));
        }
        catch (Exception e)
        {
            watch.Stop();
            LastExtraction = new ThemeColorExtraction(DateTime.Now, watch.ElapsedMilliseconds, key, 0, e.Message);
            Log.Warning($"[主题色] 提取失败: {e.Message}");
            return;
        }
        watch.Stop();
        if (palette.Count == 0)
        {
            LastExtraction = new ThemeColorExtraction(DateTime.Now, watch.ElapsedMilliseconds, key, 0, "未提取到可用颜色");
            Log.Warning("[主题色] 未提取到可用颜色");
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // 丢弃过期结果
            if (version != Volatile.Read(ref _requestVersion) || !IsWallpaperSource)
            {
                Log.Debug("[主题色] 丢弃过期结果");
                return;
            }
            var paletteText = SerializePalette(palette);
            _suppressApply = true;
            try
            {
                if (Config.ThemeColorPaletteIndex.Value != 0)
                {
                    Config.ThemeColorPaletteIndex.Value = 0;
                }
                if (!string.Equals(Config.ThemeColorPalette.Value, paletteText, StringComparison.Ordinal))
                {
                    Config.ThemeColorPalette.Value = paletteText;
                }
                if (!string.Equals(Config.ThemeColorWallpaperKey.Value, key, StringComparison.Ordinal))
                {
                    Config.ThemeColorWallpaperKey.Value = key;
                }
            }
            finally
            {
                _suppressApply = false;
            }
            ApplyPaletteSelection(palette);
            LastExtraction = new ThemeColorExtraction(DateTime.Now, watch.ElapsedMilliseconds, key, palette.Count, null);
            Log.Info($"[主题色] 壁纸提取 {palette.Count} 色: {string.Join(",", palette.Select(ToHex))} 选中 {ToHex(palette[0])} 用时 {watch.ElapsedMilliseconds}ms");
        });
    }

    public static IReadOnlyList<Color> GetPalette()
    {
        var text = Config.ThemeColorPalette.Value;
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }
        var palette = new List<Color>(MaxPalette);
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Color.TryParse(part, out var color))
            {
                palette.Add(color);
            }
        }
        return palette;
    }

    private static void OnSourceChanged(string source)
    {
        if (string.Equals(source, SourceWallpaper, StringComparison.OrdinalIgnoreCase))
        {
            Log.Info("[主题色] 来源切换为壁纸");
            _ = ApplyFromWallpaperAsync(WallpaperService.GetActivePath());
            return;
        }
        // 保留当前强调色
        Interlocked.Increment(ref _requestVersion);
        ApplyCurrentColor();
        Log.Info("[主题色] 来源切换为自定义");
    }

    private static void OnPaletteChanged(string _)
    {
        if (!_suppressApply)
        {
            ApplyPaletteSelection(GetPalette());
        }
    }

    private static void OnPaletteIndexChanged(int _)
    {
        if (!_suppressApply)
        {
            ApplyPaletteSelection(GetPalette());
        }
    }

    private static void ApplyPaletteSelection(IReadOnlyList<Color> palette)
    {
        if (!IsWallpaperSource || palette.Count == 0)
        {
            return;
        }
        var index = Math.Clamp(Config.ThemeColorPaletteIndex.Value, 0, palette.Count - 1);
        if (index != Config.ThemeColorPaletteIndex.Value)
        {
            Config.ThemeColorPaletteIndex.Value = index;
            return;
        }
        var color = palette[index];
        var hex = ToHex(color);
        if (!string.Equals(Config.ThemeColor.Value, hex, StringComparison.OrdinalIgnoreCase))
        {
            Config.ThemeColor.Value = hex;
        }
        Common.ApplyAccentColor(color);
    }

    private static void ApplyCurrentColor()
    {
        Common.ApplyAccentColor(Common.ParseAccentColor(Config.ThemeColor.Value));
    }

    private static string BuildKey(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return $"{AlgorithmVersion}|{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch
        {
            return $"{AlgorithmVersion}|{path}";
        }
    }

    private static string SerializePalette(IEnumerable<Color> palette) =>
        string.Join(",", palette.Select(ToHex));

    private static string ToHex(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    // 八叉树量化
    private static List<Color> ExtractPalette(string path)
    {
        using var bitmap = SKBitmap.Decode(path);
        if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            return [];
        }
        var step = Math.Max(1, (int)Math.Ceiling(Math.Max(bitmap.Width, bitmap.Height) / (double)MaxSamplesPerAxis));
        var root = new OctreeNode(null, 0);
        for (var y = 0; y < bitmap.Height; y += step)
        {
            for (var x = 0; x < bitmap.Width; x += step)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Alpha < 16)
                {
                    continue;
                }
                root.AddColor(pixel.Red, pixel.Green, pixel.Blue, 0);
                while (root.LeafNum > MaxLeaves)
                {
                    if (!root.ReduceTree())
                    {
                        break;
                    }
                }
            }
        }

        var stats = new Dictionary<int, (long R, long G, long B, int Count)>();
        root.Collect(stats);
        if (stats.Count == 0)
        {
            return [];
        }

        var lightLow = TargetLightValue - 0.5;
        var lightHigh = TargetLightValue + 0.5;
        var scored = new List<(Color Color, int Count, double Score)>(stats.Count);
        foreach (var item in stats.Values)
        {
            if (item.Count <= 0)
            {
                continue;
            }
            var color = Color.FromRgb(
                (byte)(item.R / item.Count),
                (byte)(item.G / item.Count),
                (byte)(item.B / item.Count));
            var (saturation, value) = ToSaturationValue(color);
            var score = (saturation + (value * (-(value - lightLow) * (value - lightHigh) * 4))) * Math.Log2(item.Count);
            scored.Add((color, item.Count, score));
        }
        return scored
            .OrderByDescending(i => i.Score)
            .ThenByDescending(i => i.Count)
            .Take(MaxPalette)
            .Select(i => i.Color)
            .ToList();
    }

    private static (double Saturation, double Value) ToSaturationValue(Color color)
    {
        var max = Math.Max(color.R, Math.Max(color.G, color.B));
        var min = Math.Min(color.R, Math.Min(color.G, color.B));
        var value = max / 255d;
        var saturation = max == 0 ? 0 : (max - min) / (double)max;
        return (saturation, value);
    }

    private sealed class OctreeNode
    {
        public int LeafNum;
        public readonly List<OctreeNode>[] ToReduce = Enumerable.Range(0, 8).Select(_ => new List<OctreeNode>()).ToArray();
        public readonly OctreeNode?[] Children = new OctreeNode?[8];
        public bool IsLeaf;
        public long R;
        public long G;
        public long B;
        public int Count;
        public readonly OctreeNode Root;

        public OctreeNode(OctreeNode? root, int level)
        {
            Root = root ?? this;
            if (root is null)
            {
                return;
            }
            if (level == 7)
            {
                IsLeaf = true;
                Root.LeafNum++;
            }
            else
            {
                Root.ToReduce[level].Add(this);
            }
        }

        public void AddColor(byte r, byte g, byte b, int level)
        {
            Count++;
            if (IsLeaf)
            {
                R += r;
                G += g;
                B += b;
                return;
            }
            var bit = 7 - level;
            var index = (((r >> bit) & 1) << 2) | (((g >> bit) & 1) << 1) | ((b >> bit) & 1);
            Children[index] ??= new OctreeNode(Root, level + 1);
            Children[index]!.AddColor(r, g, b, level + 1);
        }

        public bool ReduceTree()
        {
            var level = 6;
            while (level >= 0 && Root.ToReduce[level].Count == 0)
            {
                level--;
            }
            if (level < 0)
            {
                return false;
            }
            var nodes = Root.ToReduce[level];
            // 合并低权重节点
            var node = nodes[0];
            for (var i = 1; i < nodes.Count; i++)
            {
                if (nodes[i].Count < node.Count)
                {
                    node = nodes[i];
                }
            }
            nodes.Remove(node);

            node.IsLeaf = true;
            long r = 0, g = 0, b = 0;
            var count = 0;
            for (var i = 0; i < 8; i++)
            {
                if (node.Children[i] is not { } child)
                {
                    continue;
                }
                r += child.R;
                g += child.G;
                b += child.B;
                count += child.Count;
                Root.LeafNum--;
            }
            node.R = r;
            node.G = g;
            node.B = b;
            node.Count = count;
            Root.LeafNum++;
            return true;
        }

        public void Collect(Dictionary<int, (long R, long G, long B, int Count)> stats)
        {
            if (IsLeaf)
            {
                if (Count <= 0)
                {
                    return;
                }
                var r = (byte)(R / Count);
                var g = (byte)(G / Count);
                var b = (byte)(B / Count);
                var key = (r << 16) | (g << 8) | b;
                if (stats.TryGetValue(key, out var existing))
                {
                    stats[key] = (existing.R + R, existing.G + G, existing.B + B, existing.Count + Count);
                }
                else
                {
                    stats[key] = (R, G, B, Count);
                }
                return;
            }
            foreach (var child in Children)
            {
                child?.Collect(stats);
            }
        }
    }
}
