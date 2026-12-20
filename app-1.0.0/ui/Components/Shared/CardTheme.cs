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

// CardTheme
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

// NativeInteractive.cs

/// <summary>公告/作业板共用主题对 逐值取自模板 ThemePairs</summary>
internal static class CardTheme
{
    private static readonly Color DarkInk = NativeTheme.Rgba(255, 255, 255, 0.95);
    private static readonly Color DarkSub = NativeTheme.Rgba(255, 255, 255, 0.62);
    private static readonly Color DarkLine = NativeTheme.Rgba(255, 255, 255, 0.10);
    private static readonly Color DarkHover = NativeTheme.Rgba(255, 255, 255, 0.06);
    private static readonly Color DarkChip = NativeTheme.Rgba(255, 255, 255, 0.08);
    private static readonly Color DarkBar = NativeTheme.Rgba(255, 255, 255, 0.14);
    private static readonly Color DarkEmpty = NativeTheme.Rgba(255, 255, 255, 0.40);
    private static readonly Color DarkCard = NativeTheme.Rgba(255, 255, 255, 0.055);
    private static readonly Color DarkCardLine = NativeTheme.Rgba(255, 255, 255, 0.09);
    private static readonly Color DarkDotBd = NativeTheme.Rgba(255, 255, 255, 0.35);
    private static readonly Color LightInk = NativeTheme.Rgba(0, 0, 0, 0.89);
    private static readonly Color LightSub = NativeTheme.Rgba(0, 0, 0, 0.62);
    private static readonly Color LightLine = NativeTheme.Rgba(0, 0, 0, 0.08);
    private static readonly Color LightHover = NativeTheme.Rgba(0, 0, 0, 0.045);
    private static readonly Color LightChip = NativeTheme.Rgba(0, 0, 0, 0.05);
    private static readonly Color LightBar = NativeTheme.Rgba(0, 0, 0, 0.12);
    private static readonly Color LightEmpty = NativeTheme.Rgba(0, 0, 0, 0.45);
    private static readonly Color LightCard = NativeTheme.Rgba(255, 255, 255, 0.55);
    private static readonly Color LightCardLine = NativeTheme.Rgba(0, 0, 0, 0.06);
    private static readonly Color LightDotBd = NativeTheme.Rgba(0, 0, 0, 0.28);

    public static Color T(string key, bool dark) => dark ? key switch
    {
        "ink" => DarkInk,
        "sub" => DarkSub,
        "line" => DarkLine,
        "hover" => DarkHover,
        "chip" => DarkChip,
        "bar" => DarkBar,
        "empty" => DarkEmpty,
        "card" => DarkCard,
        "cardline" => DarkCardLine,
        "dotbd" => DarkDotBd,
        _ => Colors.White,
    } : key switch
    {
        "ink" => LightInk,
        "sub" => LightSub,
        "line" => LightLine,
        "hover" => LightHover,
        "chip" => LightChip,
        "bar" => LightBar,
        "empty" => LightEmpty,
        "card" => LightCard,
        "cardline" => LightCardLine,
        "dotbd" => LightDotBd,
        _ => Colors.Black,
    };

    internal static readonly Color Danger = NativeTheme.Parse("#e5484d");

    // 顶栏 chip
    internal static Border TagButton(string text, double fontSize, Func<bool> dark)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = WidgetWeight.Title,
            Foreground = new SolidColorBrush(dark() ? Colors.White : Colors.Black),
        };
        var btn = new Border
        {
            Child = label,
            Padding = new Thickness(10, 3, 10, 3),
            CornerRadius = new CornerRadius(WidgetSpace.RadiusInner),
            Cursor = UiCursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var hot = false;
        void Paint()
        {
            var a = NativeTheme.Accent();
            btn.Background = new SolidColorBrush(hot ? Color.FromArgb(28, a.R, a.G, a.B) : T("chip", dark()));
            label.Foreground = new SolidColorBrush(hot ? a : dark() ? Colors.White : Colors.Black);
        }
        btn.PointerEntered += (_, _) => { hot = true; Paint(); };
        btn.PointerExited += (_, _) => { hot = false; Paint(); };
        btn.ActualThemeVariantChanged += (_, _) => Paint();
        Paint();
        return btn;
    }

    // 小图标按钮
    internal static Border IconButton(string glyph, double size, bool danger, Func<bool> dark, bool iconFont = false)
    {
        var btn = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(6),
            Cursor = UiCursors.Hand,
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = iconFont ? AppIcons.Family : WidgetFonts.Ui,
                FontSize = iconFont ? Math.Max(10, size * 0.55) : Math.Max(WidgetType.Micro, size * 0.58),
                TextAlignment = TextAlignment.Center,
                Foreground = new SolidColorBrush(dark() ? Colors.White : Colors.Black),
            },
        };
        btn.PointerEntered += (_, _) =>
        {
            if (danger)
            {
                btn.Background = new SolidColorBrush(Color.FromArgb(31, 229, 72, 77));
                ((TextBlock)btn.Child!).Foreground = new SolidColorBrush(Danger);
            }
            else
            {
                btn.Background = new SolidColorBrush(T("chip", dark()));
                ((TextBlock)btn.Child!).Foreground = new SolidColorBrush(NativeTheme.Accent());
            }
        };
        btn.PointerExited += (_, _) =>
        {
            btn.Background = null;
            ((TextBlock)btn.Child!).Foreground = new SolidColorBrush(T("sub", dark()));
        };
        btn.ActualThemeVariantChanged += (_, _) =>
        {
            if (btn.Child is TextBlock tb)
            {
                tb.Foreground = new SolidColorBrush(T("sub", dark()));
            }
        };
        return btn;
    }
}
