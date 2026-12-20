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
// 壁纸页
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Glimpseon.Core;
using Glimpseon.Core.Services;

namespace Glimpseon.UI;

public class WallpaperView : UserControl
{
    private readonly MainWindow _mainWindow;
    private readonly Image _previewImage = new()
    {
        Stretch = Stretch.UniformToFill,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
    };
    private readonly TextBlock _info = new()
    {
        FontSize = 12,
        Opacity = 0.75,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(4, 8, 4, 0),
    };
    private readonly HistoryVirtualPanel _historyPanel = new();
    private string? _currentPath;

    // 缩略图缓存
    private readonly Dictionary<string, (long Length, DateTime WriteTime, Bitmap Bitmap)> _thumbCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<Bitmap?>> _thumbTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Image> _visibleThumbs = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<WallpaperRecord> _historyRecords = Array.Empty<WallpaperRecord>();
    private HashSet<string> _livePaths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim ThumbGate = new(2, 2);
    private string? _historySignature;
    private bool _historyAttached;
    private int _previewVersion;
    private const int PreviewDecodeWidth = 1600;
    private const int ThumbDecodeWidth = 320;

    public WallpaperView(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        _historyPanel.Factory = BuildHistoryCard;
        _historyPanel.VisibilityChanged = OnHistoryCardVisibilityChanged;

        var stack = new StackPanel { Spacing = 10 };

        stack.Children.Add(Common.MakeTitle(AppUtils.Tr("navigation.wallpaper")));

        // 预览大图 圆角裁切
        var previewBorder = new Border
        {
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            Height = 380,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = _previewImage,
        };
        stack.Children.Add(previewBorder);
        stack.Children.Add(_info);

        // 操作行
        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        var fetchButton = new Button { Content = AppUtils.Tr("wallpaper.get_wallpaper") };
        fetchButton.Click += async (_, _) => await FetchAndApplyAsync();
        var setDesktopButton = new Button { Content = AppUtils.Tr("wallpaper.set_desktop") };
        setDesktopButton.Click += (_, _) => SetDesktop();
        var saveButton = new Button { Content = AppUtils.Tr("wallpaper.save_as") };
        saveButton.Click += async (_, _) => await SaveWallpaperAsAsync();
        var openDirButton = new Button { Content = AppUtils.Tr("wallpaper.open_folder") };
        openDirButton.Click += (_, _) => OpenWallpaperDir();
        buttonRow.Children.Add(fetchButton);
        buttonRow.Children.Add(setDesktopButton);
        buttonRow.Children.Add(saveButton);
        buttonRow.Children.Add(openDirButton);
        stack.Children.Add(buttonRow);

        // 历史记录 缩略图墙
        stack.Children.Add(new TextBlock
        {
            Text = AppUtils.Tr("wallpaper.history"),
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 14, 0, 4),
        });
        stack.Children.Add(_historyPanel);

        Content = Common.MakePageScroll(stack);

