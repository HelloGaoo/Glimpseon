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

// NativeAnnouncementWidget
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using Glimpseon.Core;
using System.Diagnostics;
using System.Threading.Tasks;
using System.IO;
using Avalonia.Media.Imaging;
using IOPath = System.IO.Path;
using Avalonia.Controls.Shapes;
using System.Text.RegularExpressions;
using Avalonia.Animation;
using Avalonia.Threading;
using Glimpseon.Core.Services;
using Markdown.Avalonia;
using Avalonia.Input.Platform;
using System.Runtime.InteropServices;
using AvColor = Avalonia.Media.Color;
using System.Globalization;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.Utilities;
using Avalonia.VisualTree;


namespace Glimpseon.UI;

/// <summary>
/// 公告栏
/// 顶栏(标题 20px w700 + 计数胶囊 + ＋添加 + 两步确认清空) + 列表(点标记/正文 18px/时间 13px/
/// 24h 内最新条 accent 左边线+新徽标/悬停显编辑删除) + 内联输入(Enter 提交 Esc 取消)
/// 持久化 Announcements 服务
/// </summary>
public sealed class NativeAnnouncementWidget : WidgetCardBase
{
    private readonly TextBlock _title = new();
    private readonly TextBlock _countChip = new();
    private readonly Border _countBorder = new();
    private readonly Border _addBtn = new();
    private readonly Border _clearBtn = new();
    private readonly TextBlock _clearText = new();
    private readonly CardEmptyState _emptyView = new(
        FAIcons.IconGlyph("E789"),
        AppUtils.Tr("announcement.empty"),
        AppUtils.Tr("announcement.empty_hint"));
    private readonly StackPanel _list = new();
    private List<Announcement> _items = new();
    private string _lastSerialized = "";
    private bool _clearArmed;
    private readonly DispatcherTimer _clearTimer;
    private bool _suppressExternal;
    private bool _loadedOnce;
    private bool _externalQueued;
    private int _loadVersion;
    private bool _hasRendered;
    private bool _renderedDark;
    private Color _renderedAccent;

