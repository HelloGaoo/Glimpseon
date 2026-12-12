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

// 通知模块

using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Input;
using Avalonia.Threading;
using Glimpseon.Core.Win32;

namespace Glimpseon.Core;

public static class NotifType
{
    public const string Scroll = "scroll";
    public const string Corner = "corner";
    public const string Fullscreen = "fullscreen";
    // 纯语音
    public const string SpeakOnly = "speak";
}

// 公告存储

public static class Announcements
{
    public const int Max = 50;
    private static string FilePath => Path.Combine(Paths.DataUser, "announcements.json");

    // 公告变更信号
    public static event Action? Changed;

    private static readonly object Gate = new();

    private static void NotifyChanged()
    {
        if (Changed is not { } handler)
        {
            return;
        }
        // 插件可能跨线程调用
        if (Dispatcher.UIThread.CheckAccess())
        {
            handler();
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                handler();
            }
            catch (Exception e)
            {
                Log.Warning($"[Announce] 变更通知失败: {e.Message}");
            }
        });
    }

    public static List<Announcement> Load()
    {
        if (PreviewSamples.Active)
        {
            return PreviewSamples.AnnouncementItems();
        }
        try
        {
            if (File.Exists(FilePath))
            {
                var data = JsonNode.Parse(File.ReadAllText(FilePath));
                if (data is JsonArray arr)
                {
                    return Clean(arr);
                }
            }
        }
        catch (Exception e)
        {
            Log.Warning($"读取公告失败: {e.Message}");
        }
        return [];
    }

    public static void Save(List<Announcement> items)
    {
        try
        {
            Directory.CreateDirectory(Paths.DataUser);
            var arr = new JsonArray();
            foreach (var item in items.Take(Max))
            {
                arr.Add(new JsonObject { ["text"] = item.Text, ["created"] = item.Created });
            }
            File.WriteAllText(FilePath, arr.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            DailyLog.Record("announcements", arr);
        }
        catch (Exception e)
        {
            Log.Warning($"保存公告失败: {e.Message}");
        }
        NotifyChanged();
    }

    // 清外部数据 text<=200 created<=16 最多 Max 条 
    public static List<Announcement> Clean(IEnumerable<JsonNode?> raw)
    {
        var items = new List<Announcement>();
        foreach (var node in raw)
        {
            if (node is not JsonObject obj)
            {
                continue;
            }
            var text = (obj["text"]?.GetValue<string>() ?? "").Trim();
            if (text.Length == 0)
            {
                continue;
            }
            var created = (obj["created"]?.GetValue<string>() ?? "").Trim();
            items.Add(new Announcement(text[..Math.Min(200, text.Length)], created[..Math.Min(16, created.Length)]));
            if (items.Count >= Max)
            {
                break;
            }
        }
        return items;
    }

    // 头部插入一条 同分钟同内容去重
    public static bool Append(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0)
        {
            return false;
        }
        text = text[..Math.Min(200, text.Length)];
        lock (Gate)
        {
            var created = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            var items = Load();
            if (items.Count > 0 && items[0].Text == text && items[0].Created == created)
            {
                Log.Debug("[Announce] 去重跳过");
                return false;
            }
            items.Insert(0, new Announcement(text, created));
            Save(items);
            Log.Info($"[Announce] 公告已写入 共{Math.Min(items.Count, Max)}条: {text[..Math.Min(30, text.Length)]}");
        }
        NotifyChanged();
        return true;
    }
}

public sealed record Announcement(string Text, string Created);

//  通知请求

public sealed record NotificationRequest
{
    public string Type { get; init; } = "";
    public string Content { get; init; } = "";
    public int Speed { get; init; } = 5;
    public int Duration { get; init; } = 5;
    public string BgColor { get; init; } = "#000000";
    public int BgAlpha { get; init; } = 180;
    public string TextColor { get; init; } = "#ffffff";
    public int FontSize { get; init; } = 24;
    // 字重
    public int FontWeight { get; init; } = 1;
    public string TtsVoice { get; init; } = "zh-CN-XiaoxiaoNeural";
    public int TtsRate { get; init; } = 100;
    public int TtsVolume { get; init; } = 100;

    // 默认值兼容
    public string Id { get; init; } = "";
    public string Source { get; init; } = "";
    public string SourceId { get; init; } = "";
    public string SourceName { get; init; } = "";
    public string Channel { get; init; } = "default";
    public NotificationPriority Priority { get; init; } = NotificationPriority.Normal;
    public NotificationSeverity Severity { get; init; } = NotificationSeverity.Info;
    public string Title { get; init; } = "";
    public string DedupeKey { get; init; } = "";
    public bool RequireAck { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? ExpiresAt { get; init; }
    public NotificationSpeakPolicy SpeakPolicy { get; init; } = NotificationSpeakPolicy.None;
    public NotificationSlots? Slots { get; init; }
    // 字号标记
    public bool HasFontSize { get; init; }
    internal long Order { get; init; }
}

public static class NotifPalette
{
    public static (string Bg, string Fg) FollowTheme()
    {
        var dark = Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        return dark ? ("#1F1F1F", "#FFFFFF") : ("#FFFFFF", "#1F1F1F");
    }
}

//  弹窗基类

public abstract class NotifPopupWindow : Window
{
    protected NotificationRequest Request { get; private set; }
    protected string Text { get; private set; }
    protected string BgColor { get; private set; }
    protected int BgAlpha { get; private set; }
    protected string TextColor { get; private set; }
    protected new int FontSize { get; private set; }
    protected new int FontWeight { get; private set; }
    public string NotificationId => Request.Id;
    // 手动确认
    public bool Acknowledged { get; set; }
    public Action? Finished { get; set; }

    protected NotifPopupWindow(NotificationRequest request, bool mouseThrough)
    {
        Request = request;
        Text = request.Content;
        BgColor = request.BgColor;
        BgAlpha = request.BgAlpha;
        TextColor = request.TextColor;
        FontSize = request.FontSize;
        FontWeight = request.FontWeight;

        // 固定主题
        RequestedThemeVariant = Application.Current?.ActualThemeVariant ?? Avalonia.Styling.ThemeVariant.Dark;
        WindowDecorations = global::Avalonia.Controls.WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        FontFamily = Glimpseon.UI.Common.AppFontFamily;

        // 延迟建窗
        Opened += (_, _) =>
        {
            CreateContent(MapFontWeight());
            var handle = TryGetPlatformHandle()?.Handle ?? nint.Zero;
            if (handle != nint.Zero)
            {
                Native.ForceTopmost(handle);
                if (mouseThrough)
                {
                    Native.SetMouseThrough(handle, true);
                }
            }
            Dispatcher.UIThread.Post(OnOpenedCustom, DispatcherPriority.Loaded);
        };
        Closed += (_, _) =>
        {
            OnClosedCustom();
            Finished?.Invoke();
        };
    }

