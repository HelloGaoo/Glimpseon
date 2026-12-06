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

// YearProgressWidget
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Glimpseon.Core;

namespace Glimpseon.UI;

/// <summary>年度进度 百分比 + 刻度条</summary>
public sealed class YearProgressWidget : WidgetCardBase
{
    private const double BarHeight = 6;
    private static readonly int[] TickMonths = { 1, 4, 7, 10, 12 };

    private readonly TextBlock _percent = new()
    {
        FontFamily = WidgetFonts.Num,
        FontWeight = WidgetWeight.Display,
        VerticalAlignment = VerticalAlignment.Center,
        FontSize = 30,
    };
    private readonly TextBlock _year = new()
    {
        FontSize = WidgetType.Label,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Right,
    };
    private readonly TextBlock _foot = new()
    {
        FontSize = WidgetType.Micro,
        HorizontalAlignment = HorizontalAlignment.Left,
    };
    private readonly MeterBar _bar = new() { Height = BarHeight };
    private readonly TextBlock[] _ticks = new TextBlock[TickMonths.Length];
    private readonly DispatcherTimer _timer;

    private double _value;

    public YearProgressWidget(ComponentDefinition definition) : base(definition)
    {
        var title = CardChrome.Title(AppUtils.Tr("year_progress.title"));
        var head = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"),
            ColumnSpacing = WidgetSpace.Gap,
            Children = { title },
        };
        Grid.SetColumn(_year, 1);
        head.Children.Add(_year);

        var tickRow = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,*,*,*,*"),
        };
        for (var i = 0; i < TickMonths.Length; i++)
        {
            var tick = new TextBlock
            {
                Text = MonthLabel(TickMonths[i]),
                FontSize = WidgetType.Micro,
                HorizontalAlignment = i == 0
                    ? HorizontalAlignment.Left
                    : i == TickMonths.Length - 1 ? HorizontalAlignment.Right : HorizontalAlignment.Center,
            };
            Grid.SetColumn(tick, i);
            tickRow.Children.Add(tick);
            _ticks[i] = tick;
        }

        var barSection = new StackPanel
        {
            Spacing = WidgetSpace.GapXs,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _foot, _bar, tickRow },
        };

        var body = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"),
            ColumnSpacing = WidgetSpace.PadCompact,
            Children = { _percent },
        };
        Grid.SetColumn(barSection, 1);
        body.Children.Add(barSection);

        var root = new Grid
        {
            Margin = new Thickness(WidgetSpace.PadCompact),
            RowDefinitions = RowDefinitions.Parse("Auto,*"),
            RowSpacing = WidgetSpace.GapXs,
            Children = { head },
        };
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        Card.Child = root;
        Content = Card;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _timer.Tick += (_, _) => UpdateProgress();

        UpdateProgress();
        Relayout();
        SizeChanged += (_, _) => Relayout();
        ActualThemeVariantChanged += (_, _) => ApplyPalette();
        AppearanceChanged += ApplyPalette;
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
        UpdateProgress();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateProgress()
    {
        var today = DateTime.Today;
        var total = DateTime.IsLeapYear(today.Year) ? 366 : 365;
        var done = today.DayOfYear;
        _value = Math.Clamp(done / (double)total * 100.0, 0, 100);
        _percent.Text = $"{(int)_value}%";
        _year.Text = today.Year.ToString(CultureInfo.InvariantCulture);
        _foot.Text = AppUtils.Tr("year_progress.elapsed", ("done", done), ("total", total));
        ApplyPalette();
    }

    private void ApplyPalette()
    {
        var p = WidgetSurfacePalette.Resolve(CardIsDark);
        _percent.Foreground = CardInk.Fg(p);
        _year.Foreground = CardInk.Muted(p);
        _foot.Foreground = CardInk.Muted(p);
        foreach (var tick in _ticks)
        {
            tick.Foreground = CardInk.Muted(p);
        }
        _bar.Set(_value, CardAccent.Value, Alpha(p.Line, 0.5));
    }

    private void Relayout()
    {
        var h = Bounds.Height - WidgetSpace.PadCompact * 2;
        if (h <= 1)
        {
            return;
        }
        var size = Math.Clamp(h * 0.42, 22, 34);
        _percent.FontSize = Math.Round(size, 1);
        _percent.LetterSpacing = WidgetType.DisplaySpacing(size);
    }

    private static string MonthLabel(int month)
    {
        var culture = AppUtils.CurrentLanguageCode switch
        {
            "en_US" => CultureInfo.GetCultureInfo("en-US"),
            "zh_TW" => CultureInfo.GetCultureInfo("zh-TW"),
            _ => CultureInfo.GetCultureInfo("zh-CN"),
        };
        return new DateTime(2000, month, 1).ToString("MMM", culture);
    }

    private static Color Alpha(Color color, double alpha) => Color.FromArgb(
        (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), color.R, color.G, color.B);
}
