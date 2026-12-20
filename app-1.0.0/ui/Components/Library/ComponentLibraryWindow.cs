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

// ComponentLibraryWindow
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using Glimpseon.Core;

namespace Glimpseon.UI;

public sealed partial class ComponentLibraryWindow : GlimpseonWindow
{
    private const string AllCategory = ComponentRegistry.AllCategory;
    private static readonly IReadOnlyDictionary<string, int> NoCounts = new Dictionary<string, int>();

    private readonly ComponentRegistry _registry;
    private readonly Func<IReadOnlyDictionary<string, int>>? _placedCounts;
    private readonly Dictionary<string, ComponentCard> _cards = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _cardLabels = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _previewing = new(StringComparer.OrdinalIgnoreCase);
    private readonly ComponentPreviewRenderer _previews = new();
    private CancellationTokenSource? _previewCts;
    private List<ComponentDefinition> _filterDefs = new();
    private int _filterIndex;
    private int _filterGeneration;
    private bool _previewPumpRunning;
    private IReadOnlyDictionary<string, int> _counts = NoCounts;
    private ComponentDefinition? _selected;
    private string _selectedCategory = AllCategory;
    private ThemeVariant? _theme;
    private int _detailVersion;
    private bool _ready;
    private bool _opened;

    public Action<string>? DefinitionActivated;

    public ComponentLibraryWindow(ComponentRegistry registry,
        Func<IReadOnlyDictionary<string, int>>? placedCounts = null)
    {
        _registry = registry;
        _placedCounts = placedCounts;

        InitializeComponent();

        Title = AppUtils.Tr("component_library.title");
        TitleLabel.Text = Title;
        VersionText.Text = Paths.Version;
        SearchBox.PlaceholderText = AppUtils.Tr("component_library.search_placeholder");
        AddButton.Content = AppUtils.Tr("component_library.add");
        DetailHint.Text = AppUtils.Tr("component_library.drag_hint");
        DetailEmptyText.Text = AppUtils.Tr("component_library.select_hint");
        MetaCategoryLabel.Text = AppUtils.Tr("component_library.category");
        MetaSizeLabel.Text = AppUtils.Tr("component_library.size");
        MetaIdLabel.Text = AppUtils.Tr("component_library.component_id");
        LoadWindowIcon();

        BuildNav();
        BuildCardLabels();
        _ready = true;
        _theme = ActualThemeVariant;
        ApplyFilter();
        RefreshPlaced();

        SearchBox.TextChanged += (_, _) =>
        {
            if (_ready)
            {
                ApplyFilter();
            }
        };
        AddButton.Click += (_, _) =>
        {
            if (_selected is not null)
            {
                Activate(_selected);
            }
        };
        Opened += (_, _) =>
        {
            _opened = true;
            RefreshPlaced();
            QueueInitialFill();
        };
        Activated += (_, _) =>
        {
            if (_ready)
            {
                RefreshPlaced();
            }
        };
        Closed += (_, _) =>
        {
            _opened = false;
            CancelPreviews();
            _previews.Dispose();
        };
        ActualThemeVariantChanged += (_, _) => OnThemeChanged();
    }

    public void RefreshPlaced()
    {
        _counts = GetPlacedCounts();
        foreach (var (id, card) in _cards)
        {
            card.SetPlaced(_counts.GetValueOrDefault(id));
        }
        UpdateDetailPlaced();
    }

    private void LoadWindowIcon()
    {
        try
        {
            var bitmap = AppIconCache.GetBitmap();
            if (bitmap is null)
            {
                return;
            }
            Icon = bitmap;
            WindowIcon.Source = bitmap;
        }
        catch (Exception e)
        {
            Log.Warning($"[组件库] 窗口图标加载失败: {e.Message}");
        }
    }

    private void BuildNav()
    {
        var allItem = CreateNavItem(AllCategory, AppUtils.Tr("component_library.all_components"),
            AppIcons.Library, _registry.Count);
        Nav.MenuItems.Add(allItem);
        var counts = _registry.GetCategoryCounts();
        foreach (var category in _registry.GetCategoryInfos())
        {
            Nav.MenuItems.Add(CreateNavItem(category.Key, CategoryText(category),
                CategoryGlyph(category.Icon), counts.GetValueOrDefault(category.Key)));
        }
        Nav.SelectedItem = allItem;
    }

