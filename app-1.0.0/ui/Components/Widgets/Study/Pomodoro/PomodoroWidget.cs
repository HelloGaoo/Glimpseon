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

// PomodoroWidget
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Glimpseon.Core;

namespace Glimpseon.UI;

/// <summary>番茄钟 专注与休息自动轮转</summary>
public sealed class PomodoroWidget : WidgetCardBase
{
    private const int DotCount = 4;

    private readonly int _focusSeconds;
    private readonly int _breakSeconds;

    private readonly TextBlock _title = CardChrome.Title("");
    private readonly TextBlock _mode = new()
    {
        FontSize = WidgetType.Label,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    private readonly TextBlock _time = new()
    {
        FontFamily = WidgetFonts.Num,
        FontWeight = WidgetWeight.Display,
        FontSize = 36,
        HorizontalAlignment = HorizontalAlignment.Center,
        LetterSpacing = WidgetType.DisplaySpacing(36),
    };
    private readonly TextBlock _hint = new()
    {
        FontSize = WidgetType.Micro,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    private readonly ArcMeter _ring = new();
    private readonly Border[] _dots = new Border[DotCount];
    private readonly TimerPill _main;
    private readonly TimerPill _reset;
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private bool _focus = true;
    private bool _running;
    private int _total;
    private int _remaining;
    private int _completedRounds;
    private DateTime _endAt;

    public PomodoroWidget(ComponentDefinition definition, JsonElement? config) : base(definition)
    {
        _focusSeconds = (int)Math.Clamp(ReadNumber(config, "focus_minutes", 25), 1, 60) * 60;
        _breakSeconds = (int)Math.Clamp(ReadNumber(config, "break_minutes", 5), 1, 30) * 60;
        _total = _focusSeconds;
        _remaining = _focusSeconds;

        _title.Text = AppUtils.Tr("pomodoro.title");

        var dotRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = WidgetSpace.GapXs,
            VerticalAlignment = VerticalAlignment.Center,
        };
        for (var i = 0; i < DotCount; i++)
        {
            var dot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
            };
            _dots[i] = dot;
            dotRow.Children.Add(dot);
        }

        var head = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            Children = { _title },
        };
        Grid.SetColumn(dotRow, 1);
        head.Children.Add(dotRow);

        var center = new StackPanel
        {
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _mode, _time, _hint },
        };
        var ringHost = new Grid
        {
            Width = 176,
            Height = 176,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ringHost.Children.Add(_ring);
        ringHost.Children.Add(center);

        _main = new TimerPill(AppUtils.Tr("pomodoro.start"), TimerPill.PillKind.Primary, 36, WidgetType.Title, 18)
        {
            DarkProvider = () => CardIsDark,
            Width = 112,
        };
        _main.Clicked += ToggleRunning;
        _reset = new TimerPill(AppUtils.Tr("pomodoro.reset"), TimerPill.PillKind.Secondary, 36, WidgetType.Label, 18)
        {
            DarkProvider = () => CardIsDark,
            Width = 96,
        };
        _reset.Clicked += ResetPhase;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = WidgetSpace.Gap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { _main, _reset },
        };

        var root = new Grid
        {
            Margin = new Thickness(WidgetSpace.Pad),
            RowDefinitions = RowDefinitions.Parse("Auto,*,Auto"),
            RowSpacing = WidgetSpace.Gap,
            Children = { head },
        };
        Grid.SetRow(ringHost, 1);
        Grid.SetRow(buttons, 2);
        root.Children.Add(ringHost);
        root.Children.Add(buttons);
        Card.Child = root;
        Content = Card;

        _ticker.Tick += (_, _) => Tick();
        SizeChanged += (_, _) => Relayout();
        ActualThemeVariantChanged += (_, _) => UpdateChrome();
        AppearanceChanged += UpdateChrome;

        if (PreviewSamples.Active)
        {
            _completedRounds = 2;
            _remaining = _focusSeconds;
            UpdateChrome();
            Relayout();
        }
        else
        {
            UpdateChrome();
            Relayout();
        }
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_running)
        {
            _ticker.Start();
        }
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _ticker.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void ToggleRunning()
    {
        if (_running)
        {
            _remaining = LeftSeconds();
            _running = false;
        }
        else
        {
            _endAt = DateTime.Now.AddSeconds(_remaining);
            _running = true;
            _ticker.Start();
        }
        UpdateChrome();
    }

    private void ResetPhase()
    {
        _running = false;
        _remaining = _total;
        UpdateChrome();
    }

    private int LeftSeconds() => _running
        ? Math.Max(0, (int)Math.Ceiling((_endAt - DateTime.Now).TotalSeconds))
        : _remaining;

    private void Tick()
    {
        if (!_running)
        {
            return;
        }
        var left = LeftSeconds();
        if (left <= 0)
        {
            CompletePhase();
            return;
        }
        if (left != _remaining)
        {
            _remaining = left;
            UpdateChrome();
        }
    }

    private void CompletePhase()
    {
        if (_focus)
        {
            _completedRounds++;
        }
        _focus = !_focus;
        _total = _focus
            ? _focusSeconds
            : _completedRounds % DotCount == 0 ? _breakSeconds * 3 : _breakSeconds;
        _remaining = _total;
        _endAt = DateTime.Now.AddSeconds(_remaining);
        UpdateChrome();
    }

    private void UpdateChrome()
    {
        var p = WidgetSurfacePalette.Resolve(CardIsDark);
        var longBreak = !_focus && _completedRounds > 0 && _completedRounds % DotCount == 0;
        _mode.Text = _focus
            ? AppUtils.Tr("pomodoro.focus")
            : AppUtils.Tr(longBreak ? "pomodoro.long_break" : "pomodoro.break");
        _time.Text = $"{_remaining / 60:00}:{_remaining % 60:00}";
        _main.Text = _running
            ? AppUtils.Tr("pomodoro.pause")
            : _remaining < _total
                ? AppUtils.Tr("pomodoro.resume")
                : AppUtils.Tr("pomodoro.start");
        _hint.Text = AppUtils.Tr("pomodoro.round", ("n", _completedRounds + 1));

        _title.Foreground = CardInk.Fg(p);
        _mode.Foreground = _focus ? CardAccent.Brush() : CardInk.Muted(p);
        _time.Foreground = CardInk.Fg(p);
        _hint.Foreground = CardInk.Faint(p);

        var accent = _focus ? CardAccent.Value : Color.Parse("#5B9DFF");
        _ring.Set(_total <= 0 ? 0 : _remaining * 100.0 / _total, accent,
            Color.FromArgb(46, p.Line.R, p.Line.G, p.Line.B), 7);

        var filled = _completedRounds == 0 ? 0 : (_completedRounds - 1) % DotCount + 1;
        for (var i = 0; i < DotCount; i++)
        {
            _dots[i].Background = i < filled
                ? CardAccent.Brush()
                : new SolidColorBrush(p.Text, 0.14);
        }
        _main.ApplyTheme();
        _reset.ApplyTheme();
        Relayout();
    }

    private void Relayout()
    {
        if (Bounds.Width <= 1)
        {
            return;
        }
        var width = Math.Min(176, Bounds.Width - WidgetSpace.Pad * 2);
        _time.FontSize = CardText.Fit(_time.Text, _time.FontFamily, WidgetWeight.Display,
            Math.Max(40, width - 48), 36, 24, 46);
        _time.LetterSpacing = WidgetType.DisplaySpacing(_time.FontSize);
    }
}