        // 延迟解码壁纸
        AttachedToVisualTree += (_, _) =>
        {
            _historyAttached = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_historyAttached)
                {
                    return;
                }
                if (_previewImage.Source is null)
                {
                    var cached = WallpaperService.LoadCachePath() ?? MaybeDefaultWallpaper();
                    if (cached is not null)
                    {
                        UseWallpaper(cached, AppUtils.Tr("wallpaper.source_cache"), addToHistory: false);
                    }
                }
                RefreshHistoryCards();
                _historyPanel.RefreshViewport();
                _historyPanel.NotifyVisible();
            }, DispatcherPriority.Background);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _historyAttached = false;
            _visibleThumbs.Clear();
        };
    }

    private static string? MaybeDefaultWallpaper()
    {
        var def = Paths.GetResourcePath(Constants.ResourceDefaultWallpaper);
        if (File.Exists(def))
        {
            return def;
        }
        if (Directory.Exists(Paths.WallpaperDir))
        {
            return Directory.EnumerateFiles(Paths.WallpaperDir)
                .Where(f => Path.GetFileName(f).StartsWith("wallpaper_") && f.EndsWith(".jpg"))
                .OrderByDescending(File.GetLastWriteTime)
                .FirstOrDefault();
        }
        return null;
    }

    private async Task FetchAndApplyAsync()
    {
        var path = await WallpaperService.FetchAsync();
        if (path is null)
        {
            _info.Text = AppUtils.Tr("wallpaper.fetch_failed_plain");
            return;
        }
        UseWallpaper(path, "");
        if (Config.AutoSyncToDesktop.Value)
        {
            SetDesktop();
        }
        RefreshHistoryCards();
    }


    // 刷新展示
    public void NotifyWallpaperFetched(string path, string source)
    {
        try
        {
            UseWallpaper(path, source, addToHistory: false);
            RefreshHistoryCards();
        }
        catch (Exception e)
        {
            Log.Warning($"[壁纸页] 同步更新失败: {e.Message}");
        }
    }

    // 应用壁纸
    private void UseWallpaper(string path, string source, bool addToHistory = true)
    {
        if (!File.Exists(path))
        {
            Log.Warning($"选择的壁纸文件不存在: {path}");
            return;
        }
        try
        {
            // 同一壁纸跳过重复解码
            if (_previewImage.Source is not null && string.Equals(_currentPath, path, StringComparison.OrdinalIgnoreCase))
            {
                UpdateInfo(path, source);
                Log.Debug($"壁纸未变化 跳过重复解码: {path}");
                return;
            }
            _currentPath = path;
            _ = LoadPreviewAsync(path, ++_previewVersion);
            _ = _mainWindow.HomeView.SetWallpaperAsync(path);
            if (addToHistory)
            {
                WallpaperService.History.Add(path, source, "");
            }
            UpdateInfo(path, source);
            Log.Info($"已应用壁纸: {path}");
        }
        catch (Exception e)
        {
            Log.Warning($"壁纸解码失败 保持不变: {path} {e.Message}");
        }
    }

    // 后台解码预览图
    private async Task LoadPreviewAsync(string path, int version)
    {
        try
        {
            var bitmap = await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, PreviewDecodeWidth);
            });
            if (version != _previewVersion)
            {
                bitmap.Dispose();
                return;
            }
            _previewImage.Source = bitmap;
        }
        catch (Exception e)
        {
            Log.Warning($"壁纸预览解码失败: {path} {e.Message}");
        }
    }

    private void UpdateInfo(string path, string source)
    {
        var record = WallpaperService.History.Records.FirstOrDefault(r => r.Path == path);
        var sizeKb = 0;
        try
        {
            sizeKb = (int)(new FileInfo(path).Length / 1024);
        }
        catch (Exception e)
        {

            Log.Debug($"[壁纸] 大小读取失败 按 0: {e.Message}");
            // 读取失败 按 0
        }
        _info.Text = $"{path}  ({sizeKb}KB)\n{source} {record?.Resolution ?? ""}".Trim();
    }

    private void SetDesktop()
    {
        var path = _currentPath;
        if (path is null)
        {
            return;
        }
        _ = Task.Run(() =>
        {
            try
            {
                if (WallpaperService.SetDesktop(path))
                {
                    Log.Info($"已应用壁纸: {path}");
                }
            }
            catch (Exception e)
            {
                Log.Warning($"设置桌面壁纸失败: {e.Message}");
            }
        });
    }

    private async Task SaveWallpaperAsAsync()
    {
        if (_currentPath is null || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }
        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = AppUtils.Tr("wallpaper.save_title"),
            SuggestedFileName = Path.GetFileNameWithoutExtension(_currentPath),
            DefaultExtension = "jpg",
        });
        if (file is null)
        {
            Log.Debug("用户取消另存壁纸");
            return;
        }
        try
        {
            await using var source = File.OpenRead(_currentPath);
            await using var target = await file.OpenWriteAsync();
            await source.CopyToAsync(target);
            Log.Info($"壁纸已保存到: {file.Name}");
        }
        catch (Exception e)
        {
            Log.Error($"保存壁纸失败: {e.Message}");
        }
    }

    private void OpenWallpaperDir()
    {
        try
        {
            Directory.CreateDirectory(Paths.WallpaperDir);
            Process.Start(new ProcessStartInfo { FileName = Paths.WallpaperDir, UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Warning($"打开壁纸目录失败: {e.Message}");
        }
    }

    // 历史缩略图墙 点击应用
    private void RefreshHistoryCards()
    {
        if (!_historyAttached)
        {
            return;
        }
        var records = WallpaperService.History.Records;
        // 历史未变跳过重建
        var signature = string.Join("\n", records.Select(r => r.Path));
        if (signature == _historySignature && _historyPanel.ItemCount == records.Count)
        {
            return;
        }
        _historySignature = signature;
        var snapshot = records.ToArray();
        var reuse = BuildReuseMap(_historyRecords, snapshot);
        var swHistory = GlimpseonMain.JankTraceEnabled ? Stopwatch.StartNew() : null;
        _historyPanel.UpdateItems(snapshot.Length, reuse);
        PruneThumbnailCache(snapshot);
        _historyRecords = snapshot;
        _livePaths = snapshot.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _historyPanel.RefreshViewport();
        if (swHistory is not null && swHistory.ElapsedMilliseconds >= 2)
        {
            GlimpseonMain.JankLog($"[JANK] Wallpaper history n={snapshot.Length} reuse={reuse?.Count ?? 0} ms={swHistory.ElapsedMilliseconds}");
        }
    }

    // 复用映射
    private static Dictionary<int, int>? BuildReuseMap(IReadOnlyList<WallpaperRecord> oldRecords,
        IReadOnlyList<WallpaperRecord> newRecords)
    {
        if (oldRecords.Count == 0 || newRecords.Count == 0)
        {
            return null;
        }
        var oldIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < oldRecords.Count; i++)
        {
            oldIndex.TryAdd(oldRecords[i].Id, i);
        }
        var map = new Dictionary<int, int>();
        var used = new HashSet<int>();
        for (var i = 0; i < newRecords.Count; i++)
        {
            if (oldIndex.TryGetValue(newRecords[i].Id, out var old) && used.Add(old))
            {
                map[i] = old;
            }
        }
        return map.Count > 0 ? map : null;
    }

    private void PruneThumbnailCache(IReadOnlyList<WallpaperRecord> records)
    {
        var live = records.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in _thumbCache.Keys.Where(k => !live.Contains(k)).ToList())
        {
            _thumbCache[key].Bitmap.Dispose();
            _thumbCache.Remove(key);
        }
    }

    private void OnHistoryCardVisibilityChanged(Control control, bool visible)
    {
        if (control is not HistoryCard card)
        {
            return;
        }
        var path = card.Record.Path;
        if (visible)
        {
            _visibleThumbs[path] = card.Thumb;
            if (card.Thumb.Source is null)
            {
                LoadThumbnailAsync(path, card.Thumb);
            }
        }
        else if (_visibleThumbs.TryGetValue(path, out var current) && ReferenceEquals(current, card.Thumb))
        {
            _visibleThumbs.Remove(path);
        }
    }

    private Control BuildHistoryCard(int index)
    {
        var record = _historyRecords[index];
        var thumb = new Image
        {
            Width = 208,
            Height = 117,
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (_thumbCache.TryGetValue(record.Path, out var cached))
        {
            thumb.Source = cached.Bitmap;
        }
        var caption = new TextBlock
        {
            Text = $"{record.AddedTime}\n{record.Source}  {record.Resolution}",
            FontSize = 11,
            LineHeight = 14,
            Height = 30,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            Margin = new Thickness(8, 3, 8, 4),
        };
        var button = new HistoryCard(record, thumb)
        {
            Width = HistoryVirtualPanel.CellWidth,
            Height = HistoryVirtualPanel.CellHeight,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Content = new Border
            {
                Width = 208,
                Height = 158,
                Margin = new Thickness(0, 0, 10, 10),
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new StackPanel
                {
                    Children = { thumb, caption },
                },
            },
        };
        button.Click += (_, _) =>
        {
            UseWallpaper(record.Path, record.Source);
            if (Config.AutoSyncToDesktop.Value)
            {
                SetDesktop();
            }
            RefreshHistoryCards();
        };
        return button;
    }

    // 后台解码缩略图
    private async void LoadThumbnailAsync(string path, Image target)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return;
            }
            if (_thumbCache.TryGetValue(path, out var cached)
                && cached.Length == info.Length
                && cached.WriteTime == info.LastWriteTimeUtc)
            {
                target.Source = cached.Bitmap;
                return;
            }
            if (!_thumbTasks.TryGetValue(path, out var task))
            {
                task = DecodeThumbnailAsync(path, info.Length, info.LastWriteTimeUtc);
                _thumbTasks[path] = task;
            }
            var bitmap = await task;
            if (bitmap is not null)
            {
                target.Source = bitmap;
            }
        }
        catch (Exception e)
        {
            Log.Debug($"[壁纸] 缩略图加载失败 留空: {e.Message}");
        }
    }

    private async Task<Bitmap?> DecodeThumbnailAsync(string path, long length, DateTime writeTime)
    {
        Bitmap? bitmap = null;
        try
        {
            await ThumbGate.WaitAsync();
            try
            {
                if (!_visibleThumbs.ContainsKey(path) || !_livePaths.Contains(path))
                {
                    return null;
                }
                bitmap = await Task.Run(() =>
                {
                    using var stream = File.OpenRead(path);
                    return Bitmap.DecodeToWidth(stream, ThumbDecodeWidth);
                });
            }
            finally
            {
                ThumbGate.Release();
            }
            if (!_livePaths.Contains(path))
            {
                bitmap.Dispose();
                return null;
            }
            if (_thumbCache.TryGetValue(path, out var old) && !ReferenceEquals(old.Bitmap, bitmap))
            {
                old.Bitmap.Dispose();
            }
            _thumbCache[path] = (length, writeTime, bitmap);
            return bitmap;
        }
        catch (Exception e)
        {
            Log.Debug($"[壁纸] 缩略图解码失败 留空: {e.Message}");
            bitmap?.Dispose();
            return null;
        }
        finally
        {
            _thumbTasks.Remove(path);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!GlimpseonMain.JankTraceEnabled)
        {
            return base.MeasureOverride(availableSize);
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var size = base.MeasureOverride(availableSize);
        if (sw.ElapsedMilliseconds >= 2)
        {
            GlimpseonMain.JankLog($"[JANK] {GetType().Name} Measure {sw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
        }
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!GlimpseonMain.JankTraceEnabled)
        {
            return base.ArrangeOverride(finalSize);
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var size = base.ArrangeOverride(finalSize);
        if (sw.ElapsedMilliseconds >= 2)
        {
            GlimpseonMain.JankLog($"[JANK] {GetType().Name} Arrange {sw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
        }
        return size;
    }

    private sealed class HistoryCard : Button
    {
        public WallpaperRecord Record { get; }
        public Image Thumb { get; }

        public HistoryCard(WallpaperRecord record, Image thumb)
        {
            Record = record;
            Thumb = thumb;
        }
    }

    // 缩略图虚拟化
    private sealed class HistoryVirtualPanel : Panel
    {
        public const double CellWidth = 218;
        public const double CellHeight = 168;
        private const int OverscanRows = 2;

        public Func<int, Control>? Factory { get; set; }
        public Action<Control, bool>? VisibilityChanged { get; set; }

        private readonly Dictionary<int, Control> _controls = new();
        private readonly Dictionary<int, Control> _attached = new();
        private int _itemCount;
        private int _cols = 1;
        private int _rows;
        private int _first;
        private int _last = -1;
        private bool _rangeValid;
        private Rect _viewport;
        private bool _hasViewport;

        public int ItemCount => _itemCount;

        public HistoryVirtualPanel()
        {
            EffectiveViewportChanged += (_, e) =>
            {
                _viewport = e.EffectiveViewport;
                _hasViewport = true;
                UpdateRealized();
            };
        }

        // 复用卡片
        public void UpdateItems(int count, IReadOnlyDictionary<int, int>? reuse)
        {
            var newControls = new Dictionary<int, Control>();
            var reverse = new Dictionary<int, int>();
            if (reuse is { Count: > 0 })
            {
                foreach (var (index, oldIndex) in reuse)
                {
                    if (_controls.TryGetValue(oldIndex, out var control))
                    {
                        newControls[index] = control;
                        reverse[oldIndex] = index;
                    }
                }
            }
            var kept = new Dictionary<int, Control>();
            foreach (var (oldIndex, control) in _attached)
            {
                if (reverse.TryGetValue(oldIndex, out var newIndex)
                    && newControls.TryGetValue(newIndex, out var mapped)
                    && ReferenceEquals(mapped, control))
                {
                    kept[newIndex] = control;
                }
                else
                {
                    Children.Remove(control);
                    VisibilityChanged?.Invoke(control, false);
                }
            }
            _attached.Clear();
            foreach (var (index, control) in kept)
            {
                _attached[index] = control;
            }
            _controls.Clear();
            foreach (var (index, control) in newControls)
            {
                _controls[index] = control;
            }
            _itemCount = Math.Max(0, count);
            _rangeValid = false;
            _first = 0;
            _last = -1;
            _rows = (_itemCount + _cols - 1) / _cols;
            InvalidateMeasure();
            InvalidateArrange();
        }

        public void RefreshViewport() => UpdateRealized();

        public void NotifyVisible()
        {
            foreach (var control in _attached.Values)
            {
                VisibilityChanged?.Invoke(control, true);
            }
        }

        private void UpdateRealized()
        {
            if (_itemCount <= 0 || Factory is null)
            {
                if (_rangeValid || _attached.Count > 0)
                {
                    foreach (var (_, control) in _attached)
                    {
                        Children.Remove(control);
                        VisibilityChanged?.Invoke(control, false);
                    }
                    _attached.Clear();
                    _rangeValid = false;
                    _first = 0;
                    _last = -1;
                }
                return;
            }
            _rows = (_itemCount + _cols - 1) / _cols;
            int first, last;
            var totalHeight = _rows * CellHeight;
            if (_hasViewport && _viewport.Height > 0 && _viewport.Width > 0)
            {
                var y0 = Math.Max(0, _viewport.Y);
                var y1 = Math.Min(totalHeight, _viewport.Y + _viewport.Height);
                if (y1 <= y0)
                {
                    first = 0;
                    last = -1;
                }
                else
                {
                    var row0 = Math.Max(0, (int)Math.Floor(y0 / CellHeight) - OverscanRows);
                    var row1 = Math.Min(_rows - 1, (int)Math.Floor(y1 / CellHeight) + OverscanRows);
                    first = row0 * _cols;
                    last = Math.Min(_itemCount - 1, (row1 + 1) * _cols - 1);
                }
            }
            else if (!_hasViewport || Bounds.Height <= 0)
            {
                first = 0;
                last = Math.Min(_itemCount - 1, _cols * 2 - 1);
            }
            else
            {
                first = 0;
                last = -1;
            }
            if (_rangeValid && first == _first && last == _last)
            {
                return;
            }
            if (_rangeValid)
            {
                for (var i = _first; i <= _last; i++)
                {
                    if (i < first || i > last)
                    {
                        Unrealize(i);
                    }
                }
            }
            else if (_attached.Count > 0)
            {
                foreach (var index in _attached.Keys.ToList())
                {
                    if (index < first || index > last)
                    {
                        Unrealize(index);
                    }
                }
            }
            for (var i = first; i <= last; i++)
            {
                if (!_attached.ContainsKey(i))
                {
                    Realize(i);
                }
            }
            _first = first;
            _last = last;
            _rangeValid = true;
        }

        private void Realize(int index)
        {
            if (_attached.ContainsKey(index))
            {
                return;
            }
            if (!_controls.TryGetValue(index, out var control))
            {
                if (index < 0 || index >= _itemCount)
                {
                    return;
                }
                control = Factory!(index);
                _controls[index] = control;
            }
            _attached[index] = control;
            Children.Add(control);
            VisibilityChanged?.Invoke(control, true);
        }

        private void Unrealize(int index)
        {
            if (!_attached.Remove(index, out var control))
            {
                return;
            }
            Children.Remove(control);
            VisibilityChanged?.Invoke(control, false);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsFinite(availableSize.Width) ? Math.Max(0, availableSize.Width) : Bounds.Width;
            var cols = width > 0 ? Math.Max(1, (int)Math.Floor(width / CellWidth)) : 1;
            if (cols != _cols)
            {
                _cols = cols;
                UpdateRealized();
            }
            _rows = _itemCount <= 0 ? 0 : (_itemCount + _cols - 1) / _cols;
            var cell = new Size(CellWidth, CellHeight);
            foreach (var control in _attached.Values)
            {
                control.Measure(cell);
            }
            var desiredWidth = double.IsFinite(availableSize.Width) ? availableSize.Width : _cols * CellWidth;
            return new Size(desiredWidth, _rows * CellHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var cell = new Size(CellWidth, CellHeight);
            foreach (var (index, control) in _attached)
            {
                var row = index / _cols;
                var col = index % _cols;
                control.Arrange(new Rect(col * CellWidth, row * CellHeight, CellWidth, CellHeight));
            }
            return finalSize;
        }
    }
}
