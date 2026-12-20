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

// TodoListWidget
using System.IO;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Controls.Primitives;
using FluentAvalonia.UI.Controls;
using Glimpseon.Core;
using IOPath = System.IO.Path;

namespace Glimpseon.UI;

/// <summary>待办清单 勾选 增删 本地持久化</summary>
public sealed class TodoListWidget : WidgetCardBase
{
    private sealed class TodoItem
    {
        public string Text { get; set; } = "";
        public bool Done { get; set; }
    }

    private readonly bool _preview;
    private readonly List<TodoItem> _items = new();
    private readonly TextBlock _title = CardChrome.Title("");
    private readonly TextBlock _count = new()
    {
        FontSize = WidgetType.Micro,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Right,
    };
    private readonly TextBox _input;
    private readonly Border _addButton;
    private readonly StackPanel _list = new() { Spacing = 0 };
    // 与其他卡片共用统一空态(图标 + 标题 + 说明)
    private readonly CardEmptyState _emptyView = new(
        FAIcons.Glyph(AppIcons.Check, 26),
        AppUtils.Tr("todo.empty"),
        AppUtils.Tr("todo.empty_hint"));
    private readonly Grid _body = new();
    private readonly ScrollViewer _scroll;
    private readonly DispatcherTimer _saveTimer;
    private string? _dataFile;
    private bool _loaded;
    private bool _ready;
    private bool _dirty;
    private int _loadVersion;
    private Task _saveChain = Task.CompletedTask;

    public TodoListWidget(ComponentDefinition definition) : base(definition)
    {
        _preview = PreviewSamples.Active;
        _title.Text = AppUtils.Tr("todo.title");

        var head = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            Children = { _title },
        };
        Grid.SetColumn(_count, 1);
        head.Children.Add(_count);

