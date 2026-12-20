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

// PasswordGeneratorWidget
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using Glimpseon.Core;

namespace Glimpseon.UI;

/// <summary>随机密码 一键生成与复制</summary>
public sealed class PasswordGeneratorWidget : WidgetCardBase
{
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Lower = "abcdefghijkmnopqrstuvwxyz";
    private const string Digits = "23456789";
    private const string Symbols = "!@#$%^&*-_=+?";

    private readonly int _length;
    private readonly bool _symbols;
    private readonly TextBlock _title = new()
    {
        FontSize = WidgetType.Title,
        FontWeight = WidgetWeight.Title,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _meta = new()
    {
        FontSize = WidgetType.Micro,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _value = new()
    {
        FontSize = 22,
        FontWeight = WidgetWeight.Emphasis,
        VerticalAlignment = VerticalAlignment.Center,
        LetterSpacing = 1.2,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly Border _copyButton;
    private readonly Border _refreshButton;
    private readonly DispatcherTimer _toastTimer;

    public PasswordGeneratorWidget(ComponentDefinition definition, JsonElement? config) : base(definition)
    {
        _length = (int)Math.Clamp(ReadNumber(config, "length", 16), 8, 32);
        _symbols = ReadBool(config, "symbols", true);

        _title.Text = AppUtils.Tr("password_gen.title");
        _meta.Text = AppUtils.Tr(_symbols ? "password_gen.with_symbols" : "password_gen.no_symbols");
        _copyButton = MakeButton(FAIcons.Glyph(AppIcons.Copy, 14), AppUtils.Tr("password_gen.copy"));
        _refreshButton = MakeButton(FAIcons.Glyph(AppIcons.Refresh, 14), AppUtils.Tr("password_gen.refresh"));
        _copyButton.PointerReleased += async (_, e) =>
        {
            e.Handled = true;
            await CopyAsync();
        };
        _refreshButton.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            Generate();
        };

        var head = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            Children = { _title },
        };
        Grid.SetColumn(_meta, 1);
        head.Children.Add(_meta);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = WidgetSpace.GapXs,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _copyButton, _refreshButton },
        };
        var body = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            ColumnSpacing = WidgetSpace.Gap,
            Children = { _value },
        };
        Grid.SetColumn(actions, 1);
        body.Children.Add(actions);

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

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ApplyPalette();
        };

        Generate();
        SizeChanged += (_, _) => FitValue();
        ActualThemeVariantChanged += (_, _) =>
        {
            if (ShouldApplyThemeChange())
            {
                ApplyPalette();
            }
        };
        AppearanceChanged += ApplyPalette;
    }

    private void FitValue()
    {
        _value.FontSize = CardText.Fit(_value.Text, _value.FontFamily, WidgetWeight.Emphasis,
            Math.Max(120, Bounds.Width - 120), 22, 14, 24);
    }

    private Border MakeButton(FAFontIcon icon, string tip)
    {
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        var button = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = icon,
        };
        ToolTip.SetTip(button, tip);
        button.AddHandler(PointerPressedEvent, (_, e) => e.Handled = true, RoutingStrategies.Bubble);
        return button;
    }

    private void Generate()
    {
        var pool = Lower + Upper + Digits + (_symbols ? Symbols : "");
        var chars = new List<char>(_length);
        chars.Add(Lower[Random.Shared.Next(Lower.Length)]);
        chars.Add(Upper[Random.Shared.Next(Upper.Length)]);
        chars.Add(Digits[Random.Shared.Next(Digits.Length)]);
        if (_symbols)
        {
            chars.Add(Symbols[Random.Shared.Next(Symbols.Length)]);
        }
        while (chars.Count < _length)
        {
            chars.Add(pool[Random.Shared.Next(pool.Length)]);
        }
        for (var i = chars.Count - 1; i > 0; i--)
        {
            var j = Random.Shared.Next(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        _value.Text = new string(chars.ToArray());
        FitValue();
        ApplyPalette();
    }

    private async Task CopyAsync()
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null || string.IsNullOrEmpty(_value.Text))
            {
                return;
            }
            await clipboard.SetTextAsync(_value.Text);
            _meta.Text = AppUtils.Tr("password_gen.copied");
            _meta.Foreground = CardAccent.Brush();
            _toastTimer.Stop();
            _toastTimer.Start();
        }
        catch (Exception e)
        {
            Log.Warning($"[密码] 复制失败: {e.Message}");
        }
    }

    private void ApplyPalette()
    {
        var p = WidgetSurfacePalette.Resolve(CardIsDark);
        _title.Foreground = CardInk.Muted(p);
        _value.Foreground = CardInk.Fg(p);
        foreach (var button in new[] { _copyButton, _refreshButton })
        {
            button.Background = new SolidColorBrush(p.Text, 0.07);
            if (button.Child is FAFontIcon icon)
            {
                icon.Foreground = CardInk.Muted(p);
            }
        }
        if (_toastTimer.IsEnabled)
        {
            _meta.Foreground = CardAccent.Brush();
        }
        else
        {
            _meta.Foreground = CardInk.Muted(p);
            _meta.Text = AppUtils.Tr(_symbols ? "password_gen.with_symbols" : "password_gen.no_symbols");
        }
    }
}