    protected abstract void CreateContent(FontWeight weight);

    /// <summary>就地刷新</summary>
    public virtual void UpdateRequest(NotificationRequest request)
    {
        Request = request;
        Text = request.Content;
        BgColor = request.BgColor;
        BgAlpha = request.BgAlpha;
        TextColor = request.TextColor;
        FontSize = request.FontSize;
        FontWeight = request.FontWeight;
        CreateContent(MapFontWeight());
    }

    protected bool IsDark => ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;

    protected string SourceText => string.IsNullOrWhiteSpace(Request.SourceName)
        ? SourceLabel(Request.Source)
        : Request.SourceName;

    // 字号来源
    protected double BaseFont(double height) => Request.HasFontSize
        ? Math.Clamp(Request.FontSize, 10, 96)
        : NotificationLayout.BaseFont(height);

    /// <summary>工作区</summary>
    protected (PixelRect Px, double Scale, double W, double H) Metrics()
    {
        var screen = Screens?.Primary;
        var px = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1040);
        var scale = screen?.Scaling ?? 1.0;
        return (px, scale, px.Width / scale, px.Height / scale);
    }

    protected virtual void OnOpenedCustom()
    {
    }

    protected virtual void OnClosedCustom()
    {
    }

    // 全屏背景色板
    protected static Brush MakeBgBrush(string colorHex, int alpha)
    {
        try
        {
            var color = Color.Parse(colorHex);
            return new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), color.R, color.G, color.B));
        }
        catch (Exception e)
        {

            Glimpseon.Core.Log.Debug($"[通知] 颜色解析失败 用默认: {e.Message}");
            return new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), 0, 0, 0));
        }
    }

    // 主屏工作区
    protected PixelRect WorkingArea()
    {
        var screen = Screens?.Primary;
        return screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1040);
    }

    // 字重映射
    protected global::Avalonia.Media.FontWeight MapFontWeight() => FontWeight switch
    {
        0 => global::Avalonia.Media.FontWeight.Normal,
        2 => global::Avalonia.Media.FontWeight.Black,
        _ => global::Avalonia.Media.FontWeight.Bold,
    };

    // 来源名称
    protected static string SourceLabel(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return Constants.AppName;
        }
        if (source.StartsWith("plugin:", StringComparison.Ordinal))
        {
            return "插件";
        }
        return source switch
        {
            "automation" => "自动化",
            "notification_page" => "通知",
            "system" => Constants.AppName,
            _ => source,
        };
    }

    protected TextBlock MakeLabel(bool wrap = false)
    {
        return new TextBlock
        {
            Text = Text,
            Foreground = new SolidColorBrush(ParseColor(TextColor)),
            FontSize = FontSize,
            FontWeight = MapFontWeight(),
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
    }

    protected static Color ParseColor(string hex)
    {
        try
        {
            return Color.Parse(hex);
        }
        catch (Exception e)
        {

            Glimpseon.Core.Log.Debug($"[通知] 颜色解析失败 用白色: {e.Message}");
            return Colors.White;
        }
    }
}

//  滚动横幅 

public sealed class ScrollBannerWindow : NotifPopupWindow
{
    private readonly int _configuredHeight;
    private double _heightDip;
    private Border _viewport = null!;
    private TextBlock _label = null!;
    private TranslateTransform _translate = null!;
    private Border _chip = null!;
    private TextBlock _source = null!;
    private DispatcherTimer? _closeTimer;
    private DispatcherTimer? _scrollTimer;
    private Stopwatch? _stopwatch;
    private double _textWidth;
    private double _viewportWidth;
    private double _speed;
    private double _lastTime;

    public ScrollBannerWindow(NotificationRequest request, int pixelsPerSecond, int bgHeight, bool mouseThrough)
        : base(request, mouseThrough)
    {
        _configuredHeight = bgHeight;
        _speed = Math.Max(20, pixelsPerSecond);
    }

    protected override void CreateContent(FontWeight weight)
    {
        var dark = IsDark;
        var (_, _, sw, sh) = Metrics();
        var b = BaseFont(sh);
        _heightDip = Math.Max(NotificationLayout.BannerHeight(sh), Math.Min(_configuredHeight, 160));
        var severity = Request.Severity;
        var accent = NotificationPalette.Severity(severity);
        // 标题正文拼接
        var headline = OneLineText(Request.Slots?.Headline ?? "");
        if (headline.Length == 0)
        {
            headline = OneLineText(Request.Title);
        }
        var body = OneLineText(Request.Slots?.Subline ?? "");
        if (body.Length == 0)
        {
            body = OneLineText(Text);
        }
        if (headline.Length == 0)
        {
            headline = body;
            body = "";
        }

        var chip = new Border
        {
            Background = new SolidColorBrush(NotificationPalette.SeveritySurface(severity, dark)),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(b * 0.42, b * 0.14, b * 0.42, b * 0.14),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = NotificationPalette.SeverityLabel(severity),
                FontSize = NotificationLayout.Meta(b),
                FontWeight = global::Avalonia.Media.FontWeight.SemiBold,
                Foreground = new SolidColorBrush(accent),
            },
        };

        _chip = chip;
        _viewport = new Border { ClipToBounds = true, Height = _heightDip };
        var bannerInk = dark ? Colors.White : Color.Parse("#1A1A1A");
        _label = new TextBlock
        {
            FontSize = NotificationLayout.Body(b),
            FontWeight = weight,
            Foreground = new SolidColorBrush(bannerInk),
        };
        if (body.Length > 0 && !string.Equals(body, headline, StringComparison.Ordinal))
        {
            _label.Inlines!.Add(new Avalonia.Controls.Documents.Run(headline));
            _label.Inlines!.Add(new Avalonia.Controls.Documents.Run("：")
            {
                Foreground = new SolidColorBrush(bannerInk, 0.55),
            });
            _label.Inlines!.Add(new Avalonia.Controls.Documents.Run(body)
            {
                FontWeight = global::Avalonia.Media.FontWeight.Normal,
                Foreground = new SolidColorBrush(bannerInk, 0.86),
            });
        }
        else
        {
            _label.Text = headline;
        }
        _translate = new TranslateTransform();
        _label.RenderTransform = _translate;
        _viewport.Child = _label;