        _input = new TextBox
        {
            Height = 32,
            FontSize = WidgetType.Body,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(WidgetSpace.Gap, 0, WidgetSpace.Gap, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            PlaceholderText = AppUtils.Tr("todo.placeholder"),
        };
        foreach (var key in new[]
                 {
                     "TextControlBackground", "TextControlBackgroundPointerOver",
                     "TextControlBackgroundFocused", "TextControlBackgroundDisabled",
                 })
        {
            _input.Resources[key] = Brushes.Transparent;
        }
        foreach (var key in new[]
                 {
                     "TextControlBorderBrush", "TextControlBorderBrushPointerOver",
                     "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled",
                 })
        {
            _input.Resources[key] = Brushes.Transparent;
        }

        var addIcon = FAIcons.Glyph(AppIcons.Add, 12);
        addIcon.HorizontalAlignment = HorizontalAlignment.Center;
        addIcon.VerticalAlignment = VerticalAlignment.Center;
        _addButton = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = addIcon,
        };
        _addButton.PointerEntered += (_, _) =>
        {
            _addButton.Background = CardAccent.Brush(0.28);
            if (_addButton.Child is FAFontIcon hoverIcon)
            {
                hoverIcon.Foreground = CardAccent.Brush();
            }
        };
        _addButton.PointerExited += (_, _) => ApplyPalette();
        _addButton.AddHandler(PointerPressedEvent, (_, e) => e.Handled = true, RoutingStrategies.Bubble);
        _addButton.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            AddFromInput();
        };

        var inputRow = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            ColumnSpacing = WidgetSpace.GapXs,
            Children = { _input },
        };
        Grid.SetColumn(_addButton, 1);
        inputRow.Children.Add(_addButton);

        var scroll = new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _scroll = scroll;
        _body.Children.Add(scroll);
        _body.Children.Add(_emptyView);

        var root = new Grid
        {
            Margin = new Thickness(WidgetSpace.PadCompact),
            RowDefinitions = RowDefinitions.Parse("Auto,Auto,*"),
            RowSpacing = WidgetSpace.Gap,
            Children = { head },
        };
        Grid.SetRow(inputRow, 1);
        Grid.SetRow(_body, 2);
        root.Children.Add(inputRow);
        root.Children.Add(_body);
        Card.Child = root;
        Content = Card;

        _input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
            {
                return;
            }
            e.Handled = true;
            AddFromInput();
        };

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            Save();
        };

        _ready = true;
        if (_preview)
        {
            _items.Add(new TodoItem { Text = "语文背诵 赤壁赋", Done = true });
            _items.Add(new TodoItem { Text = "数学练习册 P42" });
            _items.Add(new TodoItem { Text = "整理英语错题本" });
            Rebuild();
        }
        ApplyPalette();
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_loaded || _preview)
        {
            return;
        }
        _loaded = true;
        if (string.IsNullOrEmpty(ComponentId))
        {
            return;
        }
        _dataFile = IOPath.Combine(Paths.DataUser, "todo", $"{ComponentId}.json");
        _ = LoadAsync();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (_saveTimer.IsEnabled)
        {
            _saveTimer.Stop();
            Save();
        }
        base.OnDetachedFromVisualTree(e);
    }

    // 后台读待办
    private async Task LoadAsync()
    {
        var file = _dataFile;
        if (file is null)
        {
            return;
        }
        var version = ++_loadVersion;
        List<TodoItem>? items = null;
        try
        {
            if (File.Exists(file))
            {
                items = await Task.Run(() =>
                {
                    var list = new List<TodoItem>();
                    if (JsonNode.Parse(File.ReadAllText(file)) is JsonObject obj && obj["items"] is JsonArray arr)
                    {
                        foreach (var node in arr.OfType<JsonObject>())
                        {
                            var text = node["text"]?.GetValue<string>() ?? "";
                            if (text.Length == 0)
                            {
                                continue;
                            }
                            list.Add(new TodoItem
                            {
                                Text = text,
                                Done = node["done"]?.GetValue<bool>() == true,
                            });
                        }
                    }
                    return list;
                });
            }
        }
        catch (Exception ex)
        {
            Log.Warning($"[Todo] 读取失败: {ex.Message}");
        }
        if (version != _loadVersion || items is null || _items.Count > 0 || _dirty)
        {
            return;
        }
        if (VisualRoot is null)
        {
            _loaded = false;
            return;
        }
        _items.AddRange(items);
        Rebuild();
    }

    private void AddFromInput()
    {
        var text = _input.Text?.Trim();
        if (string.IsNullOrEmpty(text) || _items.Count >= 100)
        {
            return;
        }
        _items.Add(new TodoItem { Text = text });
        _dirty = true;
        _input.Text = "";
        Rebuild();
        Save();
    }

    private void Toggle(TodoItem item)
    {
        item.Done = !item.Done;
        _dirty = true;
        Rebuild();
        ScheduleSave();
    }

    private void Remove(TodoItem item)
    {
        _items.Remove(item);
        _dirty = true;
        Rebuild();
        Save();
    }

    private void Rebuild()
    {
        if (!_ready)
        {
            return;
        }
        var p = WidgetSurfacePalette.Resolve(CardIsDark);
        _list.Children.Clear();
        foreach (var item in _items)
        {
            _list.Children.Add(BuildRow(item, p));
        }
        var done = _items.Count(i => i.Done);
        _count.Text = AppUtils.Tr("todo.count", ("done", done), ("total", _items.Count));
        _emptyView.IsVisible = _items.Count == 0;
        _emptyView.Apply(p);
        _scroll.IsVisible = _items.Count > 0;
    }

    private Border BuildRow(TodoItem item, WidgetSurfacePalette p)
    {
        var check = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.4),
            BorderBrush = item.Done ? Brushes.Transparent : new SolidColorBrush(p.Text, 0.34),
            Background = item.Done ? CardAccent.Brush() : Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = UiCursors.Hand,
        };
        if (item.Done)
        {
            var mark = FAIcons.Glyph(AppIcons.Check, 9);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            mark.VerticalAlignment = VerticalAlignment.Center;
            mark.Foreground = CardAccent.Ink();
            check.Child = mark;
        }
        check.AddHandler(PointerPressedEvent, (_, e) => e.Handled = true, RoutingStrategies.Bubble);
        check.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            Toggle(item);
        };

        var text = new TextBlock
        {
            Text = item.Text,
            FontSize = WidgetType.Body,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(WidgetSpace.Gap, 0, WidgetSpace.Gap, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextDecorations = item.Done ? TextDecorations.Strikethrough : null,
            Foreground = item.Done ? CardInk.Faint(p) : CardInk.Fg(p),
        };

        var remove = FAIcons.Glyph(AppIcons.Close, 10);
        remove.VerticalAlignment = VerticalAlignment.Center;
        remove.Foreground = CardInk.Faint(p);
        remove.Opacity = 0;
        remove.Cursor = UiCursors.Hand;
        remove.AddHandler(PointerPressedEvent, (_, e) => e.Handled = true, RoutingStrategies.Bubble);
        remove.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            Remove(item);
        };

        var row = new Border
        {
            Padding = new Thickness(0, 5),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = new SolidColorBrush(p.Line, 0.28),
        };
        var grid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto"),
            Children = { check },
        };
        // 文字必须落在第 1 列 否则和勾选框同格 勾会压在字上
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Grid.SetColumn(remove, 2);
        grid.Children.Add(remove);
        row.Child = grid;
        row.PointerEntered += (_, _) => remove.Opacity = 1;
        row.PointerExited += (_, _) => remove.Opacity = 0;
        return row;
    }

    private void ScheduleSave()
    {
        if (_preview)
        {
            return;
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Save()
    {
        if (_preview || _dataFile is null)
        {
            return;
        }
        _dirty = false;
        var file = _dataFile;
        try
        {
            var items = new JsonArray();
            foreach (var item in _items)
            {
                items.Add(new JsonObject
                {
                    ["text"] = item.Text,
                    ["done"] = item.Done,
                });
            }
            var json = new JsonObject { ["items"] = items }.ToJsonString();
            // 串行写盘
            _saveChain = _saveChain.ContinueWith(_ => WriteFile(file, json), TaskScheduler.Default);
        }
        catch (Exception e)
        {
            Log.Warning($"[Todo] 保存失败: {e.Message}");
        }
    }

    private static void WriteFile(string file, string json)
    {
        try
        {
            var dir = IOPath.GetDirectoryName(file);
            if (dir is not null)
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(file, json);
        }
        catch (Exception e)
        {
            Log.Warning($"[Todo] 保存失败: {e.Message}");
        }
    }

    protected override void ApplyCardStyle()
    {
        base.ApplyCardStyle();
        if (!_ready)
        {
            return;
        }
        ApplyPalette();
    }

    private void ApplyPalette()
    {
        var p = WidgetSurfacePalette.Resolve(CardIsDark);
        _title.Foreground = CardInk.Fg(p);
        _count.Foreground = CardInk.Muted(p);
        _input.Foreground = CardInk.Fg(p);
        _input.CaretBrush = CardAccent.Brush();
        _input.PlaceholderForeground = new SolidColorBrush(p.Text, CardInk.FaintOpacity);
        _input.SelectionBrush = CardAccent.Brush(0.28);
        _input.SelectionForegroundBrush = CardInk.Fg(p);
        // 新增是主操作 与公告/作业板同样的强调色底
        _addButton.Background = CardAccent.Brush(0.16);
        if (_addButton.Child is FAFontIcon icon)
        {
            icon.Foreground = CardAccent.Brush();
        }
        Rebuild();
    }
}
