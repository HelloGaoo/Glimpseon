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

// 轻量渲染
using System.Text;
using System.Text.RegularExpressions;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Glimpseon.Core;

namespace Glimpseon.UI;

internal static class LightMarkdown
{
    private static readonly Regex ImageLink = new(@"!\[([^\]]*)\]\(([^)]*)\)", RegexOptions.Compiled);
    private static readonly Regex Link = new(@"\[([^\]]+)\]\(([^)]*)\)", RegexOptions.Compiled);
    private static readonly Regex Bold = new(@"\*\*([^*]+)\*\*|__([^_]+)__", RegexOptions.Compiled);
    private static readonly Regex Italic = new(@"\*([^*\n]+)\*|_([^_\n]+)_", RegexOptions.Compiled);
    private static readonly Regex Code = new(@"`([^`]+)`", RegexOptions.Compiled);
    private static readonly Regex ImageLine = new(@"^!\[([^\]]*)\]\(([^)\s]+)(?:\s+""[^""]*"")?\)$", RegexOptions.Compiled);
    private static readonly Regex LinkedImageLine = new(@"^\[!\[([^\]]*)\]\(([^)\s]+)\)\]\(([^)]+)\)$", RegexOptions.Compiled);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly Dictionary<string, Bitmap> ImageCache = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim ImageGate = new(2, 2);
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, monospace");