        var source = new TextBlock
        {
            Text = SourceText,
            FontSize = NotificationLayout.Meta(b),
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _source = source;

        var grid = new Grid
        {
            Height = _heightDip,
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(b * 0.7, 0, b * 0.7, 0),
        };
        Grid.SetColumn(chip, 0);
        Grid.SetColumn(_viewport, 1);
        Grid.SetColumn(source, 2);
        _viewport.Margin = new Thickness(b * 0.5, 0, b * 0.5, 0);
        grid.Children.Add(chip);
        grid.Children.Add(_viewport);
        grid.Children.Add(source);

        Content = new Panel
        {
            Children =
            {
                new Border
                {
                    Background = new SolidColorBrush(NotificationPalette.BannerSurface(dark)),
                    BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0)),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Child = grid,
                },
                new Border
                {
                    Height = 2,
                    Background = new SolidColorBrush(accent),
                    VerticalAlignment = VerticalAlignment.Top,
                },
            },
        };
        // 兜底底色
        Background = new SolidColorBrush(NotificationPalette.BannerSurface(dark));
    }

    // 单行化
    private static string OneLineText(string text) =>
        string.IsNullOrWhiteSpace(text) ? "" : text.Replace("\r", " ").Replace("\n", " ").Trim();

    // 整屏覆盖
    private (PixelRect Px, double Scale, double W, double H) FullMetrics()
    {
        var screen = Screens?.Primary;
        var px = screen?.Bounds ?? new PixelRect(0, 0, 1920, 1080);
        var scale = screen?.Scaling ?? 1.0;
        return (px, scale, px.Width / scale, px.Height / scale);
    }

    protected override void OnOpenedCustom()
    {
        var (px, scale, sw, sh) = FullMetrics();
        Position = new PixelPoint(px.X, px.Y + (int)Math.Round(sh * 0.05 * scale));
        Width = sw;
        Height = _heightDip;
        MinWidth = sw;
        MinHeight = _heightDip;
        MaxWidth = sw;
        MaxHeight = _heightDip;

        // 可视宽度
        var b = BaseFont(sh);
        _chip.Measure(Size.Infinity);
        _source.Measure(Size.Infinity);
        var chrome = b * 2.4 + _chip.DesiredSize.Width + _source.DesiredSize.Width;
        _viewportWidth = Math.Max(120, sw - chrome);
        _viewport.Width = _viewportWidth;
        // 裁剪防溢出
        _viewport.Clip = new RectangleGeometry(new Rect(0, 0, _viewportWidth, _heightDip));
        _label.Measure(Size.Infinity);
        _textWidth = _label.DesiredSize.Width;
        var textHeight = _label.DesiredSize.Height;
        _label.Margin = new Thickness(0, Math.Max(0, (_heightDip - textHeight) / 2), 0, 0);

        // 右向左滚动
        if (_viewportWidth > 0)
        {
            _translate.X = _viewportWidth;
            _stopwatch = Stopwatch.StartNew();
            _lastTime = 0;
            _scrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _scrollTimer.Tick += (_, _) => ScrollStep();
            _scrollTimer.Start();
        }
        else
        {
            _translate.X = 0;
        }

        _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(1, Request.Duration)) };
        _closeTimer.Tick += (_, _) => Close();
        _closeTimer.Start();
    }

    private void ScrollStep()
    {
        if (_stopwatch is null)
        {
            return;
        }
        var now = _stopwatch.Elapsed.TotalSeconds;
        var dt = now - _lastTime;
        _lastTime = now;
        if (dt <= 0)
        {
            return;
        }
        _translate.X -= _speed * dt;
        if (_translate.X + _textWidth <= 0)
        {
            _translate.X = _viewportWidth;
        }
    }

    protected override void OnClosedCustom()
    {
        _closeTimer?.Stop();
        _scrollTimer?.Stop();
    }
}

//  全屏弹窗

public sealed class FullscreenPopupWindow : NotifPopupWindow
{
    private DispatcherTimer? _closeTimer;
    private DispatcherTimer? _clockTimer;
    private TextBlock? _clockText;

    // 云母底色
    // 纯黑视为未指定底色 交给云母
    private static bool IsBlackBackground(string hex) =>
        Color.TryParse(hex, out var color) && color.R == 0 && color.G == 0 && color.B == 0;

    private void ApplyMicaBackdrop()
    {
        var handle = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        Native.ApplyMica(handle, true);
    }

    private void ApplySurface(bool log)
    {
        if (!IsBlackBackground(BgColor))
        {
            Background = new SolidColorBrush(NotificationPalette.CardBackground(true, BgColor, BgAlpha));
            return;
        }
        var supported = OperatingSystem.IsWindows() && Environment.OSVersion.Version.Build >= 22000;
        Background = new SolidColorBrush(supported
            ? Color.FromArgb(112, 16, 16, 18)
            : Color.FromRgb(16, 16, 18));
        if (log)
        {
            Log.Info($"[全屏] 材质={ActualTransparencyLevel} 云母={(supported ? "开" : "关")}");
        }
    }

