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

// RandomPickerWidget
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Glimpseon.Core;

namespace Glimpseon.UI;

/// <summary>随机点名 名单取自活动花名册</summary>
public sealed class RandomPickerWidget : WidgetCardBase
{
    private readonly TextBlock _title = CardChrome.Title(AppUtils.Tr("random_picker.title"));
    private readonly TextBlock _count = new()
    {
        FontSize = WidgetType.Micro,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _name = new()
    {
        FontFamily = WidgetFonts.Num,
        FontWeight = WidgetWeight.Display,
        FontSize = 40,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly TextBlock _status = new()
    {
        FontSize = WidgetType.Micro,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    private readonly TimerPill _action;
    private readonly DispatcherTimer _rollTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };

    private List<string> _names = new();
    private readonly List<string> _bag = new();
    private long _rollUntilTick;
    private string? _lastPicked;
    private bool _rolling;

    public RandomPickerWidget(ComponentDefinition definition) : base(definition)
    {
        var head = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            Children = { _title },
        };
        Grid.SetColumn(_count, 1);
        head.Children.Add(_count);

        _action = new TimerPill(AppUtils.Tr("random_picker.start"), TimerPill.PillKind.Primary,
            36, WidgetType.Title, 22)
        {
            DarkProvider = () => CardIsDark,
            Width = 150,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _action.Clicked += StartRoll;

        var center = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _name, _status },
        };
        var root = new Grid
        {
            Margin = new Thickness(WidgetSpace.Pad),
            RowDefinitions = RowDefinitions.Parse("Auto,*,Auto"),
            RowSpacing = WidgetSpace.GapXs,
            Children = { head },
        };
        Grid.SetRow(center, 1);
        Grid.SetRow(_action, 2);
        root.Children.Add(center);
        root.Children.Add(_action);
        Card.Child = root;
        Content = Card;

        _rollTimer.Tick += (_, _) => TickRoll();
        SizeChanged += (_, _) => Relayout();
        ActualThemeVariantChanged += (_, _) =>
        {
            if (ShouldApplyThemeChange())
            {
                ApplyPalette();
            }
        };
        AppearanceChanged += ApplyPalette;
        // 挂载时加载名单
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ReloadNames();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        // 移除组件时停表 避免定时器持有实例
        _rollTimer.Stop();
        _rolling = false;
        base.OnDetachedFromVisualTree(e);
    }

    private void ReloadNames()
    {
        var names = RosterProvider.GetNames();
        if (!names.SequenceEqual(_names))
        {
            _names = names;
            // 名单变化后重开一轮
            _bag.Clear();
        }
        _count.Text = AppUtils.Tr("random_picker.total", ("count", _names.Count));
        if (!_rolling)
        {
            _action.Text = AppUtils.Tr("random_picker.start");
        }
        if (_names.Count == 0)
        {
            _lastPicked = null;
            _name.Text = AppUtils.Tr("random_picker.empty");
            _status.Text = AppUtils.Tr("random_picker.empty_hint");
        }
        else if (_lastPicked is not null && _names.Contains(_lastPicked))
        {
            // 重新挂载时保留上次结果
            _name.Text = _lastPicked;
            _status.Text = AppUtils.Tr("random_picker.picked");
        }
        else if (!_rolling)
        {
            _name.Text = AppUtils.Tr("random_picker.ready");
            _status.Text = "";
        }
        ApplyPalette();
    }

    private void StartRoll()
    {
        if (_rolling || _names.Count == 0)
        {
            return;
        }
        _rolling = true;
        _rollUntilTick = Environment.TickCount64 + 1200;
        _action.Text = AppUtils.Tr("random_picker.rolling");
        _action.Opacity = 0.7;
        _status.Text = "";
        _name.Foreground = CardAccent.Brush();
        _rollTimer.Start();
    }

    private void TickRoll()
    {
        if (!_rolling || _names.Count == 0)
        {
            _rollTimer.Stop();
            _rolling = false;
            return;
        }
        _name.Text = RandomName(_name.Text);
        Relayout();
        if (Environment.TickCount64 < _rollUntilTick)
        {
            return;
        }
        _rollTimer.Stop();
        _rolling = false;
        _lastPicked = NextFromBag();
        _name.Text = _lastPicked;
        _action.Text = AppUtils.Tr("random_picker.start");
        _action.Opacity = 1;
        _status.Text = AppUtils.Tr("random_picker.picked");
        ApplyPalette();
        Relayout();
    }

    // 一轮内不重复 跨轮不连抽
    private string NextFromBag()
    {
        if (_bag.Count == 0)
        {
            _bag.AddRange(_names);
            for (var i = _bag.Count - 1; i > 0; i--)
            {
                var j = Random.Shared.Next(i + 1);
                (_bag[i], _bag[j]) = (_bag[j], _bag[i]);
            }
            if (_bag.Count > 1 && _bag[^1] == _lastPicked)
            {
                var j = Random.Shared.Next(_bag.Count - 1);
                (_bag[j], _bag[^1]) = (_bag[^1], _bag[j]);
            }
        }
        var name = _bag[^1];
        _bag.RemoveAt(_bag.Count - 1);
        return name;
    }

    // 避免连续抽中同一人
    private string RandomName(string? exclude)
    {
        for (var i = 0; i < 8; i++)
        {
            var name = _names[Random.Shared.Next(_names.Count)];
            if (name != exclude)
            {
                return name;
            }
        }
        return _names[Random.Shared.Next(_names.Count)];
    }

    private void ApplyPalette()
    {
        var p = WidgetSurfacePalette.Resolve(CardIsDark);
        _title.Foreground = CardInk.Fg(p);
        _count.Foreground = CardInk.Muted(p);
        _name.Foreground = _rolling ? CardAccent.Brush() : CardInk.Fg(p);
        _status.Foreground = CardInk.Muted(p);
        _action.ApplyTheme();
        _action.Opacity = _names.Count == 0 ? 0.45 : _rolling ? 0.7 : 1;
        Relayout();
    }

    private void Relayout()
    {
        if (Bounds.Width <= 1)
        {
            return;
        }
        var width = Math.Max(80, Bounds.Width - WidgetSpace.Pad * 2);
        _name.FontSize = CardText.Fit(_name.Text, _name.FontFamily, WidgetWeight.Display,
            width - 16, 40, 20, 52);
        _name.LetterSpacing = WidgetType.DisplaySpacing(_name.FontSize);
    }
}
