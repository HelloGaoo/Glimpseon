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

// MoonPhaseWidget
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Glimpseon.Core;
using Glimpseon.Core.Services;

namespace Glimpseon.UI;

/// <summary>月相 光照面 + 农历 + 照明百分比</summary>
public sealed class MoonPhaseWidget : WidgetCardBase
{
    private static readonly string[] PhaseKeys =
    {
        "new_moon", "waxing_crescent", "first_quarter", "waxing_gibbous",
        "full_moon", "waning_gibbous", "last_quarter", "waning_crescent",
    };

    private readonly MoonPhaseView _moon = new();
    private readonly TextBlock _title = new()
    {
        FontSize = WidgetType.Title,
        FontWeight = WidgetWeight.Title,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _phase = new()
    {
        FontSize = WidgetType.Title,
        FontWeight = WidgetWeight.Title,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    private readonly TextBlock _sub = new()
    {
        FontSize = WidgetType.Micro,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly DispatcherTimer _timer;

    public MoonPhaseWidget(ComponentDefinition definition) : base(definition)
    {
        _title.Text = AppUtils.Tr("moon_phase.title");
        _moon.Width = 96;
        _moon.Height = 96;
        _moon.HorizontalAlignment = HorizontalAlignment.Center;
        _moon.VerticalAlignment = VerticalAlignment.Center;

        var root = new Grid
        {
            Margin = new Thickness(WidgetSpace.PadCompact),
            RowDefinitions = RowDefinitions.Parse("Auto,*,Auto,Auto"),
            RowSpacing = WidgetSpace.GapXs,
            Children = { _title },
        };
        Grid.SetRow(_moon, 1);
        Grid.SetRow(_phase, 2);
        Grid.SetRow(_sub, 3);
        root.Children.Add(_moon);
        root.Children.Add(_phase);
        root.Children.Add(_sub);
        Card.Child = root;
        Content = Card;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        _timer.Tick += (_, _) => Update();
        Update();
        ActualThemeVariantChanged += (_, _) => Update();
        AppearanceChanged += Update;
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
        Update();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void Update()
    {
        var phase = PhaseFraction(AppUtils.PreciseNow());
        var illumination = (int)Math.Round((1 - Math.Cos(2 * Math.PI * phase)) / 2 * 100);
        var index = ((int)Math.Floor(phase * 8 + 0.5)) % 8;
        _phase.Text = AppUtils.Tr($"moon_phase.{PhaseKeys[index]}");

        var sub = AppUtils.Tr("moon_phase.illumination", ("percent", illumination));
        if (AppUtils.CurrentLanguageCode.StartsWith("zh", StringComparison.Ordinal))
        {
            var lunar = AlmanacService.GetToday();
            if (lunar is { LunarMonth.Length: > 0 })
            {
                sub = $"{lunar.LunarMonth}{lunar.LunarDay} · {sub}";
            }
        }
        _sub.Text = sub;

        var p = WidgetSurfacePalette.Resolve(CardIsDark);
        _title.Foreground = CardInk.Fg(p);
        _phase.Foreground = CardInk.Fg(p);
        _sub.Foreground = CardInk.Muted(p);
        _moon.Set(phase, CardIsDark);
    }

    // 朔望月相位 0=新月 0.5=满月
    private static double PhaseFraction(DateTime localTime)
    {
        var knownNewMoon = new DateTime(2000, 1, 6, 18, 14, 0, DateTimeKind.Utc);
        var days = (localTime.ToUniversalTime() - knownNewMoon).TotalDays;
        var phase = days % 29.530588853;
        if (phase < 0)
        {
            phase += 29.530588853;
        }
        return phase / 29.530588853;
    }
}

/// <summary>月相绘制 半圆与明暗界线椭圆布尔组合</summary>
internal sealed class MoonPhaseView : Control
{
    private double _phase;
    private bool _dark;

    public void Set(double phase, bool dark)
    {
        _phase = Math.Clamp(phase, 0, 0.9999);
        _dark = dark;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var side = Math.Min(Bounds.Width, Bounds.Height);
        if (side <= 8)
        {
            return;
        }
        var radius = side / 2 - 4;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var lit = Color.Parse("#F3EAD0");
        var shade = _dark ? Color.Parse("#3B4048") : Color.Parse("#E2DED4");

        context.DrawEllipse(new SolidColorBrush(lit, _dark ? 0.07 : 0.12), null,
            center, radius + 3.5, radius + 3.5);
        context.DrawEllipse(new SolidColorBrush(shade), null, center, radius, radius);

        var cos = Math.Cos(2 * Math.PI * _phase);
        var termWidth = Math.Max(0.5, Math.Abs(cos) * radius);
        var waxing = _phase < 0.5;
        var half = new RectangleGeometry(new Rect(waxing ? center.X : center.X - radius,
            center.Y - radius, radius, radius * 2));
        var terminator = new EllipseGeometry(new Rect(center.X - termWidth,
            center.Y - radius, termWidth * 2, radius * 2));
        var litGeometry = new CombinedGeometry(
            cos > 0 ? GeometryCombineMode.Exclude : GeometryCombineMode.Union, half, terminator);

        using (context.PushGeometryClip(new EllipseGeometry(
                   new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2))))
        {
            context.DrawGeometry(new SolidColorBrush(lit), null, litGeometry);
        }
        context.DrawEllipse(null,
            new Pen(new SolidColorBrush(_dark ? Colors.White : Colors.Black, 0.10), 1),
            center, radius, radius);
    }
}