    public FullscreenPopupWindow(NotificationRequest request) : base(request, mouseThrough: false)
    {
        // 云母窗口
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        ShowActivated = true;
        // 无边框
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = OperatingSystem.IsWindows() && Environment.OSVersion.Version.Build >= 22000
            ?
            [
                WindowTransparencyLevel.Mica,
                WindowTransparencyLevel.AcrylicBlur,
                WindowTransparencyLevel.Blur,
            ]
            :
            [
                WindowTransparencyLevel.AcrylicBlur,
                WindowTransparencyLevel.Blur,
            ];
        TransparencyBackgroundFallback = new SolidColorBrush(Color.FromRgb(16, 16, 18));
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    protected override void CreateContent(FontWeight weight)
    {
        var dark = true;
        var (_, _, sw, sh) = FullMetrics();
        var b = BaseFont(sh);
        var (statusH, actionH) = NotificationLayout.Fullscreen(b);
        ApplySurface(false);
        var hairline = new SolidColorBrush(dark
            ? Color.FromArgb(28, 255, 255, 255)
            : Color.FromArgb(16, 0, 0, 0));
        var severity = Request.Severity;
        var accent = NotificationPalette.Severity(severity);
        var slots = Request.Slots;
        var headline = slots?.Headline;
        if (string.IsNullOrWhiteSpace(headline))
        {
            headline = string.IsNullOrWhiteSpace(Request.Title) ? Text : Request.Title;
        }
        var subline = slots?.Subline ?? "";
        var metaSize = Math.Max(18, b * 0.68);
        var statusSize = Math.Max(24, b * 0.95);
        var bodySize = NotificationLayout.Body(b);
        var ink = TextColor.ToLowerInvariant() == "#ffffff" && !dark
            ? Color.Parse("#1A1A1A")
            : ParseColor(TextColor);

        // 状态栏
        var chip = new Border
        {
            Background = new SolidColorBrush(NotificationPalette.SeveritySurface(severity, dark)),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(b * 0.6, b * 0.22, b * 0.6, b * 0.22),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = NotificationPalette.SeverityLabel(severity),
                FontSize = statusSize,
                FontWeight = global::Avalonia.Media.FontWeight.SemiBold,
                Foreground = new SolidColorBrush(accent),
            },
        };
        // 发送人优先
        var source = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(Request.SourceName)
                ? Request.SourceName
                : string.IsNullOrWhiteSpace(Request.Title) ? SourceText : Request.Title,
            FontSize = statusSize * 1.15,
            FontWeight = global::Avalonia.Media.FontWeight.SemiBold,
            Opacity = 0.86,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(b * 0.7, 0, 0, 0),
        };
        // 实时时钟
        var clock = new TextBlock
        {
            Text = DateTime.Now.ToString("HH:mm:ss"),
            FontFamily = Glimpseon.UI.WidgetFonts.Num,
            FontSize = statusSize * 1.2,
            Opacity = 0.9,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _clockText = clock;
        var statusGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(chip, 0);
        Grid.SetColumn(source, 1);
        Grid.SetColumn(clock, 2);
        statusGrid.Children.Add(chip);
        statusGrid.Children.Add(source);
        statusGrid.Children.Add(clock);
        var statusRow = new Border
        {
            Height = statusH,
            Padding = new Thickness(b * 0.7, 0, b * 0.7, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = hairline,
            Child = statusGrid,
        };

        // 主视觉
        var ratio = sw / Math.Max(1, sh);
        var stacked = ratio < 1.3;
        var icon = new Border
        {
            Width = b * 2.3,
            Height = b * 2.3,
            CornerRadius = new CornerRadius(999),
            Background = new SolidColorBrush(NotificationPalette.SeveritySurface(severity, dark)),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, b * 0.18, 0, 0),
            Child = new TextBlock
            {
                Text = severity is NotificationSeverity.Critical or NotificationSeverity.Error
                    ? Glimpseon.UI.AppIcons.Warning
                    : Glimpseon.UI.AppIcons.Info,
                FontFamily = Glimpseon.UI.AppIcons.Family,
                FontSize = b * 1.15,
                Foreground = new SolidColorBrush(accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var titleStack = new StackPanel { Spacing = b * 0.24, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = headline,
            FontSize = NotificationLayout.FullscreenTitle(b),
            FontWeight = global::Avalonia.Media.FontWeight.Bold,
            Foreground = new SolidColorBrush(ink),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
        });
        if (!string.IsNullOrWhiteSpace(subline))
        {
            titleStack.Children.Add(new TextBlock
            {
                Text = subline,
                FontSize = bodySize * 1.1,
                FontWeight = global::Avalonia.Media.FontWeight.SemiBold,
                Foreground = new SolidColorBrush(ink, 0.82),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
            });
        }
        var heroLeft = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(titleStack, 1);
        titleStack.Margin = new Thickness(b * 0.62, 0, 0, 0);
        heroLeft.Children.Add(icon);
        heroLeft.Children.Add(titleStack);

        // 基线对齐
        var metricValue = slots?.Metric?.Value ?? "—";
        var metricUnit = slots?.Metric?.Unit ?? "";
        var metricLabel = slots?.Metric?.Label ?? "";
        var metricLine = new TextBlock
        {
            FontFamily = Glimpseon.UI.WidgetFonts.Num,
            FontSize = NotificationLayout.FullscreenMetric(b),
            Foreground = new SolidColorBrush(accent),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        metricLine.Inlines!.Add(new Avalonia.Controls.Documents.Run(metricValue)
        {
            FontSize = NotificationLayout.FullscreenMetric(b),
            FontWeight = global::Avalonia.Media.FontWeight.SemiBold,
        });
        if (!string.IsNullOrWhiteSpace(metricUnit))
        {
            metricLine.Inlines!.Add(new Avalonia.Controls.Documents.Run($" {metricUnit}")
            {
                FontSize = bodySize * 1.1,
                FontWeight = global::Avalonia.Media.FontWeight.Medium,
                Foreground = new SolidColorBrush(ink, 0.72),
            });
        }
        var metricStack = new StackPanel
        {
            Spacing = b * 0.16,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            MaxWidth = b * 9,
        };
        metricStack.Children.Add(metricLine);
        if (!string.IsNullOrWhiteSpace(metricLabel))
        {
            metricStack.Children.Add(new TextBlock
            {
                Text = metricLabel,
                FontSize = metaSize * 1.15,
                Foreground = new SolidColorBrush(ink, 0.7),
                HorizontalAlignment = HorizontalAlignment.Right,
            });
        }
        if (slots?.Metric?.Progress is { } progress)
        {
            // 自绘进度条
            var fillRatio = Math.Clamp(progress, 0, 1);
            var fillHost = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions(
                    $"{Math.Max(0.001, fillRatio)}*,{Math.Max(0.001, 1 - fillRatio)}*"),
            };
            var fill = new Border
            {
                CornerRadius = new CornerRadius(999),
                Background = new SolidColorBrush(accent),
            };
            Grid.SetColumn(fill, 0);
            fillHost.Children.Add(fill);
            metricStack.Children.Add(new Border
            {
                Width = b * 7.5,
                Height = Math.Max(6, b * 0.16),
                CornerRadius = new CornerRadius(999),
                Background = new SolidColorBrush(dark ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0)),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, b * 0.3, 0, 0),
                Child = fillHost,
            });
        }

        var compact = slots?.Metric is null && (slots?.Facts?.Count ?? 0) == 0;
        Control hero;
        if (compact)
        {
            var announcement = new StackPanel
            {
                Spacing = b * 0.42,
                MaxWidth = sw * 0.72,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            announcement.Children.Add(new TextBlock
            {
                Text = headline,
                FontSize = NotificationLayout.FullscreenTitle(b) * 1.45,
                FontWeight = global::Avalonia.Media.FontWeight.Bold,
                Foreground = new SolidColorBrush(ink),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                MaxLines = 3,
            });
            if (!string.IsNullOrWhiteSpace(subline))
            {
                announcement.Children.Add(new TextBlock
                {
                    Text = subline,
                    FontSize = bodySize * 1.55,
                    FontWeight = global::Avalonia.Media.FontWeight.Medium,
                    Foreground = new SolidColorBrush(ink, 0.82),
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    MaxLines = 4,
                });
            }
            hero = new Grid { Children = { announcement } };
        }
        else
        {
            var heroGrid = new Grid
            {
                ColumnDefinitions = stacked ? new ColumnDefinitions("1.35*,1*") : new ColumnDefinitions("1.5*,1*"),
                Margin = new Thickness(b * 0.9, b * 0.45, b * 0.9, b * 0.35),
            };
            heroLeft.Margin = new Thickness(0, 0, NotificationLayout.Gap(b), 0);
            Grid.SetColumn(heroLeft, 0);
            Grid.SetColumn(metricStack, 1);
            heroGrid.Children.Add(heroLeft);
            heroGrid.Children.Add(metricStack);
            hero = heroGrid;
        }

        // 信息带
        var facts = slots?.Facts ?? [];
        var factCols = facts.Count == 0 ? 0 : Math.Min(stacked ? 3 : 6, facts.Count);
        var factRows = factCols == 0 ? 0 : (facts.Count + factCols - 1) / factCols;
        var factsGrid = new Grid();
        if (factCols > 0)
        {
            var cols = new ColumnDefinitions();
            for (var i = 0; i < factCols; i++)
            {
                cols.Add(new ColumnDefinition(1, GridUnitType.Star));
            }
            var rows = new RowDefinitions();
            for (var i = 0; i < factRows; i++)
            {
                rows.Add(new RowDefinition(1, GridUnitType.Star));
            }
            factsGrid.ColumnDefinitions = cols;
            factsGrid.RowDefinitions = rows;
            for (var i = 0; i < facts.Count; i++)
            {
                var col = i % factCols;
                var row = i / factCols;
                var cell = new Border
                {
                    Padding = new Thickness(b * 0.55, b * 0.16, b * 0.55, b * 0.16),
                    BorderThickness = new Thickness(col == 0 ? 0 : 1, row == 0 ? 0 : 1, 0, 0),
                    BorderBrush = hairline,
                    Child = new StackPanel
                    {
                        Spacing = b * 0.16,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = facts[i].Label,
                                FontSize = metaSize,
                                Foreground = new SolidColorBrush(ink, 0.55),
                            },
                            new TextBlock
                            {
                                Text = facts[i].Value,
                                FontFamily = Glimpseon.UI.WidgetFonts.Num,
                                FontSize = b * 1.1,
                                FontWeight = global::Avalonia.Media.FontWeight.SemiBold,
                                Foreground = new SolidColorBrush(ink),
                                TextTrimming = TextTrimming.CharacterEllipsis,
                                MaxLines = 1,
                            },
                        },
                    },
                };
                Grid.SetColumn(cell, col);
                Grid.SetRow(cell, row);
                factsGrid.Children.Add(cell);
            }
        }
        var factsBand = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = hairline,
            Padding = new Thickness(b * 0.9, b * 0.42, b * 0.9, b * 0.42),
            IsVisible = factCols > 0,
            Child = factsGrid,
        };

        // 操作栏
        var instruction = slots?.Instruction ?? "";
        var actionInner = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var actionGrid = new Border
        {
            Height = actionH,
            Padding = new Thickness(b * 0.8, 0, b * 0.8, 0),
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0)),
            Child = actionInner,
        };
        var instructionText = new TextBlock
        {
            Text = instruction,
            FontSize = bodySize * 1.05,
            FontWeight = global::Avalonia.Media.FontWeight.Medium,
            Foreground = new SolidColorBrush(ink, 0.9),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        // 主次按钮
        var ackText = Request.RequireAck ? "知道了" : "关闭";
        // 对比度
        var ackInk = 0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B > 150
            ? Color.Parse("#1A1A1A")
            : Colors.White;
        var ack = new Border
        {
            Height = NotificationLayout.Button(b),
            Padding = new Thickness(b * 1.05, 0, b * 1.05, 0),
            CornerRadius = new CornerRadius(10),
            Background = Request.RequireAck
                ? new SolidColorBrush(accent)
                : new SolidColorBrush(dark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(10, 0, 0, 0)),
            BorderThickness = new Thickness(Request.RequireAck ? 0 : 1),
            BorderBrush = hairline,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new TextBlock
            {
                Text = ackText,
                FontSize = bodySize,
                FontWeight = global::Avalonia.Media.FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Request.RequireAck ? ackInk : ink, Request.RequireAck ? 1 : 0.78),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        ack.PointerReleased += (_, _) =>
        {
            Acknowledged = true;
            Close();
        };
        Grid.SetColumn(instructionText, 0);
        Grid.SetColumn(ack, 1);
        actionInner.Children.Add(instructionText);
        actionInner.Children.Add(ack);

        // 栅格分区
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,*,Auto") };
        Grid.SetRow(statusRow, 0);
        Grid.SetRow(hero, 2);
        Grid.SetRow(factsBand, 3);
        Grid.SetRow(actionGrid, 5);
        body.Children.Add(statusRow);
        body.Children.Add(hero);
        body.Children.Add(factsBand);
        body.Children.Add(actionGrid);

        // 全屏留白
        body.Margin = new Thickness(b * 1.7, b * 1.2, b * 1.7, b * 1.2);
        body.MaxWidth = 1760;
        body.HorizontalAlignment = HorizontalAlignment.Stretch;
        Content = body;
    }

    // 整屏覆盖
    private (PixelRect Px, double Scale, double W, double H) FullMetrics()
    {
        var screen = Screens?.Primary;
        var px = screen?.Bounds ?? new PixelRect(0, 0, 1920, 1080);
        var scale = screen?.Scaling ?? 1.0;
        return (px, scale, px.Width / scale, px.Height / scale);
    }

    protected override void OnOpenedCustom()
    {
        var (px, scale, sw, sh) = FullMetrics();
        Position = new PixelPoint(px.X, px.Y);
        Width = sw;
        Height = sh;
        MinWidth = sw;
        MinHeight = sh;
        MaxWidth = sw;
        MaxHeight = sh;

        ApplySurface(true);
        ApplyMicaBackdrop();
        Activated += (_, _) => ApplyMicaBackdrop();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ActualTransparencyLevelProperty)
            {
                ApplyMicaBackdrop();
            }
        };
        DispatcherTimer.RunOnce(ApplyMicaBackdrop, TimeSpan.FromMilliseconds(300));
        DispatcherTimer.RunOnce(ApplyMicaBackdrop, TimeSpan.FromMilliseconds(1200));
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) =>
        {
            if (_clockText is not null)
            {
                _clockText.Text = DateTime.Now.ToString("HH:mm:ss");
            }
        };
        _clockTimer.Start();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Acknowledged = true;
                Close();
            }
        };

        // 超时兜底
        var seconds = Request.RequireAck
            ? Math.Max(300, Request.Duration)
            : Math.Max(1, Request.Duration);
        _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        _closeTimer.Tick += (_, _) => Close();
        _closeTimer.Start();
    }

    protected override void OnClosedCustom()
    {
        _closeTimer?.Stop();
        _clockTimer?.Stop();
        _clockText = null;
    }
}

