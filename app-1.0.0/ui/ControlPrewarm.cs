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

// 控件预热
using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using Glimpseon.Core;

namespace Glimpseon.UI;

internal static class ControlPrewarm
{
    private static int _done;

    public static async Task RunAsync(Window host, params Control[] extras)
    {
        if (host.Content is not Border { Child: Panel root })
        {
            return;
        }
        if (Interlocked.Exchange(ref _done, 1) != 0)
        {
            return;
        }
        var watch = Stopwatch.StartNew();
        var panel = new StackPanel { Opacity = 0, IsHitTestVisible = false };
        var size = new Size(1400, double.PositiveInfinity);
        try
        {
            root.Children.Add(panel);
            var batch = 0;
            foreach (var control in WarmControls(extras))
            {
                panel.Children.Clear();
                panel.Children.Add(control);
                panel.Measure(size);
                panel.Arrange(new Rect(0, 0, 1400, panel.DesiredSize.Height));
                if (++batch >= 5)
                {
                    batch = 0;
                    await YieldAsync();
                }
            }
        }
        catch (Exception e)
        {
            Log.Warning($"[预热] 控件预热失败: {e.Message}");
        }
        finally
        {
            panel.Children.Clear();
            root.Children.Remove(panel);
        }
        GlimpseonMain.JankLog($"[JANK] ControlPrewarm {watch.ElapsedMilliseconds}ms");
    }

    private static async Task YieldAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static IEnumerable<Control> WarmControls(Control[] extras)
    {
        // 输入优先
        yield return new TextBox { Text = "预热" };
        yield return new Button { Content = "预热" };
        yield return new SelectableTextBlock { Text = "预热" };
        yield return new CheckBox { Content = "预热" };
        yield return new RadioButton { Content = "预热" };
        yield return new ToggleSwitch { Content = "预热" };
        yield return new Slider();
        yield return new ProgressBar { Value = 40 };
        yield return new NumericUpDown { Value = 5 };
        yield return new ComboBox { ItemsSource = new[] { "甲", "乙" }, SelectedIndex = 0 };
        yield return new ListBox { ItemsSource = new[] { "甲", "乙" }, SelectedIndex = 0 };
        yield return new Expander { Header = "预热", Content = new TextBlock { Text = "预热" } };
        yield return new TabControl { ItemsSource = new[] { "甲" }, SelectedIndex = 0 };
        yield return new Menu { Items = { new MenuItem { Header = "预热" } } };
        yield return new CalendarDatePicker();
        yield return new DatePicker();
        yield return new TimePicker();
        yield return new FAInfoBar { Title = "预热", IsOpen = true };
        yield return new PathIcon { Data = StreamGeometry.Parse("M0,0 L8,8 L0,8 Z") };
        yield return new Rectangle { Height = 10, Width = 10, Fill = Brushes.Transparent };
        yield return new ColorPicker { Color = Colors.Orange };
        yield return new Avalonia.Controls.Primitives.TabStrip { Items = { new Avalonia.Controls.Primitives.TabStripItem { Content = "预热" } } };
        foreach (var extra in extras)
        {
            yield return extra;
        }
    }
}