    public static Control Render(string? markdown)
    {
        var panel = new StackPanel { Spacing = 8 };
        var lines = Sanitize(markdown).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var paragraph = new List<string>();
        void Flush()
        {
            if (paragraph.Count == 0)
            {
                return;
            }
            panel.Children.Add(Text(StripInline(string.Join(" ", paragraph)), 13.5, wrap: true));
            paragraph.Clear();
        }
        var i = 0;
        while (i < lines.Length)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0)
            {
                Flush();
                i++;
                continue;
            }
            if (trimmed.StartsWith("```"))
            {
                Flush();
                var code = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].Trim().StartsWith("```"))
                {
                    code.Add(lines[i]);
                    i++;
                }
                i++;
                panel.Children.Add(CodeBlock(string.Join("\n", code)));
                continue;
            }
            if (trimmed.StartsWith('|') && i + 1 < lines.Length && IsSeparator(lines[i + 1]))
            {
                Flush();
                var rows = new List<string[]> { SplitRow(trimmed) };
                i += 2;
                while (i < lines.Length && lines[i].Trim().StartsWith('|'))
                {
                    rows.Add(SplitRow(lines[i].Trim()));
                    i++;
                }
                panel.Children.Add(Table(rows));
                continue;
            }
            if (IsRule(trimmed))
            {
                Flush();
                panel.Children.Add(new Border
                {
                    Height = 1,
                    Background = new SolidColorBrush(Color.Parse("#808080"), 0.22),
                    Margin = new Thickness(0, 4, 0, 4),
                });
                i++;
                continue;
            }
            if (trimmed.StartsWith('#'))
            {
                Flush();
                var level = 0;
                while (level < trimmed.Length && trimmed[level] == '#')
                {
                    level++;
                }
                var title = trimmed[level..].Trim();
                panel.Children.Add(Text(StripInline(title), level <= 1 ? 18 : level == 2 ? 15.5 : 14,
                    weight: FontWeight.SemiBold, top: level <= 1 ? 4 : 2));
                i++;
                continue;
            }
            if (trimmed.StartsWith('>'))
            {
                Flush();
                var quote = new List<string>();
                while (i < lines.Length && lines[i].Trim().StartsWith('>'))
                {
                    quote.Add(lines[i].Trim().TrimStart('>').Trim());
                    i++;
                }
                panel.Children.Add(new Border
                {
                    BorderBrush = new SolidColorBrush(Color.Parse("#808080"), 0.55),
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(10, 0, 0, 0),
                    Child = Text(StripInline(string.Join(" ", quote)), 13.5, opacity: 0.86, wrap: true),
                });
                continue;
            }
            var imgMatch = ImageLine.Match(trimmed);
            if (imgMatch.Success)
            {
                Flush();
                panel.Children.Add(ImageBlock(imgMatch.Groups[1].Value, imgMatch.Groups[2].Value, null));
                i++;
                continue;
            }
            var linkedImg = LinkedImageLine.Match(trimmed);
            if (linkedImg.Success)
            {
                Flush();
                panel.Children.Add(ImageBlock(linkedImg.Groups[1].Value, linkedImg.Groups[2].Value, linkedImg.Groups[3].Value));
                i++;
                continue;
            }
            if (IsBullet(trimmed))
            {
                Flush();
                var indent = IndentOf(lines[i]);
                var text = trimmed.Length > 2 ? trimmed[2..].Trim() : "";
                panel.Children.Add(ListRow(indent >= 2 ? "◦" : "•", StripInline(text), indent));
                i++;
                continue;
            }
            if (TryOrdered(trimmed, out var marker, out var orderedText))
            {
                Flush();
                panel.Children.Add(ListRow(marker, StripInline(orderedText), IndentOf(lines[i])));
                i++;
                continue;
            }
            paragraph.Add(trimmed);
            i++;
        }
        Flush();
        return new ScrollViewer
        {
            Content = panel,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
    }

    // 图片块
    private static Control ImageBlock(string alt, string url, string? link)
    {
        var image = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = 420,
            MaxHeight = 260,
            IsVisible = false,
        };
        var stack = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Left };
        var isRemote = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (isRemote)
        {
            var fallback = Text($"[图片: {alt}]", 12.5, opacity: 0.8, wrap: true);
            TextBlock? caption = null;
            if (!string.IsNullOrWhiteSpace(alt) && !AltIsLinkText(alt))
            {
                caption = Text(alt, 12, opacity: 0.72);
                caption.IsVisible = false;
            }
            stack.Children.Add(image);
            if (caption is not null)
            {
                stack.Children.Add(caption);
            }
            stack.Children.Add(fallback);
            LoadImageAsync(image, fallback, caption, url);
        }
        else
        {
            stack.Children.Add(Text($"[图片: {alt}]", 12.5, opacity: 0.8, wrap: true));
        }
        var host = new Border { Child = stack, HorizontalAlignment = HorizontalAlignment.Left };
        if (!string.IsNullOrEmpty(link) && (link.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || link.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            host.Cursor = UiCursors.Hand;
            host.PointerPressed += (_, e) =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = link, UseShellExecute = true });
                }
                catch (Exception e2)
                {
                    Log.Debug($"[Markdown] 打开链接失败: {e2.Message}");
                }
            };
        }
        return host;
    }

    private static bool AltIsLinkText(string alt) => alt.Contains("点击", StringComparison.Ordinal) || alt.Contains("link", StringComparison.OrdinalIgnoreCase);

    private static void ShowLoaded(Image target, TextBlock fallback, TextBlock? caption, Bitmap bitmap)
    {
        target.Source = bitmap;
        target.IsVisible = true;
        if (caption is not null)
        {
            caption.IsVisible = true;
        }
        fallback.IsVisible = false;
    }

    private static void LoadImageAsync(Image target, TextBlock fallback, TextBlock? caption, string url)
    {
        if (ImageCache.TryGetValue(url, out var cached))
        {
            ShowLoaded(target, fallback, caption, cached);
            return;
        }
        _ = Task.Run(async () =>
        {
            Bitmap? bitmap = null;
            await ImageGate.WaitAsync();
            try
            {
                var bytes = await Http.GetByteArrayAsync(url);
                using var stream = new MemoryStream(bytes);
                bitmap = Bitmap.DecodeToWidth(stream, 480);
            }
            catch (Exception e)
            {
                Log.Debug($"[Markdown] 图片加载失败: {e.Message}");
            }
            finally
            {
                ImageGate.Release();
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (bitmap is null)
                {
                    return;
                }
                ImageCache[url] = bitmap;
                ShowLoaded(target, fallback, caption, bitmap);
            });
        });
    }

    private static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    sb.Append(c).Append(text[i + 1]);
                    i++;
                }
                continue;
            }
            if (char.IsLowSurrogate(c) || c is '\uFE0F' or '\u200D' or '\uFE0E')
            {
                continue;
            }
            switch (c)
            {
                case '✅':
                    sb.Append("[√]");
                    continue;
                case '❌':
                    sb.Append("[×]");
                    continue;
                case '⚠':
                    sb.Append("[!]");
                    continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool IsBullet(string trimmed) =>
        trimmed.Length >= 2 && (trimmed[0] is '-' or '*' or '+') && trimmed[1] == ' ';

    private static bool TryOrdered(string trimmed, out string marker, out string text)
    {
        marker = "";
        text = "";
        var i = 0;
        while (i < trimmed.Length && char.IsDigit(trimmed[i]))
        {
            i++;
        }
        if (i == 0 || i + 1 >= trimmed.Length || trimmed[i] != '.' || trimmed[i + 1] != ' ')
        {
            return false;
        }
        marker = trimmed[..i] + ".";
        text = trimmed[(i + 2)..].Trim();
        return true;
    }

    private static int IndentOf(string line)
    {
        var n = 0;
        foreach (var c in line)
        {
            if (c == ' ')
            {
                n++;
            }
            else if (c == '\t')
            {
                n += 4;
            }
            else
            {
                break;
            }
        }
        return n;
    }

    private static bool IsSeparator(string line)
    {
        var t = line.Trim();
        if (!t.StartsWith('|'))
        {
            return false;
        }
        var cells = SplitRow(t);
        return cells.Length > 0 && cells.All(c => c.Length > 0 && c.All(ch => ch is '-' or ':' or ' '));
    }

    private static bool IsRule(string trimmed) =>
        trimmed.Length >= 3 && trimmed.All(c => c is '-' or '*' or '_' or ' ');

    private static string[] SplitRow(string line)
    {
        var t = line.Trim();
        if (t.StartsWith('|'))
        {
            t = t[1..];
        }
        if (t.EndsWith('|'))
        {
            t = t[..^1];
        }
        return t.Split('|').Select(c => StripInline(c.Trim())).ToArray();
    }

    private static string StripInline(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }
        text = ImageLink.Replace(text, m => m.Groups[1].Value.Length > 0 ? $"[图片: {m.Groups[1].Value}]" : "[图片]");
        text = Link.Replace(text, "$1");
        text = Bold.Replace(text, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        text = Italic.Replace(text, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        text = Code.Replace(text, "$1");
        return text.Trim();
    }

    private static TextBlock Text(string text, double size, double opacity = 1, FontWeight weight = FontWeight.Normal,
        double top = 0, bool wrap = false, FontFamily? family = null)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            FontFamily = family ?? Common.AppFontFamily,
            Opacity = opacity,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Margin = new Thickness(0, top, 0, 0),
        };
    }

    private static Control ListRow(string marker, string text, int indent)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(Math.Min(indent, 12) * 1.5, 0, 0, 0),
        };
        var mark = Text(marker, 13.5, opacity: 0.85);
        mark.Margin = new Thickness(0, 0, 6, 0);
        grid.Children.Add(mark);
        var body = Text(text, 13.5, opacity: 0.92, wrap: true);
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);
        return grid;
    }

    private static Control CodeBlock(string code)
    {
        return new Border
        {
            Background = new SolidColorBrush(Color.Parse("#808080"), 0.14),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            Child = Text(code, 12.5, opacity: 0.95, wrap: true, family: Mono),
        };
    }

    private static Control Table(List<string[]> rows)
    {
        var cols = rows.Max(r => r.Length);
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", Math.Max(1, cols)))),
        };
        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var isHead = r == 0;
            for (var c = 0; c < cols; c++)
            {
                var cell = Text(c < rows[r].Length ? rows[r][c] : "", 13, opacity: isHead ? 1 : 0.9,
                    weight: isHead ? FontWeight.SemiBold : FontWeight.Normal, wrap: true);
                var border = new Border
                {
                    Child = cell,
                    Padding = new Thickness(8, 4),
                    BorderBrush = new SolidColorBrush(Color.Parse("#808080"), isHead ? 0.45 : 0.2),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                };
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                grid.Children.Add(border);
            }
        }
        return grid;
    }
}