//  右下角弹窗

public sealed class CornerPopupWindow : NotifPopupWindow
{
    // 纵向堆叠
    private static readonly List<CornerPopupWindow> Active = [];

    private const int AnimMs = 260;
    private const double MarginDip = 16;

    private readonly int _durationSeconds;
    private double _cardWidth;
    private Border _card = null!;
    private TranslateTransform _translate = null!;
    private DispatcherTimer? _closeTimer;
    private DispatcherTimer? _animTimer;
    private bool _closing;

    public CornerPopupWindow(NotificationRequest request) : base(request, mouseThrough: false)
    {
        _durationSeconds = Math.Clamp(request.Duration, 3, 60);
        SizeToContent = SizeToContent.Height;
    }

    protected override void CreateContent(FontWeight weight)
    {
        var dark = IsDark;
        var (_, _, sw, sh) = Metrics();
        var b = BaseFont(sh);
        _cardWidth = NotificationLayout.CornerWidth(sw, b);
        // 固定宽度
        Width = _cardWidth;
        var severity = Request.Severity;
        var accent = NotificationPalette.Severity(severity);
        var ink = TextColor.ToLowerInvariant() == "#ffffff" && !dark
            ? Color.Parse("#1A1A1A")
            : ParseColor(TextColor);

        var headline = string.IsNullOrWhiteSpace(Request.Title) ? Text : Request.Title;
        var content = Request.Slots?.Subline ?? "";
        if (string.IsNullOrWhiteSpace(content) && !string.IsNullOrWhiteSpace(Request.Title))
        {
            content = Text;
        }

        var bar = new Border
        {
            Width = 6,
            Background = new SolidColorBrush(accent),
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, b * 0.2, 0, b * 0.2),
        };
        var icon = new Border
        {
            Width = b * 1.6,
            Height = b * 1.6,
            CornerRadius = new CornerRadius(999),
            Background = new SolidColorBrush(NotificationPalette.SeveritySurface(severity, dark)),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = severity is NotificationSeverity.Critical or NotificationSeverity.Error
                    ? Glimpseon.UI.AppIcons.Warning
                    : Glimpseon.UI.AppIcons.Info,
                FontFamily = Glimpseon.UI.AppIcons.Family,
                FontSize = b * 0.7,
                Foreground = new SolidColorBrush(accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var textStack = new StackPanel { Spacing = b * 0.16, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = headline,
            FontSize = b * 0.8,
            FontWeight = global::Avalonia.Media.FontWeight.SemiBold,
            Foreground = new SolidColorBrush(ink),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
        });
        if (!string.IsNullOrWhiteSpace(content))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = content,
                FontSize = b * 0.7,
                Foreground = new SolidColorBrush(ink, 0.72),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
            });
        }
        textStack.Children.Add(new TextBlock
        {
            Text = $"{SourceText} · {(Request.CreatedAt == default ? DateTime.Now : Request.CreatedAt):HH:mm}",
            FontSize = Math.Max(18, b * 0.55),
            Foreground = new SolidColorBrush(ink, 0.55),
        });

        var closeGlyph = new TextBlock
        {
            Text = Glimpseon.UI.AppIcons.Close,
            FontFamily = Glimpseon.UI.AppIcons.Family,
            FontSize = 13,
            Foreground = new SolidColorBrush(ink, 0.55),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var close = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Top,
            Child = closeGlyph,
        };
        close.PointerEntered += (_, _) =>
        {
            close.Background = new SolidColorBrush(dark ? Color.FromArgb(16, 255, 255, 255) : Color.FromArgb(12, 0, 0, 0));
            closeGlyph.Foreground = new SolidColorBrush(ink, 0.9);
        };
        close.PointerExited += (_, _) =>
        {
            close.Background = Brushes.Transparent;
            closeGlyph.Foreground = new SolidColorBrush(ink, 0.55);
        };
        close.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            BeginClose();
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("6,Auto,*,Auto") };
        Grid.SetColumn(bar, 0);
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(textStack, 2);
        Grid.SetColumn(close, 3);
        icon.Margin = new Thickness(b * 0.5, 0, b * 0.5, 0);
        textStack.Margin = new Thickness(0, 0, b * 0.4, 0);
        grid.Children.Add(bar);
        grid.Children.Add(icon);
        grid.Children.Add(textStack);
        grid.Children.Add(close);

        _card = new Border
        {
            Width = _cardWidth,
            Background = new SolidColorBrush(NotificationPalette.CardLayer(dark)),
            CornerRadius = new CornerRadius(16),
            BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse(dark ? "0 12 40 0 #66000000" : "0 12 40 0 #2A000000"),
            Padding = new Thickness(b * 0.55, b * 0.45, b * 0.35, b * 0.45),
            Child = grid,
        };
        _translate = new TranslateTransform();
        _card.RenderTransform = _translate;
        _card.Opacity = 0;
        Content = _card;
        // 点击任意处关闭
        PointerReleased += (_, _) => BeginClose();
    }

    public override void UpdateRequest(NotificationRequest request)
    {
        base.UpdateRequest(request);
        if (_card is not null)
        {
            _card.Opacity = 1;
        }
    }

    protected override void OnOpenedCustom()
    {
        _translate.Y = 24;
        Active.Add(this);
        Dispatcher.UIThread.Post(() =>
        {
            Relayout();
            PlayTo(1, 0, null);
            _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_durationSeconds) };
            _closeTimer.Tick += (_, _) => BeginClose();
            _closeTimer.Start();
        }, DispatcherPriority.Loaded);
    }

    protected override void OnClosedCustom()
    {
        _closeTimer?.Stop();
        _animTimer?.Stop();
        Active.Remove(this);
        Dispatcher.UIThread.Post(() => Active.FirstOrDefault()?.Relayout());
    }

    // 最新在下
    private void Relayout()
    {
        var (px, scale, _, _) = Metrics();
        var offset = 0.0;
        for (var i = Active.Count - 1; i >= 0; i--)
        {
            var window = Active[i];
            if (!window.IsVisible)
            {
                continue;
            }
            var height = window.Bounds.Height > 1 ? window.Bounds.Height : 96;
            window.Position = new PixelPoint(
                px.Right - (int)Math.Ceiling((window.Bounds.Width + MarginDip) * scale),
                px.Bottom - (int)Math.Ceiling((height + MarginDip + offset) * scale));
            offset += height + 12;
        }
    }

    private void BeginClose()
    {
        if (_closing)
        {
            return;
        }
        _closing = true;
        _closeTimer?.Stop();
        PlayTo(0, 48, Close);
    }

    // 滑入滑出 opacity+Y 同步插值
    private void PlayTo(double toOpacity, double toY, Action? done)
    {
        _animTimer?.Stop();
        var fromOpacity = _card.Opacity;
        var fromY = _translate.Y;
        var watch = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            var t = Math.Min(1, watch.Elapsed.TotalMilliseconds / AnimMs);
            var e = 1 - Math.Pow(1 - t, 3);
            _card.Opacity = fromOpacity + (toOpacity - fromOpacity) * e;
            _translate.Y = fromY + (toY - fromY) * e;
            if (t >= 1)
            {
                timer.Stop();
                done?.Invoke();
            }
        };
        _animTimer = timer;
        timer.Start();
    }
}