    private static FANavigationViewItem CreateNavItem(string key, string label, string glyph, int count)
    {
        var icon = new FAFontIconSource
        {
            FontFamily = FAIcons.SymbolsFont,
            Glyph = glyph,
            FontSize = 20,
        };
        var item = new FANavigationViewItem
        {
            Content = label,
            Tag = key,
            IconSource = icon,
        };
        if (count > 0)
        {
            item.InfoBadge = new FAInfoBadge { Value = count };
        }
        return item;
    }

    private void OnNavSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs e)
    {
        if (!_ready || e.SelectedItem is not FANavigationViewItem { Tag: string key })
        {
            return;
        }
        _selectedCategory = key;
        ApplyFilter();
        CardScroll.Offset = new Vector(0, 0);
    }

    private void BuildCardLabels()
    {
        foreach (var category in _registry.GetCategoryInfos())
        {
            _cardLabels[category.Key] = CategoryText(category);
        }
    }

    private ComponentCard GetOrCreateCard(ComponentDefinition definition)
    {
        if (_cards.TryGetValue(definition.Id, out var card))
        {
            return card;
        }
        var label = _cardLabels.GetValueOrDefault(definition.Category, definition.Category);
        card = new ComponentCard(definition, label, OnCardSelected, Activate);
        card.SetPlaced(_counts.GetValueOrDefault(definition.Id));
        _cards[definition.Id] = card;
        return card;
    }

    private void ApplyFilter()
    {
        if (!_ready)
        {
            return;
        }
        _filterGeneration++;
        _filterDefs = _registry.Search(SearchBox.Text, _selectedCategory).ToList();
        _filterIndex = 0;
        CardPanel.Children.Clear();
        if (_opened)
        {
            AppendFilterBatch();
        }
        UpdateHeader(_filterDefs.Count);
        EmptyState.IsVisible = _filterDefs.Count == 0;
        EmptyText.Text = string.IsNullOrWhiteSpace(SearchBox.Text)
            ? AppUtils.Tr("component_library.no_components")
            : AppUtils.Tr("component_library.no_result");
        if (_selected is not null && _filterDefs.All(d => d.Id != _selected.Id))
        {
            ShowDetail(null);
        }
    }

    private void QueueInitialFill()
    {
        var generation = _filterGeneration;
        DispatcherTimer.RunOnce(() =>
        {
            if (_opened && generation == _filterGeneration)
            {
                AppendFilterBatch();
            }
        }, TimeSpan.FromMilliseconds(24));
    }

    // 分批挂卡片
    private void AppendFilterBatch()
    {
        var generation = _filterGeneration;
        var limit = 4;
        var added = 0;
        while (_filterIndex < _filterDefs.Count && added < limit)
        {
            var definition = _filterDefs[_filterIndex++];
            CardPanel.Children.Add(GetOrCreateCard(definition));
            added++;
        }
        if (_opened)
        {
            EnsurePreviewPump();
        }
        if (_filterIndex < _filterDefs.Count)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (generation == _filterGeneration && _ready && _opened)
                {
                    AppendFilterBatch();
                }
            }, DispatcherPriority.Background);
        }
    }

    private void UpdateHeader(int count)
    {
        CategoryTitle.Text = _selectedCategory == AllCategory
            ? AppUtils.Tr("component_library.all_components")
            : CategoryLabel(_selectedCategory);
        CategorySubtitle.Text = AppUtils.Tr("component_library.result_count", ("count", count));
    }

    private void OnCardSelected(ComponentCard card) => ShowDetail(card.Definition);

    private void Activate(ComponentDefinition definition)
    {
        DefinitionActivated?.Invoke(definition.Id);
        RefreshPlaced();
    }

    private void EnsurePreviewPump()
    {
        if (_previewPumpRunning || !_opened)
        {
            return;
        }
        _previewCts ??= new CancellationTokenSource();
        _previewPumpRunning = true;
        _ = PumpPreviewsAsync(_previewCts);
    }

    // 分批加载预览
    private async Task PumpPreviewsAsync(CancellationTokenSource source)
    {
        var token = source.Token;
        var filled = 0;
        try
        {
            while (!token.IsCancellationRequested && _opened)
            {
                var batch = new List<ComponentCard>(3);
                foreach (var child in CardPanel.Children)
                {
                    if (child is ComponentCard card && !card.HasPreview && !_previewing.Contains(card.Definition.Id))
                    {
                        batch.Add(card);
                        if (batch.Count >= 3)
                        {
                            break;
                        }
                    }
                }
                if (batch.Count == 0)
                {
                    if (_filterIndex < _filterDefs.Count)
                    {
                        await Task.Delay(16, token);
                        continue;
                    }
                    break;
                }
                foreach (var card in batch)
                {
                    _previewing.Add(card.Definition.Id);
                }
                var tasks = batch.Select(card => _previews.GetAsync(card.Definition)).ToArray();
                Bitmap?[] bitmaps;
                try
                {
                    bitmaps = await Task.WhenAll(tasks);
                }
                catch (Exception e)
                {
                    Log.Debug($"[组件库] 预览批量加载失败: {e.Message}");
                    bitmaps = new Bitmap?[batch.Count];
                }
                if (token.IsCancellationRequested || !_opened)
                {
                    break;
                }
                for (var i = 0; i < batch.Count; i++)
                {
                    if (bitmaps[i] is not null)
                    {
                        batch[i].SetPreview(bitmaps[i]);
                    }
                    _previewing.Remove(batch[i].Definition.Id);
                }
                filled += batch.Count;
                GlimpseonMain.JankLog($"[JANK] Lib PreviewBatch {filled} t={GlimpseonMain.JankNow}");
                await Task.Delay(16, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Log.Warning($"[组件库] 预览加载失败: {e.Message}");
        }
        finally
        {
            if (ReferenceEquals(_previewCts, source))
            {
                _previewPumpRunning = false;
                if (_opened && !token.IsCancellationRequested && HasPendingPreview())
                {
                    EnsurePreviewPump();
                }
            }
        }
    }

    private bool HasPendingPreview()
    {
        if (_filterIndex < _filterDefs.Count)
        {
            return true;
        }
        foreach (var child in CardPanel.Children)
        {
            if (child is ComponentCard card && !card.HasPreview && !_previewing.Contains(card.Definition.Id))
            {
                return true;
            }
        }
        return false;
    }

    private void CancelPreviews()
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = null;
        _previewing.Clear();
        _previewPumpRunning = false;
    }

    private void OnThemeChanged()
    {
        if (!_ready || ActualThemeVariant == _theme)
        {
            return;
        }
        _theme = ActualThemeVariant;
        DetailPreviewImage.Source = null;
        CancelPreviews();
        foreach (var card in _cards.Values)
        {
            card.ClearPreview();
        }
        _previews.Clear();
        if (_selected is not null)
        {
            ShowDetail(_selected);
        }
        if (_opened)
        {
            EnsurePreviewPump();
        }
    }

    private async void ShowDetail(ComponentDefinition? definition)
    {
        _selected = definition;
        var version = ++_detailVersion;
        var hasDetail = definition is not null;
        ContentGrid.ColumnDefinitions[1].Width = hasDetail ? new GridLength(300) : new GridLength(0);
        ContentGrid.ColumnSpacing = hasDetail ? 20 : 0;
        DetailColumn.IsVisible = hasDetail;
        foreach (var card in _cards.Values)
        {
            card.SetSelected(ReferenceEquals(card.Definition, definition));
        }
        DetailBody.IsVisible = definition is not null;
        DetailEmpty.IsVisible = definition is null;
        DetailPreviewImage.Source = null;
        if (definition is null)
        {
            return;
        }

        DetailName.Text = definition.DisplayName;
        DetailDesc.Text = definition.Description;
        DetailDesc.IsVisible = !string.IsNullOrWhiteSpace(definition.Description);
        MetaCategoryValue.Text = CategoryLabel(definition.Category);
        MetaSizeValue.Text = $"{definition.DefaultWidth:0} × {definition.DefaultHeight:0}";
        MetaIdValue.Text = definition.Id;
        var aspect = definition.DefaultWidth / Math.Max(1.0, definition.DefaultHeight);
        DetailPreviewHost.Height = aspect < 0.8 ? 300 : aspect < 1.25 ? 220 : 176;
        UpdateDetailPlaced();
        var bitmap = await _previews.GetAsync(definition);
        if (version == _detailVersion && ReferenceEquals(_selected, definition))
        {
            DetailPreviewImage.Source = bitmap;
        }
    }

    private void UpdateDetailPlaced()
    {
        if (_selected is null)
        {
            return;
        }
        var count = _counts.GetValueOrDefault(_selected.Id);
        DetailPlaced.Text = count > 0
            ? AppUtils.Tr("component_library.placed_count", ("count", count))
            : AppUtils.Tr("component_library.no_placed");
    }

    private IReadOnlyDictionary<string, int> GetPlacedCounts()
    {
        try
        {
            return _placedCounts?.Invoke() ?? NoCounts;
        }
        catch (Exception e)
        {
            Log.Warning($"[组件库] 已放置统计失败: {e.Message}");
            return NoCounts;
        }
    }

    private static string CategoryLabel(string key)
    {
        var category = ComponentCategories.All.FirstOrDefault(c =>
            string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));
        return category is null ? key : CategoryText(category);
    }

    private static string CategoryText(ComponentCategoryInfo category)
    {
        var text = AppUtils.Tr(category.LocaleKey);
        return text == category.LocaleKey ? category.Key : text;
    }

    private static string CategoryGlyph(string icon) => icon switch
    {
        "Clock" => AppIcons.Clock,
        "Sun" => AppIcons.Sun,
        "Info" => AppIcons.Info,
        "Music" => AppIcons.Music,
        "Grid" => AppIcons.Grid,
        "Education" => AppIcons.Education,
        "Wrench" => AppIcons.Wrench,
        "Settings" => AppIcons.Settings,
        "Books" => AppIcons.Books,
        _ => AppIcons.Grid,
    };
}