    public NativeAnnouncementWidget(ComponentDefinition definition) : base(definition)
    {
        _clearTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
        _clearTimer.Tick += (_, _) =>
        {
            _clearTimer.Stop();
            _clearArmed = false;
            _clearText.Text = AppUtils.Tr("announcement.clear");
            _clearBtn.Background = new SolidColorBrush(CardTheme.T("chip", IsDarkNow));
        };

        BuildLayout();
        ActualThemeVariantChanged += (_, _) =>
        {
            if (ShouldApplyThemeChange())
            {
                Render();
            }
        };
        if (PreviewSamples.Active)
        {
            _items = Announcements.Load();
            _lastSerialized = SerializeItems(_items);
            _loadedOnce = true;
        }
        Render();
        Log.Debug($"[AN] 公告栏组件初始化(原生) id={ComponentId}");
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Announcements.Changed -= OnExternalChanged;
        Announcements.Changed += OnExternalChanged;
        if (!_loadedOnce)
        {
            _loadedOnce = true;
            _ = ReloadAsync(renderWhenSame: true);
        }
        if (!_hasRendered || _renderedDark != IsDarkNow || _renderedAccent != NativeTheme.Accent())
        {
            Render();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Announcements.Changed -= OnExternalChanged;
        _clearTimer.Stop();
        _externalQueued = false;
        _loadedOnce = false;
        base.OnDetachedFromVisualTree(e);
    }

    private static string SerializeItems(IEnumerable<Announcement> items) =>
        System.Text.Json.JsonSerializer.Serialize(items.Select(a => new { text = a.Text, created = a.Created }));

    // 后台读公告
    private async Task ReloadAsync(bool renderWhenSame)
    {
        var version = ++_loadVersion;
        List<Announcement> items;
        try
        {
            items = await Task.Run(Announcements.Load);
        }
        catch (Exception e)
        {
            Log.Warning($"[AN] 读取失败: {e.Message}");
            return;
        }
        if (version != _loadVersion)
        {
            return;
        }
        if (VisualRoot is null)
        {
            _loadedOnce = false;
            return;
        }
        var json = SerializeItems(items);
        if (!renderWhenSame && json == _lastSerialized)
        {
            return;
        }
        _items = items;
        _lastSerialized = json;
        Render();
    }

    private bool IsDarkNow => CardIsDark;

    private void BuildLayout()
    {
        _title.Text = AppUtils.Tr("announcement.title");
        _title.FontSize = WidgetType.Title;
        _title.FontWeight = WidgetWeight.Title;
        _title.VerticalAlignment = VerticalAlignment.Center;

        _countBorder.Child = _countChip;
        _countChip.FontSize = WidgetType.Label;
        _countChip.FontWeight = WidgetWeight.Title;
        _countBorder.Padding = new Thickness(WidgetSpace.Gap, 2);
        _countBorder.CornerRadius = new CornerRadius(WidgetSpace.RadiusPill);
        _countBorder.VerticalAlignment = VerticalAlignment.Center;

        _addBtn.Child = new TextBlock { Text = "+ " + AppUtils.Tr("announcement.add"), FontSize = WidgetType.Label, FontWeight = WidgetWeight.Title };
        _addBtn.Padding = new Thickness(10, 3);
        _addBtn.CornerRadius = new CornerRadius(WidgetSpace.RadiusInner);
        _addBtn.Cursor = new Cursor(StandardCursorType.Hand);
        _addBtn.VerticalAlignment = VerticalAlignment.Center;
        _addBtn.PointerEntered += (_, _) => StyleAddBtn(48);
        _addBtn.PointerExited += (_, _) => StyleAddBtn(28);
        _addBtn.PointerReleased += (_, _) => StartAdd();

        _clearBtn.Child = _clearText;
        _clearText.Text = AppUtils.Tr("announcement.clear");
        _clearText.FontSize = WidgetType.Label;
        _clearText.FontWeight = WidgetWeight.Title;
        _clearBtn.Padding = new Thickness(10, 3);
        _clearBtn.CornerRadius = new CornerRadius(WidgetSpace.RadiusInner);
        _clearBtn.Cursor = new Cursor(StandardCursorType.Hand);
        _clearBtn.VerticalAlignment = VerticalAlignment.Center;
        _clearBtn.PointerReleased += (_, _) => OnClearClicked();

        var topGrid = new Grid { ColumnDefinitions = Avalonia.Controls.ColumnDefinitions.Parse("Auto,Auto,*,Auto,Auto,Auto") };
        topGrid.ColumnSpacing = WidgetSpace.Gap;
        var anHistoryBtn = CardTheme.TagButton(AppUtils.Tr("announcement.history"), WidgetType.Label, () => IsDarkNow);
        anHistoryBtn.PointerReleased += (_, _) => ComponentExpander.Show(this, AppUtils.Tr("announcement.history"),
            DailyLogPanel.ForAnnouncements());
        Grid.SetColumn(_title, 0);
        Grid.SetColumn(_countBorder, 1);
        Grid.SetColumn(anHistoryBtn, 3);
        Grid.SetColumn(_addBtn, 4);
        Grid.SetColumn(_clearBtn, 5);
        topGrid.Children.Add(_title);
        topGrid.Children.Add(_countBorder);
        topGrid.Children.Add(anHistoryBtn);
        topGrid.Children.Add(_addBtn);
        topGrid.Children.Add(_clearBtn);

        var scroll = new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var body = new Grid();
        body.Children.Add(scroll);
        body.Children.Add(_emptyView);

        var root = new Grid
        {
            RowDefinitions = Avalonia.Controls.RowDefinitions.Parse("Auto,*"),
            Margin = new Thickness(WidgetSpace.PadCompact, WidgetSpace.GapXs, WidgetSpace.PadCompact, WidgetSpace.PadCompact),
        };
        Grid.SetRow(topGrid, 0);
        Grid.SetRow(body, 1);
        root.Children.Add(topGrid);
        root.Children.Add(body);
        Card.Child = root;
        Content = Card;
    }

    private static string NowStr() => DateTime.Now.ToString("yyyy-MM-dd HH:mm");

    // 原版 fmtTime: 当年 MM-DD HH:mm 跨年完整
    private static bool TryParseCreated(string? created, out DateTime time) =>
        DateTime.TryParseExact(created, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    private static string FmtTime(string? created)
    {
        if (string.IsNullOrEmpty(created))
        {
            return "";
        }
        if (!TryParseCreated(created, out var time))
        {
            return created;
        }
        return time.Year != DateTime.Now.Year
            ? time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : time.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    // 原版 isFresh: 24h 内
    private static bool IsFresh(string? created) =>
        TryParseCreated(created, out var time) && DateTime.Now - time < TimeSpan.FromHours(24);

    private void Commit()
    {
        _suppressExternal = true;
        _lastSerialized = SerializeItems(_items);
        Announcements.Save(_items);
        _suppressExternal = false;
    }

    private void OnExternalChanged()
    {
        if (_suppressExternal || _externalQueued)
        {
            return;
        }
        _externalQueued = true;
        Dispatcher.UIThread.Post(async () =>
        {
            _externalQueued = false;
            await ReloadAsync(renderWhenSame: false);
        });
    }

    private void OnClearClicked()
    {
        if (_items.Count == 0)
        {
            return;
        }
        if (!_clearArmed)
        {
            _clearArmed = true;
            _clearText.Text = AppUtils.Tr("announcement.confirm_clear");
            _clearBtn.Background = new SolidColorBrush(Color.FromArgb(230, 229, 72, 77));
            _clearText.Foreground = Brushes.White;
            _clearTimer.Stop();
            _clearTimer.Start();
            return;
        }
        _clearArmed = false;
        _clearTimer.Stop();
        _clearText.Text = AppUtils.Tr("announcement.clear");
        _items.Clear();
        Commit();
        Render();
    }

    private TextBox MakeInlineInput(string? initial, string placeholder, double fontSize)
    {
        var input = new TextBox
        {
            Text = initial ?? "",
            PlaceholderText = placeholder,
            FontSize = fontSize,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(CardTheme.T("chip", IsDarkNow)),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 8),
            AcceptsReturn = false,
        };
        input.Foreground = new SolidColorBrush(CardTheme.T("ink", IsDarkNow));
        return input;
    }

    private void StartAdd()
    {
        _addBtn.IsVisible = false;
        var underline = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 2),
            BorderBrush = new SolidColorBrush(NativeTheme.Accent()),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = MakeInlineInput(null, AppUtils.Tr("announcement.item_ph"), WidgetType.Body),
        };
        var input = (TextBox)underline.Child!;
        var finished = false;
        var finish = (bool save) =>
        {
            if (finished)
            {
                return;
            }
            finished = true;
            _addBtn.IsVisible = true;
            var v = input.Text?.Trim() ?? "";
            if (save && v.Length > 0)
            {
                _items.Insert(0, new Announcement(v, NowStr()));
                Commit();
            }
            Render();
        };
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                finish(true);
            }
            else if (e.Key == Key.Escape)
            {
                finish(false);
            }
        };
        input.LostFocus += (_, _) => finish(true);
        _list.Children.Insert(0, underline);
        input.Focus();
    }

    private void StartEdit(int index, Border? oldHost)
    {
        var it = _items[index];
        var finished = false;
        var underline = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 2),
            BorderBrush = new SolidColorBrush(NativeTheme.Accent()),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = MakeInlineInput(it.Text, AppUtils.Tr("announcement.item_ph"), WidgetType.Body),
        };
        var input = (TextBox)underline.Child!;
        var finish = (bool save) =>
        {
            if (finished)
            {
                return;
            }
            finished = true;
            var v = input.Text?.Trim() ?? "";
            if (save && v.Length > 0 && v != it.Text)
            {
                _items[index] = it with { Text = v };
                Commit();
            }
            Render();
        };
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                finish(true);
            }
            else if (e.Key == Key.Escape)
            {
                finish(false);
            }
        };
        input.LostFocus += (_, _) => finish(true);
        if (oldHost is not null && _list.Children.Contains(oldHost))
        {
            var pos = _list.Children.IndexOf(oldHost);
            _list.Children[pos] = underline;
        }
        else
        {
            _list.Children.Insert(0, underline);
        }
        input.Focus();
        input.SelectAll();
    }

    // 主操作强调
    private void StyleAddBtn(int alpha = 28)
    {
        var a = NativeTheme.Accent();
        _addBtn.Background = new SolidColorBrush(Color.FromArgb((byte)alpha, a.R, a.G, a.B));
        ((TextBlock)_addBtn.Child!).Foreground = new SolidColorBrush(a);
    }

    private void Render()
    {
        var dark = IsDarkNow;
        var accent = NativeTheme.Accent();
        // 复用画刷
        var inkBrush = new SolidColorBrush(CardTheme.T("ink", dark));
        var subBrush = new SolidColorBrush(CardTheme.T("sub", dark));
        var chipBrush = new SolidColorBrush(CardTheme.T("chip", dark));
        var lineBrush = new SolidColorBrush(CardTheme.T("line", dark));
        var accentBrush = new SolidColorBrush(accent);
        var accent22Brush = new SolidColorBrush(Color.FromArgb(33, accent.R, accent.G, accent.B));
        _title.Foreground = inkBrush;
        _countChip.Foreground = subBrush;
        _countBorder.Background = chipBrush;
        _countChip.Text = _items.Count > 0 ? _items.Count.ToString() : "";
        _countBorder.IsVisible = _items.Count > 0;
        StyleAddBtn();
        if (!_clearArmed)
        {
            _clearBtn.Background = chipBrush;
            _clearText.Foreground = subBrush;
        }
        _clearBtn.IsVisible = _items.Count > 0;
        _emptyView.Apply(WidgetSurfacePalette.Resolve(dark));
        _emptyView.IsVisible = _items.Count == 0;

        _list.Children.Clear();
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var idx = i;
            var fresh = i == 0 && IsFresh(it.Created);

            var text = new TextBlock
            {
                Text = it.Text,
                FontSize = WidgetType.Body,
                LineHeight = WidgetType.LineHeight(WidgetType.Body),
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = WidgetType.LineHeight(WidgetType.Body) * 3,
                ClipToBounds = true,
                Cursor = UiCursors.Hand,
                Foreground = inkBrush,
            };
            var textHost = new Border { Child = text };
            text.DoubleTapped += (_, _) => StartEdit(idx, textHost);

            var time = new TextBlock
            {
                Text = FmtTime(it.Created),
                FontSize = WidgetType.Label,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = subBrush,
            };

            var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = WidgetSpace.Gap, Margin = new Thickness(0, WidgetSpace.GapXs, 0, 0) };
            meta.Children.Add(time);
            if (fresh)
            {
                meta.Children.Add(new Border
                {
                    Background = accent22Brush,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = AppUtils.Tr("announcement.new"),
                        FontSize = WidgetType.Micro,
                        FontWeight = WidgetWeight.Title,
                        Foreground = accentBrush,
                    },
                });
            }
            // 悬停显示
            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(0, 0, 0, 0), Opacity = 0 };
            var editBtn = CardTheme.IconButton(AppIcons.Edit, 24, false, () => IsDarkNow, iconFont: true);
            editBtn.PointerReleased += (_, _) => StartEdit(idx, textHost);
            var delBtn = CardTheme.IconButton(AppIcons.Close, 24, true, () => IsDarkNow, iconFont: true);
            delBtn.PointerReleased += (_, _) =>
            {
                _items.RemoveAt(idx);
                Commit();
                Render();
            };
            // 悬停整卡时按钮全显
            btns.Children.Add(editBtn);
            btns.Children.Add(delBtn);
            meta.Children.Add(btns);

            var body = new StackPanel();
            body.Children.Add(textHost);
            body.Children.Add(meta);

            var dot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = accentBrush,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, WidgetSpace.Gap, 0, 0),
            };

            var itemGrid = new Grid { ColumnDefinitions = Avalonia.Controls.ColumnDefinitions.Parse("Auto,*") };
            itemGrid.ColumnSpacing = WidgetSpace.Gap;
            Grid.SetColumn(dot, 0);
            Grid.SetColumn(body, 1);
            itemGrid.Children.Add(dot);
            itemGrid.Children.Add(body);

            // 平面列表: 透明底 最新条 accent 左缘 条目间 1px 分隔线
            var itemBorder = new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = fresh ? accentBrush : lineBrush,
                BorderThickness = fresh ? new Thickness(2, 0, 0, 0) : new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(0),
                Padding = new Thickness(fresh ? WidgetSpace.Gap : 0, WidgetSpace.Gap, 0, WidgetSpace.Gap),
                Margin = new Thickness(0, 0, 0, 0),
                Child = itemGrid,
            };
            itemBorder.PointerEntered += (_, _) => btns.Opacity = 1;
            itemBorder.PointerExited += (_, _) => btns.Opacity = 0;
            _list.Children.Add(itemBorder);
        }
        _renderedDark = dark;
        _renderedAccent = accent;
        _hasRendered = true;
    }
}
