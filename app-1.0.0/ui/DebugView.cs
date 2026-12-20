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

// 调试页
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Glimpseon.Core;
using Glimpseon.Core.Services;

namespace Glimpseon.UI;

public class DebugView : UserControl
{
    private static readonly FontFamily Ui = Common.AppFontFamily;
    // 统一字体
    private static readonly FontFamily Mono = Ui;
    private static readonly Color WarnColor = Color.Parse("#D29922");
    private static readonly Color ErrColor = Color.Parse("#F85149");
    private static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#3FB950"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(WarnColor);
    private static readonly IBrush ErrBrush = new SolidColorBrush(ErrColor);
    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.Parse("#8B949E"));
    private static readonly IBrush DarkPrimaryBrush = new SolidColorBrush(Color.Parse("#FFFFFFFF"));
    private static readonly IBrush LightPrimaryBrush = new SolidColorBrush(Color.Parse("#E4000000"));
    private static readonly IBrush DarkSecondaryBrush = new SolidColorBrush(Color.Parse("#B3FFFFFF"));
    private static readonly IBrush LightSecondaryBrush = new SolidColorBrush(Color.Parse("#9E000000"));
    private static readonly IBrush DarkTertiaryBrush = new SolidColorBrush(Color.Parse("#8AFFFFFF"));
    private static readonly IBrush LightTertiaryBrush = new SolidColorBrush(Color.Parse("#72000000"));
    private static readonly IBrush DarkCardBrush = new SolidColorBrush(Color.Parse("#0DFFFFFF"));
    private static readonly IBrush LightCardBrush = new SolidColorBrush(Color.Parse("#B3FFFFFF"));
    private static readonly IBrush DarkNavHoverBrush = new SolidColorBrush(Color.Parse("#16FFFFFF"));
    private static readonly IBrush LightNavHoverBrush = new SolidColorBrush(Color.Parse("#10000000"));
    private static readonly IBrush DarkNavSelectedBrush = new SolidColorBrush(Color.Parse("#1FFFFFFF"));
    private static readonly IBrush LightNavSelectedBrush = new SolidColorBrush(Color.Parse("#FFFFFFFF"));
    private static readonly IBrush DarkStrokeBrush = new SolidColorBrush(Color.Parse("#24FFFFFF"));
    private static readonly IBrush LightStrokeBrush = new SolidColorBrush(Color.Parse("#14000000"));
    private static readonly IBrush DarkSubtleBrush = new SolidColorBrush(Color.Parse("#12FFFFFF"));
    private static readonly IBrush LightSubtleBrush = new SolidColorBrush(Color.Parse("#08000000"));
    private static readonly IBrush DarkDividerBrush = new SolidColorBrush(Color.Parse("#1FFFFFFF"));
    private static readonly IBrush LightDividerBrush = new SolidColorBrush(Color.Parse("#0F000000"));

    private readonly TextBlock _header = new();
    private readonly Grid _nav = new() { ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*") };
    private readonly Grid _host = new();
    private readonly Dictionary<string, Button> _tabButtons = new();
    private readonly Dictionary<string, Func<Control>> _builders = new();
    private readonly Dictionary<string, Control> _built = new();
    private readonly FAInfoBar _infoBar = new();
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _lagTick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Queue<double> _lag = new();
    private readonly Queue<double> _lagHistory = new();
    private readonly Queue<double> _memHistory = new();
    private readonly Queue<double> _cpuHistory = new();
    private readonly Stopwatch _lagClock = Stopwatch.StartNew();
    private readonly Sampler _sampler = new();
    private TimeSpan _lagLast;
    private CancellationTokenSource _pageCts = new();
    private MainWindow? _main;
    private Window? _hostWindow;
    private static DebugView? _inspectorOwner;
    private string _active = "overview";
    private readonly bool _detached;
    private Button? _popoutButton;
    private Button? _pinButton;
    private TextBlock? _pinLabel;

    private bool _overviewReady;
    private bool _servicesReady;
    private bool _logsReady;
    private StackPanel? _notifyPanel;
    private TextBlock? _memValue;
    private TextBlock? _cpuValue;
    private TextBlock? _lagValue;
    private TextBlock? _threadValue;
    private TextBlock? _handleValue;
    private TextBlock? _gcValue;
    private TextBlock? _gcCountValue;
    private TextBlock? _poolValue;
    private Sparkline? _memSpark;
    private Sparkline? _cpuSpark;
    private Sparkline? _lagSpark;
    private WrapPanel? _startupPanel;
    private string _startupSig = "";
    private readonly Dictionary<string, TextBlock> _stateValues = new();

    private TextBlock? _themeSource;
    private TextBlock? _themeWallpaper;
    private TextBlock? _themeIndex;
    private TextBlock? _themeLast;
    private StackPanel? _themeSwatches;
    private string _themeSig = "";
    private Button? _themeReextract;
    private TextBlock? _notifCounts;
    private TextBlock? _notifRecent;
    private TextBox? _notifContent;
    private TextBox? _notifTitle;
    private ComboBox? _notifSeverity;
    private ComboBox? _notifVoice;
    private NumericUpDown? _notifRate;
    private NumericUpDown? _notifDuration;
    private NumericUpDown? _notifSpeed;
    private CheckBox? _notifSpeak;
    private readonly List<string> _voiceIds = new();
    private TextBlock? _lanStatus;
    private TextBlock? _lanPort;
    private TextBlock? _lanPin;
    private TextBlock? _lanUrls;
    private TextBlock? _lanError;
    private Button? _lanPinBtn;
    private bool _lanPinVisible;
    private TextBlock? _pluginSummary;
    private TextBlock? _pluginList;
    private TextBlock? _pluginErrors;
    private TextBlock? _automationSummary;
    private TextBlock? _automationLogs;

    private const string LogColumns = "156,88,136,*";
    private Grid? _logBody;
    private StackPanel? _logActions;
    private ListBox? _logList;
    private TextBox? _logFilter;
    private TextBlock? _logPath;
    private TextBlock? _logMeta;
    private TextBlock? _logCount;
    private TextBlock? _logDot;
    private TextBlock? _logLive;
    private TextBlock? _logEmpty;
    private Button? _logPauseBtn;
    private Button? _logClear;
    private static readonly string[] LogLevelValues = ["CRITICAL", "ERROR", "WARNING", "INFO", "DEBUG"];
    private readonly Dictionary<string, Button> _logLevelButtons = new();
    private readonly Dictionary<string, (Border Box, TextBlock Check, TextBlock Label)> _logLevelToggleParts = new();
    private readonly List<LogEntry> _logShown = new();
    private readonly HashSet<string> _logLevels = new(LogLevelValues, StringComparer.Ordinal);
    private string _logCopyText = "";
    private string _logFileSig = "";
    private string _logViewSig = "";
    private bool _logScrolled;
    private bool _logPaused;
    private int _logVersion;
    private LogRequest? _logPending;
    private bool _logPumpRunning;
    private string _logCacheSig = "";
    private readonly List<LogEntry> _logCacheEntries = new();
    private readonly Dictionary<(string Level, bool Dark), (IBrush Bg, IBrush Border, IBrush Label)> _logBadgeBrushes = new();
    private ScrollViewer? _logScroll;

    private sealed record LogRequest(
        int Version, string Path, string FileSig, bool ViewChanged, string Keyword,
        string[] Levels, bool AllLevels);

    private readonly record struct LogEntry(string Raw, string Time, string Level, string Area, string Content);

    private sealed class NetTarget
    {
        public required string NameKey;
        public required Func<string> Url;
        public required TextBlock Status;
        public required TextBlock UrlText;
        public required Button Button;
        public bool? Ok;
    }

    private readonly List<NetTarget> _netTargets = new();
    private TextBlock? _ntpOffset;
    private TextBlock? _ntpLast;
    private Button? _netAllBtn;
    private TextBlock? _netSummary;

    private CheckBox? _inspectorToggle;
    private StackPanel? _inspectorDetail;
    private Control? _inspectorEmpty;
    private TextBlock? _inspectorEmptyTitle;
    private TextBlock? _inspectorStatus;
    private TextBlock? _inspectorStatusDot;
    private string _inspectorLast = "";
    private string _inspectorHoverInfo = "";
    private bool _inspectorEnabled;
    private bool _inspectorPaused;
    private bool _inspectorSpaceDown;
    private readonly List<InputElement> _inspectorKeyTargets = new();
    private Window? _inspectorHost;
    private Control? _inspectorHovered;
    private Control? _inspectorPendingSource;
    private Point _inspectorPendingPoint;
    private bool _inspectorFlushQueued;
    private Border? _inspectorHighlight;
    private Border? _inspectorLabel;
    private TextBlock? _inspectorLabelType;
    private TextBlock? _inspectorLabelMeta;
    private TextBlock? _inspectorLabelSize;
    private OverlayLayer? _inspectorLayer;

    private bool Dark => ThemeSense.IsDark(this);
    private Window? DialogOwner => _hostWindow ?? (Window?)_main;
    private IBrush PrimaryBrush => Dark ? DarkPrimaryBrush : LightPrimaryBrush;
    private IBrush SecondaryBrush => Dark ? DarkSecondaryBrush : LightSecondaryBrush;
    private IBrush TertiaryBrush => Dark ? DarkTertiaryBrush : LightTertiaryBrush;
    // 卡片底色
    private IBrush CardBrush => Dark ? DarkCardBrush : LightCardBrush;
    private IBrush NavHoverBrush => Dark ? DarkNavHoverBrush : LightNavHoverBrush;
    private IBrush NavSelectedBrush => Dark ? DarkNavSelectedBrush : LightNavSelectedBrush;
    private IBrush StrokeBrush => Dark ? DarkStrokeBrush : LightStrokeBrush;
    private IBrush SubtleBrush => Dark ? DarkSubtleBrush : LightSubtleBrush;
    private IBrush DividerBrush => Dark ? DarkDividerBrush : LightDividerBrush;


    public DebugView(bool detached = false)
    {
        _detached = detached;
        AddNavStyles();
        FontFamily = Ui;

        _header.FontFamily = Ui;
        _header.FontSize = 12.5;
        _header.FontWeight = FontWeight.Medium;
        _header.Opacity = 0.68;
        _header.TextTrimming = TextTrimming.CharacterEllipsis;
        _header.Margin = new Thickness(0, 7, 0, 0);
        _header.LetterSpacing = 0.2;
        _header.LineHeight = 18;

        var title = new TextBlock
        {
            Text = AppUtils.Tr("navigation.debug"),
            FontFamily = Ui,
            FontSize = 30,
            FontWeight = FontWeight.SemiBold,
            LineHeight = 38,
            LetterSpacing = -0.2,
        };
        var subtitle = new TextBlock
        {
            Text = Tr("debug.subtitle"),
            FontFamily = Ui,
            FontSize = 14,
            FontWeight = FontWeight.Normal,
            LetterSpacing = 0.1,
            Opacity = 0.68,
            LineHeight = 20,
            Margin = new Thickness(0, 2, 0, 0),
        };

        var badge = new Border
        {
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(11, 4, 13, 4),
            Background = new SolidColorBrush(Color.Parse("#3FB950"), 0.12),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(2, 6, 0, 0),
        };
        badge.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Children =
            {
                new TextBlock { Text = "●", FontSize = 8, Foreground = OkBrush, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock
                {
                    Text = $"{Tr("debug.state_debug")} · {Tr("debug.on")}",
                    FontFamily = Ui,
                    FontSize = 12.5,
                    FontWeight = FontWeight.Medium,
                    LineHeight = 18,
                    LetterSpacing = 0.1,
                    Foreground = OkBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };

        _popoutButton = GlyphButton("debug.popout", AppIcons.OpenInNew, compact: true);
        _popoutButton.Click += (_, _) => Popout();
        _popoutButton.IsVisible = !_detached;
        ToolTip.SetTip(_popoutButton, Tr("debug.popout_tip"));
        AutomationProperties.SetAutomationId(_popoutButton, "debug-popout");
        _popoutButton.Margin = new Thickness(0, 6, 0, 0);

        _pinLabel = new TextBlock
        {
            Text = Tr("debug.topmost"),
            FontFamily = Ui,
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            LineHeight = 18,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var pinGlyph = FAIcons.GlyphCenter(AppIcons.Pin, 12);
        pinGlyph.VerticalAlignment = VerticalAlignment.Center;
        _pinButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { pinGlyph, _pinLabel },
            },
            MinWidth = 0,
            MinHeight = 28,
            Padding = new Thickness(10, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
            [AutomationProperties.NameProperty] = Tr("debug.topmost"),
        };
        _pinButton.Click += (_, _) => ToggleTopmost();
        ToolTip.SetTip(_pinButton, Tr("debug.topmost_tip"));
        AutomationProperties.SetAutomationId(_pinButton, "debug-pin");

        var headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12, 0, 0, 0),
            Children = { _popoutButton, _pinButton, badge },
        };

        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var titles = new StackPanel
        {
            Children = { title, subtitle, _header },
        };
        titleRow.Children.Add(titles);
        Grid.SetColumn(headerActions, 1);
        titleRow.Children.Add(headerActions);

        var navBar = new Border
        {
            Background = SubtleBrush,
            BorderBrush = StrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(3),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 16, 0, 0),
            Child = _nav,
        };
        AddTab("overview", "debug.tab_overview", BuildOverview);
        AddTab("services", "debug.tab_services", BuildServices);
        AddTab("logs", "debug.tab_logs", BuildLogs);
        AddTab("network", "debug.tab_network", BuildNetwork);
        AddTab("tools", "debug.tab_tools", BuildTools);
        AddTab("inspector", "debug.tab_inspector", BuildInspector);

        _infoBar.Title = Tr("debug.status_ready");
        _infoBar.IsOpen = false;
        _infoBar.IsClosable = true;
        _infoBar.Margin = new Thickness(0, 8, 0, 0);

        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            _infoBar.IsOpen = false;
        };
        _tick.Tick += (_, _) => TickActive();
        _lagTick.Tick += (_, _) => SampleLag();

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"),
            Margin = new Thickness(24, 20, 24, 0),
            MaxWidth = 1240,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        root.Children.Add(titleRow);
        Grid.SetRow(navBar, 1);
        root.Children.Add(navBar);
        Grid.SetRow(_infoBar, 2);
        root.Children.Add(_infoBar);
        Grid.SetRow(_host, 3);
        _host.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(_host);
        Content = root;
    }

    private void AddNavStyles()
    {
        // 统一字体
        void FontStyle<T>() where T : TemplatedControl
        {
            var style = new Style(x => x.OfType<T>());
            style.Setters.Add(new Setter(TemplatedControl.FontFamilyProperty, Ui));
            Styles.Add(style);
        }
        FontStyle<Button>();
        FontStyle<TextBox>();
        FontStyle<ComboBox>();
        FontStyle<ComboBoxItem>();
        FontStyle<CheckBox>();
        FontStyle<NumericUpDown>();
        FontStyle<ToolTip>();
        var textFont = new Style(x => x.OfType<TextBlock>());
        textFont.Setters.Add(new Setter(TextBlock.FontFamilyProperty, Ui));
        Styles.Add(textFont);
        var selectableFont = new Style(x => x.OfType<SelectableTextBlock>());
        selectableFont.Setters.Add(new Setter(TextBlock.FontFamilyProperty, Ui));
        Styles.Add(selectableFont);

        var buttonType = new Style(x => x.OfType<Button>());
        buttonType.Setters.Add(new Setter(TemplatedControl.FontSizeProperty, 13.0));
        buttonType.Setters.Add(new Setter(TemplatedControl.FontWeightProperty, FontWeight.Medium));
        buttonType.Setters.Add(new Setter(TemplatedControl.LetterSpacingProperty, 0.1));
        Styles.Add(buttonType);

        var normal = new Style(x => x.OfType<Button>().Class("debug-nav"));
        normal.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent));
        normal.Setters.Add(new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)));
        normal.Setters.Add(new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(15)));
        normal.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(15, 6)));
        normal.Setters.Add(new Setter(TemplatedControl.FontSizeProperty, 14.0));
        normal.Setters.Add(new Setter(TemplatedControl.FontWeightProperty, FontWeight.Medium));
        normal.Setters.Add(new Setter(TemplatedControl.LetterSpacingProperty, 0.2));
        normal.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, SecondaryBrush));
        normal.Setters.Add(new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
        Styles.Add(normal);

        var hover = new Style(x => x.OfType<Button>().Class("debug-nav").Class(":pointerover"));
        hover.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, NavHoverBrush));
        hover.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, PrimaryBrush));
        Styles.Add(hover);

        var pressed = new Style(x => x.OfType<Button>().Class("debug-nav").Class(":pressed"));
        pressed.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, NavSelectedBrush));
        pressed.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, PrimaryBrush));
        Styles.Add(pressed);

        var selected = new Style(x => x.OfType<Button>().Class("debug-nav").Class("selected"));
        selected.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, NavSelectedBrush));
        selected.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, PrimaryBrush));
        selected.Setters.Add(new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold));
        Styles.Add(selected);

        var accent = new Style(x => x.OfType<Button>().Class("debug-accent"));
        accent.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, CardAccent.Brush(0.16)));
        accent.Setters.Add(new Setter(TemplatedControl.BorderBrushProperty, CardAccent.Brush(0.45)));
        accent.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, PrimaryBrush));
        Styles.Add(accent);

        var accentHover = new Style(x => x.OfType<Button>().Class("debug-accent").Class(":pointerover"));
        accentHover.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, CardAccent.Brush(0.24)));
        accentHover.Setters.Add(new Setter(TemplatedControl.BorderBrushProperty, CardAccent.Brush(0.6)));
        Styles.Add(accentHover);

        var accentPressed = new Style(x => x.OfType<Button>().Class("debug-accent").Class(":pressed"));
        accentPressed.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, CardAccent.Brush(0.32)));
        Styles.Add(accentPressed);

        var logItem = new Style(x => x.OfType<ListBoxItem>());
        logItem.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(0)));
        logItem.Setters.Add(new Setter(TemplatedControl.MinHeightProperty, 0.0));
        logItem.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent));
        logItem.Setters.Add(new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        // 不可命中
        logItem.Setters.Add(new Setter(InputElement.IsHitTestVisibleProperty, false));
        Styles.Add(logItem);
    }

    private void Popout()
    {
        if (_detached)
        {
            return;
        }
        DebugWindow.ShowFor(_hostWindow ?? (Window?)_main, (_hostWindow ?? (Window?)_main)?.Topmost == true);
    }

    private void ToggleTopmost()
    {
        var host = _hostWindow;
        if (host is null)
        {
            return;
        }
        var next = !host.Topmost;
        host.Topmost = next;
        if (host is DebugWindow)
        {
            DebugWindow.PreferredTopmost = next;
        }
        UpdateTopmostUi();
        Log.Info($"[调试] 窗口置顶={next}");
    }

    private void UpdateTopmostUi()
    {
        var topmost = _hostWindow?.Topmost == true;
        if (_pinLabel is not null)
        {
            _pinLabel.Text = Tr(topmost ? "debug.topmost_on" : "debug.topmost");
        }
        if (_pinButton is not null)
        {
            if (topmost)
            {
                _pinButton.Classes.Add("debug-accent");
            }
            else
            {
                _pinButton.Classes.Remove("debug-accent");
            }
            AutomationProperties.SetName(_pinButton, Tr(topmost ? "debug.topmost_on" : "debug.topmost"));
        }
        if (_popoutButton is not null)
        {
            _popoutButton.IsVisible = !_detached;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _hostWindow = TopLevel.GetTopLevel(this) as Window;
        _main = _hostWindow as MainWindow
            ?? this.FindAncestorOfType<MainWindow>()
            ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<MainWindow>().FirstOrDefault();
        if (_pageCts.IsCancellationRequested)
        {
            _pageCts.Dispose();
            _pageCts = new CancellationTokenSource();
        }
        if (_host.Children.Count == 0)
        {
            ShowTab(_active);
        }
        RefreshHeader();
        UpdateTopmostUi();
        UpdateActive();
        if (_inspectorEnabled && !AttachInspector())
        {
            ResetInspectorState();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopTimers();
        _pageCts.Cancel();
        SetInspector(false);
        _host.Children.Clear();
        _main = null;
        _hostWindow = null;
    }

    private void AddTab(string tag, string key, Func<Control> build)
    {
        var column = _tabButtons.Count;
        var button = new Button
        {
            Content = Tr(key),
            Classes = { "debug-nav" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(1, 0),
        };
        button.Click += (_, _) => ShowTab(tag);
        AutomationProperties.SetAutomationId(button, $"debug-tab-{tag}");
        Grid.SetColumn(button, column);
        _tabButtons[tag] = button;
        _builders[tag] = build;
        _nav.Children.Add(button);
    }

    internal string CurrentTabForPerf => _active;

    internal void SelectTabForPerf(string tag) => ShowTab(tag);

    internal void PopoutForPerf() => Popout();

    private void ShowTab(string tag)
    {
        if (!_builders.ContainsKey(tag))
        {
            return;
        }
        if (_active != tag || _host.Children.Count == 0)
        {
            StopTimers();
            _active = tag;
            if (!_built.TryGetValue(tag, out var page))
            {
                var sw = Stopwatch.StartNew();
                page = _builders[tag]();
                _built[tag] = page;
                if (GlimpseonMain.JankTraceEnabled && sw.ElapsedMilliseconds >= 2)
                {
                    GlimpseonMain.JankLog($"[JANK] DebugBuild({tag}) {sw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
                }
            }
            _host.Children.Clear();
            _host.Children.Add(page);
            if (VisualRoot is not null)
            {
                StartTimers();
            }
        }
        foreach (var (key, button) in _tabButtons)
        {
            if (key == tag)
            {
                button.Classes.Add("selected");
            }
            else
            {
                button.Classes.Remove("selected");
            }
        }
        UpdateActive();
    }

    private void StartTimers()
    {
        if (VisualRoot is null)
        {
            return;
        }
        if (_active is "overview" or "services" or "logs")
        {
            _tick.Start();
        }
        if (_active == "overview")
        {
            _lag.Clear();
            _lagClock.Restart();
            _lagLast = TimeSpan.Zero;
            _lagTick.Start();
        }
    }

    private void StopTimers()
    {
        _tick.Stop();
        _lagTick.Stop();
        _statusTimer.Stop();
    }

    private bool CanSample()
    {
        var host = _hostWindow;
        if (host is null || !host.IsVisible || host.WindowState == WindowState.Minimized)
        {
            return false;
        }
        if (_main is null)
        {
            return false;
        }
        // 可见性采样
        return _detached || _main.CurrentPage == "debug";
    }

    private void TickActive()
    {
        if (!CanSample())
        {
            if (_inspectorEnabled)
            {
                SetInspector(false);
            }
            return;
        }
        RefreshHeader();
        switch (_active)
        {
            case "overview":
                UpdateOverview();
                break;
            case "services":
                RefreshServices();
                break;
            case "logs":
                RefreshLogs();
                break;
        }
    }

    private void UpdateActive()
    {
        switch (_active)
        {
            case "overview":
                UpdateOverview();
                break;
            case "services":
                RefreshServices();
                break;
            case "logs":
                RefreshLogs();
                break;
            case "network":
                RefreshNetwork();
                break;
        }
    }

    private void SampleLag()
    {
        var now = _lagClock.Elapsed;
        if (!CanSample())
        {
            _lagLast = now;
            return;
        }
        var lag = Math.Max(0, (now - _lagLast).TotalMilliseconds - 250);
        _lagLast = now;
        Push(_lag, Math.Min(lag, 2000), 60);
    }

    // 概览

    private Control BuildOverview()
    {
        _overviewReady = false;
        var stack = new StackPanel { Spacing = 0 };
        if (_detached)
        {
            _ = BuildOverviewDeferredAsync(stack);
        }
        else
        {
            BuildOverviewMetrics(stack);
            var right = BuildOverviewColumns(stack);
            BuildOverviewState(right);
            _overviewReady = true;
        }
        return Page(stack);
    }

    private async Task BuildOverviewDeferredAsync(StackPanel stack)
    {
        try
        {
            await Task.Delay(32);
            BuildOverviewMetrics(stack);
            await Task.Delay(32);
            var right = BuildOverviewColumns(stack);
            await Task.Delay(32);
            BuildOverviewState(right);
            if (VisualRoot is not null && _active == "overview")
            {
                UpdateOverview();
            }
        }
        catch (Exception e)
        {
            Log.Warning($"[调试] 概览构建失败: {e.Message}");
        }
    }

    private void BuildOverviewMetrics(StackPanel stack)
    {
        var metrics = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            Margin = new Thickness(0, 0, 0, 4),
        };
        _memValue = MetricValue();
        _memSpark = NewSpark(Color.Parse("#4C9AFF"));
        AddMetric(metrics, 0, 0, "debug.metric_memory", AppIcons.Diagnostic, _memValue, _memSpark);
        _cpuValue = MetricValue();
        _cpuSpark = NewSpark(Color.Parse("#D29922"));
        AddMetric(metrics, 0, 1, "debug.metric_cpu", AppIcons.Calculator, _cpuValue, _cpuSpark);
        _lagValue = MetricValue();
        _lagSpark = NewSpark(Color.Parse("#F85149"));
        AddMetric(metrics, 0, 2, "debug.metric_uilag", AppIcons.Stopwatch, _lagValue, _lagSpark);
        _threadValue = MetricValue();
        AddMetric(metrics, 0, 3, "debug.metric_threads", AppIcons.List, _threadValue, null);
        _handleValue = MetricValue();
        AddMetric(metrics, 1, 0, "debug.metric_handles", AppIcons.Attach, _handleValue, null);
        _gcValue = MetricValue();
        AddMetric(metrics, 1, 1, "debug.metric_gc", AppIcons.Delete, _gcValue, null);
        _gcCountValue = MetricValue();
        _gcCountValue.FontSize = 18;
        AddMetric(metrics, 1, 2, "debug.metric_gc_count", AppIcons.Refresh, _gcCountValue, null);
        _poolValue = MetricValue();
        AddMetric(metrics, 1, 3, "debug.metric_pool", AppIcons.Grid, _poolValue, null);
        stack.Children.Add(new TextBlock
        {
            Text = Tr("debug.overview_run"),
            FontFamily = Ui,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            LineHeight = 20,
            LetterSpacing = 0.1,
            Margin = new Thickness(2, 0, 0, 10),
        });
        stack.Children.Add(metrics);
    }

    private StackPanel BuildOverviewColumns(StackPanel stack)
    {
        var quick = new StackPanel { Spacing = 0 };
        quick.Children.Add(ActionRow("debug.tools_bundle", "debug.overview_bundle_desc", AppIcons.Download, ExportBundleAsync, true));
        quick.Children.Add(ActionRow("debug.tools_screenshot", "debug.overview_screenshot_desc", AppIcons.Camera, () => CaptureScreenshotAsync()));
        quick.Children.Add(ActionRow("debug.tools_copy", "debug.overview_copy_desc", AppIcons.Copy, async () =>
        {
            await CopyTextAsync(BuildSummary());
            SetToolStatus(Tr("debug.tools_copied"), true);
        }));
        quick.Children.Add(ActionRow("debug.overview_open_log", "debug.overview_log_desc", AppIcons.Folder, () =>
        {
            OpenPath(Paths.DataLog);
            return Task.CompletedTask;
        }));
        _startupPanel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
        };
        RefreshStartupPanel();
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        var left = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
        left.Children.Add(Card("debug.overview_actions", AppIcons.Flash, quick));
        left.Children.Add(Card("debug.overview_startup", AppIcons.Stopwatch, _startupPanel));
        var right = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
        columns.Children.Add(left);
        Grid.SetColumn(right, 1);
        columns.Children.Add(right);
        stack.Children.Add(columns);
        return right;
    }

    private void BuildOverviewState(StackPanel right)
    {
        var stateGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
        };
        AddState(stateGrid, 0, 0, "page", "debug.state_page");
        AddState(stateGrid, 0, 1, "window", "debug.state_window");
        AddState(stateGrid, 1, 0, "size", "debug.state_size");
        AddState(stateGrid, 1, 1, "scale", "debug.state_scale");
        AddState(stateGrid, 2, 0, "floating", "debug.state_floating");
        AddState(stateGrid, 2, 1, "ntp", "debug.state_ntp");
        AddState(stateGrid, 3, 0, "sync", "debug.state_sync");
        AddState(stateGrid, 3, 1, "debug", "debug.state_debug");
        right.Children.Add(Card("debug.overview_state", AppIcons.Desktop, stateGrid));
        _overviewReady = true;
    }

    private void AddState(Grid grid, int row, int column, string key, string labelKey)
    {
        var value = new TextBlock
        {
            Text = "-",
            FontFamily = Ui,
            FontSize = 14,
            FontWeight = FontWeight.Medium,
            LineHeight = 20,
            LetterSpacing = 0.1,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = PrimaryBrush,
        };
        var cell = new StackPanel
        {
            Spacing = 3,
            Margin = new Thickness(column == 0 ? 0 : 14, row == 0 ? 0 : 14, column == 0 ? 14 : 0, 0),
            Children =
            {
                new TextBlock
                {
                    Text = Tr(labelKey),
                    FontFamily = Ui,
                    FontSize = 12,
                    LineHeight = 18,
                    Foreground = SecondaryBrush,
                    LetterSpacing = 0.2,
                },
                value,
            },
        };
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
        _stateValues[key] = value;
    }

    private void UpdateOverview()
    {
        if (!_overviewReady || _memValue is null)
        {
            return;
        }
        _sampler.Sample();
        Push(_memHistory, _sampler.WorkingSetMb);
        Push(_cpuHistory, _sampler.Cpu);
        var lagP95 = Percentile(_lag, 0.95);
        Push(_lagHistory, lagP95);

        _memValue.Text = $"{_sampler.WorkingSetMb} MB";
        _cpuValue!.Text = $"{_sampler.Cpu:F0} %";
        _lagValue!.Text = $"{lagP95:F0} ms";
        _threadValue!.Text = $"{_sampler.Threads}";
        _handleValue!.Text = $"{_sampler.Handles}";
        _gcValue!.Text = $"{_sampler.GcHeapMb} MB";
        _gcCountValue!.Text = $"{_sampler.Gc0}/{_sampler.Gc1}/{_sampler.Gc2}";
        _poolValue!.Text = $"{_sampler.PoolPending}";

        _memSpark?.SetValues(_memHistory);
        _cpuSpark?.SetValues(_cpuHistory);
        _lagSpark?.SetValues(_lagHistory);

        RefreshStartupPanel();

        var floating = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            && desktop.Windows.Any(w => w is FloatingBallWindow && w.IsVisible);
        SetState("page", _main?.CurrentPage ?? "-");
        SetState("window", _main?.WindowState.ToString() ?? "-");
        SetState("size", _main is null ? "-" : $"{_main.Bounds.Width:F0} × {_main.Bounds.Height:F0}");
        SetState("scale", _main is null ? "-" : $"{_main.RenderScaling * 100:F0}%");
        SetState("floating", floating ? Tr("debug.visible") : Tr("debug.hidden"));
        SetState("ntp", $"{AppUtils.NtpOffset.TotalSeconds:+0.000;-0.000} s");
        SetState("sync", AppUtils.LastSyncTime?.ToString("MM-dd HH:mm:ss") ?? "-");
        SetState("debug", Config.DebugMode.Value ? Tr("debug.on") : Tr("debug.off"));
    }

    private void SetState(string key, string text)
    {
        if (_stateValues.TryGetValue(key, out var value))
        {
            value.Text = text;
        }
    }

    private static string StartupText()
    {
        var marks = StartupMetrics.Snapshot();
        if (marks.Count == 0)
        {
            return Tr("debug.startup_none");
        }
        var text = new StringBuilder();
        long previous = 0;
        foreach (var (name, ms) in marks)
        {
            if (text.Length > 0)
            {
                text.Append("  ·  ");
            }
            text.Append($"{Tr($"debug.startup_{name}")} +{ms - previous}ms");
            previous = ms;
        }
        text.Append("  ·  ").Append(Tr("debug.startup_total", ("ms", marks[^1].Ms)));
        return text.ToString();
    }

    private void RefreshStartupPanel()
    {
        if (_startupPanel is null)
        {
            return;
        }
        var marks = StartupMetrics.Snapshot();
        var sig = string.Join("|", marks.Select(m => $"{m.Name}:{m.Ms}"));
        if (sig == _startupSig)
        {
            return;
        }
        _startupSig = sig;
        _startupPanel.Children.Clear();
        if (marks.Count == 0)
        {
            _startupPanel.Children.Add(new TextBlock
            {
                Text = Tr("debug.startup_none"),
                FontFamily = Ui,
                FontSize = 12.5,
                LineHeight = 18,
                Foreground = SecondaryBrush,
            });
            return;
        }
        long previous = 0;
        foreach (var (name, ms) in marks)
        {
            _startupPanel.Children.Add(StartupChip($"{Tr($"debug.startup_{name}")} +{ms - previous}ms"));
            previous = ms;
        }
        _startupPanel.Children.Add(StartupChip(Tr("debug.startup_total", ("ms", marks[^1].Ms)), true));
    }

    private Border StartupChip(string text, bool total = false) => new()
    {
        Background = total ? CardAccent.Brush(0.14) : SubtleBrush,
        BorderBrush = total ? CardAccent.Brush(0.35) : Brushes.Transparent,
        BorderThickness = new Thickness(total ? 1 : 0),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(9, 4),
        Margin = new Thickness(0, 0, 6, 6),
        Child = new TextBlock
        {
            Text = text,
            FontFamily = Ui,
            FontSize = 12,
            FontWeight = total ? FontWeight.SemiBold : FontWeight.Normal,
            LineHeight = 18,
            Foreground = total ? PrimaryBrush : SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            LetterSpacing = 0.1,
        },
    };

    private void AddMetric(Grid grid, int row, int column, string titleKey, string icon, TextBlock value, Sparkline? spark)
    {
        var card = MetricCard(titleKey, icon, value, spark);
        card.Margin = new Thickness(0, 0, column == 3 ? 0 : 8, 8);
        Grid.SetRow(card, row);
        Grid.SetColumn(card, column);
        grid.Children.Add(card);
    }

    private Border MetricCard(string titleKey, string icon, TextBlock value, Sparkline? spark)
    {
        var caption = new TextBlock
        {
            Text = Tr(titleKey),
            FontFamily = Ui,
            FontSize = 13,
            FontWeight = FontWeight.Medium,
            LineHeight = 19,
            Foreground = SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            LetterSpacing = 0.2,
        };
        var glyph = FAIcons.GlyphCenter(icon, 14);
        glyph.Foreground = TertiaryBrush;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        top.Children.Add(caption);
        Grid.SetColumn(glyph, 1);
        top.Children.Add(glyph);
        value.Margin = new Thickness(0, 6, 0, 0);
        var panel = new StackPanel { Children = { top, value } };
        if (spark is not null)
        {
            spark.Margin = new Thickness(0, 8, 0, 0);
            spark.Height = 28;
            spark.HorizontalAlignment = HorizontalAlignment.Stretch;
            panel.Children.Add(spark);
        }
        return new Border
        {
            Background = CardBrush,
            BorderBrush = StrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 14, 16, 14),
            MinHeight = 104,
            Child = panel,
        };
    }

    private static TextBlock MetricValue() => new()
    {
        Text = "-",
        FontFamily = Ui,
        FontSize = 24,
        FontWeight = FontWeight.SemiBold,
        LineHeight = 30,
        LetterSpacing = -0.2,
    };

    private static Sparkline NewSpark(Color color) => new()
    {
        Height = 24,
        Stroke = new SolidColorBrush(color),
    };

    // 服务

    private Control BuildServices()
    {
        _servicesReady = false;
        var stack = new StackPanel { Spacing = 0 };
        var page = Page(stack);
        _ = BuildServicesDeferredAsync(stack);
        return page;
    }

    private async Task BuildServicesDeferredAsync(StackPanel stack)
    {
        try
        {
            await Task.Delay(32);
            var psw = Stopwatch.StartNew();
            AddServicesTheme(stack);
            GlimpseonMain.JankLog($"[JANK] SvcStep theme {psw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
            await Task.Delay(32);
            psw.Restart();
            AddServicesNotify(stack);
            GlimpseonMain.JankLog($"[JANK] SvcStep notify {psw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
            await Task.Delay(32);
            psw.Restart();
            AddServicesNotifyOptions();
            GlimpseonMain.JankLog($"[JANK] SvcStep notify2 {psw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
            await Task.Delay(32);
            psw.Restart();
            AddServicesLan(stack);
            GlimpseonMain.JankLog($"[JANK] SvcStep lan {psw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
            await Task.Delay(32);
            psw.Restart();
            AddServicesPlugins(stack);
            GlimpseonMain.JankLog($"[JANK] SvcStep plugins {psw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
            await Task.Delay(32);
            psw.Restart();
            AddServicesAutomation(stack);
            GlimpseonMain.JankLog($"[JANK] SvcStep auto {psw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
            await Task.Delay(32);
            psw.Restart();
            _servicesReady = true;
            if (VisualRoot is not null && _active == "services")
            {
                RefreshServices();
            }
            GlimpseonMain.JankLog($"[JANK] SvcStep refresh {psw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
        }
        catch (Exception e)
        {
            Log.Warning($"[调试] 服务页构建失败: {e.Message}");
        }
    }

    private void AddServicesTheme(StackPanel stack)
    {
        var theme = new StackPanel { Spacing = 10 };
        _themeSource = MonoText();
        _themeWallpaper = MonoText();
        _themeWallpaper.TextTrimming = TextTrimming.CharacterEllipsis;
        _themeWallpaper.TextWrapping = TextWrapping.NoWrap;
        _themeIndex = MonoText();
        _themeLast = MonoText();
        _themeSwatches = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 2, 0, 2),
        };
        theme.Children.Add(Row("debug.theme_source", _themeSource, 96));
        theme.Children.Add(Row("debug.theme_wallpaper", _themeWallpaper, 96));
        theme.Children.Add(Row("debug.theme_palette", _themeSwatches, 96));
        theme.Children.Add(Row("debug.theme_index", _themeIndex, 96));
        theme.Children.Add(Row("debug.theme_last", _themeLast, 96));
        _themeReextract = GlyphBtnAsync("debug.theme_reextract", AppIcons.Refresh, () => ExtractThemeAsync(), compact: true);
        var themeCopy = GlyphBtnAsync("debug.theme_copy", AppIcons.Copy, async () =>
        {
            var palette = ThemeColorService.GetPalette();
            var text = palette.Count == 0 ? "" : string.Join(",", palette.Select(ToHex));
            await CopyTextAsync(text);
            SetToolStatus(Tr("debug.theme_copied"), true);
        }, compact: true);
        var themeActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _themeReextract, themeCopy },
        };
        stack.Children.Add(Card("debug.services_theme", AppIcons.Color, theme, themeActions));
    }

    private void AddServicesNotify(StackPanel stack)
    {
        var notify = new StackPanel { Spacing = 10 };
        _notifCounts = MonoText();
        _notifCounts.FontSize = 13;
        _notifCounts.Foreground = SecondaryBrush;
        _notifRecent = new SelectableTextBlock
        {
            FontFamily = Mono,
            FontSize = 12,
            Foreground = SecondaryBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
        };
        notify.Children.Add(_notifCounts);
        notify.Children.Add(new TextBlock { Text = Tr("debug.notify_recent"), FontSize = 12, Foreground = SecondaryBrush });
        notify.Children.Add(new Border
        {
            Background = SubtleBrush,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            Child = new ScrollViewer
            {
                MaxHeight = 150,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _notifRecent,
            },
        });

        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        _notifTitle = new TextBox
        {
            Text = Tr("debug.notify_default_title"),
            FontFamily = Ui,
            FontSize = 13,
        };
        titleRow.Children.Add(_notifTitle);
        var severityLabel = new TextBlock
        {
            Text = Tr("debug.notify_severity"),
            FontFamily = Ui,
            FontSize = 12.5,
            LineHeight = 18,
            LetterSpacing = 0.1,
            Foreground = SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 8, 0),
        };
        Grid.SetColumn(severityLabel, 1);
        titleRow.Children.Add(severityLabel);
        _notifSeverity = new ComboBox
        {
            Width = 120,
            FontFamily = Ui,
            FontSize = 13,
            ItemsSource = new[]
            {
                Tr("debug.severity_info"), Tr("debug.severity_success"), Tr("debug.severity_warning"),
                Tr("debug.severity_error"), Tr("debug.severity_critical"),
            },
            SelectedIndex = 0,
        };
        AutomationProperties.SetAutomationId(_notifSeverity, "debug-notify-severity");
        Grid.SetColumn(_notifSeverity, 2);
        titleRow.Children.Add(_notifSeverity);
        notify.Children.Add(Row("debug.notify_title", titleRow, 96));

        _notifContent = new TextBox { Text = Tr("debug.notify_default_content"), FontFamily = Ui, FontSize = 13 };
        notify.Children.Add(Row("debug.notify_content", _notifContent, 96));
        var recentCopy = GlyphBtnAsync("debug.notify_copy", AppIcons.Copy, async () =>
        {
            await CopyTextAsync(BuildNotificationReport());
            SetToolStatus(Tr("debug.notify_copied"), true);
        }, compact: true);
        _notifyPanel = notify;
        stack.Children.Add(Card("debug.services_notify", AppIcons.Bell, notify, recentCopy));
    }

    private void AddServicesNotifyOptions()
    {
        var notify = _notifyPanel;
        if (notify is null)
        {
            return;
        }
        var options = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _notifSpeak = new CheckBox
        {
            Content = Tr("debug.notify_speak"),
            FontFamily = Ui,
            FontSize = 13,
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        _voiceIds.AddRange(LanNotificationService.Voices.Select(v => v.Id));
        _notifVoice = new ComboBox
        {
            Width = 170,
            FontFamily = Ui,
            FontSize = 13,
            ItemsSource = LanNotificationService.Voices.Select(v => v.Label).ToList(),
            SelectedIndex = 0,
        };
        _notifRate = new NumericUpDown
        {
            Minimum = 50,
            Maximum = 200,
            Increment = 10,
            Value = 100,
            Width = 110,
            FontFamily = Ui,
            FontSize = 13,
        };
        options.Children.Add(_notifSpeak);
        options.Children.Add(new TextBlock { Text = Tr("debug.notify_voice"), FontFamily = Ui, FontSize = 12.5, LineHeight = 18, LetterSpacing = 0.1, Foreground = SecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
        options.Children.Add(_notifVoice);
        options.Children.Add(new TextBlock { Text = Tr("debug.notify_rate"), FontFamily = Ui, FontSize = 12.5, LineHeight = 18, LetterSpacing = 0.1, Foreground = SecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
        options.Children.Add(_notifRate);
        notify.Children.Add(Row("debug.notify_options", options, 96));

        _notifDuration = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 60,
            Increment = 1,
            Value = 6,
            Width = 110,
            FontFamily = Ui,
            FontSize = 13,
        };
        _notifSpeed = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 10,
            Increment = 1,
            Value = 5,
            Width = 110,
            FontFamily = Ui,
            FontSize = 13,
        };
        var timing = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _notifDuration,
                new TextBlock
                {
                    Text = Tr("debug.notify_speed"),
                    FontFamily = Ui,
                    FontSize = 12.5,
                    LineHeight = 18,
                    LetterSpacing = 0.1,
                    Foreground = SecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                },
                _notifSpeed,
            },
        };
        AutomationProperties.SetAutomationId(_notifDuration, "debug-notify-duration");
        AutomationProperties.SetAutomationId(_notifSpeed, "debug-notify-speed");
        ToolTip.SetTip(_notifDuration, Tr("debug.notify_duration_tip"));
        ToolTip.SetTip(_notifSpeed, Tr("debug.notify_speed_tip"));
        notify.Children.Add(Row("debug.notify_duration", timing, 96));

        var notifyBtns = new WrapPanel { Orientation = Orientation.Horizontal };
        void AddNotifyButton(string key, string glyph, string type)
        {
            var button = GlyphBtn(key, glyph, () => SendTestNotification(type));
            button.Margin = new Thickness(0, 0, 8, 6);
            AutomationProperties.SetAutomationId(button, $"debug-notify-{type}");
            notifyBtns.Children.Add(button);
        }
        AddNotifyButton("debug.notify_scroll", AppIcons.Megaphone, NotifType.Scroll);
        AddNotifyButton("debug.notify_corner", AppIcons.Bell, NotifType.Corner);
        AddNotifyButton("debug.notify_fullscreen", AppIcons.Desktop, NotifType.Fullscreen);
        AddNotifyButton("debug.notify_speak_only", AppIcons.Volume, NotifType.SpeakOnly);
        notify.Children.Add(notifyBtns);
    }

    private void AddServicesLan(StackPanel stack)
    {
        var lan = new StackPanel { Spacing = 8 };
        _lanStatus = MonoText();
        _lanPin = MonoText();
        _lanUrls = MonoText();
        _lanError = MonoText();
        _lanPort = MonoText();
        lan.Children.Add(Row("debug.lan_status", _lanStatus, 96));
        lan.Children.Add(Row("debug.lan_port", _lanPort, 96));
        lan.Children.Add(Row("debug.lan_pin", _lanPin, 96));
        lan.Children.Add(Row("debug.lan_urls", _lanUrls, 96));
        lan.Children.Add(Row("debug.lan_error", _lanError, 96));
        var lanBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _lanPinBtn = Btn("debug.lan_show", () =>
        {
            _lanPinVisible = !_lanPinVisible;
            RefreshServices();
        });
        lanBtns.Children.Add(_lanPinBtn);
        lanBtns.Children.Add(GlyphBtnAsync("debug.lan_copy", AppIcons.Copy, async () =>
        {
            var url = LanNotificationService.Urls.FirstOrDefault() ?? "";
            if (url.Length > 0)
            {
                await CopyTextAsync(url);
                SetToolStatus(Tr("debug.lan_copy"), true);
            }
        }));
        lanBtns.Children.Add(GlyphBtn("debug.lan_open", AppIcons.OpenInNew, () =>
        {
            var url = LanNotificationService.Urls.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(url))
            {
                OpenUrl(url);
            }
        }));
        lanBtns.Children.Add(GlyphBtn("debug.lan_restart", AppIcons.Refresh, () =>
        {
            LanNotificationService.Restart();
            RefreshServices();
            SetToolStatus(Tr("debug.lan_restarted"), true);
        }));
        lan.Children.Add(lanBtns);
        stack.Children.Add(Card("debug.services_lan", AppIcons.Wifi, lan));
    }

    private void AddServicesPlugins(StackPanel stack)
    {
        var plugins = new StackPanel { Spacing = 10 };
        _pluginSummary = MonoText();
        _pluginSummary.FontSize = 13;
        _pluginSummary.Foreground = SecondaryBrush;
        _pluginList = new SelectableTextBlock
        {
            FontFamily = Mono,
            FontSize = 12,
            Foreground = SecondaryBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
        };
        _pluginErrors = new SelectableTextBlock
        {
            FontFamily = Mono,
            FontSize = 12,
            Foreground = SecondaryBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
        };
        plugins.Children.Add(_pluginSummary);
        plugins.Children.Add(new Border
        {
            Background = SubtleBrush,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            Child = _pluginList,
        });
        plugins.Children.Add(Hairline(2, 2));
        plugins.Children.Add(new TextBlock { Text = Tr("debug.plugins_errors"), FontSize = 12, Foreground = SecondaryBrush });
        plugins.Children.Add(_pluginErrors);
        var openPlugins = GlyphBtn("debug.plugins_open", AppIcons.Settings, () =>
        {
            _main?.OpenSettingsWindow().ShowPage("plugins");
        }, compact: true);
        stack.Children.Add(Card("debug.services_plugins", AppIcons.Devices, plugins, openPlugins));
    }

    private void AddServicesAutomation(StackPanel stack)
    {
        var automation = new StackPanel { Spacing = 8 };
        _automationSummary = MonoText();
        _automationSummary.FontSize = 13;
        _automationSummary.Foreground = SecondaryBrush;
        _automationLogs = new SelectableTextBlock
        {
            FontFamily = Mono,
            FontSize = 12,
            Foreground = SecondaryBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
        };
        automation.Children.Add(_automationSummary);
        automation.Children.Add(new TextBlock { Text = Tr("debug.automation_logs"), FontSize = 12, Foreground = SecondaryBrush });
        automation.Children.Add(new Border
        {
            Background = SubtleBrush,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            Child = _automationLogs,
        });
        stack.Children.Add(Card("debug.services_automation", AppIcons.Robot, automation));
    }

    private void RefreshServices()
    {
        if (!_servicesReady || _themeSource is null)
        {
            return;
        }
        var sw = Stopwatch.StartNew();
        var wallpaper = WallpaperService.GetActivePath();
        _themeSource.Text = ThemeColorService.IsWallpaperSource
            ? Tr("debug.theme_source_wallpaper")
            : Tr("debug.theme_source_custom");
        _themeWallpaper.Text = wallpaper ?? "-";
        ToolTip.SetTip(_themeWallpaper, wallpaper ?? "-");

        var palette = ThemeColorService.GetPalette();
        var index = Config.ThemeColorPaletteIndex.Value;
        var sig = $"{ThemeColorService.IsWallpaperSource}|{string.Join(",", palette.Select(ToHex))}|{index}";
        if (sig != _themeSig)
        {
            _themeSig = sig;
            RebuildSwatches(palette, index);
        }
        _themeIndex!.Text = palette.Count == 0
            ? "-"
            : $"{Math.Clamp(index, 0, palette.Count - 1) + 1}/{palette.Count} · {ToHex(palette[Math.Clamp(index, 0, palette.Count - 1)])}";

        var last = ThemeColorService.LastExtraction;
        _themeLast!.Text = last is null
            ? Tr(palette.Count > 0 ? "debug.theme_cached" : "debug.theme_none")
            : $"{last.At:MM-dd HH:mm:ss} · {last.DurationMs}ms · {Tr("debug.theme_colors", ("count", last.ColorCount))}" +
              (string.IsNullOrWhiteSpace(last.Error) ? "" : $" · {last.Error}");
        if (_themeReextract is not null)
        {
            _themeReextract.IsEnabled = ThemeColorService.IsWallpaperSource;
            ToolTip.SetTip(_themeReextract, ThemeColorService.IsWallpaperSource ? null : Tr("debug.theme_need_wallpaper"));
        }

        var snapshot = NotificationCenter.Instance.SnapshotAll(8);
        _notifCounts!.Text = Tr("debug.notify_counts",
            ("active", snapshot.Active.Count),
            ("pending", snapshot.Pending.Count),
            ("recent", snapshot.Recent.Count));
        var records = snapshot.Active.Concat(snapshot.Pending).Concat(snapshot.Recent).Take(8).ToArray();
        _notifRecent!.Text = records.Length == 0
            ? Tr("debug.notify_empty")
            : string.Join("\n", records.Select(r =>
                $"{r.CreatedAt:HH:mm:ss}  {r.Type,-10}  {r.State,-8}  {r.Title}"));

        var pin = LanNotificationService.Pin;
        _lanStatus!.Text = LanNotificationService.IsRunning ? Tr("debug.lan_running") : Tr("debug.lan_stopped");
        _lanStatus.Foreground = LanNotificationService.IsRunning ? OkBrush : ErrBrush;
        _lanPort!.Text = LanNotificationService.IsRunning ? LanNotificationService.Port.ToString() : "-";
        _lanPin!.Text = pin.Length == 0
            ? "-"
            : _lanPinVisible ? pin : new string('•', Math.Min(pin.Length, 12));
        var urls = LanNotificationService.Urls;
        var shown = _lanPinVisible
            ? urls
            : urls.Select(u => pin.Length > 0 ? u.Replace(pin, "••••", StringComparison.Ordinal) : u).ToArray();
        _lanUrls!.Text = shown.Count == 0 ? "-" : string.Join("\n", shown.Take(3));
        ToolTip.SetTip(_lanUrls, shown.Count == 0 ? "-" : string.Join("\n", shown));
        _lanError!.Text = string.IsNullOrWhiteSpace(LanNotificationService.LastError) ? "-" : LanNotificationService.LastError;
        if (_lanPinBtn is not null)
        {
            _lanPinBtn.Content = _lanPinVisible ? Tr("debug.lan_hide") : Tr("debug.lan_show");
        }

        var plugins = PluginService.Plugins;
        var loaded = plugins.Count(p => p.Status == PluginLoadStatus.Loaded);
        var failed = plugins.Count(p => p.Status == PluginLoadStatus.Error);
        var disabled = plugins.Count(p => p.Status == PluginLoadStatus.Disabled);
        _pluginSummary!.Text = Tr("debug.plugins_summary",
            ("total", plugins.Count), ("loaded", loaded), ("failed", failed), ("disabled", disabled));
        _pluginList!.Text = plugins.Count == 0
            ? "-"
            : string.Join("\n", plugins.Take(12).Select(p =>
                $"{p.Manifest.Id}  {p.Manifest.Version}  ·  {PluginStatusText(p.Status)}"));
        var failures = plugins.Where(p => p.Status == PluginLoadStatus.Error).ToArray();
        _pluginErrors!.Text = failures.Length == 0
            ? Tr("debug.plugins_none")
            : string.Join("\n", failures.Select(p => $"{p.Manifest.Id} · {p.Error ?? p.Status.ToString()}"));
        _pluginErrors.Foreground = failures.Length == 0 ? SecondaryBrush : ErrBrush;

        var recipes = AutomationService.Recipes;
        _automationSummary!.Text = Tr("debug.automation_summary",
            ("total", recipes.Count), ("enabled", recipes.Count(r => r.Enabled)));
        var logs = AutomationService.Logs.OrderByDescending(l => l.Time).Take(5).ToArray();
        _automationLogs!.Text = logs.Length == 0
            ? Tr("debug.automation_empty")
            : string.Join("\n", logs.Select(l =>
                $"{l.Time:MM-dd HH:mm:ss}  {l.RecipeName}  {(l.Ok ? "OK" : "FAIL")}  {l.Ms}ms  {l.Detail}"));
        if (GlimpseonMain.JankTraceEnabled && sw.ElapsedMilliseconds >= 5)
        {
            GlimpseonMain.JankLog($"[JANK] DebugServices {sw.ElapsedMilliseconds}ms");
        }
    }

    private static string PluginStatusText(PluginLoadStatus status) => status switch
    {
        PluginLoadStatus.Loaded => Tr("debug.plugins_status_loaded"),
        PluginLoadStatus.Disabled => Tr("debug.plugins_status_disabled"),
        PluginLoadStatus.Error => Tr("debug.plugins_status_error"),
        _ => Tr("debug.plugins_status_pending"),
    };

    private void RebuildSwatches(IReadOnlyList<Color> palette, int index)
    {
        if (_themeSwatches is null)
        {
            return;
        }
        _themeSwatches.Children.Clear();
        for (var i = 0; i < palette.Count; i++)
        {
            var selected = i == index;
            var swatch = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(palette[i]),
                BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = selected ? CardAccent.Brush() : new SolidColorBrush(Colors.Gray, 0.35),
                Cursor = UiCursors.Hand,
            };
            ToolTip.SetTip(swatch, ToHex(palette[i]));
            var captured = i;
            swatch.PointerPressed += (_, _) =>
            {
                Config.ThemeColorPaletteIndex.Value = captured;
                RefreshServices();
            };
            _themeSwatches.Children.Add(swatch);
        }
    }

    private async Task ExtractThemeAsync()
    {
        if (!ThemeColorService.IsWallpaperSource)
        {
            SetToolStatus(Tr("debug.theme_need_wallpaper"), false);
            return;
        }
        try
        {
            await ThemeColorService.RefreshAsync();
            RefreshServices();
        }
        catch (Exception e)
        {
            Log.Warning($"[调试] 取色失败: {e.Message}");
            SetToolStatus(Tr("debug.tools_failed", ("error", e.Message)), false);
        }
    }

    private void SendTestNotification(string type)
    {
        var content = string.IsNullOrWhiteSpace(_notifContent?.Text) ? Tr("debug.notify_default_content") : _notifContent!.Text!;
        var title = string.IsNullOrWhiteSpace(_notifTitle?.Text) ? Tr("debug.notify_default_title") : _notifTitle!.Text!;
        var (bg, fg) = NotifPalette.FollowTheme();
        var voiceIndex = Math.Clamp(_notifVoice?.SelectedIndex ?? 0, 0, Math.Max(0, _voiceIds.Count - 1));
        var voice = _voiceIds.Count > 0 ? _voiceIds[voiceIndex] : "zh-CN-XiaoxiaoNeural";
        var rate = (int)(_notifRate?.Value ?? 100);
        var duration = (int)Math.Clamp(_notifDuration?.Value ?? 6, 1, 60);
        var speed = (int)Math.Clamp(_notifSpeed?.Value ?? 5, 1, 10);
        var speak = _notifSpeak?.IsChecked == true || type == NotifType.SpeakOnly;
        var severity = (_notifSeverity?.SelectedIndex ?? 0) switch
        {
            1 => NotificationSeverity.Success,
            2 => NotificationSeverity.Warning,
            3 => NotificationSeverity.Error,
            4 => NotificationSeverity.Critical,
            _ => NotificationSeverity.Info,
        };
        NotificationCenter.Instance.Submit(new NotificationRequest
        {
            Type = type,
            Content = content,
            Title = title,
            Source = "debug",
            Channel = "debug",
            Severity = severity,
            Priority = type == NotifType.Fullscreen ? NotificationPriority.High : NotificationPriority.Normal,
            Duration = duration,
            Speed = speed,
            BgColor = bg,
            TextColor = fg,
            TtsVoice = voice,
            TtsRate = rate,
            SpeakPolicy = speak ? NotificationSpeakPolicy.Once : NotificationSpeakPolicy.None,
            Slots = new NotificationSlots { Headline = title, Subline = content },
        });
        Log.Info($"[调试] 提交通知 {type} {severity} {title} · {content}");
        SetToolStatus(Tr("debug.notify_sent"), true);
        RefreshServices();
    }

    // 日志

    private Control BuildLogs()
    {
        _logsReady = false;
        _logBody = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        _logActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var page = new Grid
        {
            Margin = new Thickness(0, 0, 8, 24),
            Children = { FillCard("debug.logs_title", AppIcons.ListLines, _logBody, _logActions) },
        };
        _ = BuildLogsDeferredAsync();
        return page;
    }

    private async Task BuildLogsDeferredAsync()
    {
        try
        {
            await Task.Delay(32);
            var lsw = Stopwatch.StartNew();
            BuildLogsFilter();
            GlimpseonMain.JankLog($"[JANK] LogStep filter {lsw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
            await Task.Delay(32);
            lsw.Restart();
            BuildLogsConsole();
            GlimpseonMain.JankLog($"[JANK] LogStep console {lsw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
            await Task.Delay(32);
            lsw.Restart();
            BuildLogsActions();
            GlimpseonMain.JankLog($"[JANK] LogStep actions {lsw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
            await Task.Delay(32);
            lsw.Restart();
            _logsReady = true;
            if (VisualRoot is not null && _active == "logs")
            {
                UpdateLogLiveIndicator();
                UpdateLogLevelButtons();
                RefreshLogs();
            }
            GlimpseonMain.JankLog($"[JANK] LogStep refresh {lsw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
        }
        catch (Exception e)
        {
            Log.Warning($"[调试] 日志页构建失败: {e.Message}");
        }
    }

    private void BuildLogsFilter()
    {
        if (_logBody is null)
        {
            return;
        }
        // 级别筛选
        var filterRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(0, 0, 0, 10),
        };
        var levelBar = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        void AddLevelButton(string level, string key, string id)
        {
            var check = new TextBlock
            {
                Text = AppIcons.Check,
                FontFamily = AppIcons.Family,
                FontSize = 9,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsVisible = false,
            };
            var box = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = check,
            };
            var label = new TextBlock
            {
                Text = Tr(key),
                FontFamily = Ui,
                FontSize = 12.5,
                FontWeight = FontWeight.Medium,
                LineHeight = 18,
                LetterSpacing = 0.1,
                Foreground = SecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var button = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { box, label },
                },
                MinWidth = 0,
                MinHeight = 28,
                Padding = new Thickness(9, 2, 11, 2),
                CornerRadius = new CornerRadius(14),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Transparent,
                Margin = new Thickness(0, 0, 6, 6),
                VerticalAlignment = VerticalAlignment.Center,
                [AutomationProperties.NameProperty] = Tr(key),
            };
            AutomationProperties.SetAutomationId(button, $"debug-log-level-{id}");
            ToolTip.SetTip(button, $"{Tr("debug.logs_filter_label")} · {Tr(key)}");
            button.Click += (_, _) =>
            {
                if (level.Length == 0)
                {
                    if (AllLogLevelsSelected)
                    {
                        return;
                    }
                    _logLevels.Clear();
                    foreach (var item in LogLevelValues)
                    {
                        _logLevels.Add(item);
                    }
                }
                else if (!_logLevels.Remove(level))
                {
                    _logLevels.Add(level);
                }
                UpdateLogLevelButtons();
                RefreshLogs(force: true);
            };
            _logLevelButtons[level] = button;
            _logLevelToggleParts[level] = (box, check, label);
            levelBar.Children.Add(button);
        }
        AddLevelButton("", "debug.logs_all", "all");
        AddLevelButton("CRITICAL", "debug.logs_level_critical", "critical");
        AddLevelButton("ERROR", "debug.logs_level_error", "error");
        AddLevelButton("WARNING", "debug.logs_level_warning", "warning");
        AddLevelButton("INFO", "debug.logs_level_info", "info");
        AddLevelButton("DEBUG", "debug.logs_level_debug", "debug");
        filterRow.Children.Add(levelBar);

        var searchBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 0, 0, 0),
        };
        _logFilter = new TextBox
        {
            PlaceholderText = Tr("debug.logs_filter_hint"),
            Width = 230,
            MinWidth = 150,
            FontFamily = Ui,
            FontSize = 13,
            Margin = new Thickness(0, 0, 4, 0),
        };
        AutomationProperties.SetAutomationId(_logFilter, "debug-log-filter");
        _logFilter.TextChanged += (_, _) =>
        {
            if (_logClear is not null)
            {
                _logClear.IsVisible = !string.IsNullOrEmpty(_logFilter.Text);
            }
            RefreshLogs(force: true);
        };
        searchBar.Children.Add(_logFilter);
        _logClear = IconButton("debug.logs_filter", AppIcons.Close, () =>
        {
            if (_logFilter is not null)
            {
                _logFilter.Text = "";
            }
        });
        _logClear.IsVisible = false;
        searchBar.Children.Add(_logClear);
        Grid.SetColumn(searchBar, 1);
        filterRow.Children.Add(searchBar);
        _logBody.Children.Add(filterRow);
    }

    private void BuildLogsConsole()
    {
        if (_logBody is null)
        {
            return;
        }
        _logPath = MonoText();
        _logPath.FontSize = 12;
        _logPath.LineHeight = 18;
        _logPath.LetterSpacing = 0.1;
        _logPath.Foreground = SecondaryBrush;
        _logPath.TextWrapping = TextWrapping.NoWrap;
        _logPath.TextTrimming = TextTrimming.CharacterEllipsis;
        _logPath.VerticalAlignment = VerticalAlignment.Center;
        _logPath.HorizontalAlignment = HorizontalAlignment.Stretch;
        _logPath.MinWidth = 0;
        _logMeta = MonoText();
        _logMeta.FontSize = 12;
        _logMeta.LineHeight = 18;
        _logMeta.Foreground = SecondaryBrush;
        _logMeta.TextWrapping = TextWrapping.NoWrap;
        _logMeta.TextTrimming = TextTrimming.CharacterEllipsis;
        _logMeta.VerticalAlignment = VerticalAlignment.Center;
        _logMeta.Margin = new Thickness(0, 0, 12, 0);

        _logDot = new TextBlock
        {
            Text = "●",
            FontFamily = Ui,
            FontSize = 8,
            Foreground = OkBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _logLive = new TextBlock
        {
            Text = Tr("debug.logs_live"),
            FontFamily = Ui,
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            LineHeight = 18,
            LetterSpacing = 0.1,
            Foreground = SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };
        var livePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _logDot, _logLive },
        };
        _logCount = new TextBlock
        {
            FontFamily = Ui,
            FontSize = 12,
            LineHeight = 18,
            LetterSpacing = 0.1,
            Foreground = SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Text = "-",
        };
        var statusBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            Margin = new Thickness(12, 8, 12, 6),
        };
        statusBar.Children.Add(livePanel);
        _logPath.Margin = new Thickness(12, 0, 10, 0);
        Grid.SetColumn(_logPath, 1);
        statusBar.Children.Add(_logPath);
        Grid.SetColumn(_logMeta, 2);
        statusBar.Children.Add(_logMeta);
        Grid.SetColumn(_logCount, 3);
        statusBar.Children.Add(_logCount);

        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions(LogColumns) };
        void AddHeader(string key, int column)
        {
            var text = new TextBlock
            {
                Text = Tr(key),
                FontFamily = Ui,
                FontSize = 12,
                FontWeight = FontWeight.Medium,
                LineHeight = 18,
                LetterSpacing = 0.1,
                Foreground = SecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(text, column);
            headerGrid.Children.Add(text);
        }
        AddHeader("debug.logs_col_time", 0);
        AddHeader("debug.logs_col_level", 1);
        AddHeader("debug.logs_col_area", 2);
        AddHeader("debug.logs_col_content", 3);
        var header = new Border
        {
            Background = SubtleBrush,
            BorderBrush = DividerBrush,
            BorderThickness = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(10, 6, 10, 6),
            Child = headerGrid,
        };
        Grid.SetRow(header, 1);

        _logList = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Focusable = false,
            MinHeight = 120,
            ItemTemplate = new FuncDataTemplate<LogEntry>((entry, _) => BuildLogRow(entry)),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_logList, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_logList, ScrollBarVisibility.Disabled);
        _logEmpty = new TextBlock
        {
            Text = Tr("debug.logs_empty"),
            FontFamily = Ui,
            FontSize = 13,
            LineHeight = 20,
            LetterSpacing = 0.1,
            Foreground = SecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        var table = new Grid();
        table.Children.Add(_logList);
        table.Children.Add(_logEmpty);
        Grid.SetRow(table, 2);

        var consoleGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        consoleGrid.Children.Add(statusBar);
        consoleGrid.Children.Add(header);
        consoleGrid.Children.Add(table);
        var console = new Border
        {
            Background = SubtleBrush,
            BorderBrush = StrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Child = consoleGrid,
        };
        Grid.SetRow(console, 1);
        _logBody.Children.Add(console);
    }

    private void BuildLogsActions()
    {
        if (_logActions is null)
        {
            return;
        }
        _logPauseBtn = Btn("debug.logs_pause", () =>
        {
            _logPaused = !_logPaused;
            if (_logPauseBtn is not null)
            {
                _logPauseBtn.Content = _logPaused ? Tr("debug.logs_resume") : Tr("debug.logs_pause");
            }
            UpdateLogLiveIndicator();
            RefreshLogs();
        });
        AutomationProperties.SetAutomationId(_logPauseBtn, "debug-log-pause");
        var copyBtn = IconButtonAsync("debug.logs_copy", AppIcons.Copy, async () =>
        {
            await CopyTextAsync(_logCopyText);
            SetToolStatus(Tr("debug.logs_copied"), true);
        });
        AutomationProperties.SetAutomationId(copyBtn, "debug-log-copy");
        var openBtn = IconButton("debug.logs_open", AppIcons.Folder, () => OpenPath(Paths.DataLog));
        AutomationProperties.SetAutomationId(openBtn, "debug-log-open");
        _logActions.Children.Add(_logPauseBtn);
        _logActions.Children.Add(copyBtn);
        _logActions.Children.Add(openBtn);
        UpdateLogLiveIndicator();
        UpdateLogLevelButtons();
    }

    private void RefreshLogs(bool force = false)
    {
        if (!_logsReady || _logPath is null || _logList is null)
        {
            return;
        }
        UpdateLogLiveIndicator();
        var path = Log.CurrentLogFilePath;
        _logPath.Text = path ?? Tr("debug.logs_disabled");
        ToolTip.SetTip(_logPath, string.IsNullOrWhiteSpace(path) ? Tr("debug.logs_disabled") : path);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _logMeta!.Text = "-";
            ClearLogRows(Tr("debug.logs_disabled"));
            if (_logCount is not null)
            {
                _logCount.Text = "-";
            }
            _logFileSig = "";
            _logViewSig = "";
            _logVersion++;
            _logPending = null;
            return;
        }
        var length = 0L;
        var writeTicks = 0L;
        try
        {
            var info = new FileInfo(path);
            length = info.Length;
            writeTicks = info.LastWriteTimeUtc.Ticks;
            _logMeta!.Text = $"{info.LastWriteTime:HH:mm:ss} · {info.Length / 1024.0:F1} KB";
        }
        catch
        {
            _logMeta!.Text = "-";
        }
        if (_logPaused && !force)
        {
            return;
        }
        var keyword = _logFilter?.Text?.Trim() ?? "";
        var levelSig = string.Join(",", _logLevels.OrderBy(v => v, StringComparer.Ordinal));
        var viewSig = $"{levelSig}\u0001{keyword}";
        var fileSig = $"{path}|{length}|{writeTicks}";
        if (!force && fileSig == _logFileSig && viewSig == _logViewSig)
        {
            return;
        }
        _logFileSig = fileSig;
        var viewChanged = viewSig != _logViewSig;
        _logViewSig = viewSig;
        // 日志后台解析
        _logPending = new LogRequest(++_logVersion, path, fileSig, viewChanged, keyword,
            _logLevels.ToArray(), AllLogLevelsSelected);
        if (_logPumpRunning)
        {
            return;
        }
        _logPumpRunning = true;
        _ = PumpLogRefreshAsync();
    }

    private async Task PumpLogRefreshAsync()
    {
        try
        {
            while (_logPending is { } req)
            {
                _logPending = null;
                var result = await Task.Run(() => BuildLogView(req));
                if (req.Version != _logVersion || VisualRoot is null)
                {
                    continue;
                }
                ApplyLogView(req, result);
            }
        }
        finally
        {
            _logPumpRunning = false;
            if (_logPending is not null)
            {
                _logPumpRunning = true;
                _ = PumpLogRefreshAsync();
            }
        }
    }

    private (List<LogEntry> Shown, string Copy, bool ViewChanged) BuildLogView(LogRequest req)
    {
        if (!string.Equals(_logCacheSig, req.FileSig, StringComparison.Ordinal))
        {
            _logCacheEntries.Clear();
            try
            {
                var text = Log.ReadTail(req.Path, 800, 200_000);
                foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    _logCacheEntries.Add(ParseLogEntry(line));
                }
            }
            catch (Exception e)
            {
                Log.Debug($"[调试] 日志读取失败: {e.Message}");
            }
            _logCacheSig = req.FileSig;
        }
        var filtered = new List<LogEntry>(_logCacheEntries.Count);
        var levels = new HashSet<string>(req.Levels, StringComparer.Ordinal);
        foreach (var entry in _logCacheEntries)
        {
            if (!req.AllLevels)
            {
                var level = NormalizeLogLevel(entry.Level);
                if (level.Length == 0 || !levels.Contains(level))
                {
                    continue;
                }
            }
            if (req.Keyword.Length > 0 && !entry.Raw.Contains(req.Keyword, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            filtered.Add(entry);
        }
        var total = filtered.Count;
        var shown = total > 400 ? filtered.GetRange(total - 400, 400) : filtered;
        var copy = string.Join("\n", shown.Select(e => e.Raw));
        return (shown, copy, req.ViewChanged);
    }

    private void ApplyLogView(LogRequest req, (List<LogEntry> Shown, string Copy, bool ViewChanged) result)
    {
        if (_logCount is null || _logList is null)
        {
            return;
        }
        var shown = result.Shown;
        _logCount.Text = Tr("debug.logs_count", ("count", shown.Count));
        if (!result.ViewChanged && string.Equals(result.Copy, _logCopyText, StringComparison.Ordinal))
        {
            if (_logEmpty is not null)
            {
                _logEmpty.IsVisible = shown.Count == 0;
            }
            return;
        }
        var scroll = _logScroll;
        if (scroll is null)
        {
            scroll = _logList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            _logScroll = scroll;
        }
        var lastOffset = scroll?.Offset ?? default;
        var atBottom = result.ViewChanged || !_logScrolled || scroll is null
            || scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 24;
        if (shown.Count == 0)
        {
            ClearLogRows(Tr("debug.logs_empty"));
            _logScrolled = true;
            return;
        }
        if (_logEmpty is not null)
        {
            _logEmpty.IsVisible = false;
        }
        _logShown.Clear();
        _logShown.AddRange(shown);
        _logCopyText = result.Copy;
        _logList.ItemsSource = shown;
        Dispatcher.UIThread.Post(() => RestoreLogScroll(atBottom, lastOffset), DispatcherPriority.Loaded);
    }

    private void RestoreLogScroll(bool atBottom, Vector lastOffset)
    {
        if (_logList is null)
        {
            return;
        }
        var scroll = _logScroll;
        if (scroll is null)
        {
            scroll = _logList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            _logScroll = scroll;
        }
        if (atBottom)
        {
            if (scroll is not null)
            {
                scroll.ScrollToEnd();
            }
            else if (_logShown.Count > 0)
            {
                _logList.ScrollIntoView(_logShown[^1]);
            }
            _logScrolled = true;
            return;
        }
        if (scroll is null)
        {
            return;
        }
        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        scroll.Offset = new Vector(lastOffset.X, Math.Min(lastOffset.Y, max));
    }

    private void ClearLogRows(string emptyText)
    {
        if (_logList is not null)
        {
            _logList.ItemsSource = null;
        }
        _logShown.Clear();
        _logCopyText = "";
        if (_logEmpty is not null)
        {
            _logEmpty.Text = emptyText;
            _logEmpty.IsVisible = true;
        }
    }

    private bool AllLogLevelsSelected => _logLevels.Count == LogLevelValues.Length;

    private void UpdateLogLevelButtons()
    {
        foreach (var (level, button) in _logLevelButtons)
        {
            var active = level.Length == 0 ? AllLogLevelsSelected : _logLevels.Contains(level);
            var color = level.Length == 0 ? CardAccent.Value : LogLevelColor(level);
            button.Background = new SolidColorBrush(
                color,
                active ? (Dark ? 0.22 : 0.16) : (Dark ? 0.07 : 0.05));
            button.BorderBrush = new SolidColorBrush(
                color,
                active ? (Dark ? 0.50 : 0.40) : (Dark ? 0.20 : 0.16));
            if (_logLevelToggleParts.TryGetValue(level, out var parts))
            {
                parts.Box.Background = active ? new SolidColorBrush(color, Dark ? 0.24 : 0.18) : Brushes.Transparent;
                parts.Box.BorderBrush = new SolidColorBrush(color, active ? 1.0 : 0.55);
                parts.Check.IsVisible = active;
                parts.Check.Foreground = new SolidColorBrush(color);
                parts.Label.Foreground = active ? PrimaryBrush : SecondaryBrush;
                parts.Label.FontWeight = active ? FontWeight.SemiBold : FontWeight.Medium;
            }
        }
    }

    private Control BuildLogRow(LogEntry entry)
    {
        var level = NormalizeLogLevel(entry.Level);
        var hasLevel = level.Length > 0;
        IBrush badgeBg = Brushes.Transparent;
        IBrush badgeBorder = Brushes.Transparent;
        IBrush labelBrush = Brushes.Transparent;
        if (hasLevel)
        {
            var key = (level, Dark);
            if (!_logBadgeBrushes.TryGetValue(key, out var brushes))
            {
                var color = LogLevelColor(level);
                brushes = (
                    new SolidColorBrush(color, Dark ? 0.16 : 0.12),
                    new SolidColorBrush(color, Dark ? 0.38 : 0.30),
                    new SolidColorBrush(color));
                _logBadgeBrushes[key] = brushes;
            }
            badgeBg = brushes.Bg;
            badgeBorder = brushes.Border;
            labelBrush = brushes.Label;
        }
        return new LogRowView(
            entry.Time,
            hasLevel ? LogLevelLabel(level) : "",
            entry.Area,
            entry.Content,
            entry.Raw,
            badgeBg,
            badgeBorder,
            labelBrush,
            PrimaryBrush,
            SecondaryBrush,
            DividerBrush);
    }

    private sealed class LogRowView : Control
    {
        private static readonly Typeface RegularTypeface = new(Ui, FontStyle.Normal, FontWeight.Normal);
        private static readonly Typeface MediumTypeface = new(Ui, FontStyle.Normal, FontWeight.Medium);
        private static readonly Dictionary<(string Text, IBrush Brush, double MaxWidth, bool Medium), FormattedText> SingleLineCache = new();
        private static readonly Dictionary<(string Text, IBrush Brush, double MaxWidth), FormattedText> ContentCache = new();
        private static readonly Dictionary<IBrush, Pen> DividerPens = new();

        private readonly string _timeText;
        private readonly string _levelText;
        private readonly string _areaText;
        private readonly string _contentText;
        private readonly IBrush _badgeBg;
        private readonly IBrush _badgeBorder;
        private readonly IBrush _labelBrush;
        private readonly IBrush _primary;
        private readonly IBrush _secondary;
        private readonly IBrush _divider;
        private FormattedText? _timeLayout;
        private FormattedText? _levelLayout;
        private FormattedText? _areaLayout;
        private FormattedText? _contentLayout;
        private double _layoutWidth = -1;
        private double _badgeWidth;
        private double _rowHeight = 35;
        private Pen? _badgePen;
        private Pen? _dividerPen;

        public LogRowView(
            string timeText, string levelText, string areaText, string contentText, string raw,
            IBrush badgeBg, IBrush badgeBorder, IBrush labelBrush,
            IBrush primary, IBrush secondary, IBrush divider)
        {
            _timeText = timeText;
            _levelText = levelText;
            _areaText = areaText;
            _contentText = contentText;
            _badgeBg = badgeBg;
            _badgeBorder = badgeBorder;
            _labelBrush = labelBrush;
            _primary = primary;
            _secondary = secondary;
            _divider = divider;
            if (raw.Length > 0)
            {
                ToolTip.SetTip(this, raw);
            }
        }

        private void BuildLayouts(double width)
        {
            _layoutWidth = width;
            var inner = Math.Max(1, width - 20);
            var contentWidth = Math.Max(20, inner - 156 - 88 - 136);
            _timeLayout = GetSingleLine(_timeText, RegularTypeface, 12, _secondary, 146, false);
            _areaLayout = GetSingleLine(_areaText, RegularTypeface, 12, _secondary, 126, false);
            if (_levelText.Length > 0)
            {
                _levelLayout = GetSingleLine(_levelText, MediumTypeface, 12, _labelBrush, 60, true);
                _badgeWidth = Math.Min(78, _levelLayout.Width + 16);
                _badgePen ??= new Pen(_badgeBorder, 1);
            }
            else
            {
                _levelLayout = null;
                _badgeWidth = 0;
            }
            _contentLayout = GetContent(_contentText, contentWidth);
            var contentHeight = Math.Max(_timeLayout.Height, _levelText.Length > 0 ? 20 : 0);
            contentHeight = Math.Max(contentHeight, _areaLayout.Height);
            contentHeight = Math.Max(contentHeight, _contentLayout.Height);
            _rowHeight = Math.Ceiling(contentHeight) + 15;
        }

        private static FormattedText GetSingleLine(
            string text, Typeface typeface, double size, IBrush brush, double maxWidth, bool medium)
        {
            var key = (text, brush, maxWidth, medium);
            if (SingleLineCache.TryGetValue(key, out var layout))
            {
                return layout;
            }
            if (SingleLineCache.Count > 1024)
            {
                SingleLineCache.Clear();
            }
            layout = new FormattedText(
                text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush)
            {
                LineHeight = 18,
                MaxTextWidth = maxWidth,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            SingleLineCache[key] = layout;
            return layout;
        }

        private FormattedText GetContent(string text, double maxWidth)
        {
            var key = (text, _primary, maxWidth);
            if (ContentCache.TryGetValue(key, out var layout))
            {
                return layout;
            }
            if (ContentCache.Count > 1024)
            {
                ContentCache.Clear();
            }
            layout = new FormattedText(
                text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                RegularTypeface, 12.5, _primary)
            {
                LineHeight = 19,
                MaxTextWidth = maxWidth,
            };
            ContentCache[key] = layout;
            return layout;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsFinite(availableSize.Width) && availableSize.Width > 0
                ? availableSize.Width
                : 640;
            if (Math.Abs(width - _layoutWidth) > 0.5)
            {
                BuildLayouts(width);
            }
            return new Size(width, _rowHeight);
        }

        public override void Render(DrawingContext context) => RenderCore(context);

        private void RenderCore(DrawingContext context)
        {
            var width = Bounds.Width;
            var height = Bounds.Height;
            if (width <= 1 || height <= 1)
            {
                return;
            }
            if (Math.Abs(width - _layoutWidth) > 0.5)
            {
                BuildLayouts(width);
            }
            if (_dividerPen is null)
            {
                if (!DividerPens.TryGetValue(_divider, out _dividerPen))
                {
                    _dividerPen = new Pen(_divider, 1);
                    DividerPens[_divider] = _dividerPen;
                }
            }
            context.DrawLine(_dividerPen, new Point(0, height - 0.5), new Point(width, height - 0.5));
            if (_timeLayout is not null)
            {
                context.DrawText(_timeLayout, new Point(10, 7));
            }
            if (_levelLayout is not null)
            {
                const double badgeX = 166;
                const double badgeY = 7;
                const double badgeHeight = 20;
                context.DrawRectangle(_badgeBg, _badgePen, new Rect(badgeX, badgeY, _badgeWidth, badgeHeight), 10, 10);
                context.DrawText(_levelLayout, new Point(
                    badgeX + (_badgeWidth - _levelLayout.Width) / 2,
                    badgeY + (badgeHeight - _levelLayout.Height) / 2));
            }
            if (_areaLayout is not null)
            {
                context.DrawText(_areaLayout, new Point(254, 7));
            }
            if (_contentLayout is not null)
            {
                context.DrawText(_contentLayout, new Point(390, 7));
            }
        }
    }

    private static LogEntry ParseLogEntry(string raw)
    {
        var line = raw.TrimEnd('\r');
        var parts = line.Split('|', 5);
        if (parts.Length < 5)
        {
            return new LogEntry(line, "", "", "", line);
        }
        var source = parts[3].Trim();
        var colon = source.LastIndexOf(':');
        var area = colon > 0 ? source[..colon] : source;
        if (area.StartsWith("Glimpseon.", StringComparison.Ordinal))
        {
            area = area["Glimpseon.".Length..];
        }
        if (area.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
        {
            area = area[..^".axaml".Length];
        }
        return new LogEntry(line, parts[0].Trim(), parts[1].Trim(), area, parts[4]);
    }

    private static string NormalizeLogLevel(string level) => level.Trim().ToUpperInvariant() switch
    {
        "CRITICAL" => "CRITICAL",
        "ERROR" => "ERROR",
        "WARNING" => "WARNING",
        "INFO" => "INFO",
        "DEBUG" => "DEBUG",
        _ => "",
    };

    private static string LogLevelLabel(string level) => level switch
    {
        "CRITICAL" => Tr("debug.logs_level_critical"),
        "ERROR" => Tr("debug.logs_level_error"),
        "WARNING" => Tr("debug.logs_level_warning"),
        "INFO" => Tr("debug.logs_level_info"),
        "DEBUG" => Tr("debug.logs_level_debug"),
        _ => level,
    };

    private Color LogLevelColor(string level) => Color.Parse(level switch
    {
        "CRITICAL" => Dark ? "#FF7B72" : "#A4262C",
        "ERROR" => Dark ? "#F85149" : "#C42B1C",
        "WARNING" => Dark ? "#E3B341" : "#9A6700",
        "INFO" => Dark ? "#58A6FF" : "#0F6CBD",
        "DEBUG" => Dark ? "#A371F7" : "#6E40C9",
        _ => Dark ? "#8B949E" : "#6E7781",
    });

    private static int FindLogOverlap(List<LogEntry> old, List<LogEntry> next)
    {
        var max = Math.Min(old.Count, next.Count);
        if (max == 0)
        {
            return 0;
        }
        var last = old[old.Count - 1].Raw;
        for (var k = max; k >= 1; k--)
        {
            if (!string.Equals(last, next[k - 1].Raw, StringComparison.Ordinal))
            {
                continue;
            }
            var match = true;
            for (var i = 0; i < k; i++)
            {
                if (!string.Equals(old[old.Count - k + i].Raw, next[i].Raw, StringComparison.Ordinal))
                {
                    match = false;
                    break;
                }
            }
            if (match)
            {
                return k;
            }
        }
        return 0;
    }

    private void UpdateLogLiveIndicator()
    {
        if (_logDot is null || _logLive is null)
        {
            return;
        }
        var disabled = string.IsNullOrWhiteSpace(Log.CurrentLogFilePath);
        _logDot.Foreground = disabled ? TertiaryBrush : _logPaused ? WarnBrush : OkBrush;
        _logLive.Text = _logPaused ? Tr("debug.logs_paused") : Tr("debug.logs_live");
    }

    // 网络

    private Control BuildNetwork()
    {
        var stack = new StackPanel { Spacing = 0 };
        _ntpOffset = MonoText();
        _ntpLast = MonoText();
        var ntp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 36,
            Children =
            {
                StatBlock("debug.network_offset", _ntpOffset),
                StatBlock("debug.network_last", _ntpLast),
            },
        };
        var ntpBody = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                ntp,
                new TextBlock
                {
                    Text = Tr("debug.network_ntp_desc"),
                    FontSize = 12,
                    Foreground = SecondaryBrush,
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 18,
                },
            },
        };
        var sync = GlyphBtnAsync("debug.network_sync", AppIcons.Sync, SyncNtpAsync, compact: true);
        stack.Children.Add(Card("debug.network_ntp", AppIcons.Clock, ntpBody, sync));

        var targets = new StackPanel { Spacing = 0 };
        _netAllBtn = BtnAsync("debug.network_all", RunAllNetworkAsync, "debug.network_testing", accent: true);
        _netSummary = new TextBlock
        {
            FontSize = 11.5,
            Foreground = SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var netActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _netSummary, _netAllBtn },
        };
        var defs = new (string Label, Func<string> Url)[]
        {
            ("debug.net_poetry", () => Config.PoetryApiUrl.Value),
            ("debug.net_weather", () =>
                $"{WeatherApi.Url}?appKey={WeatherApi.AppKey}&sign={WeatherApi.Sign}&isGlobal=False&locale=zh_cn" +
                $"&latitude={Config.Latitude.Value}&longitude={Config.Longitude.Value}"),
            ("debug.net_market", () => Config.MarketSource.Value),
            ("debug.net_update", () => Updater.ReleaseApi),
        };
        for (var i = 0; i < defs.Length; i++)
        {
            AddNetTarget(targets, defs[i].Label, defs[i].Url);
            if (i < defs.Length - 1)
            {
                targets.Children.Add(Hairline(10, 10));
            }
        }
        stack.Children.Add(Card("debug.network_targets", AppIcons.Globe, targets, netActions));

        return Page(stack);
    }

    private StackPanel StatBlock(string labelKey, TextBlock value)
    {
        value.FontSize = 13.5;
        value.Foreground = PrimaryBrush;
        value.Margin = new Thickness(0, 2, 0, 0);
        return new StackPanel
        {
            Spacing = 0,
            Children =
            {
                new TextBlock { Text = Tr(labelKey), FontSize = 11, Foreground = SecondaryBrush },
                value,
            },
        };
    }

    private void AddNetTarget(Panel panel, string labelKey, Func<string> url)
    {
        var status = new TextBlock
        {
            FontSize = 11.5,
            Foreground = SecondaryBrush,
            Text = Tr("debug.network_untested"),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        var urlText = new SelectableTextBlock
        {
            FontFamily = Mono,
            FontSize = 11,
            Foreground = TertiaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var test = new Button { Content = Tr("debug.network_test"), MinWidth = 72, MinHeight = 30 };
        var target = new NetTarget
        {
            NameKey = labelKey,
            Url = url,
            Status = status,
            UrlText = urlText,
            Button = test,
        };
        test.Click += async (_, _) => await TestNetworkAsync(target);
        var copy = IconButtonAsync("debug.network_copy_url", AppIcons.Copy, async () =>
        {
            var text = url();
            if (!string.IsNullOrWhiteSpace(text))
            {
                await CopyTextAsync(text);
                SetToolStatus(Tr("debug.network_copy_url"), true);
            }
        });
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        head.Children.Add(new TextBlock
        {
            Text = Tr(labelKey),
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = PrimaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(status, 1);
        head.Children.Add(status);
        var info = new StackPanel
        {
            Spacing = 2,
            Children = { head, urlText },
        };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { copy, test },
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        row.Children.Add(info);
        Grid.SetColumn(actions, 1);
        row.Children.Add(actions);
        panel.Children.Add(row);
        _netTargets.Add(target);
    }

    private void RefreshNetwork()
    {
        if (_ntpOffset is null)
        {
            return;
        }
        _ntpOffset.Text = $"{AppUtils.NtpOffset.TotalSeconds:+0.000;-0.000} s";
        _ntpLast!.Text = AppUtils.LastSyncTime?.ToString("MM-dd HH:mm:ss") ?? "-";
        foreach (var target in _netTargets)
        {
            var url = MaskUrlSecrets(target.Url());
            target.UrlText.Text = url;
            ToolTip.SetTip(target.UrlText, url);
        }
    }

    private void UpdateNetSummary()
    {
        if (_netSummary is null)
        {
            return;
        }
        var total = _netTargets.Count;
        var done = _netTargets.Count(t => t.Ok is not null);
        var ok = _netTargets.Count(t => t.Ok == true);
        _netSummary.Text = done == 0
            ? ""
            : Tr("debug.network_summary", ("ok", ok), ("total", total));
        _netSummary.Foreground = done == total
            ? (ok == total ? OkBrush : ErrBrush)
            : MutedBrush;
    }

    private async Task TestNetworkAsync(NetTarget target)
    {
        var url = target.Url();
        if (string.IsNullOrWhiteSpace(url))
        {
            target.Ok = null;
            SetStatus(target.Status, Tr("debug.network_no_url"), null);
            UpdateNetSummary();
            return;
        }
        target.Ok = null;
        target.Button.IsEnabled = false;
        SetStatus(target.Status, Tr("debug.network_testing"), null);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_pageCts.Token);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            var result = await GitHubFetch.SendAsync(url, true, cts.Token);
            if (VisualRoot is null)
            {
                return;
            }
            var ok = result.Status is >= 200 and < 400;
            var text = $"{result.Status} · {result.Ms:F0}ms · {SizeText(result.Length)}";
            if (!string.IsNullOrWhiteSpace(result.Error))
            {
                text += $" · {result.Error}";
            }
            var dns = await ResolveAsync(url, cts.Token);
            if (!string.IsNullOrWhiteSpace(dns))
            {
                text += $" · {dns}";
            }
            target.Ok = ok;
            SetStatus(target.Status, text, ok);
        }
        catch (OperationCanceledException)
        {
            target.Ok = false;
            SetStatus(target.Status, Tr("debug.network_canceled"), false);
        }
        catch (Exception e)
        {
            target.Ok = false;
            SetStatus(target.Status, e.Message, false);
        }
        finally
        {
            target.Button.IsEnabled = true;
            UpdateNetSummary();
        }
    }

    private async Task RunAllNetworkAsync()
    {
        if (_netAllBtn is null)
        {
            return;
        }
        _netAllBtn.IsEnabled = false;
        try
        {
            await Task.WhenAll(_netTargets.Select(TestNetworkAsync));
        }
        finally
        {
            _netAllBtn.IsEnabled = true;
        }
    }

    private async Task SyncNtpAsync()
    {
        try
        {
            await Task.Run(() => AppUtils.SyncNtp());
            RefreshNetwork();
            SetToolStatus(Tr("debug.network_synced"), true);
        }
        catch (Exception e)
        {
            SetToolStatus(Tr("debug.tools_failed", ("error", e.Message)), false);
        }
    }

    private static async Task<string> ResolveAsync(string url, CancellationToken ct)
    {
        try
        {
            var host = new Uri(url).Host;
            var addresses = await Dns.GetHostAddressesAsync(host, ct);
            return addresses.Length > 0 ? $"DNS {addresses[0]}" : Tr("debug.network_dns_fail");
        }
        catch (OperationCanceledException)
        {
            return Tr("debug.network_canceled");
        }
        catch
        {
            return Tr("debug.network_dns_fail");
        }
    }

    // 工具

    private Control BuildTools()
    {
        var stack = new StackPanel { Spacing = 0 };
        var actions = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
        };
        AddToolAction(actions, 0, 0, "debug.tools_gc", AppIcons.Refresh, () =>
        {
            ForceGc();
            return Task.CompletedTask;
        });
        AddToolAction(actions, 0, 1, "debug.tools_preview", AppIcons.Image, RebuildPreviewsAsync);
        AddToolAction(actions, 0, 2, "debug.tools_screenshot", AppIcons.Camera, () => CaptureScreenshotAsync());
        AddToolAction(actions, 1, 0, "debug.tools_bundle", AppIcons.Download, ExportBundleAsync, true);
        AddToolAction(actions, 1, 1, "debug.tools_copy", AppIcons.Copy, async () =>
        {
            await CopyTextAsync(BuildSummary());
            SetToolStatus(Tr("debug.tools_copied"), true);
        });
        AddToolAction(actions, 1, 2, "debug.tools_resource", AppIcons.Megaphone, () =>
        {
            SendResourceTest();
            return Task.CompletedTask;
        });
        stack.Children.Add(Card("debug.tools_actions", AppIcons.Wrench, actions));

        var danger = new StackPanel { Spacing = 12 };
        danger.Children.Add(new TextBlock
        {
            Text = Tr("debug.tools_danger_hint"),
            FontSize = 12,
            Foreground = SecondaryBrush,
            TextWrapping = TextWrapping.Wrap,
        });
        var dangerButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                DangerBtnAsync("debug.tools_crash", CrashAsync),
                DangerBtnAsync("debug.tools_restart", RestartAsync),
            },
        };
        danger.Children.Add(dangerButtons);
        stack.Children.Add(Card("debug.tools_danger", AppIcons.Warning, danger, danger: true));

        var paths = new StackPanel { Spacing = 0 };
        paths.Children.Add(PathRow("PACKAGE_ROOT", Paths.PackageRoot));
        paths.Children.Add(Hairline(3, 3));
        paths.Children.Add(PathRow("APP_DIR", Paths.AppDir));
        paths.Children.Add(Hairline(3, 3));
        paths.Children.Add(PathRow("DATA_ROOT", Paths.DataRoot));
        paths.Children.Add(Hairline(3, 3));
        paths.Children.Add(PathRow("DATA_LOG", Paths.DataLog));
        paths.Children.Add(Hairline(3, 3));
        paths.Children.Add(PathRow("DATA_CONFIG", Paths.DataConfig));
        paths.Children.Add(Hairline(3, 3));
        paths.Children.Add(PathRow("DATA_CACHE", Paths.DataCache));
        paths.Children.Add(Hairline(3, 3));
        paths.Children.Add(PathRow("DATA_TEMP", Paths.DataTemp));
        paths.Children.Add(Hairline(3, 3));
        paths.Children.Add(PathRow("DATA_PLUGINS", Paths.DataPlugins));
        paths.Children.Add(Hairline(3, 3));
        paths.Children.Add(PathRow("WALLPAPER", Paths.DataWallpaper));
        paths.Children.Add(Hairline(3, 3));
        paths.Children.Add(PathRow("PREVIEW", PreviewDir()));
        stack.Children.Add(Card("debug.tools_paths", AppIcons.Folder, paths));

        var env = new StackPanel { Spacing = 8 };
        var command = MonoText(Environment.CommandLine);
        command.TextWrapping = TextWrapping.NoWrap;
        command.TextTrimming = TextTrimming.CharacterEllipsis;
        command.FontSize = 11.5;
        ToolTip.SetTip(command, Environment.CommandLine);
        var commandRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        commandRow.Children.Add(command);
        var copyCommand = IconButtonAsync("debug.tools_copy", AppIcons.Copy, async () =>
        {
            await CopyTextAsync(Environment.CommandLine);
            SetToolStatus(Tr("debug.tools_copied"), true);
        });
        Grid.SetColumn(copyCommand, 1);
        commandRow.Children.Add(copyCommand);
        env.Children.Add(Row("debug.tools_cmdline", commandRow, 120));
        env.Children.Add(Row("debug.tools_culture", MonoText($"{System.Globalization.CultureInfo.CurrentUICulture.Name} · {System.Globalization.CultureInfo.CurrentCulture.Name}"), 120));
        var gpu = MonoText(Config.EnableGpuAcceleration.Value ? Tr("debug.on") : Tr("debug.off"));
        gpu.Foreground = Config.EnableGpuAcceleration.Value ? OkBrush : SecondaryBrush;
        env.Children.Add(Row("debug.tools_gpu", gpu, 120));
        var single = MonoText(Config.AllowMultipleInstances.Value ? Tr("debug.on") : Tr("debug.off"));
        single.Foreground = Config.AllowMultipleInstances.Value ? OkBrush : SecondaryBrush;
        env.Children.Add(Row("debug.tools_single", single, 120));
        stack.Children.Add(Card("debug.tools_env", AppIcons.Settings, env));

        return Page(stack);
    }

    private void AddToolAction(Grid grid, int row, int column, string key, string glyph, Func<Task> action, bool accent = false)
    {
        var button = GlyphBtnAsync(key, glyph, action, accent);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.MinHeight = 38;
        button.Margin = new Thickness(0, 0, column == 2 ? 0 : 8, 8);
        Grid.SetRow(button, row);
        Grid.SetColumn(button, column);
        grid.Children.Add(button);
    }

    private async Task CrashAsync()
    {
        var confirm = await Common.Confirm(DialogOwner, Tr("debug.tools_confirm_title"), Tr("debug.tools_confirm_crash"));
        if (!confirm)
        {
            return;
        }
        Log.Warning("[调试] 模拟崩溃");
        new Thread(() => throw new InvalidOperationException("CrashTest 模拟崩溃")).Start();
    }

    private void ForceGc()
    {
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect();
        SetToolStatus(Tr("debug.tools_gc_done"), true);
    }

    private async Task RebuildPreviewsAsync()
    {
        var confirm = await Common.Confirm(DialogOwner, Tr("debug.tools_confirm_title"), Tr("debug.tools_confirm_preview"));
        if (!confirm)
        {
            return;
        }
        var dir = PreviewDir();
        Directory.CreateDirectory(dir);
        try
        {
            var (exported, skipped) = await ComponentPreviewRenderer.DumpAllAsync(
                dir, BuiltinComponentDefinitions.All, true, null, _pageCts.Token);
            if (_pageCts.IsCancellationRequested || VisualRoot is null)
            {
                Log.Info($"[调试] 预览重建完成(已关闭) 更新 {exported} 跳过 {skipped}");
                return;
            }
            SetToolStatus(Tr("debug.tools_preview_done", ("exported", exported), ("skipped", skipped), ("path", dir)), true);
            Log.Info($"[调试] 预览重建 更新 {exported} 跳过 {skipped} {dir}");
        }
        catch (OperationCanceledException)
        {
            Log.Info("[调试] 预览重建已取消");
        }
    }

    private Task CaptureScreenshotAsync()
    {
        if (_main is null)
        {
            SetToolStatus(Tr("debug.tools_no_window"), false);
            return Task.CompletedTask;
        }
        var path = Path.Combine(Paths.DataTemp, $"debug_{DateTime.Now:yyyyMMdd_HHmmss}.png");
        if (TryCapture(_main, path))
        {
            SetToolStatus(Tr("debug.tools_screenshot_done", ("path", path)), true);
        }
        else
        {
            SetToolStatus(Tr("debug.tools_screenshot_failed"), false);
        }
        return Task.CompletedTask;
    }

    private async Task ExportBundleAsync()
    {
        if (_main is null)
        {
            SetToolStatus(Tr("debug.tools_no_window"), false);
            return;
        }
        var dir = Paths.DataTemp;
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var zipPath = Path.Combine(dir, $"diag_{stamp}.zip");
        var shotPath = Path.Combine(dir, $"diag_{stamp}.png");
        if (File.Exists(zipPath))
        {
            File.Delete(zipPath);
        }
        var hasShot = TryCapture(_main, shotPath);
        var summary = BuildSummary();
        var logTail = Log.ReadTail(Log.CurrentLogFilePath, 800, 256_000);
        var config = ReadRedactedConfig();
        var plugins = BuildPluginReport();
        var notifications = BuildNotificationReport();
        var theme = BuildThemeReport();
        var lan = BuildLanReport();

        await Task.Run(() =>
        {
            using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            AddText(zip, "summary.txt", summary);
            AddText(zip, "config.redacted.json", config);
            AddText(zip, "log-tail.txt", logTail);
            AddText(zip, "plugins.txt", plugins);
            AddText(zip, "notifications.txt", notifications);
            AddText(zip, "theme.txt", theme);
            AddText(zip, "lan.txt", lan);
            if (hasShot && File.Exists(shotPath))
            {
                zip.CreateEntryFromFile(shotPath, "screen.png", CompressionLevel.Optimal);
            }
        });
        SetToolStatus(Tr("debug.tools_bundle_done", ("path", zipPath)), true);
        Log.Info($"[调试] 诊断包 {zipPath}");
    }

    private async Task RestartAsync()
    {
        var confirm = await Common.Confirm(DialogOwner, Tr("debug.tools_confirm_title"), Tr("debug.tools_confirm_restart"));
        if (!confirm)
        {
            return;
        }
        Log.Info("[调试] 重启应用");
        AppUtils.RequestRestart();
    }

    private void SendResourceTest()
    {
        var (bg, fg) = NotifPalette.FollowTheme();
        var content = Tr("debug.tools_resource_content");
        NotificationCenter.Instance.Submit(new NotificationRequest
        {
            Type = NotifType.Corner,
            Content = content,
            Title = content,
            Source = "debug",
            Channel = "resource",
            Severity = NotificationSeverity.Warning,
            Duration = 6,
            BgColor = bg,
            TextColor = fg,
            TtsVoice = _voiceIds.FirstOrDefault() ?? "zh-CN-XiaoxiaoNeural",
            Slots = new NotificationSlots { Headline = content },
        });
        SetToolStatus(Tr("debug.tools_resource_sent"), true);
        RefreshServices();
    }

    private Control PathRow(string label, string path)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("112,*,Auto,Auto"), MinHeight = 30 };
        grid.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = Mono,
            FontSize = 10.5,
            Foreground = TertiaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var value = new SelectableTextBlock
        {
            Text = path,
            FontFamily = Mono,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        };
        ToolTip.SetTip(value, path);
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        var copy = IconButtonAsync("debug.tools_copy_path", AppIcons.Copy, async () =>
        {
            await CopyTextAsync(path);
            SetToolStatus(Tr("debug.tools_copied"), true);
        });
        copy.Width = 26;
        copy.Height = 26;
        Grid.SetColumn(copy, 2);
        grid.Children.Add(copy);
        var open = IconButton("debug.tools_open", AppIcons.Folder, () => OpenPath(path));
        open.Width = 26;
        open.Height = 26;
        Grid.SetColumn(open, 3);
        grid.Children.Add(open);
        return grid;
    }

    private string BuildSummary()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{Constants.AppName} {Paths.Version} ({Paths.BuildDate})");
        sb.AppendLine($"时间 {AppUtils.PreciseNow():yyyy-MM-dd HH:mm:ss}  PID {Environment.ProcessId}");
        sb.AppendLine($"系统 {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($"页面 {_main?.CurrentPage ?? "-"}  UI {_main?.WindowState} {_main?.Bounds.Width:F0}x{_main?.Bounds.Height:F0} 缩放 {_main?.RenderScaling:P0}");
        sb.AppendLine($"启动 {StartupText()}");
        sb.AppendLine($"主题 来源={Config.ThemeColorSource.Value} 颜色={Config.ThemeColor.Value} 索引={Config.ThemeColorPaletteIndex.Value} 壁纸={WallpaperService.GetActivePath() ?? "-"}");
        var snapshot = NotificationCenter.Instance.SnapshotAll(50);
        sb.AppendLine($"通知 活动={snapshot.Active.Count} 等待={snapshot.Pending.Count} 最近={snapshot.Recent.Count}");
        sb.AppendLine($"局域网 运行={LanNotificationService.IsRunning} 端口={LanNotificationService.Port} 错误={LanNotificationService.LastError}");
        var plugins = PluginService.Plugins;
        sb.AppendLine($"插件 总数={plugins.Count} 加载={plugins.Count(p => p.Status == PluginLoadStatus.Loaded)} 失败={plugins.Count(p => p.Status == PluginLoadStatus.Error)}");
        sb.AppendLine($"自动化 配方={AutomationService.Recipes.Count} 日志={AutomationService.Logs.Count}");
        sb.AppendLine($"日志 {Log.CurrentLogFilePath ?? "禁用"}");
        return sb.ToString();
    }

    private static string BuildPluginReport()
    {
        var sb = new StringBuilder();
        foreach (var plugin in PluginService.Plugins)
        {
            sb.AppendLine($"{plugin.Manifest.Id}\t{plugin.Status}\t{plugin.Error}");
        }
        return sb.ToString();
    }

    private static string BuildNotificationReport()
    {
        var snapshot = NotificationCenter.Instance.SnapshotAll(100);
        var sb = new StringBuilder();
        sb.AppendLine("time\tsource\ttype\tstate\tseverity\ttitle\tcontent\treason");
        var records = snapshot.Active
            .Concat(snapshot.Pending)
            .Concat(snapshot.Recent)
            .GroupBy(r => r.Id)
            .Select(g => g.First())
            .OrderByDescending(r => r.CreatedAt);
        foreach (var r in records)
        {
            sb.AppendLine(string.Join('\t',
                r.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                Clean(r.Source), Clean(r.Type), Clean(r.State), Clean(r.Severity.ToString()),
                Clean(r.Title), Clean(r.Content), Clean(r.Reason)));
        }
        return sb.ToString();
    }

    private static string BuildThemeReport()
    {
        var palette = ThemeColorService.GetPalette();
        var last = ThemeColorService.LastExtraction;
        var sb = new StringBuilder();
        sb.AppendLine($"source={Config.ThemeColorSource.Value}");
        sb.AppendLine($"color={Config.ThemeColor.Value}");
        sb.AppendLine($"index={Config.ThemeColorPaletteIndex.Value}");
        sb.AppendLine($"wallpaper={WallpaperService.GetActivePath() ?? "-"}");
        sb.AppendLine($"palette={string.Join(",", palette.Select(ToHex))}");
        sb.AppendLine(last is null
            ? "last=-"
            : $"last={last.At:yyyy-MM-dd HH:mm:ss} duration={last.DurationMs}ms colors={last.ColorCount} error={last.Error}");
        return sb.ToString();
    }

    private static string BuildLanReport()
    {
        var pin = LanNotificationService.Pin;
        var sb = new StringBuilder();
        sb.AppendLine($"running={LanNotificationService.IsRunning} port={LanNotificationService.Port} " +
                      $"pin={(pin.Length == 0 ? "-" : "***")} error={LanNotificationService.LastError}");
        foreach (var url in LanNotificationService.Urls)
        {
            sb.AppendLine($"url={MaskPin(url, pin)}");
        }
        var voices = LanNotificationService.Voices;
        sb.AppendLine($"voices={voices.Count}");
        foreach (var (id, label) in voices)
        {
            sb.AppendLine($"voice={id}\t{label}");
        }
        return sb.ToString();
    }

    private static string MaskPin(string url, string pin) =>
        pin.Length == 0 ? url : url.Replace(pin, "******", StringComparison.Ordinal);

    private static string Clean(string value) =>
        value.Replace('\r', ' ').Replace('\n', ' ');

    private static string ReadRedactedConfig()
    {
        try
        {
            if (!File.Exists(Config.ConfigPath))
            {
                return "{}";
            }
            var node = JsonNode.Parse(File.ReadAllText(Config.ConfigPath));
            Redact(node);
            return node?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "{}";
        }
        catch (Exception e)
        {
            return $"// 读取失败: {e.Message}";
        }
    }

    private static void Redact(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(kv => kv.Key).ToArray())
            {
                if (IsSecret(key) && obj[key] is JsonValue)
                {
                    obj[key] = "***";
                    continue;
                }
                Redact(obj[key]);
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                Redact(item);
            }
        }
    }

    private static bool IsSecret(string key) =>
        key.Contains("key", StringComparison.OrdinalIgnoreCase)
        || key.Contains("token", StringComparison.OrdinalIgnoreCase)
        || key.Contains("secret", StringComparison.OrdinalIgnoreCase)
        || key.Contains("password", StringComparison.OrdinalIgnoreCase)
        || key.Contains("pin", StringComparison.OrdinalIgnoreCase);

    private static void AddText(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private static bool TryCapture(Window window, string path)
    {
        try
        {
            var scale = window.RenderScaling;
            var width = Math.Max(1, (int)Math.Ceiling(window.Bounds.Width * scale));
            var height = Math.Max(1, (int)Math.Ceiling(window.Bounds.Height * scale));
            using var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
            bitmap.Render(window);
            bitmap.Save(path);
            return true;
        }
        catch (Exception e)
        {
            Log.Warning($"[调试] 截图失败: {e.Message}");
            return false;
        }
    }

    // 界面检查器

    private Control BuildInspector()
    {
        _inspectorToggle = new CheckBox
        {
            Content = Tr("debug.inspector_toggle"),
            IsChecked = false,
            FontSize = 13.5,
            MinHeight = 32,
        };
        _inspectorToggle.Click += (_, _) => SetInspector(_inspectorToggle.IsChecked == true);
        _inspectorStatusDot = new TextBlock
        {
            Text = "●",
            FontSize = 8,
            Foreground = TertiaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _inspectorStatus = new TextBlock
        {
            Text = Tr("debug.inspector_disabled"),
            FontSize = 12.5,
            Foreground = SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var statusRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Margin = new Thickness(2, 0, 0, 0),
            Children = { _inspectorStatusDot, _inspectorStatus },
        };
        var emptyIcon = FAIcons.GlyphCenter(AppIcons.Mouse, 34);
        emptyIcon.Foreground = TertiaryBrush;
        emptyIcon.HorizontalAlignment = HorizontalAlignment.Center;
        _inspectorEmptyTitle = new TextBlock
        {
            Text = Tr("debug.inspector_disabled"),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var emptyHint = new TextBlock
        {
            Text = Tr("debug.inspector_empty_hint"),
            FontSize = 12.5,
            Foreground = SecondaryBrush,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 320,
            LineHeight = 19,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _inspectorEmpty = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20, 18),
            Child = new StackPanel
            {
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { emptyIcon, _inspectorEmptyTitle, emptyHint },
            },
        };
        var settings = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                _inspectorToggle,
                statusRow,
                new Border
                {
                    Background = SubtleBrush,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12, 10),
                    Child = new StackPanel
                    {
                        Spacing = 6,
                        Children =
                        {
                            new TextBlock { Text = Tr("debug.inspector_hint"), FontSize = 12.5, Foreground = SecondaryBrush, TextWrapping = TextWrapping.Wrap, LineHeight = 19 },
                            new TextBlock { Text = Tr("debug.inspector_click"), FontSize = 12.5, Foreground = SecondaryBrush, TextWrapping = TextWrapping.Wrap, LineHeight = 19 },
                            new TextBlock { Text = Tr("debug.inspector_pause_hint"), FontSize = 12.5, Foreground = SecondaryBrush, TextWrapping = TextWrapping.Wrap, LineHeight = 19 },
                        },
                    },
                },
            },
        };
        var copy = IconButtonAsync("debug.inspector_copy", AppIcons.Copy, async () =>
        {
            if (_inspectorLast.Length == 0)
            {
                SetToolStatus(Tr("debug.inspector_pick"), false);
                return;
            }
            await CopyTextAsync(_inspectorLast);
            SetToolStatus(Tr("debug.inspector_copied"), true);
        });
        var clear = IconButton("debug.inspector_clear", AppIcons.Delete, () =>
        {
            _inspectorLast = "";
            _inspectorHovered = null;
            _inspectorHoverInfo = "";
            HideInspectorOverlay();
            ShowInspectorInfo(null);
        });
        var resultActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { copy, clear },
        };
        _inspectorDetail = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 10, 0) };
        var resultHost = new Grid { MinHeight = 200 };
        resultHost.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _inspectorDetail,
        });
        resultHost.Children.Add(_inspectorEmpty);
        var result = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = resultHost,
        };
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        var left = FillCard("debug.inspector_title", AppIcons.Mouse, settings);
        left.Margin = new Thickness(0, 0, 6, 12);
        columns.Children.Add(left);
        var right = FillCard("debug.inspector_result", AppIcons.ListLines, result, resultActions);
        right.Margin = new Thickness(6, 0, 0, 12);
        Grid.SetColumn(right, 1);
        columns.Children.Add(right);
        return new Grid
        {
            Margin = new Thickness(0, 0, 8, 24),
            Children = { columns },
        };
    }

    private void SetInspector(bool enabled)
    {
        if (_inspectorEnabled == enabled)
        {
            return;
        }
        if (enabled && _inspectorOwner is not null && !ReferenceEquals(_inspectorOwner, this))
        {
            _inspectorOwner.DisableInspectorFromPeer();
        }
        if (enabled && !AttachInspector())
        {
            // 失败回滚
            ResetInspectorState();
            Log.Warning("[调试] 界面检查器挂载失败");
            return;
        }
        _inspectorEnabled = enabled;
        _inspectorSpaceDown = false;
        if (enabled)
        {
            _inspectorOwner = this;
            _inspectorPaused = false;
        }
        else
        {
            if (ReferenceEquals(_inspectorOwner, this))
            {
                _inspectorOwner = null;
            }
            _inspectorHovered = null;
            _inspectorHoverInfo = "";
            _inspectorPaused = false;
            DetachInspector();
        }
        ApplyInspectorStateUi();
        if (enabled && _inspectorHovered is not null)
        {
            ShowInspectorInfo(_inspectorHovered);
        }
        else
        {
            ShowInspectorInfo(null);
        }
        Log.Info($"[调试] 元素检查 {(enabled ? "开" : "关")}");
    }

    private void ResetInspectorState()
    {
        _inspectorEnabled = false;
        _inspectorPaused = false;
        _inspectorSpaceDown = false;
        if (ReferenceEquals(_inspectorOwner, this))
        {
            _inspectorOwner = null;
        }
        _inspectorHovered = null;
        _inspectorHoverInfo = "";
        DetachInspector();
        ApplyInspectorStateUi();
        ShowInspectorInfo(null);
    }

    private void DisableInspectorFromPeer()
    {
        if (!_inspectorEnabled)
        {
            return;
        }
        _inspectorEnabled = false;
        _inspectorPaused = false;
        _inspectorSpaceDown = false;
        if (ReferenceEquals(_inspectorOwner, this))
        {
            _inspectorOwner = null;
        }
        _inspectorHovered = null;
        _inspectorHoverInfo = "";
        DetachInspector();
        ApplyInspectorStateUi();
        ShowInspectorInfo(null);
        Log.Info("[调试] 元素检查 关 (互斥)");
    }

    private void ApplyInspectorStateUi()
    {
        if (_inspectorStatus is not null)
        {
            var key = !_inspectorEnabled
                ? "debug.inspector_disabled"
                : _inspectorPaused ? "debug.inspector_paused" : "debug.inspector_enabled";
            _inspectorStatus.Text = Tr(key);
        }
        if (_inspectorStatusDot is not null)
        {
            _inspectorStatusDot.Foreground = !_inspectorEnabled ? TertiaryBrush : _inspectorPaused ? WarnBrush : OkBrush;
        }
        if (_inspectorToggle is not null)
        {
            _inspectorToggle.IsChecked = _inspectorEnabled;
        }
    }

    private void ToggleInspectorPause()
    {
        if (!_inspectorEnabled)
        {
            return;
        }
        _inspectorPaused = !_inspectorPaused;
        ApplyInspectorStateUi();
        UpdateInspectorPauseVisuals();
        Log.Info($"[调试] 元素检查 {(_inspectorPaused ? "暂停" : "继续")}");
    }

    private void UpdateInspectorPauseVisuals()
    {
        if (_inspectorHighlight is not null)
        {
            _inspectorHighlight.BorderBrush = _inspectorPaused
                ? WarnBrush
                : new SolidColorBrush(Common.ParseAccentColor(Config.ThemeColor.Value));
        }
        if (_inspectorLabel is not null)
        {
            _inspectorLabel.BorderBrush = _inspectorPaused
                ? new SolidColorBrush(WarnColor, 0.7)
                : new SolidColorBrush(Color.Parse("#26FFFFFF"));
        }
        if (_inspectorLabelSize is not null)
        {
            _inspectorLabelSize.Text = _inspectorPaused && _inspectorHoverInfo.Length > 0
                ? $"{_inspectorHoverInfo} · {Tr("debug.inspector_paused_tag")}"
                : _inspectorHoverInfo;
        }
        if (_inspectorLabel is not null && _inspectorLayer is not null && _inspectorLabel.IsVisible)
        {
            _inspectorLabel.Measure(Size.Infinity);
            var size = _inspectorLabel.DesiredSize;
            var left = Canvas.GetLeft(_inspectorLabel);
            var top = Canvas.GetTop(_inspectorLabel);
            if (!double.IsNaN(left) && !double.IsNaN(top))
            {
                left = Math.Clamp(left, 8, Math.Max(8, _inspectorLayer.Bounds.Width - size.Width - 8));
                top = Math.Clamp(top, 8, Math.Max(8, _inspectorLayer.Bounds.Height - size.Height - 8));
                Canvas.SetLeft(_inspectorLabel, left);
                Canvas.SetTop(_inspectorLabel, top);
            }
        }
    }

    private void OnInspectorKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_inspectorEnabled || e.Key != Key.Space)
        {
            return;
        }
        e.Handled = true;
        if (_inspectorSpaceDown)
        {
            return;
        }
        _inspectorSpaceDown = true;
        ToggleInspectorPause();
    }

    private void OnInspectorKeyUp(object? sender, KeyEventArgs e)
    {
        if (!_inspectorEnabled || e.Key != Key.Space)
        {
            return;
        }
        e.Handled = true;
        _inspectorSpaceDown = false;
    }

    private void ShowInspectorInfo(Control? control)
    {
        if (_inspectorDetail is null)
        {
            return;
        }
        if (control is null)
        {
            _inspectorDetail.Children.Clear();
            _inspectorDetail.IsVisible = false;
            if (_inspectorEmptyTitle is not null)
            {
                _inspectorEmptyTitle.Text = _inspectorEnabled
                    ? Tr("debug.inspector_waiting")
                    : Tr("debug.inspector_disabled");
            }
            if (_inspectorEmpty is not null)
            {
                _inspectorEmpty.IsVisible = true;
            }
            return;
        }
        _inspectorHovered = control;
        _inspectorLast = InspectorText(control);
        _inspectorDetail.Children.Clear();
        BuildInspectorDetail(control);
        _inspectorDetail.IsVisible = true;
        if (_inspectorEmpty is not null)
        {
            _inspectorEmpty.IsVisible = false;
        }
    }

    private void BuildInspectorDetail(Control control)
    {
        if (_inspectorDetail is null)
        {
            return;
        }
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(new TextBlock
        {
            Text = control.GetType().Name,
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            LetterSpacing = -0.1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var size = InspectorChip($"{control.Bounds.Width:F0} × {control.Bounds.Height:F0}", false);
        size.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(size, 1);
        header.Children.Add(size);
        _inspectorDetail.Children.Add(header);

        var tags = new WrapPanel { Margin = new Thickness(0, 0, 0, 0) };
        if (!string.IsNullOrWhiteSpace(control.Name))
        {
            tags.Children.Add(InspectorChip("#" + control.Name, true));
        }
        foreach (var cls in control.Classes)
        {
            tags.Children.Add(InspectorChip(ClassLabel(cls), false));
        }
        if (tags.Children.Count > 0)
        {
            _inspectorDetail.Children.Add(tags);
        }

        _inspectorDetail.Children.Add(Hairline(2, 2));
        _inspectorDetail.Children.Add(InspectorSection("debug.inspector_type"));
        var type = control.GetType();
        var asmName = type.Assembly.GetName();
        var typePanel = new StackPanel { Spacing = 7 };
        InspectorRow(typePanel, "debug.inspector_fullname", type.FullName ?? type.Name);
        InspectorRow(typePanel, "debug.inspector_assembly", $"{asmName.Name} · {asmName.Version?.ToString() ?? "?"}");
        InspectorRow(typePanel, "debug.inspector_datacontext", DataContextText(control.DataContext));
        InspectorRow(typePanel, "debug.inspector_templated_parent", ElementText(control.TemplatedParent));
        InspectorRow(typePanel, "debug.inspector_logical_parent", ElementText(control.Parent));
        _inspectorDetail.Children.Add(new Border
        {
            Background = SubtleBrush,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            Child = typePanel,
        });

        _inspectorDetail.Children.Add(InspectorSection("debug.inspector_props"));
        var props = new StackPanel { Spacing = 7 };
        InspectorRow(props, "debug.inspector_margin", FormatThickness(control.Margin));
        if (control is TemplatedControl templated)
        {
            InspectorRow(props, "debug.inspector_padding", FormatThickness(templated.Padding));
        }
        InspectorRow(props, "debug.inspector_available", control.IsEnabled ? "✓" : "—");
        InspectorRow(props, "debug.inspector_visible", control.IsVisible ? "✓" : "—");
        _inspectorDetail.Children.Add(new Border
        {
            Background = SubtleBrush,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            Child = props,
        });

        var chain = VisualChain(control).Split(" < ").Length;
        _inspectorDetail.Children.Add(InspectorSection("debug.inspector_chain", chain));
        _inspectorDetail.Children.Add(InspectorChain(control));
    }

    private Border InspectorChip(string text, bool accent)
    {
        var chip = new Border
        {
            Background = accent ? CardAccent.Brush(0.13) : SubtleBrush,
            BorderBrush = accent ? CardAccent.Brush(0.3) : StrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(8, 2, 8, 3),
            Margin = new Thickness(0, 0, 6, 6),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = Mono,
                FontSize = 11.5,
                Foreground = accent ? CardAccent.Brush() : SecondaryBrush,
            },
        };
        return chip;
    }

    private void InspectorRow(Panel panel, string labelKey, string value)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("88,*") };
        row.Children.Add(new TextBlock
        {
            Text = Tr(labelKey),
            FontSize = 12,
            Foreground = SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var text = new SelectableTextBlock
        {
            Text = value,
            FontFamily = Mono,
            FontSize = 12,
            Foreground = PrimaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        panel.Children.Add(row);
    }

    private SelectableTextBlock InspectorSection(string key, int count = 0)
    {
        var text = Tr(key);
        if (count > 0)
        {
            text += $" · {count}";
        }
        return new SelectableTextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = SecondaryBrush,
            LetterSpacing = 0.6,
        };
    }

    private Control InspectorChain(Control control)
    {
        var stack = new StackPanel { Spacing = 4 };
        Visual? visual = control;
        var level = 0;
        while (visual is Control current && level < 6)
        {
            var currentLevel = level == 0;
            var meta = DescribeMeta(current);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
            row.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = currentLevel ? CardAccent.Brush() : TertiaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 8, 0),
            });
            var type = new SelectableTextBlock
            {
                Text = current.GetType().Name,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = currentLevel ? CardAccent.Brush() : PrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(type, 1);
            row.Children.Add(type);
            if (meta.Length > 0)
            {
                var detail = new SelectableTextBlock
                {
                    Text = meta,
                    FontFamily = Mono,
                    FontSize = 11.5,
                    Foreground = SecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(8, 0, 0, 0),
                };
                Grid.SetColumn(detail, 2);
                row.Children.Add(detail);
            }
            stack.Children.Add(new Border
            {
                Background = currentLevel ? CardAccent.Brush(0.09) : Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 5),
                Margin = new Thickness(level * 7, 0, 0, 0),
                Child = row,
            });
            visual = current.GetVisualParent();
            level++;
        }
        return stack;
    }

    private static string FormatThickness(Thickness value)
    {
        if (value.Left == 0 && value.Top == 0 && value.Right == 0 && value.Bottom == 0)
        {
            return "0";
        }
        if (value.Left == value.Top && value.Top == value.Right && value.Right == value.Bottom)
        {
            return $"{value.Left:F0}";
        }
        return $"{value.Left:F0}, {value.Top:F0}, {value.Right:F0}, {value.Bottom:F0}";
    }

    private bool AttachInspector()
    {
        var host = _hostWindow ?? _main;
        if (host is null)
        {
            return false;
        }
        if (_inspectorLayer is not null)
        {
            return true;
        }
        var layer = OverlayLayer.GetOverlayLayer(host);
        if (layer is null)
        {
            ShowInspectorInfo(null);
            if (_inspectorEmptyTitle is not null)
            {
                _inspectorEmptyTitle.Text = Tr("debug.inspector_overlay_fail");
            }
            return false;
        }
        _inspectorHighlight = new Border
        {
            BorderBrush = new SolidColorBrush(Common.ParseAccentColor(Config.ThemeColor.Value)),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(3),
            IsVisible = false,
            IsHitTestVisible = false,
        };
        _inspectorLabelType = new TextBlock
        {
            FontFamily = Ui,
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
        };
        _inspectorLabelMeta = new TextBlock
        {
            FontFamily = Mono,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#D9FFFFFF")),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 380,
        };
        _inspectorLabelSize = new TextBlock
        {
            FontFamily = Mono,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#99FFFFFF")),
        };
        _inspectorLabel = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#E6101012")),
            BorderBrush = new SolidColorBrush(Color.Parse("#26FFFFFF")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 5),
            IsVisible = false,
            IsHitTestVisible = false,
            BoxShadow = BoxShadows.Parse("0 4 14 0 #55000000"),
            Child = new StackPanel
            {
                Spacing = 1,
                Children = { _inspectorLabelType, _inspectorLabelMeta, _inspectorLabelSize },
            },
        };
        layer.Children.Add(_inspectorHighlight);
        layer.Children.Add(_inspectorLabel);
        _inspectorLayer = layer;
        _inspectorHost = host;
        host.PointerMoved += OnInspectorMove;
        host.PointerPressed += OnInspectorPressed;
        host.PointerExited += OnInspectorExit;
        HookInspectorKeys(host);
        Log.Info("[调试] 界面检查器已挂载");
        return true;
    }

    private void HookInspectorKeys(InputElement target)
    {
        if (_inspectorKeyTargets.Contains(target))
        {
            return;
        }
        target.AddHandler(InputElement.KeyDownEvent, OnInspectorKeyDown, RoutingStrategies.Tunnel);
        target.AddHandler(InputElement.KeyUpEvent, OnInspectorKeyUp, RoutingStrategies.Tunnel);
        _inspectorKeyTargets.Add(target);
    }

    private void DetachInspector()
    {
        if (_inspectorHost is not null)
        {
            _inspectorHost.PointerMoved -= OnInspectorMove;
            _inspectorHost.PointerPressed -= OnInspectorPressed;
            _inspectorHost.PointerExited -= OnInspectorExit;
            _inspectorHost = null;
        }
        foreach (var target in _inspectorKeyTargets)
        {
            target.RemoveHandler(InputElement.KeyDownEvent, OnInspectorKeyDown);
            target.RemoveHandler(InputElement.KeyUpEvent, OnInspectorKeyUp);
        }
        _inspectorKeyTargets.Clear();
        _inspectorFlushQueued = false;
        _inspectorPendingSource = null;
        _inspectorSpaceDown = false;
        if (_inspectorLayer is not null)
        {
            if (_inspectorHighlight is not null)
            {
                _inspectorLayer.Children.Remove(_inspectorHighlight);
            }
            if (_inspectorLabel is not null)
            {
                _inspectorLayer.Children.Remove(_inspectorLabel);
            }
        }
        _inspectorLayer = null;
        _inspectorHighlight = null;
        _inspectorLabel = null;
        _inspectorLabelType = null;
        _inspectorLabelMeta = null;
        _inspectorLabelSize = null;
    }

    private void OnInspectorMove(object? sender, PointerEventArgs e)
    {
        if (!_inspectorEnabled || _inspectorPaused || _inspectorLayer is null || _inspectorHighlight is null || e.Source is not Control source)
        {
            return;
        }
        var point = source.TranslatePoint(new Point(0, 0), _inspectorLayer);
        if (point is null)
        {
            return;
        }
        _inspectorHighlight.IsVisible = true;
        Canvas.SetLeft(_inspectorHighlight, point.Value.X);
        Canvas.SetTop(_inspectorHighlight, point.Value.Y);
        _inspectorHighlight.Width = Math.Max(0, source.Bounds.Width);
        _inspectorHighlight.Height = Math.Max(0, source.Bounds.Height);
        _inspectorHoverInfo = $"{source.Bounds.Width:F0} × {source.Bounds.Height:F0}";
        // 合并重建
        _inspectorPendingSource = source;
        _inspectorPendingPoint = point.Value;
        if (_inspectorFlushQueued)
        {
            return;
        }
        _inspectorFlushQueued = true;
        Dispatcher.UIThread.Post(FlushInspectorMove, DispatcherPriority.Background);
    }

    private void FlushInspectorMove()
    {
        _inspectorFlushQueued = false;
        var source = _inspectorPendingSource;
        _inspectorPendingSource = null;
        if (source is null || !_inspectorEnabled || _inspectorPaused || _inspectorLayer is null || _inspectorHighlight is null || TopLevel.GetTopLevel(source) is null)
        {
            return;
        }
        var point = _inspectorPendingPoint;
        var info = $"{source.Bounds.Width:F0} × {source.Bounds.Height:F0}";
        _inspectorHoverInfo = info;
        if (!ReferenceEquals(_inspectorHovered, source))
        {
            ShowInspectorInfo(source);
        }
        if (_inspectorLabel is not null && _inspectorLabelType is not null)
        {
            _inspectorLabelType.Text = source.GetType().Name;
            if (_inspectorLabelMeta is not null)
            {
                var meta = DescribeMeta(source);
                _inspectorLabelMeta.Text = meta;
                _inspectorLabelMeta.IsVisible = meta.Length > 0;
            }
            if (_inspectorLabelSize is not null)
            {
                _inspectorLabelSize.Text = info;
            }
            _inspectorLabel.IsVisible = true;
            _inspectorLabel.Measure(Size.Infinity);
            var size = _inspectorLabel.DesiredSize;
            var layerWidth = _inspectorLayer.Bounds.Width;
            var layerHeight = _inspectorLayer.Bounds.Height;
            var left = point.X + source.Bounds.Width + 10;
            var top = point.Y + source.Bounds.Height + 8;
            if (left + size.Width > layerWidth - 8)
            {
                left = point.X - size.Width - 10;
            }
            if (top + size.Height > layerHeight - 8)
            {
                top = point.Y - size.Height - 8;
            }
            left = Math.Clamp(left, 8, Math.Max(8, layerWidth - size.Width - 8));
            top = Math.Clamp(top, 8, Math.Max(8, layerHeight - size.Height - 8));
            Canvas.SetLeft(_inspectorLabel, left);
            Canvas.SetTop(_inspectorLabel, top);
        }
    }

    private void OnInspectorExit(object? sender, PointerEventArgs e)
    {
        var host = _inspectorHost;
        if (host is null || _inspectorPaused)
        {
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_inspectorHost, host) && _inspectorEnabled && !_inspectorPaused && !host.IsPointerOver)
            {
                HideInspectorOverlay();
            }
        }, DispatcherPriority.Background);
    }

    private void HideInspectorOverlay()
    {
        if (_inspectorHighlight is not null)
        {
            _inspectorHighlight.IsVisible = false;
        }
        if (_inspectorLabel is not null)
        {
            _inspectorLabel.IsVisible = false;
        }
    }

    private void OnInspectorPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_inspectorEnabled || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }
        var target = _inspectorPaused ? _inspectorHovered : e.Source as Control;
        if (target is null)
        {
            return;
        }
        var text = InspectorText(target);
        _inspectorLast = text;
        e.Handled = true;
        _ = CopyTextAsync(text);
        SetToolStatus(Tr("debug.inspector_copied"), true);
    }

    private static string Describe(Control control)
    {
        var meta = DescribeMeta(control);
        return meta.Length == 0 ? control.GetType().Name : $"{control.GetType().Name} {meta}";
    }

    private static string DescribeMeta(Control control)
    {
        var name = string.IsNullOrWhiteSpace(control.Name) ? "" : $"#{control.Name}";
        var classes = control.Classes.Count == 0 ? "" : string.Join(" ", control.Classes.Select(ClassLabel));
        if (name.Length == 0)
        {
            return classes;
        }
        return classes.Length == 0 ? name : $"{name} {classes}";
    }

    private static string ClassLabel(string cls) => cls.StartsWith(':') ? cls : "." + cls;

    private static string DataContextText(object? value)
    {
        if (value is null)
        {
            return "—";
        }
        var type = value.GetType();
        var name = string.IsNullOrWhiteSpace(type.FullName) ? type.Name : type.FullName;
        if (value is string text)
        {
            var preview = text.Length > 48 ? text[..48] + "…" : text;
            return $"{name} · \"{preview}\"";
        }
        return name;
    }

    private static string ElementText(AvaloniaObject? element) => element switch
    {
        null => "—",
        Control control => Describe(control),
        _ => element.GetType().FullName ?? element.GetType().Name,
    };

    private static string InspectorText(Control control)
    {
        var type = control.GetType();
        var asm = type.Assembly.GetName();
        var sb = new StringBuilder();
        sb.AppendLine(Describe(control));
        sb.AppendLine($"{control.Bounds.Width:F0} × {control.Bounds.Height:F0}");
        sb.AppendLine($"{Tr("debug.inspector_fullname")}: {type.FullName ?? type.Name}");
        sb.AppendLine($"{Tr("debug.inspector_assembly")}: {asm.Name} · {asm.Version?.ToString() ?? "?"}");
        sb.AppendLine($"{Tr("debug.inspector_datacontext")}: {DataContextText(control.DataContext)}");
        sb.AppendLine($"{Tr("debug.inspector_templated_parent")}: {ElementText(control.TemplatedParent)}");
        sb.AppendLine($"{Tr("debug.inspector_logical_parent")}: {ElementText(control.Parent)}");
        sb.Append(VisualChain(control));
        return sb.ToString();
    }

    private static string VisualChain(Control control)
    {
        var parts = new List<string>();
        Visual? visual = control;
        while (visual is Control current && parts.Count < 6)
        {
            parts.Add(Describe(current));
            visual = current.GetVisualParent();
        }
        return string.Join(" < ", parts);
    }

    private static string AvaloniaVersion() =>
        typeof(Control).Assembly.GetName().Version?.ToString(3) ?? "?";

    // 公共

    private static Control Page(Control content) => new ScrollViewer
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Content = new StackPanel
        {
            Margin = new Thickness(0, 0, 8, 24),
            Children = { content },
        },
    };

    private Border Card(string titleKey, Control body) => Card(titleKey, AppIcons.Diagnostic, body);

    private Border Card(string titleKey, string icon, Control body, Control? right = null, bool danger = false)
        => CardCore(titleKey, icon, body, right, danger, false);

    private Border FillCard(string titleKey, string icon, Control body, Control? right = null)
        => CardCore(titleKey, icon, body, right, false, true);

    private Border CardCore(string titleKey, string icon, Control body, Control? right, bool danger, bool fill)
    {
        var glyph = FAIcons.GlyphCenter(icon, 16);
        glyph.Foreground = danger ? ErrBrush : CardAccent.Brush();
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var title = new TextBlock
        {
            Text = Tr(titleKey),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            LetterSpacing = 0.1,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 0, 0, 0),
        };
        var head = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            MinHeight = 28,
        };
        head.Children.Add(glyph);
        Grid.SetColumn(title, 1);
        head.Children.Add(title);
        if (right is not null)
        {
            Grid.SetColumn(right, 2);
            head.Children.Add(right);
        }
        var bodyHost = new ContentControl
        {
            Content = body,
            Margin = new Thickness(0, 14, 0, 0),
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        var panel = new Grid { RowDefinitions = new RowDefinitions(fill ? "Auto,*" : "Auto,Auto") };
        panel.Children.Add(head);
        Grid.SetRow(bodyHost, 1);
        panel.Children.Add(bodyHost);
        return new Border
        {
            Background = CardBrush,
            BorderBrush = danger ? new SolidColorBrush(Color.Parse("#F85149"), 0.35) : StrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16, 18, 16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = panel,
        };
    }

    private Border Hairline(double top = 10, double bottom = 10) => new()
    {
        Height = 1,
        Background = DividerBrush,
        Margin = new Thickness(0, top, 0, bottom),
    };

    private Grid Row(string labelKey, Control value, double labelWidth = 104)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"{labelWidth},*") };
        grid.Children.Add(new TextBlock
        {
            Text = Tr(labelKey),
            FontSize = 12,
            Foreground = SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        });
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        return grid;
    }

    private static SelectableTextBlock MonoText(string text = "-") => new()
    {
        Text = text,
        FontFamily = Mono,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static Button Btn(string key, Action action)
    {
        var button = new Button { Content = Tr(key), MinWidth = 0, MinHeight = 32 };
        button.Click += (_, _) => action();
        return button;
    }

    private Button GlyphBtn(string key, string glyph, Action action, bool accent = false, bool compact = false)
    {
        var button = GlyphButton(key, glyph, compact);
        if (accent)
        {
            button.Classes.Add("debug-accent");
        }
        button.Click += (_, _) => action();
        return button;
    }

    private Button GlyphBtnAsync(string key, string glyph, Func<Task> action, bool accent = false, bool compact = false)
    {
        var button = GlyphButton(key, glyph, compact);
        if (accent)
        {
            button.Classes.Add("debug-accent");
        }
        button.Click += async (_, _) =>
        {
            if (!button.IsEnabled)
            {
                return;
            }
            button.IsEnabled = false;
            try
            {
                await action();
            }
            catch (Exception e)
            {
                SetToolStatus(Tr("debug.tools_failed", ("error", e.Message)), false);
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
        return button;
    }

    private Button GlyphButton(string key, string glyph, bool compact)
    {
        var icon = FAIcons.GlyphCenter(glyph, compact ? 12 : 13);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var label = new TextBlock
        {
            Text = Tr(key),
            FontSize = compact ? 12 : 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { icon, label },
        };
        return new Button
        {
            Content = content,
            MinWidth = 0,
            MinHeight = compact ? 28 : 32,
            Padding = compact ? new Thickness(10, 2) : new Thickness(12, 4),
            VerticalAlignment = VerticalAlignment.Center,
            [AutomationProperties.NameProperty] = Tr(key),
        };
    }

    private Button IconButton(string tipKey, string glyph, Action action)
    {
        var button = IconButton(tipKey, glyph);
        button.Click += (_, _) => action();
        return button;
    }

    private Button IconButtonAsync(string tipKey, string glyph, Func<Task> action)
    {
        var button = IconButton(tipKey, glyph);
        button.Click += async (_, _) =>
        {
            if (!button.IsEnabled)
            {
                return;
            }
            button.IsEnabled = false;
            try
            {
                await action();
            }
            catch (Exception e)
            {
                SetToolStatus(Tr("debug.tools_failed", ("error", e.Message)), false);
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
        return button;
    }

    private Button IconButton(string tipKey, string glyph)
    {
        var button = new Button
        {
            Content = FAIcons.GlyphCenter(glyph, 13),
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, Tr(tipKey));
        AutomationProperties.SetName(button, Tr(tipKey));
        return button;
    }

    private Button ActionRow(string titleKey, string descKey, string glyph, Func<Task> action, bool accent = false)
    {
        var icon = FAIcons.GlyphCenter(glyph, 17);
        icon.Foreground = accent ? CardAccent.Brush() : SecondaryBrush;
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(2, 0, 0, 0);
        var title = new TextBlock
        {
            Text = Tr(titleKey),
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = PrimaryBrush,
        };
        var desc = new TextBlock
        {
            Text = Tr(descKey),
            FontSize = 12,
            Foreground = SecondaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0),
        };
        var texts = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 8, 0),
            Spacing = 1,
            Children = { title, desc },
        };
        var chevron = FAIcons.GlyphCenter(AppIcons.ChevronRight, 12);
        chevron.Opacity = 0.5;
        chevron.VerticalAlignment = VerticalAlignment.Center;
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        content.Children.Add(icon);
        Grid.SetColumn(texts, 1);
        content.Children.Add(texts);
        Grid.SetColumn(chevron, 2);
        content.Children.Add(chevron);
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 4, 8, 4),
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 1, 0, 1),
        };
        button.Click += async (_, _) =>
        {
            if (!button.IsEnabled)
            {
                return;
            }
            button.IsEnabled = false;
            try
            {
                await action();
            }
            catch (Exception e)
            {
                Log.Warning($"[调试] {titleKey} 失败: {e.Message}");
                SetToolStatus(Tr("debug.tools_failed", ("error", e.Message)), false);
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
        AutomationProperties.SetName(button, Tr(titleKey));
        AutomationProperties.SetHelpText(button, Tr(descKey));
        return button;
    }

    private static string PreviewDir()
    {
        var dir = Environment.GetEnvironmentVariable("GLIMPSEON_DUMP_PREVIEWS");
        return string.IsNullOrWhiteSpace(dir)
            ? Path.Combine(AppContext.BaseDirectory, "obj", "preview-new")
            : dir;
    }

    private Button DangerBtnAsync(string key, Func<Task> action)
    {
        var button = BtnAsync(key, action);
        button.Foreground = ErrBrush;
        button.BorderBrush = new SolidColorBrush(Color.Parse("#F85149"), 0.55);
        button.Background = new SolidColorBrush(Color.Parse("#F85149"), 0.08);
        return button;
    }

    private Button BtnAsync(string key, Func<Task> action, string? busyKey = null, bool accent = false)
    {
        var button = new Button { Content = Tr(key), MinWidth = 0, MinHeight = 32 };
        if (accent)
        {
            button.Classes.Add("debug-accent");
        }
        button.Click += async (_, _) =>
        {
            if (!button.IsEnabled)
            {
                return;
            }
            var original = button.Content;
            button.IsEnabled = false;
            if (busyKey is not null)
            {
                button.Content = Tr(busyKey);
            }
            try
            {
                await action();
            }
            catch (Exception e)
            {
                Log.Warning($"[调试] {key} 失败: {e.Message}");
                SetToolStatus(Tr("debug.tools_failed", ("error", e.Message)), false);
            }
            finally
            {
                button.Content = original;
                button.IsEnabled = true;
            }
        };
        return button;
    }

    private void SetToolStatus(string text, bool? ok)
    {
        _statusTimer.Stop();
        _infoBar.Severity = ok switch
        {
            true => FAInfoBarSeverity.Success,
            false => FAInfoBarSeverity.Error,
            _ => FAInfoBarSeverity.Informational,
        };
        _infoBar.Title = ok switch
        {
            true => Tr("debug.status_done"),
            false => Tr("debug.status_failed"),
            _ => Tr("debug.status_ready"),
        };
        _infoBar.Message = text;
        _infoBar.IsOpen = true;
        // 卸载停计时器
        if (ok != false && VisualRoot is not null)
        {
            _statusTimer.Start();
        }
    }

    private static void SetStatus(TextBlock target, string text, bool? ok)
    {
        target.Text = text;
        target.Foreground = ok switch
        {
            true => OkBrush,
            false => ErrBrush,
            _ => MutedBrush,
        };
        ToolTip.SetTip(target, text);
    }

    private async Task CopyTextAsync(string text)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
            }
        }
        catch (Exception e)
        {
            Log.Warning($"[调试] 复制失败: {e.Message}");
        }
    }

    private void OpenPath(string path)
    {
        try
        {
            if (!Directory.Exists(path) && !File.Exists(path))
            {
                SetToolStatus(Tr("debug.tools_failed", ("error", path)), false);
                return;
            }
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception e)
        {
            SetToolStatus(Tr("debug.tools_failed", ("error", e.Message)), false);
        }
    }

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            SetToolStatus(Tr("debug.tools_failed", ("error", e.Message)), false);
        }
    }

    private void RefreshHeader()
    {
        var uptime = StartupMetrics.Elapsed;
        _header.Text = string.Join("  ·  ",
            $"{Constants.AppName} {Paths.Version}",
            $".NET {Environment.Version}",
            $"Avalonia {AvaloniaVersion()}",
            RuntimeInformation.ProcessArchitecture.ToString(),
            $"{Tr("debug.uptime")} {uptime:hh\\:mm\\:ss}",
            $"PID {Environment.ProcessId}");
        ToolTip.SetTip(_header, string.Join("  ·  ",
            $"{Constants.AppName} {Paths.Version} ({Paths.BuildDate})",
            RuntimeInformation.OSDescription,
            $"{Tr("debug.page")} {_main?.CurrentPage ?? "-"}"));
    }

    private static string MaskUrlSecrets(string url)
    {
        foreach (var key in new[] { "appKey=", "sign=" })
        {
            var start = url.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                continue;
            }
            start += key.Length;
            var end = url.IndexOf('&', start);
            if (end < 0)
            {
                end = url.Length;
            }
            if (end - start > 8)
            {
                url = url[..start] + url.Substring(start, 4) + "…" + url[end..];
            }
        }
        return url;
    }

    private static string SizeText(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:F1} MB",
        >= 1024 => $"{bytes / 1024.0:F1} KB",
        _ => $"{bytes} B",
    };

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static void Push(Queue<double> queue, double value, int max = 60)
    {
        queue.Enqueue(value);
        while (queue.Count > max)
        {
            queue.Dequeue();
        }
    }

    private static double Percentile(IEnumerable<double> values, double p)
    {
        var array = values.OrderBy(v => v).ToArray();
        if (array.Length == 0)
        {
            return 0;
        }
        var index = (int)Math.Ceiling(p * array.Length) - 1;
        return array[Math.Clamp(index, 0, array.Length - 1)];
    }

    private static string Tr(string key, params (string Name, object? Value)[] args) => AppUtils.Tr(key, args);

    private sealed class Sampler
    {
        private readonly Process _process = Process.GetCurrentProcess();
        private DateTime _lastAt = DateTime.UtcNow;
        private TimeSpan _lastCpu;
        public double Cpu { get; private set; }
        public long WorkingSetMb { get; private set; }
        public int Threads { get; private set; }
        public int Handles { get; private set; }
        public long GcHeapMb { get; private set; }
        public int Gc0 { get; private set; }
        public int Gc1 { get; private set; }
        public int Gc2 { get; private set; }
        public long PoolPending { get; private set; }

        public void Sample()
        {
            try
            {
                _process.Refresh();
                var now = DateTime.UtcNow;
                var cpu = _process.TotalProcessorTime;
                var elapsed = (now - _lastAt).TotalMilliseconds;
                if (elapsed > 0)
                {
                    Cpu = Math.Clamp((cpu - _lastCpu).TotalMilliseconds / elapsed / Environment.ProcessorCount * 100, 0, 100);
                }
                _lastCpu = cpu;
                _lastAt = now;
                WorkingSetMb = _process.WorkingSet64 / 1024 / 1024;
                Threads = _process.Threads.Count;
                Handles = _process.HandleCount;
            }
            catch (Exception e)
            {
                Log.Debug($"[调试] 进程采样失败: {e.Message}");
            }
            GcHeapMb = GC.GetTotalMemory(false) / 1024 / 1024;
            Gc0 = GC.CollectionCount(0);
            Gc1 = GC.CollectionCount(1);
            Gc2 = GC.CollectionCount(2);
            PoolPending = ThreadPool.PendingWorkItemCount;
        }
    }

    private sealed class Sparkline : Control
    {
        private double[] _values = [];

        public IBrush Stroke { get; set; } = Brushes.DodgerBlue;

        public void SetValues(IEnumerable<double> values)
        {
            _values = values.ToArray();
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var width = Bounds.Width;
            var height = Bounds.Height;
            if (width <= 1 || height <= 1)
            {
                return;
            }
            context.DrawLine(
                new Pen(new SolidColorBrush(Colors.Gray, 0.25), 1),
                new Point(0, height - 1),
                new Point(width, height - 1));
            if (_values.Length < 2)
            {
                return;
            }
            var min = _values.Min();
            var max = _values.Max();
            if (Math.Abs(max - min) < 0.001)
            {
                min -= 1;
                max += 1;
            }
            var step = width / (_values.Length - 1);
            var pen = new Pen(Stroke, 1.4);
            var previous = new Point(0, height - 2 - (_values[0] - min) / (max - min) * (height - 4));
            for (var i = 1; i < _values.Length; i++)
            {
                var point = new Point(i * step, height - 2 - (_values[i] - min) / (max - min) * (height - 4));
                context.DrawLine(pen, previous, point);
                previous = point;
            }
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!GlimpseonMain.JankTraceEnabled)
        {
            return base.MeasureOverride(availableSize);
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var size = base.MeasureOverride(availableSize);
        if (sw.ElapsedMilliseconds >= 2)
        {
            GlimpseonMain.JankLog($"[JANK] {GetType().Name} Measure {sw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
        }
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!GlimpseonMain.JankTraceEnabled)
        {
            return base.ArrangeOverride(finalSize);
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var size = base.ArrangeOverride(finalSize);
        if (sw.ElapsedMilliseconds >= 2)
        {
            GlimpseonMain.JankLog($"[JANK] {GetType().Name} Arrange {sw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
        }
        return size;
    }
}

public static class StartupMetrics
{
    private static readonly Stopwatch Watch = new();
    private static readonly List<(string Name, long Ms)> Marks = new();
    private static readonly object Gate = new();

    public static TimeSpan Elapsed => Watch.Elapsed;

    public static void Begin()
    {
        lock (Gate)
        {
            Marks.Clear();
            Watch.Restart();
        }
    }

    public static void Mark(string name)
    {
        lock (Gate)
        {
            if (Watch.IsRunning)
            {
                Marks.Add((name, Watch.ElapsedMilliseconds));
            }
        }
    }

    public static IReadOnlyList<(string Name, long Ms)> Snapshot()
    {
        lock (Gate)
        {
            return Marks.ToArray();
        }
    }
}