/// <summary>自适应卡片面板</summary>
public sealed class ComponentCardPanel : Panel
{
    public double MinItemWidth { get; set; } = 196;

    public double MaxItemWidth { get; set; } = 300;

    public double ColumnSpacing { get; set; } = 14;

    public double RowSpacing { get; set; } = 14;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 0;
        var count = Children.Count;
        if (count == 0)
        {
            return new Size(width, 0);
        }

        var (columns, itemWidth, _) = Plan(width, count);
        var total = 0.0;
        for (var i = 0; i < count; i += columns)
        {
            var rowHeight = 0.0;
            for (var j = 0; j < columns && i + j < count; j++)
            {
                var child = Children[i + j];
                child.Measure(new Size(itemWidth, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            }
            total += rowHeight;
            if (i + columns < count)
            {
                total += RowSpacing;
            }
        }
        return new Size(width, total);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = double.IsFinite(finalSize.Width) ? finalSize.Width : 0;
        var count = Children.Count;
        if (count == 0)
        {
            return finalSize;
        }

        var (columns, itemWidth, offset) = Plan(width, count);
        var y = 0.0;
        for (var i = 0; i < count; i += columns)
        {
            var rowHeight = 0.0;
            for (var j = 0; j < columns && i + j < count; j++)
            {
                rowHeight = Math.Max(rowHeight, Children[i + j].DesiredSize.Height);
            }
            for (var j = 0; j < columns && i + j < count; j++)
            {
                var child = Children[i + j];
                child.Arrange(new Rect(offset + j * (itemWidth + ColumnSpacing), y, itemWidth, rowHeight));
            }
            y += rowHeight;
            if (i + columns < count)
            {
                y += RowSpacing;
            }
        }
        return finalSize;
    }

    private (int Columns, double ItemWidth, double Offset) Plan(double width, int count)
    {
        var columns = Math.Max(1,
            (int)Math.Floor((width + ColumnSpacing) / (MinItemWidth + ColumnSpacing)));
        columns = Math.Min(columns, count);
        var itemWidth = (width - (columns - 1) * ColumnSpacing) / columns;
        if (itemWidth > MaxItemWidth)
        {
            itemWidth = MaxItemWidth;
        }
        if (itemWidth < 1)
        {
            itemWidth = Math.Max(1, width);
        }
        var rowWidth = columns * itemWidth + (columns - 1) * ColumnSpacing;
        var offset = Math.Max(0, (width - rowWidth) / 2);
        return (columns, itemWidth, offset);
    }
}