//  管理器

public class NotificationManager
{
    // TTS 串行
    private static readonly SemaphoreSlim TtsGate = new(1, 1);

    private readonly List<Window> _activeWindows = [];
    private string _ttsVoice = "zh-CN-XiaoxiaoNeural";
    private int _ttsRate = 100;
    private int _ttsVolume = 100;

    public Action? NotificationFinished { get; set; }

    // 兼容入口
    public void HandleNotification(NotificationRequest data)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => HandleNotification(data));
            return;
        }
        Show(data);
    }

    /// <summary>创建窗口</summary>
    public NotifPopupWindow? Show(NotificationRequest data, Action? finished = null)
    {
        _ttsVoice = data.TtsVoice;
        _ttsRate = data.TtsRate;
        _ttsVolume = data.TtsVolume;

        var text = string.IsNullOrWhiteSpace(data.Content) ? data.Slots?.Headline ?? "" : data.Content;
        if (string.IsNullOrWhiteSpace(text))
        {
            Log.Warning("通知内容为空");
            return null;
        }

        Log.Info($"显示通知: type={data.Type} 时长={data.Duration}s 内容: {text[..Math.Min(40, text.Length)]}");
        if (data.Type == NotifType.SpeakOnly)
        {
            SpeakText(text);
            return null;
        }
        if (data.SpeakPolicy != NotificationSpeakPolicy.None || data.TtsVoice != "done")
        {
            SpeakText(text);
        }

        var popup = data.Type switch
        {
            NotifType.Scroll => ShowScroll(data),
            NotifType.Fullscreen => ShowFullscreen(data),
            NotifType.Corner => ShowCorner(data),
            _ => null,
        };
        if (popup is null)
        {
            Log.Warning($"未知通知类型: {data.Type}");
            return null;
        }

        popup.Finished = () =>
        {
            _activeWindows.Remove(popup);
            finished?.Invoke();
            OnNotificationFinished();
        };
        _activeWindows.Add(popup);
        popup.Show();
        return popup;
    }

    private NotifPopupWindow ShowScroll(NotificationRequest data)
    {
        // 速度映射
        var pxSpeed = 30 + (data.Speed - 1) * 20;
        var banner = new ScrollBannerWindow(data, pxSpeed, Config.ScrollBannerBgHeight.Value, Config.ScrollBannerMouseThrough.Value);
        Log.Info($"横幅速度 {pxSpeed}px/s 时长 {data.Duration}s 背景 {data.BgColor}/{data.BgAlpha} 文字 {data.TextColor}/{data.FontSize}px/字重{data.FontWeight}");
        return banner;
    }

    private NotifPopupWindow ShowFullscreen(NotificationRequest data)
    {
        // 隐藏悬浮球
        var ball = Glimpseon.UI.FloatingBallWindow.Instance;
        var restoreBall = ball?.IsVisible == true;
        if (restoreBall)
        {
            ball!.Hide();
        }
        var popup = new FullscreenPopupWindow(data);
        if (restoreBall)
        {
            popup.Closed += (_, _) => ball!.Show();
        }
        Log.Info($"全屏通知 {data.Duration}s 背景 {data.BgColor}/{data.BgAlpha} 文字 {data.TextColor}/{data.FontSize}px/字重{data.FontWeight}");
        return popup;
    }

    private NotifPopupWindow ShowCorner(NotificationRequest data)
    {
        var popup = new CornerPopupWindow(data);
        Log.Info($"右下角弹窗 时长 {data.Duration}s 背景 {data.BgColor}/{data.BgAlpha} 文字 {data.TextColor}/{data.FontSize}px 内容: {(data.Content.Length > 0 ? data.Content : data.Slots?.Headline ?? "")}");
        return popup;
    }

    private void OnNotificationFinished()
    {
        NotificationFinished?.Invoke();
    }

    //  TTS

    // 本地 TTS
    private static bool TrySpeakLocal(string text)
    {
        try
        {
            var type = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (type is null)
            {
                return false;
            }
            var voice = Activator.CreateInstance(type);
            if (voice is null)
            {
                return false;
            }
            // 中文音色
            try
            {
                var tokens = type.InvokeMember("GetVoices", System.Reflection.BindingFlags.InvokeMethod, null, voice, [""]);
                if (tokens is not null)
                {
                    var tokensType = tokens.GetType();
                    var count = Convert.ToInt32(tokensType.InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, tokens, null));
                    for (var i = 1; i <= count; i++) // 1-based
                    {
                        try
                        {
                            var token = tokensType.InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, tokens, [i]);
                            if (token is null)
                            {
                                continue;
                            }
                            var language = token.GetType()
                                .InvokeMember("GetAttribute", System.Reflection.BindingFlags.InvokeMethod, null, token, ["Language"]) as string;
                            if (language != "804")
                            {
                                continue;
                            }
                            type.InvokeMember("Voice", System.Reflection.BindingFlags.SetProperty, null, voice, [token]);
                            break;
                        }
                        catch (Exception e)
                        {
                            // 引擎未注册
                            Log.Debug($"[TTS] 音色 {i} 不可用: {e.Message}");
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Log.Debug($"[TTS] 中文音色选择失败，用默认音色: {e.Message}");
            }
            type.InvokeMember("Speak", System.Reflection.BindingFlags.InvokeMethod, null, voice, [text, 0]);
            return true;
        }
        catch (Exception e)
        {
            Log.Debug($"[TTS] 本地语音不可用: {e.Message}");
            return false;
        }
    }

    private static void FormatTtsPercent(int value, out string formatted)
    {
        var delta = value - 100;
        formatted = (delta >= 0 ? "+" : "") + delta + "%";
    }

    // 单行化
    private static string OneLine(string text)
    {
        var one = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return one.Length > 200 ? one[..200] : one;
    }

    private void SpeakText(string text)
    {
        if (_ttsVoice == "done")
        {
            Log.Info("TTS 已禁用");
            return;
        }
        // 短数字走 SAPI
        if (text.Length is > 0 and <= 4 && text.All(char.IsDigit))
        {
            _ = Task.Run(() => TrySpeakLocal(text));
            return;
        }
        FormatTtsPercent(_ttsRate, out var rate);
        FormatTtsPercent(_ttsVolume, out var volume);
        Log.Info($"TTS 合成 voice={_ttsVoice} rate={rate} volume={volume}");

        var voice = _ttsVoice;
        _ = Task.Run(async () =>
        {
            if (!await TtsGate.WaitAsync(TimeSpan.FromSeconds(60)))
            {
                Log.Warning("TTS 队列等待超时，跳过本次播报");
                return;
            }
            var textFile = "";
            var audioFile = "";
            try
            {
                var tempDir = Path.GetTempPath();
                textFile = Path.Combine(tempDir, $"tts_text_{Guid.NewGuid().ToString("N")[..8]}.txt");
                audioFile = Path.Combine(tempDir, $"tts_{Guid.NewGuid().ToString("N")[..8]}.mp3");
                await File.WriteAllTextAsync(textFile, text);
                var args = $"--voice {voice} --rate {rate} --volume {volume} -f \"{textFile}\" --write-media \"{audioFile}\"";

                var venvPython = Path.Combine(Paths.DataRoot, "tts-venv", "Scripts", "python.exe");
                var candidates = new List<(string File, string Arguments)>();
                if (File.Exists(venvPython))
                {
                    candidates.Add((venvPython, $"-m edge_tts {args}"));
                }
                candidates.Add(("python", $"-m edge_tts {args}"));
                candidates.Add(("edge-tts", args));

                var failures = new List<string>();
                var ok = false;
                foreach (var (file, arguments) in candidates)
                {
                    var (attemptOk, attemptErr) = await RunShellAsync(file, arguments, audioFile);
                    if (attemptOk)
                    {
                        ok = true;
                        break;
                    }
                    failures.Add($"{file}: {OneLine(attemptErr)}");
                }
                if (!ok)
                {
                    TryDelete(audioFile);
                    // 失败回退 SAPI
                    var detail = string.Join(" | ", failures);
                    if (TrySpeakLocal(text))
                    {
                        Log.Info($"[TTS] edge-tts 不可用，回退系统语音: {OneLine(detail)}");
                    }
                    else
                    {
                        Log.Error($"TTS 生成失败且本地语音不可用: {OneLine(detail)}");
                    }
                    return;
                }
                Log.Debug($"TTS 已合成 {text.Length}字符 {audioFile}");
                var playbackTimeout = TimeSpan.FromSeconds(Math.Clamp(20 + text.Length * 0.3, 30, 150));
                await PlayAudioAsync(audioFile, playbackTimeout);
            }
            catch (Exception e)
            {
                Log.Error($"TTS 生成失败: {e.Message}");
                TryDelete(audioFile);
            }
            finally
            {
                TryDelete(textFile);
                TtsGate.Release();
            }
        });
    }

    /// <summary>仅朗读 不弹通知 自动化动作用</summary>
    public void SpeakOnly(string text, string voice = "zh-CN-XiaoxiaoNeural", int rate = 100)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        _ttsVoice = string.IsNullOrWhiteSpace(voice) ? "zh-CN-XiaoxiaoNeural" : voice;
        _ttsRate = Math.Clamp(rate, 50, 200);
        _ttsVolume = 100;
        SpeakText(text);
    }

    // 脱离作业对象
    private static async Task<(bool Ok, string Error)> RunShellAsync(string fileName, string arguments, string expectedFile)
    {
        // 清掉上一次候选留下的半截产物
        TryDelete(expectedFile);
        const int timeoutMs = 15000;
        // 作业对象拒绝
        var detached = await Task.Run(() => Native.StartDetached(fileName, arguments, timeoutMs));
        if (detached.Status == Native.DetachedStatus.Exited)
        {
            var produced = File.Exists(expectedFile) ? new FileInfo(expectedFile).Length : 0;
            return detached.ExitCode == 0 && produced > 4096
                ? (true, "")
                : (false, $"exit={detached.ExitCode} 产物 {produced}B");
        }
        if (detached.Status == Native.DetachedStatus.TimedOut)
        {
            TryDelete(expectedFile);
            return (false, $"{fileName}: 超时 {timeoutMs / 1000}s");
        }
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = true,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (proc is null)
            {
                return (false, $"{fileName}: 进程未创建");
            }
            using var timeout = new CancellationTokenSource(timeoutMs);
            try
            {
                await proc.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch (Exception e)
                {
                    Log.Debug($"[TTS] 终止超时进程失败: {e.Message}");
                }
                TryDelete(expectedFile);
                return (false, $"{fileName}: 超时 {timeoutMs / 1000}s");
            }
            var code = proc.ExitCode;
            var size = File.Exists(expectedFile) ? new FileInfo(expectedFile).Length : 0;
            return code == 0 && size > 4096 ? (true, "") : (false, $"exit={code} 产物 {size}B");
        }
        catch (Exception e)
        {
            return (false, e.Message);
        }
    }

    private Windows.Media.Playback.MediaPlayer? _player;
    private string _currentAudioFile = "";

    // 串行播放
    private async Task PlayAudioAsync(string filePath, TimeSpan timeout)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                StopPlayer();
                if (_currentAudioFile.Length > 0 && File.Exists(_currentAudioFile))
                {
                    TryDelete(_currentAudioFile);
                }
                _currentAudioFile = filePath;

                var player = new Windows.Media.Playback.MediaPlayer();
                _player = player;
                player.MediaEnded += (_, _) =>
                {
                    completion.TrySetResult();
                    if (ReferenceEquals(_player, player))
                    {
                        OffAudio();
                    }
                };
                player.MediaFailed += (_, args) =>
                {
                    Log.Error($"播放失败: {args.ErrorMessage}");
                    completion.TrySetResult();
                    if (ReferenceEquals(_player, player))
                    {
                        OffAudio();
                    }
                };
                player.Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(filePath));
                Log.Info($"播放 TTS {filePath}");
                player.Play();
            }
            catch (Exception e)
            {
                Log.Error($"播放失败: {e.Message}");
                completion.TrySetResult();
                OffAudio();
            }
        });
        var finished = await Task.WhenAny(completion.Task, Task.Delay(timeout));
        if (finished != completion.Task)
        {
            Log.Warning($"播放超时 {timeout.TotalSeconds:F0}s: {filePath}");
            Dispatcher.UIThread.Post(OffAudio);
        }
    }

    // 关闭播放 清理临时文件
    public void OffAudio()
    {
        StopPlayer();
        if (_currentAudioFile.Length > 0 && File.Exists(_currentAudioFile))
        {
            DeleteWithRetry(_currentAudioFile, 0);
            _currentAudioFile = "";
        }
        Log.Debug("音频播放已清理");
    }

    private void StopPlayer()
    {
        var player = _player;
        _player = null;
        if (player is null)
        {
            return;
        }
        try
        {
            player.Pause();
            player.Source = null;
            player.Dispose();
        }
        catch (Exception e)
        {
            Glimpseon.Core.Log.Debug($"[通知] 资源释放失败: {e.Message}");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception e)
        {

            Glimpseon.Core.Log.Debug($"[通知] 文件删除失败: {e.Message}");
            // 删除失败忽略
        }
    }

    private static void DeleteWithRetry(string path, int attempt)
    {
        try
        {
            File.Delete(path);
            Log.Debug($"已删除临时文件: {path}");
        }
        catch (Exception) when (attempt < 3)
        {
            _ = Task.Delay(300 * (attempt + 1)).ContinueWith(_ =>
                Dispatcher.UIThread.Post(() => DeleteWithRetry(path, attempt + 1)));
        }
        catch (Exception)
        {
            Log.Warning($"临时文件删除失败 {path}");
        }
    }
}
