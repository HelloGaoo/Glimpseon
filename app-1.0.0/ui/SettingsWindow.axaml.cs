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

// 设置窗口
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using QRCoder;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using Glimpseon.Core;
using Glimpseon.Core.Services;
using Markdown.Avalonia;

namespace Glimpseon.UI;

public partial class SettingsWindow : GlimpseonWindow
{
    private readonly Dictionary<string, Control> _pages = new();
    private FAFrame? _navFrame;
    private string _currentTag = "general";
    private int _buildVersion;
    private bool _initialNavDone;
    private bool _closed;

    internal string CurrentPageTag => _currentTag;

    private static string Tr(string key) => AppUtils.Tr(key);

    // 单槽浮层
    private StackPanel? _toastHost;
    private FAInfoBar? _toast;
    private DispatcherTimer? _toastTimer;

    public SettingsWindow()
    {
        var ctorWatch = System.Diagnostics.Stopwatch.StartNew();
        InitializeComponent();
        GlimpseonMain.JankLog($"[JANK] SettingsCtor initcomp {ctorWatch.ElapsedMilliseconds}ms");
        ctorWatch.Restart();
        Title = Tr("settings.title");
        TitleLabel.Text = Tr("settings.title");
        if (Content is Grid root)
        {
            _toastHost = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 20),
                Spacing = 8,
                IsHitTestVisible = false,
                ZIndex = 100,
            };
            Grid.SetRowSpan(_toastHost, 2);
            root.Children.Add(_toastHost);
        }

        try
        {
            var iconBitmap = AppIconCache.GetBitmap();
            if (iconBitmap is not null)
            {
                WindowIcon.Source = iconBitmap;
            }
        }
        catch (Exception e)
        {
            Log.Debug($"[设置] 图标加载失败: {e.Message}");
        }
        VersionText.Text = Paths.Version;

        SetNavLabels();
        _navFrame = new FAFrame { IsNavigationStackEnabled = false, NavigationPageFactory = PassThroughNavigationPageFactory.Instance };
        Nav.Content = _navFrame;
        // 延迟挂载导航
        if (Content is Grid rootGrid)
        {
            rootGrid.Children.Remove(Nav);
            var navAttached = false;
            rootGrid.AttachedToVisualTree += (_, _) =>
            {
                if (navAttached)
                {
                    return;
                }
                navAttached = true;
                DispatcherTimer.RunOnce(() =>
                {
                    var swNav = System.Diagnostics.Stopwatch.StartNew();
                    rootGrid.Children.Add(Nav);
                    GlimpseonMain.JankLog($"[JANK] SettingsNavAttach {swNav.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
                }, TimeSpan.FromMilliseconds(16), DispatcherPriority.Background);
            };
        }
        GlimpseonMain.JankLog($"[JANK] SettingsCtor rest {ctorWatch.ElapsedMilliseconds}ms");
        _navFrame.Loaded += (_, _) => Dispatcher.UIThread.Post(SelectInitialPage, DispatcherPriority.Background);
        ActualThemeVariantChanged += OnSettingsThemeChanged;
        Closed += (_, _) =>
        {
            GlimpseonMain.JankLog($"[JANK] SettingsClosed t={GlimpseonMain.JankNow}");
            _closed = true;
            _buildVersion++;
            _pages.Clear();
        };
        Closing += (_, _) => GlimpseonMain.JankLog($"[JANK] SettingsClosing t={GlimpseonMain.JankNow}");
    }

    // 首屏页延迟导航
    private void SelectInitialPage()
    {
        if (_initialNavDone || _navFrame is not { IsLoaded: true })
        {
            return;
        }
        _initialNavDone = true;
        if (!ReferenceEquals(Nav.SelectedItem, NavGeneral))
        {
            Nav.SelectedItem = NavGeneral;
            return;
        }
        var page = GetPage("general");
        if (page is null)
        {
            return;
        }
        _currentTag = "general";
        _navFrame.NavigateFromObject(page, new FAFrameNavigationOptions());
    }

    // 分步构页
    private void RunChunks(string tag, Control page, List<Action> steps)
    {
        if (steps.Count == 0)
        {
            return;
        }
        var version = _buildVersion;
        var index = 0;
        void Next()
        {
            if (version != _buildVersion
                || index >= steps.Count
                || !_pages.TryGetValue(tag, out var current)
                || !ReferenceEquals(current, page))
            {
                return;
            }
            var step = steps[index++];
            var stepIdx = index;
            try
            {
                var swStep = System.Diagnostics.Stopwatch.StartNew();
                step();
                if (swStep.ElapsedMilliseconds >= 1)
                {
                    GlimpseonMain.JankLog($"[JANK] Chunk {tag}#{stepIdx} {swStep.ElapsedMilliseconds}ms");
                }
            }
            catch (Exception e)
            {
                Log.Warning($"[设置] 分步构建失败: {e.Message}");
            }
            if (version == _buildVersion && index < steps.Count)
            {
                DispatcherTimer.RunOnce(Next, TimeSpan.FromMilliseconds(18), DispatcherPriority.Background);
            }
        }
        DispatcherTimer.RunOnce(Next, TimeSpan.FromMilliseconds(6), DispatcherPriority.Background);
    }

    // 主题切换重建预设
    private bool _appearanceRebuildQueued;
    private void OnSettingsThemeChanged(object? sender, EventArgs e)
    {
        if (_currentTag != "appearance" || _appearanceRebuildQueued || _navFrame is not { IsLoaded: true })
        {
            return;
        }
        _appearanceRebuildQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _appearanceRebuildQueued = false;
            if (_currentTag != "appearance" || _navFrame is not { IsLoaded: true })
            {
                return;
            }
            var deferred = new List<Action>();
            var page = Page(Tr("settings.appearance"), BuildAppearancePage(deferred));
            _pages["appearance"] = page;
            RunChunks("appearance", page, deferred);
            _navFrame.NavigateFromObject(page, new FAFrameNavigationOptions());
        }, DispatcherPriority.Background);
    }

    // 导航

    private void SetNavLabels()
    {
        NavGeneral.Content = Tr("settings.general");
        NavNotify.Content = Tr("navigation.notification");
        NavTime.Content = Tr("settings.time");
        NavAppearance.Content = Tr("settings.appearance");
        NavWeather.Content = Tr("settings.weather");
        NavAi.Content = Tr("settings.ai.title");
        NavMaintenance.Content = Tr("settings.maintenance");
        NavPlugins.Content = Tr("settings.plugins.title");
        // FASymbol 无 Puzzle 用 Shop
        var pluginsIcon = FAIcons.IconSource(FASymbol.Shop);
        pluginsIcon.FontSize = 20;
        NavPlugins.IconSource = pluginsIcon;
    }

    private void OnNavSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs e)
    {
        if (e.SelectedItem is FANavigationViewItem item && item.Tag is string tag && _navFrame is { IsLoaded: true })
        {
            _initialNavDone = true;
            var page = GetPage(tag);
            if (page is null)
            {
                return;
            }
            _currentTag = tag;
            // FUI 切一次页面有两遍动画 断第二遍的
            if (ReferenceEquals(_navFrame.Content, page))
            {
                return;
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            _navFrame.NavigateFromObject(page, new FAFrameNavigationOptions());
            GlimpseonMain.JankLog($"[JANK] SettingsNavigate({tag}) {watch.ElapsedMilliseconds}ms");
        }
    }

    // 卡片构建器

    // 分组标题
    private static Control SectionHeader(string glyph, string text, bool first = false)
    {
        var icon = FAIcons.GlyphCenter(glyph, 16);
        icon.Opacity = 0.9;
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                icon,
                new TextBlock
                {
                    Text = text,
                    FontSize = 15,
                    FontWeight = FontWeight.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };
        var panel = new StackPanel { Margin = new Thickness(0, first ? 16 : 12, 0, 8) };
        if (!first)
        {
            panel.Children.Add(Divider(0, 12));
        }
        panel.Children.Add(header);
        return panel;
    }

    // 分隔线
    private static Border Divider(double top, double bottom) => new()
    {
        Height = 1,
        Background = new SolidColorBrush(Color.Parse("#808080"), 0.22),
        Margin = new Thickness(0, top, 0, bottom),
    };

    private static string HexOf(FASymbol symbol) => ((int)symbol).ToString("X");

    /// <summary>高级折叠组</summary>
    private static Control Fold(string title, params Control[] children)
    {
        var content = new StackPanel { IsVisible = false, Margin = new Thickness(0, 6, 0, 6) };
        foreach (var child in children)
        {
            content.Children.Add(child);
        }
        var gear = FAIcons.Glyph(AppIcons.Settings, 13);
        gear.Opacity = 0.5;
        var chevron = new TextBlock
        {
            Text = AppIcons.ChevronDown,
            FontFamily = FAIcons.SymbolsFont,
            FontSize = 10,
            Opacity = 0.55,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var toggle = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children = { gear, label, chevron },
            },
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        toggle.Click += (_, _) =>
        {
            content.IsVisible = !content.IsVisible;
            chevron.Text = content.IsVisible ? AppIcons.ChevronUp : AppIcons.ChevronDown;
            label.Opacity = content.IsVisible ? 0.9 : 0.7;
        };
        return new StackPanel { Children = { toggle, content } };
    }

    private static Control Card(FASymbol icon, string header, string? description, Control? footer) =>
        Card(HexOf(icon), header, description, footer);

    /// <summary>开关卡片</summary>
    private static Control CardSwitch(FASymbol icon, string header, string description, ConfigItem<bool> item) =>
        CardSwitch(HexOf(icon), header, description, item);

    /// <summary>数值卡片</summary>
    private static Control CardSpin(FASymbol icon, string header, string description, ConfigItem<int> item, double min, double max) =>
        CardSpin(HexOf(icon), header, description, item, min, max);

    /// <summary>文本行卡片</summary>
    private static Control CardText(FASymbol icon, string header, string description, ConfigItem<string> item) =>
        CardText(HexOf(icon), header, description, item);

    /// <summary>下拉卡片</summary>
    private static Control CardCombo<T>(FASymbol icon, string header, string description, ConfigItem<T> item, (string Text, T Value)[] options) =>
        CardCombo(HexOf(icon), header, description, item, options);

    /// <summary>文本行卡片 码位直引</summary>
    private static Control CardText(string hexIcon, string header, string description, ConfigItem<string> item)
    {
        var box = new TextBox { Text = item.Value, Width = 260 };
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                item.Value = box.Text ?? "";
            }
        };
        item.ValueChanged += v => Dispatcher.UIThread.Post(() =>
        {
            if (box.Text != v)
            {
                box.Text = v;
            }
        });
        return Card(hexIcon, header, description, box);
    }

    /// <summary>下拉卡片 码位直引</summary>
    private static Control CardCombo<T>(string hexIcon, string header, string description, ConfigItem<T> item, (string Text, T Value)[] options)
    {
        var combo = new ComboBox { MinWidth = 180 };
        combo.ItemsSource = options.Select(o => o.Text).ToList();
        var idx = Array.FindIndex(options, o => EqualityComparer<T>.Default.Equals(o.Value, item.Value));
        combo.SelectedIndex = idx < 0 ? 0 : idx;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0 && combo.SelectedIndex < options.Length)
            {
                item.Value = options[combo.SelectedIndex].Value;
            }
        };
        item.ValueChanged += v => Dispatcher.UIThread.Post(() =>
        {
            var i = Array.FindIndex(options, o => EqualityComparer<T>.Default.Equals(o.Value, v));
            if (i >= 0 && combo.SelectedIndex != i)
            {
                combo.SelectedIndex = i;
            }
        });
        return Card(hexIcon, header, description, combo);
    }

    /// <summary>颜色卡片 码位直引</summary>
    private static Control CardColor(string hexIcon, string header, string description, ConfigItem<string> item)
    {
        var picker = new ColorPicker
        {
            Color = ParseColor(item.Value),
            IsAlphaEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // 回写防重入
        var syncing = false;
        picker.ColorChanged += (_, e) =>
        {
            if (!syncing)
            {
                item.Value = ToHex(e.NewColor);
            }
        };
        item.ValueChanged += v => Dispatcher.UIThread.Post(() =>
        {
            var c = ParseColor(v);
            if (picker.Color == c)
            {
                return;
            }
            syncing = true;
            try
            {
                picker.Color = c;
            }
            finally
            {
                syncing = false;
            }
        });
        return Card(hexIcon, header, description, picker);
    }

    /// <summary>按钮卡片</summary>
    private static Control CardButton(FASymbol icon, string header, string description, string buttonText, Action onClick)
    {
        var btn = new Button { Content = buttonText, MinWidth = 110 };
        btn.Click += (_, _) => onClick();
        return Card(icon, header, description, btn);
    }

    /// <summary>颜色卡片</summary>
    private static Control CardColor(FASymbol icon, string header, string description, ConfigItem<string> item) =>
        CardColor(HexOf(icon), header, description, item);

    /// <summary>Color → #RRGGBB/#AARRGGBB</summary>
    private static string ToHex(Color c) => c.A == 255
        ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
        : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>码位直引卡片</summary>
    private static Control Card(string hexIcon, string header, string? description, Control? footer)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 16,
        };
        var icon = FAIcons.IconGlyph(hexIcon, 20);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 3, 0, 0);
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);
        var text = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };
        text.Children.Add(new TextBlock
        {
            Text = header,
            FontSize = 14,
            FontWeight = FontWeight.Medium,
            TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrEmpty(description))
        {
            text.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 12,
                Opacity = 0.72,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (footer is not null)
        {
            footer.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(footer, 2);
            grid.Children.Add(footer);
        }
        return new Border
        {
            Classes = { "settings-card" },
            Child = grid,
        };
    }

    /// <summary>开关卡片 码位直引</summary>
    private Control BuildLanAddressCard()
    {
        IReadOnlyList<string> urls = [];
        var text = new TextBlock
        {
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copy = LanActionButton("\uE8C8", Tr("settings.lan_copy_short"), Tr("settings.lan_copy"));
        var qr = LanActionButton("\uE8B0", Tr("settings.lan_qr_short"), Tr("settings.lan_qr"));
        // 右缘对齐
        var qrFlyout = new Flyout { Placement = PlacementMode.TopEdgeAlignedRight };
        copy.Click += async (_, _) =>
        {
            try
            {
                if (urls.Count > 0 && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                {
                    await clipboard.SetTextAsync(urls[0]);
                    FlashCopied(copy);
                }
            }
            catch
            {
                ShowLanToast(FAInfoBarSeverity.Error, Tr("settings.lan_copy_failed"));
            }
        };
        qr.Click += (_, _) =>
        {
            // 重建防旧码
            var current = LanNotificationService.Urls.FirstOrDefault() ?? "";
            if (current.Length == 0)
            {
                return;
            }
            qrFlyout.Content = BuildLanQrPanel(current, qrFlyout);
            qrFlyout.ShowAt(qr);
        };

        void Sync()
        {
            urls = LanNotificationService.Urls;
            text.Text = urls.Count > 0 ? string.Join("\n", urls) : Tr("settings.lan_url_empty");
            copy.IsEnabled = urls.Count > 0;
            qr.IsEnabled = urls.Count > 0;
        }

        Sync();
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { copy, qr },
        };
        // 地址贴右
        text.TextAlignment = TextAlignment.Right;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Margin = new Thickness(0, 0, 12, 0);
        // 超宽折行
        text.MaxWidth = 380;
        // 限制行宽
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(text, 0);
        Grid.SetColumn(right, 1);
        row.Children.Add(text);
        row.Children.Add(right);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Sync();
        var card = Card("E774", Tr("settings.lan_url"), Tr("settings.lan_url_desc"), row);
        card.AttachedToVisualTree += (_, _) => timer.Start();
        card.DetachedFromVisualTree += (_, _) => timer.Stop();
        return card;
    }

    private Control BuildLanToolsCard()
    {
        var shareFlyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var shareBtn = LanActionButton("\uE72D", Tr("settings.lan_share"), Tr("settings.lan_share_desc"));
        shareBtn.Click += async (_, _) => await ShareFilesAsync(shareFlyout, shareBtn);
        var folderFlyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var folderBtn = LanActionButton("\uE8B7", Tr("settings.lan_share_folder"), Tr("settings.lan_share_folder_desc"));
        folderBtn.Click += async (_, _) => await ShareFolderAsync(folderFlyout, folderBtn);

        var clipBtn = LanActionButton("\uE8C8", Tr("settings.lan_push_clip"), Tr("settings.lan_push_clip_desc"));
        clipBtn.Click += async (_, _) =>
        {
            try
            {
                var text = "";
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard && await clipboard.TryGetDataAsync() is { } data)
                {
                    text = await data.TryGetTextAsync() ?? "";
                }
                if (string.IsNullOrWhiteSpace(text))
                {
                    ShowLanToast(FAInfoBarSeverity.Warning, Tr("settings.lan_push_clip_empty"));
                    return;
                }
                if (LanNotificationService.PushClipboard(text))
                {
                    ShowLanToast(FAInfoBarSeverity.Success, Tr("settings.lan_push_clip_ok"));
                }
                else
                {
                    ShowLanToast(FAInfoBarSeverity.Error, Tr("settings.lan_push_clip_fail"));
                }
            }
            catch
            {
                ShowLanToast(FAInfoBarSeverity.Error, Tr("settings.lan_push_clip_fail"));
            }
        };

        var openBtn = LanActionButton("\uE838", Tr("settings.lan_open_inbox"), Tr("settings.lan_open_inbox_desc"));
        openBtn.Click += (_, _) =>
        {
            try
            {
                var dir = LanNotificationService.InboxDirectory;
                Directory.CreateDirectory(dir);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
            catch (Exception e)
            {
                ShowLanToast(FAInfoBarSeverity.Error, e.Message);
            }
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(shareBtn);
        row.Children.Add(folderBtn);
        row.Children.Add(clipBtn);
        row.Children.Add(openBtn);
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = row,
        };
        return Card("E774", Tr("settings.lan_tools"), Tr("settings.lan_tools_desc"), scroll);
    }

    private async Task ShareFilesAsync(Flyout flyout, Control anchor)
    {
        if (!LanNotificationService.IsRunning)
        {
            ShowLanToast(FAInfoBarSeverity.Warning, Tr("settings.lan_need_enabled"));
            return;
        }
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
        {
            return;
        }
        IReadOnlyList<IStorageFile> files;
        try
        {
            files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Tr("settings.lan_share_pick"),
                AllowMultiple = true,
            });
        }
        catch (Exception e)
        {
            ShowLanToast(FAInfoBarSeverity.Error, e.Message);
            return;
        }
        if (files.Count == 0)
        {
            return;
        }
        var paths = new List<string>();
        foreach (var file in files)
        {
            try
            {
                var path = file.Path.LocalPath;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    paths.Add(path);
                }
            }
            catch
            {
                // 非本地文件
            }
        }
        await PresentSharesAsync(paths, flyout, anchor);
    }

    private async Task ShareFolderAsync(Flyout flyout, Control anchor)
    {
        if (!LanNotificationService.IsRunning)
        {
            ShowLanToast(FAInfoBarSeverity.Warning, Tr("settings.lan_need_enabled"));
            return;
        }
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
        {
            return;
        }
        IReadOnlyList<IStorageFolder> folders;
        try
        {
            folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Tr("settings.lan_share_pick_folder"),
                AllowMultiple = false,
            });
        }
        catch (Exception e)
        {
            ShowLanToast(FAInfoBarSeverity.Error, e.Message);
            return;
        }
        if (folders.Count == 0)
        {
            return;
        }
        var paths = new List<string>();
        foreach (var folder in folders)
        {
            try
            {
                var path = folder.Path.LocalPath;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    paths.Add(path);
                }
            }
            catch
            {
                // 非本地目录
            }
        }
        await PresentSharesAsync(paths, flyout, anchor);
    }

    private async Task PresentSharesAsync(IReadOnlyList<string> paths, Flyout flyout, Control anchor)
    {
        IReadOnlyList<LanShareInfo>? shares;
        try
        {
            shares = LanNotificationService.ShareFiles(paths);
        }
        catch (Exception e)
        {
            ShowLanToast(FAInfoBarSeverity.Error, e.Message);
            return;
        }
        if (shares is null)
        {
            ShowLanToast(FAInfoBarSeverity.Warning, Tr("settings.lan_need_enabled"));
            return;
        }
        if (shares.Count == 0)
        {
            ShowLanToast(FAInfoBarSeverity.Warning, Tr("settings.lan_share_empty"));
            return;
        }
        flyout.Content = BuildLanSharesPanel(shares, flyout);
        flyout.ShowAt(anchor);
        ShowLanToast(FAInfoBarSeverity.Success, Tr("settings.lan_share_ok"));
    }

    private Control BuildLanSharesPanel(IReadOnlyList<LanShareInfo> shares, Flyout flyout)
    {
        var stack = new StackPanel { Spacing = 8, Width = 280 };
        stack.Children.Add(new TextBlock { Text = Tr("settings.lan_share_title"), FontSize = 16, FontWeight = FontWeight.SemiBold });
        if (CreateQr(shares[0].Url) is { } bitmap)
        {
            var image = new Image
            {
                Source = bitmap,
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
            stack.Children.Add(image);
        }
        stack.Children.Add(new TextBlock
        {
            Text = Tr("settings.lan_share_qr_desc"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
        });
        foreach (var share in shares.Take(6))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
            var name = new TextBlock
            {
                Text = share.IsDirectory ? share.Name + "/" : share.Name,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(name, 0);
            var copy = new Button
            {
                Content = Tr("settings.lan_copy_short"),
                FontSize = 12,
                Height = 28,
                Padding = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            copy.Click += async (_, _) =>
            {
                try
                {
                    if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                    {
                        await clipboard.SetTextAsync(share.Url);
                        ShowLanToast(FAInfoBarSeverity.Success, Tr("settings.lan_copied"));
                    }
                }
                catch
                {
                    ShowLanToast(FAInfoBarSeverity.Error, Tr("settings.lan_copy_failed"));
                }
            };
            Grid.SetColumn(copy, 1);
            row.Children.Add(name);
            row.Children.Add(copy);
            stack.Children.Add(row);
        }
        if (shares.Count > 6)
        {
            stack.Children.Add(new TextBlock
            {
                Text = string.Format(Tr("settings.lan_share_more"), shares.Count - 6),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.6,
            });
        }
        stack.Children.Add(new TextBlock
        {
            Text = Tr("settings.lan_share_list_hint"),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.55,
        });
        var close = new Button { Content = Tr("settings.lan_close"), MinWidth = 84 };
        close.Click += (_, _) => flyout.Hide();
        stack.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { close },
        });
        return stack;
    }

    private static Button LanActionButton(string glyph, string label, string tip)
    {
        var button = new Button
        {
            Height = 32,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            // 定宽防抖
            MinWidth = 96,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new TextBlock
                    {
                        Text = glyph,
                        FontFamily = Glimpseon.UI.AppIcons.Family,
                        FontSize = 13,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        ToolTip.SetTip(button, tip);
        return button;
    }

    private Control BuildLanQrPanel(string? url, Flyout flyout)
    {
        // 面板宽 236
        var stack = new StackPanel { Spacing = 8, Width = 236 };
        if (string.IsNullOrWhiteSpace(url))
        {
            stack.Children.Add(new TextBlock { Text = Tr("settings.lan_url_empty"), FontSize = 12 });
            return stack;
        }
        stack.Children.Add(new TextBlock
        {
            Text = Tr("settings.lan_qr_title"),
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
        });
        if (CreateQr(url) is { } bitmap)
        {
            var image = new Image
            {
                Source = bitmap,
                // 1:1 像素
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
            stack.Children.Add(image);
        }
        stack.Children.Add(new TextBlock
        {
            Text = Tr("settings.lan_qr_desc"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
        });
        // 编码地址
        stack.Children.Add(new TextBlock
        {
            Text = url,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.45,
        });
        var close = new Button { Content = Tr("settings.lan_close"), MinWidth = 84 };
        close.Click += (_, _) => flyout.Hide();
        stack.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { close },
        });
        return stack;
    }

    private static Bitmap? CreateQr(string url)
    {
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
            // 整数模块
            var modules = Math.Max(1, data.ModuleMatrix.Count);
            var pixelsPerModule = Math.Max(2, 200 / modules);
            var png = new PngByteQRCode(data).GetGraphic(pixelsPerModule);
            using var stream = new MemoryStream(png);
            return new Bitmap(stream);
        }
        catch (Exception e)
        {
            Log.Warning($"[局域网通知] 二维码生成失败: {e.Message}");
            return null;
        }
    }

    private static Control CardSwitch(string hexIcon, string header, string description, ConfigItem<bool> item)
    {
        var toggle = new ToggleSwitch { IsChecked = item.Value, OnContent = null, OffContent = null };
        toggle.IsCheckedChanged += (_, _) => item.Value = toggle.IsChecked == true;
        item.ValueChanged += v => Dispatcher.UIThread.Post(() =>
        {
            if (toggle.IsChecked != v)
            {
                toggle.IsChecked = v;
            }
        });
        return Card(hexIcon, header, description, toggle);
    }

    /// <summary>小数数值卡片</summary>
    private static Control CardSpin(FASymbol icon, string header, string description, ConfigItem<double> item, double min, double max, double increment, string format = "0.0") =>
        CardSpin(HexOf(icon), header, description, item, min, max, increment, format);

    /// <summary>小数数值卡片 码位直引</summary>
    private static Control CardSpin(string hexIcon, string header, string description, ConfigItem<double> item, double min, double max, double increment, string format = "0.0")
    {
        var num = new NumericUpDown
        {
            Value = (decimal)item.Value,
            Minimum = (decimal)min,
            Maximum = (decimal)max,
            Increment = (decimal)increment,
            FormatString = format,
            Width = 150,
        };
        num.ValueChanged += (_, e) => item.Value = (double)(e.NewValue ?? 0);
        item.ValueChanged += v => Dispatcher.UIThread.Post(() =>
        {
            if ((double)(num.Value ?? 0) != v)
            {
                num.Value = (decimal)v;
            }
        });
        return Card(hexIcon, header, description, num);
    }

    /// <summary>整数数值卡片 码位直引</summary>
    private static Control CardSpin(string hexIcon, string header, string description, ConfigItem<int> item, double min, double max)
    {
        var num = new NumericUpDown
        {
            Value = item.Value,
            Minimum = (decimal)min,
            Maximum = (decimal)max,
            Increment = 1,
            Width = 150,
            FormatString = "0",
        };
        num.ValueChanged += (_, e) => item.Value = (int)(e.NewValue ?? 0);
        item.ValueChanged += v => Dispatcher.UIThread.Post(() =>
        {
            if ((int)(num.Value ?? 0) != v)
            {
                num.Value = v;
            }
        });
        return Card(hexIcon, header, description, num);
    }

    // 页容器
    private static StackPanel MakePageStack() => new()
    {
        Margin = new Thickness(12, 0, 18, 32),
        MaxWidth = 960,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Top,
    };

    // 页标题
    private static TextBlock PageTitle(string text) => new()
    {
        Text = text,
        FontSize = 28,
        FontWeight = FontWeight.Normal,
        Margin = new Thickness(12, 20, 18, 12),
    };

    // 页头 + 滚动
    private static Control Page(string title, Control content)
    {
        var scroll = new ScrollViewer { Content = content };
        // 进页回到顶部
        scroll.AttachedToVisualTree += (_, _) =>
            Dispatcher.UIThread.Post(() => scroll.Offset = default, DispatcherPriority.Background);
        Grid.SetRow(scroll, 1);
        return new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Children =
            {
                PageTitle(title),
                scroll,
            },
        };
    }

    /// <summary>页内提示条</summary>
    private static void Info(Panel host, FAInfoBarSeverity severity, string message, bool persist = false)
    {
        // 同文案去重
        foreach (var old in host.Children.OfType<FAInfoBar>().ToList())
        {
            if (old.Message == message)
            {
                old.IsOpen = false;
                host.Children.Remove(old);
            }
        }
        var bar = new FAInfoBar
        {
            IsOpen = true,
            IsClosable = true,
            Severity = severity,
            Message = message,
            Margin = new Thickness(0, 0, 0, 8),
        };
        host.Children.Insert(0, bar);
        if (persist)
        {
            return;
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            bar.IsOpen = false;
            host.Children.Remove(bar);
        };
        timer.Start();
    }

    // 单槽提示
    private void ShowLanToast(FAInfoBarSeverity severity, string title)
    {
        if (_toastHost is null)
        {
            return;
        }
        _toastTimer?.Stop();
        if (_toast is not null)
        {
            _toastHost.Children.Remove(_toast);
            _toast = null;
        }
        var bar = new FAInfoBar
        {
            Severity = severity,
            Title = title,
            IsOpen = true,
            IsClosable = false,
            MinWidth = 180,
            MaxWidth = 380,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _toastHost.Children.Add(bar);
        _toast = bar;
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer?.Stop();
            if (!ReferenceEquals(_toast, bar))
            {
                return;
            }
            bar.IsOpen = false;
            _toastHost.Children.Remove(bar);
            _toast = null;
        };
        _toastTimer.Start();
    }

    // 就地反馈
    private static void FlashCopied(Button button)
    {
        if (button.Tag is "copied")
        {
            return;
        }
        var panel = button.Content as StackPanel;
        var glyph = panel?.Children.OfType<TextBlock>().FirstOrDefault();
        var label = panel?.Children.OfType<TextBlock>().LastOrDefault();
        var oldContent = button.Content as string;
        var oldGlyph = glyph?.Text;
        var oldLabel = label?.Text;
        button.Tag = "copied";
        if (glyph is not null)
        {
            glyph.Text = AppIcons.Check;
        }
        if (label is not null)
        {
            label.Text = Tr("settings.lan_copied");
        }
        if (oldContent is not null)
        {
            button.Content = Tr("settings.lan_copied");
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (glyph is not null && oldGlyph is not null)
            {
                glyph.Text = oldGlyph;
            }
            if (label is not null && oldLabel is not null)
            {
                label.Text = oldLabel;
            }
            if (oldContent is not null)
            {
                button.Content = oldContent;
            }
            button.Tag = null;
        };
        timer.Start();
    }

    private static Color ParseColor(string? text) => TryParseColor(text, out var c) ? c : Colors.Gray;

    private static bool TryParseColor(string? text, out Color color)
    {
        if (!string.IsNullOrWhiteSpace(text) && Color.TryParse(text.Trim(), out color))
        {
            return true;
        }
        color = Colors.Gray;
        return false;
    }

    // 各子页

    private void BuildPages()
    {
        _buildVersion++;
        _pages.Clear();
    }

    // 按需构建设置页
    private Control? GetPage(string tag)
    {
        if (_pages.TryGetValue(tag, out var cached))
        {
            return cached;
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var deferred = new List<Action>();
        Control? page = tag switch
        {
            "general" => Page(Tr("settings.general"), BuildGeneralPage(deferred)),
            "notify" => Page(Tr("navigation.notification"), BuildNotifyPage()),
            "time" => Page(Tr("settings.time"), BuildTimePage(deferred)),
            "appearance" => Page(Tr("settings.appearance"), BuildAppearancePage(deferred)),
            "weather" => Page(Tr("settings.weather"), BuildWeatherPage(deferred)),
            "ai" => Page(Tr("settings.ai.title"), BuildAiPage()),
            "maintenance" => Page(Tr("settings.maintenance"), BuildMaintenancePage(deferred)),
            "plugins" => BuildPluginsPage(deferred),
            _ => null,
        };
        if (page is null)
        {
            return null;
        }
        _pages[tag] = page;
        if (deferred.Count > 0)
        {
            RunChunks(tag, page, deferred);
        }
        GlimpseonMain.JankLog($"[JANK] SettingsPage({tag}) {watch.ElapsedMilliseconds}ms");
        return page;
    }

    /// <summary>直达页面</summary>
    public void ShowPage(string tag)
    {
        var retries = 0;
        void Apply()
        {
            if (_closed)
            {
                return;
            }
            if (_navFrame is not { IsLoaded: true })
            {
                // 等待导航就绪
                if (retries++ < 120)
                {
                    DispatcherTimer.RunOnce(Apply, TimeSpan.FromMilliseconds(25), DispatcherPriority.Background);
                }
                return;
            }
            var page = GetPage(tag);
            if (page is null)
            {
                return;
            }
            _initialNavDone = true;
            _currentTag = tag;
            _navFrame.NavigateFromObject(page, new FAFrameNavigationOptions());
            var item = Nav.MenuItems.Concat(Nav.FooterMenuItems)
                .OfType<FANavigationViewItem>()
                .FirstOrDefault(i => (i.Tag as string) == tag);
            if (item is not null && !ReferenceEquals(Nav.SelectedItem, item))
            {
                Nav.SelectedItem = item;
            }
        }
        Dispatcher.UIThread.Post(Apply, DispatcherPriority.Background);
    }

    /// <summary>直达插件</summary>
    public void ShowInstalledPlugin(string? pluginId)
    {
        var retries = 0;
        void Apply()
        {
            if (_closed)
            {
                return;
            }
            if (_pluginsTabStrip is null || _pluginsInstalledTab is null)
            {
                // 未就绪重试
                if (retries++ < 120)
                {
                    DispatcherTimer.RunOnce(Apply, TimeSpan.FromMilliseconds(25), DispatcherPriority.Background);
                }
                return;
            }
            _pluginsTabStrip.SelectedItem = _pluginsInstalledTab;
            if (!string.IsNullOrEmpty(pluginId) && PluginCatalog.Find(pluginId) is { } info)
            {
                SelectLocalPlugin(info);
            }
        }
        if (!_closed)
        {
            GetPage("plugins");
        }
        Dispatcher.UIThread.Post(Apply, DispatcherPriority.Background);
    }

    /// <summary>重建页面</summary>
    private void RebuildPages()
    {
        BuildPages();
        if (_navFrame is not null && GetPage(_currentTag) is { } page)
        {
            _navFrame.NavigateFromObject(page, new FAFrameNavigationOptions());
        }
    }

    /// <summary>
    /// 配置重置/导入后广播全部配置
    /// </summary>
    private void ApplyConfigToAllUi()
    {
        RebuildPages();
        var suppressed = AppUtils.RestartPromptSuppressed;
        AppUtils.RestartPromptSuppressed = true;
        try
        {
            Config.BroadcastAll();
        }
        finally
        {
            AppUtils.RestartPromptSuppressed = suppressed;
        }
        // 强调色/主题不是纯 ValueChanged 驱动, 这里再确保一次
        Common.ApplyAccentColor(Common.ParseAccentColor(Config.ThemeColor.Value));
        Log.Info("[设置] 配置已下发到全部界面");
    }

    // 通用

    private Control BuildGeneralPage(List<Action> steps)
    {
        var stack = MakePageStack();
        steps.AddRange(new Action[]
        {
            () =>
            {
                stack.Children.Add(SectionHeader(AppIcons.Power, Tr("settings.group_startup"), true));
                stack.Children.Add(CardSwitch(FASymbol.Play, Tr("wizard.auto_start"), Tr("wizard.auto_start_desc"), Config.AutoStart));
            },
            () =>
            {
                stack.Children.Add(CardSwitch(FASymbol.View, Tr("wizard.auto_open_idle"), Tr("wizard.auto_open_idle_desc"), Config.AutoOpenOnIdle));
            },
            () =>
            {
                stack.Children.Add(CardSpin("E823", Tr("settings.idle_minutes"), Tr("settings.idle_minutes_desc"), Config.IdleMinutes, 1, 60));
            },
            () =>
            {
                stack.Children.Add(CardSwitch("E1D9", Tr("wizard.auto_open_maximize"), Tr("wizard.auto_open_maximize_desc"), Config.AutoOpenMaximize));
            },
            () =>
            {
                stack.Children.Add(CardCombo(FASymbol.Cancel, Tr("settings.close_action"), Tr("settings.close_action_desc"), Config.CloseAction,
                    new (string, string)[]
                    {
                        (Tr("settings.minimize_to_tray"), "minimize"),
                        (Tr("settings.close_directly"), "close"),
                    }));
            },
            () =>
            {
                stack.Children.Add(SectionHeader(AppIcons.Settings, Tr("settings.group_ui")));
            },
            () =>
            {
                stack.Children.Add(CardCombo(FASymbol.World, Tr("settings.language"), Tr("settings.language_desc"), Config.Language,
                    new (string, LanguageOption)[]
                    {
                        (Tr("settings.lang_zh_cn"), LanguageOption.ChineseSimplified),
                        (Tr("settings.lang_zh_tw"), LanguageOption.ChineseTraditional),
                        ("English", LanguageOption.English),
                        ("Auto", LanguageOption.Auto),
                    }));
            },
            () =>
            {
                stack.Children.Add(CardSwitch(FASymbol.SlideShow, Tr("settings.writing_freeze"), Tr("settings.writing_freeze_desc"), Config.WritingFreeze));
            },
            () =>
            {
                stack.Children.Add(SectionHeader(AppIcons.Document, Tr("settings.group_content")));
            },
            () =>
            {
                stack.Children.Add(CardCombo(FASymbol.Shuffle, Tr("settings.content.rotate"), Tr("settings.content.rotate_desc"), Config.ContentPackRotate,
                    new (string, string)[]
                    {
                        (Tr("settings.content.rotate_schedule"), "schedule"),
                        (Tr("settings.content.rotate_10"), "10分钟"),
                        (Tr("settings.content.rotate_20"), "20分钟"),
                        (Tr("settings.content.rotate_30"), "30分钟"),
                    }));
            },
        });
        return stack;
    }

    // 通知页
    private Control BuildNotifyPage()
    {
        var stack = MakePageStack();

        stack.Children.Add(SectionHeader(AppIcons.Bell, Tr("settings.notify_group_onscreen"), true));
        stack.Children.Add(CardCombo("E7E8", Tr("settings.notify_corner_mode"), Tr("settings.notify_corner_mode_desc"), Config.NotificationCornerMode,
            new (string, string)[]
            {
                (Tr("settings.notify_corner_system"), "system"),
                (Tr("settings.notify_corner_builtin"), "builtin"),
            }));
        stack.Children.Add(CardSpin("E8A1", Tr("settings.notify_max"), Tr("settings.notify_max_desc"),
            Config.NotificationMaxActive, 1, 8));
        stack.Children.Add(CardSpin("E7BA", Tr("settings.notify_rate"), Tr("settings.notify_rate_desc"),
            Config.NotificationSourceRateLimit, 0, 200));
        stack.Children.Add(CardSwitch(FASymbol.Alert, Tr("settings.notify_board"), Tr("settings.notify_board_desc"),
            Config.NotificationSyncBoard));

        stack.Children.Add(SectionHeader(AppIcons.Globe, Tr("settings.lan_notify")));
        stack.Children.Add(CardSwitch("E774", Tr("settings.lan_notify_switch"), Tr("settings.lan_notify_desc"),
            Config.LanNotifyEnabled));
        stack.Children.Add(CardSpin("E774", Tr("settings.lan_port"), Tr("settings.lan_port_desc"),
            Config.LanNotifyPort, 1024, 65535));
        stack.Children.Add(BuildLanAddressCard());
        stack.Children.Add(BuildLanToolsCard());
        stack.Children.Add(BuildSystemDndCard());

        return stack;
    }

    private Control BuildSystemDndCard()
    {
        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Opacity = 0.75 };
        var button = LanActionButton("\uE708", Tr("settings.dnd_turn_off"), Tr("settings.dnd_turn_off_tip"));
        var checking = false;
        async Task SyncAsync()
        {
            if (checking)
            {
                return;
            }
            checking = true;
            try
            {
                var profile = await Task.Run(SystemDnd.ReadActiveProfile);
                var active = SystemDnd.IsRestricted(profile);
                status.Text = active ? Tr("settings.dnd_on") : Tr("settings.dnd_off");
                button.IsEnabled = active;
            }
            finally
            {
                checking = false;
            }
        }
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            var result = await Task.Run(SystemDnd.TurnOff);
            await SyncAsync();
            if (!result.Ok)
            {
                ShowLanToast(FAInfoBarSeverity.Error, Tr("settings.dnd_off_failed"));
            }
            else if (!result.WasActive)
            {
                ShowLanToast(FAInfoBarSeverity.Informational, Tr("settings.dnd_off_inactive"));
            }
            else if (result.StillActive)
            {
                ShowLanToast(FAInfoBarSeverity.Warning, Tr("settings.dnd_still_active"));
            }
            else
            {
                ShowLanToast(FAInfoBarSeverity.Success, Tr("settings.dnd_off_ok"));
            }
        };
        _ = SyncAsync();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => _ = SyncAsync();
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { status, button },
        };
        var card = Card("E708", Tr("settings.dnd_title"), Tr("settings.dnd_desc"), row);
        card.AttachedToVisualTree += (_, _) => timer.Start();
        card.DetachedFromVisualTree += (_, _) => timer.Stop();
        return card;
    }

    /// <summary>开学日期</summary>
    private Control BuildStartDateCard()
    {
        var masterName = Config.ScheduleProfile.Value;
        var picker = new CalendarDatePicker
        {
            Width = 180,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            PlaceholderText = Tr("settings.week_start_pick"),
        };
        var hint = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        var note = new TextBlock
        {
            Text = Tr("settings.week_start_where"),
            FontSize = 11.5,
            Opacity = 0.55,
            TextWrapping = TextWrapping.Wrap,
        };
        var syncing = false;

        void UpdateHint(ScheduleProfile master)
        {
            var today = DateOnly.FromDateTime(AppUtils.PreciseNow());
            var week = ScheduleRules.GetWeekNumber(today, master.WeekStart);
            if (week is > 0)
            {
                var parity = ScheduleRules.WeekParity(master, today) switch
                {
                    "odd" => AppUtils.Tr("schedule.week_mode_single"),
                    "even" => AppUtils.Tr("schedule.week_mode_double"),
                    _ => null,
                };
                hint.Text = parity is null
                    ? AppUtils.Tr("settings.week_start_now", ("week", week.Value))
                    : AppUtils.Tr("settings.week_start_now_parity", ("week", week.Value), ("parity", parity));
            }
            else
            {
                hint.Text = Tr("settings.week_start_unset");
            }
        }

        void Load()
        {
            var master = ScheduleStore.LoadMaster(masterName);
            syncing = true;
            picker.SelectedDate = DateOnly.TryParse(master.WeekStart, out var picked)
                ? picked.ToDateTime(TimeOnly.MinValue)
                : null;
            syncing = false;
            UpdateHint(master);
        }

        picker.SelectedDateChanged += (_, _) =>
        {
            if (syncing || picker.SelectedDate is not { } value)
            {
                return;
            }
            var master = ScheduleStore.LoadMaster(masterName);
            master.WeekStart = DateOnly.FromDateTime(value).ToString("yyyy-MM-dd");
            // 单双周仅由日期决定
            master.WeekOffsets.Clear();
            master.Save();
            Log.Info($"[设置] 开学日期: {masterName} {master.WeekStart}");
            UpdateHint(master);
        };

        Load();
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { picker, hint },
        };
        var panel = new StackPanel
        {
            Spacing = 4,
            Children = { row, note },
        };
        return Card(FASymbol.Calendar, Tr("settings.week_start"), Tr("settings.week_start_desc"), panel);
    }

    // 时间

    private Control BuildTimePage(List<Action> steps)
    {
        var stack = MakePageStack();
        stack.Children.Add(SectionHeader(AppIcons.Clock, Tr("settings.group_clock"), true));
        stack.Children.Add(CardSwitch(FASymbol.Calendar, Tr("settings.use_precise_time"), Tr("settings.use_precise_time_desc"), Config.UsePreciseTime));

        // 同步状态
        var statusText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 };
        void UpdateStatus()
        {
            statusText.Text = string.IsNullOrEmpty(Config.LastSyncTime.Value)
                ? Tr("settings.precise_time_not_synced")
                : AppUtils.Tr("settings.precise_time_synced_at", ("time", Config.LastSyncTime.Value));
        }
        UpdateStatus();
        Config.LastSyncTime.ValueChanged += _ => Dispatcher.UIThread.Post(UpdateStatus);

        var syncBtn = new Button { Content = Tr("settings.precise_time_sync_now"), MinWidth = 110 };
        syncBtn.Click += (_, _) =>
        {
            syncBtn.IsEnabled = false;
            syncBtn.Content = Tr("settings.precise_time_syncing");
            var server = Config.TimeServer.Value;
            Task.Run(() =>
            {
                var ok = AppUtils.SyncNtp(server);
                Dispatcher.UIThread.Post(() =>
                {
                    syncBtn.IsEnabled = true;
                    syncBtn.Content = Tr("settings.precise_time_sync_now");
                    if (ok && AppUtils.LastSyncTime is { } t)
                    {
                        Config.LastSyncTime.Value = t.ToString("HH:mm:ss");
                        Info(stack, FAInfoBarSeverity.Success,
                            AppUtils.Tr("settings.precise_time_sync_success", ("time", t.ToString("HH:mm:ss"))));
                    }
                    else
                    {
                        Info(stack, FAInfoBarSeverity.Error, Tr("settings.precise_time_sync_failed"));
                    }
                    UpdateStatus();
                });
            });
        };
        var syncRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children = { statusText, syncBtn },
        };
        stack.Children.Add(Card(FASymbol.Sync, Tr("settings.time_sync_status"), Tr("settings.time_sync_status_desc"), syncRow));

        stack.Children.Add(CardSpin(FASymbol.Zoom, Tr("settings.time_offset"), Tr("settings.time_offset_desc"), Config.TimeOffset, -9999, 9999));

        // 自动偏移
        var autoToggle = new ToggleSwitch { IsChecked = Config.AutoTimeOffsetEnabled.Value, OnContent = null, OffContent = null };
        autoToggle.IsCheckedChanged += (_, _) => Config.AutoTimeOffsetEnabled.Value = autoToggle.IsChecked == true;
        var inc = new NumericUpDown
        {
            Value = Config.AutoTimeOffsetIncrement.Value,
            Minimum = -9999,
            Maximum = 9999,
            Increment = 1,
            Width = 130,
            FormatString = "0",
        };
        inc.ValueChanged += (_, e) => Config.AutoTimeOffsetIncrement.Value = (int)(e.NewValue ?? 0);
        var autoRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children = { autoToggle, inc },
        };
        var autoCard = Card(FASymbol.Add, Tr("settings.auto_time_offset"), Tr("settings.auto_time_offset_desc"), autoRow);

        stack.Children.Add(Fold(Tr("settings.fold_advanced"),
            CardText("E774", Tr("settings.time_server"), Tr("settings.time_server_desc"), Config.TimeServer),
            autoCard));

        steps.Add(() =>
        {
            stack.Children.Add(SectionHeader(AppIcons.Calendar, Tr("settings.group_course")));
            stack.Children.Add(BuildStartDateCard());
        });
        return stack;
    }

    // 外观

    /// <summary>卡片外观预设</summary>
    private sealed record SkinPreset(string NameKey, string DescKey, int Opacity, int Radius, int Shadow, int Blur, int Border, int Material = 0);

    private static readonly SkinPreset[] Skins =
    {
        // 每套一材质
        // 磨砂
        new("settings.skin.glass", "settings.skin.glass_desc", 100, 20, 1, 20, 1),
        // 深空
        new("settings.skin.instrument", "settings.skin.instrument_desc", 74, 22, 1, 0, 1),
        // 玻璃
        new("settings.skin.liquid_glass", "settings.skin.liquid_glass_desc", 55, 20, 1, 0, 1, 1),
        // 亚克力
        new("settings.skin.acrylic", "settings.skin.acrylic_desc", 55, 20, 1, 0, 1, 2),
    };

    private Control BuildAppearancePage(List<Action> steps)
    {
        var stack = MakePageStack();
        Control? themeColorCard = null;
        Control? themePaletteCard = null;
        void SyncThemeSource()
        {
            var wallpaper = ThemeColorService.IsWallpaperSource;
            if (themeColorCard is not null)
            {
                themeColorCard.IsVisible = !wallpaper;
            }
            if (themePaletteCard is not null)
            {
                themePaletteCard.IsVisible = wallpaper;
            }
        }
        void OnThemeSourceChanged(string _) => Dispatcher.UIThread.Post(SyncThemeSource);
        Config.ThemeColorSource.ValueChanged += OnThemeSourceChanged;
        stack.DetachedFromVisualTree += (_, _) => Config.ThemeColorSource.ValueChanged -= OnThemeSourceChanged;

        Control? blurCard = null;
        Control? scrimCard = null;
        Control? strengthCard = null;
        void SyncGlass()
        {
            var material = Math.Clamp(Config.ComponentCardMaterial.Value, 0, 2);
            if (blurCard is not null)
            {
                blurCard.IsVisible = material == 0;
            }
            if (scrimCard is not null)
            {
                scrimCard.IsVisible = material > 0;
            }
            if (strengthCard is not null)
            {
                strengthCard.IsVisible = material > 0 && Config.GlassScrimMode.Value != 3;
            }
        }
        void OnMaterialChanged(int _) => Dispatcher.UIThread.Post(SyncGlass);
        void OnScrimChanged(int _) => Dispatcher.UIThread.Post(SyncGlass);
        Config.ComponentCardMaterial.ValueChanged += OnMaterialChanged;
        Config.GlassScrimMode.ValueChanged += OnScrimChanged;
        stack.DetachedFromVisualTree += (_, _) =>
        {
            Config.ComponentCardMaterial.ValueChanged -= OnMaterialChanged;
            Config.GlassScrimMode.ValueChanged -= OnScrimChanged;
        };

        steps.Add(() =>
        {
            stack.Children.Add(SectionHeader(AppIcons.Moon, Tr("settings.group_theme"), true));
            stack.Children.Add(CardCombo("E708", Tr("wizard.theme_mode"), Tr("wizard.theme_mode_desc"), Config.ThemeMode,
                new (string, ThemeMode)[]
                {
                    (Tr("wizard.theme_light"), ThemeMode.Light),
                    (Tr("wizard.theme_dark"), ThemeMode.Dark),
                    (Tr("wizard.theme_system"), ThemeMode.Auto),
                }));
        });
        steps.Add(() =>
        {
            stack.Children.Add(CardCombo("E790", Tr("settings.theme_color_source"), Tr("settings.theme_color_source_desc"), Config.ThemeColorSource,
                new (string, string)[]
                {
                    (Tr("settings.theme_color_custom"), ThemeColorService.SourceCustom),
                    (Tr("settings.theme_color_wallpaper"), ThemeColorService.SourceWallpaper),
                }));
        });
        steps.Add(() =>
        {
            themeColorCard = CardColor("E790", Tr("wizard.primary_color"), Tr("wizard.primary_color_desc"), Config.ThemeColor);
            SyncThemeSource();
            stack.Children.Add(themeColorCard);
        });
        steps.Add(() =>
        {
            themePaletteCard = BuildThemePaletteCard();
            SyncThemeSource();
            stack.Children.Add(themePaletteCard);
        });

        Control? skinPicker = null;
        steps.Add(() =>
        {
            stack.Children.Add(SectionHeader(AppIcons.Color, Tr("settings.skin.title")));
            stack.Children.Add(Note(Tr("settings.skin.desc")));
            if (skinPicker is not null)
            {
                stack.Children.Add(skinPicker);
            }
        });
        skinPicker = BuildSkinPicker(steps);

        steps.Add(() =>
        {
            stack.Children.Add(SectionHeader(AppIcons.Page, Tr("settings.card_group")));
            stack.Children.Add(CardSpin(FASymbol.Crop, Tr("settings.grid.component_card_radius"), Tr("settings.grid.component_card_radius_desc"), Config.ComponentCardRadius, 0, 29));
            stack.Children.Add(CardSpin("E793", Tr("settings.grid.component_card_opacity"), Tr("settings.grid.component_card_opacity_desc"), Config.ComponentCardOpacity, 0, 100));
        });
        steps.Add(() =>
        {
            blurCard = CardSpin(FASymbol.View, Tr("settings.card_blur"), Tr("settings.card_blur_desc"), Config.ComponentCardBlur, 0, 40);
            scrimCard = CardCombo("E8EC", Tr("settings.glass_scrim"), Tr("settings.glass_scrim_desc"), Config.GlassScrimMode,
                new (string, int)[]
                {
                    (Tr("settings.glass_scrim_auto"), 0),
                    (Tr("settings.glass_scrim_light"), 1),
                    (Tr("settings.glass_scrim_dark"), 2),
                    (Tr("settings.glass_scrim_off"), 3),
                });
            SyncGlass();
            stack.Children.Add(blurCard);
            stack.Children.Add(scrimCard);
        });
        steps.Add(() =>
        {
            strengthCard = CardSpin("E8D2", Tr("settings.glass_scrim_strength"), Tr("settings.glass_scrim_strength_desc"), Config.GlassScrimStrength, 0, 60);
            SyncGlass();
            stack.Children.Add(strengthCard);
        });
        steps.Add(() =>
        {
            stack.Children.Add(Fold(Tr("settings.fold_detail"),
                CardCombo("E794", Tr("settings.card_shadow"), Tr("settings.card_shadow_desc"), Config.ComponentCardShadow,
                    new (string, int)[]
                    {
                        (Tr("settings.shadow_soft"), 1),
                        (Tr("settings.shadow_hard"), 2),
                        (Tr("settings.off"), 0),
                    }),
                CardCombo(FASymbol.Crop, Tr("settings.card_border"), Tr("settings.card_border_desc"), Config.ComponentCardBorder,
                    new (string, int)[]
                    {
                        (Tr("settings.border_thin"), 1),
                        (Tr("settings.border_strong"), 2),
                        (Tr("settings.border_glow"), 3),
                        (Tr("settings.border_twin"), 4),
                        (Tr("settings.off"), 0),
                    })));
        });

        var gridSection = new StackPanel();
        steps.Add(() =>
        {
            stack.Children.Add(SectionHeader(AppIcons.Grid, Tr("settings.grid.title")));
            stack.Children.Add(gridSection);
        });
        AddGridSectionSteps(gridSection, steps);
        return stack;
    }

    // 页内说明小字
    private static TextBlock Note(string text) => new()
    {
        Text = text,
        FontSize = 12.5,
        LineHeight = 19,
        Opacity = 0.62,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(2, 0, 0, 12),
    };

    // 调色板卡片
    private Control BuildThemePaletteCard()
    {
        var swatches = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var empty = new TextBlock
        {
            Text = Tr("settings.theme_palette_empty"),
            FontSize = 12,
            Opacity = 0.68,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var refresh = new Button
        {
            Content = Tr("settings.theme_palette_refresh"),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var host = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { swatches, empty, refresh },
        };

        void Render()
        {
            swatches.Children.Clear();
            var palette = ThemeColorService.GetPalette();
            empty.IsVisible = palette.Count == 0;
            swatches.IsVisible = palette.Count > 0;
            var selected = Math.Clamp(Config.ThemeColorPaletteIndex.Value, 0, Math.Max(0, palette.Count - 1));
            for (var i = 0; i < palette.Count; i++)
            {
                var index = i;
                var color = palette[i];
                var isSelected = i == selected;
                var swatch = new Border
                {
                    Width = 34,
                    Height = 34,
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(color),
                };
                // 选中白描边 置于色块外
                var frame = new Border
                {
                    Padding = new Thickness(3),
                    CornerRadius = new CornerRadius(11),
                    BorderThickness = new Thickness(2),
                    BorderBrush = isSelected ? new SolidColorBrush(Colors.White) : Brushes.Transparent,
                    Child = swatch,
                };
                var button = new Button
                {
                    Padding = new Thickness(0),
                    MinWidth = 0,
                    MinHeight = 0,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Content = frame,
                };
                ToolTip.SetTip(button, ToHex(color));
                button.Click += (_, _) => Config.ThemeColorPaletteIndex.Value = index;
                swatches.Children.Add(button);
            }
        }

        async void RefreshPalette()
        {
            refresh.IsEnabled = false;
            var oldContent = refresh.Content;
            refresh.Content = Tr("settings.theme_palette_refreshing");
            try
            {
                await ThemeColorService.RefreshAsync();
            }
            catch (Exception e)
            {
                Log.Warning($"[设置] 主题色提取失败: {e.Message}");
            }
            finally
            {
                refresh.Content = oldContent;
                refresh.IsEnabled = true;
            }
        }

        refresh.Click += (_, _) => RefreshPalette();
        void OnPaletteChanged(string _) => Dispatcher.UIThread.Post(Render);
        void OnPaletteIndexChanged(int _) => Dispatcher.UIThread.Post(Render);
        Config.ThemeColorPalette.ValueChanged += OnPaletteChanged;
        Config.ThemeColorPaletteIndex.ValueChanged += OnPaletteIndexChanged;

        var card = Card("E790", Tr("settings.theme_palette"), Tr("settings.theme_palette_desc"), host);
        card.DetachedFromVisualTree += (_, _) =>
        {
            Config.ThemeColorPalette.ValueChanged -= OnPaletteChanged;
            Config.ThemeColorPaletteIndex.ValueChanged -= OnPaletteIndexChanged;
        };
        Render();
        return card;
    }

    // 网格
    private void AddGridSectionSteps(StackPanel panel, List<Action> steps)
    {
        GridPreviewControl? gridPreview = null;
        CornerRadiusPreviewControl? radiusPreview = null;
        steps.Add(() =>
        {
            gridPreview = new GridPreviewControl
            {
                ShortSideCells = Config.GridShortSideCells.Value,
                InsetPercent = Config.GridInsetPercent.Value,
            };
            radiusPreview = new CornerRadiusPreviewControl
            {
                CardRadius = Config.ComponentCardRadius.Value,
                CardOpacity = Config.ComponentCardOpacity.Value,
            };
            var gridItem = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    gridPreview,
                    new TextBlock { Text = Tr("settings.grid.preview"), FontSize = 12, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center },
                },
            };
            var cardItem = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    radiusPreview,
                    new TextBlock { Text = Tr("settings.grid.cornerRadius_preview"), FontSize = 12, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center },
                },
            };
            var previewRow = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto,*,Auto,*"), Margin = new Thickness(0, 2, 0, 10) };
            Grid.SetColumn(gridItem, 1);
            Grid.SetColumn(cardItem, 3);
            previewRow.Children.Add(gridItem);
            previewRow.Children.Add(cardItem);
            panel.Children.Add(previewRow);
        });
        steps.Add(() =>
        {
            if (gridPreview is null || radiusPreview is null)
            {
                return;
            }
            var gp = gridPreview;
            var rp = radiusPreview;
            void OnCells(int v) => Dispatcher.UIThread.Post(() => gp.ShortSideCells = v);
            void OnInset(int v) => Dispatcher.UIThread.Post(() => gp.InsetPercent = v);
            void OnRadius(int v) => Dispatcher.UIThread.Post(() => rp.CardRadius = v);
            void OnOpacity(int v) => Dispatcher.UIThread.Post(() => rp.CardOpacity = v);
            Config.GridShortSideCells.ValueChanged += OnCells;
            Config.GridInsetPercent.ValueChanged += OnInset;
            Config.ComponentCardRadius.ValueChanged += OnRadius;
            Config.ComponentCardOpacity.ValueChanged += OnOpacity;
            panel.DetachedFromVisualTree += (_, _) =>
            {
                Config.GridShortSideCells.ValueChanged -= OnCells;
                Config.GridInsetPercent.ValueChanged -= OnInset;
                Config.ComponentCardRadius.ValueChanged -= OnRadius;
                Config.ComponentCardOpacity.ValueChanged -= OnOpacity;
            };

            panel.Children.Add(Fold(Tr("settings.fold_advanced"),
                CardSpin(FASymbol.ViewAll, Tr("settings.grid.short_side_cells"), Tr("settings.grid.short_side_cells_desc"), Config.GridShortSideCells, 6, 96),
                CardSpin(FASymbol.AllApps, Tr("settings.grid.inset_percent"), Tr("settings.grid.inset_percent_desc"), Config.GridInsetPercent, 0, 30)));
        });
    }

    // 三列预设卡
    private Control BuildSkinPicker(List<Action> steps)
    {
        const int columns = 3;
        var rows = (Skins.Length + columns - 1) / columns;
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 16, Margin = new Thickness(0, 0, 0, 8) };
        for (var c = 0; c < columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        }
        for (var r = 0; r < rows; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }
        var accent = ParseColor(Config.ThemeColor.Value);
        var lightMode = !ThemeSense.IsDark(this);
        var darkInk = Color.FromRgb(26, 28, 32);
        var lightInk = Color.FromRgb(232, 236, 239);
        var hosts = new Border[Skins.Length];
        var checks = new Border[Skins.Length];
        const int batch = 2;
        for (var start = 0; start < Skins.Length; start += batch)
        {
            var from = start;
            steps.Add(() =>
            {
                var end = Math.Min(Skins.Length, from + batch);
                for (var i = from; i < end; i++)
                {
                    var skin = Skins[i];
                    // 字色随卡面
                    var lightCard = skin.Material > 0 ? lightMode : skin.Blur <= 0 && lightMode;
                    var previewFg = lightCard ? darkInk : lightInk;

                    // 迷你卡样例
                    var topRow = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto") };
                    topRow.Children.Add(new Border
                    {
                        Width = 5,
                        Height = 5,
                        CornerRadius = new CornerRadius(2.5),
                        Background = new SolidColorBrush(accent),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    var caption = new TextBlock
                    {
                        Text = Tr("settings.skin.preview"),
                        FontSize = 9,
                        Foreground = new SolidColorBrush(previewFg, 0.5),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(6, 0, 0, 0),
                    };
                    Grid.SetColumn(caption, 1);
                    topRow.Children.Add(caption);

                    var time = new TextBlock
                    {
                        Text = "20:41",
                        FontSize = 28,
                        FontWeight = FontWeight.SemiBold,
                        LetterSpacing = -0.8,
                        Foreground = new SolidColorBrush(previewFg),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 2, 0, 0),
                    };
                    Grid.SetRow(time, 1);

                    var foot = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    foot.Children.Add(new Border
                    {
                        Width = 18,
                        Height = 3,
                        CornerRadius = new CornerRadius(1.5),
                        Background = new SolidColorBrush(accent),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    foot.Children.Add(new TextBlock
                    {
                        Text = Tr("settings.skin.preview_date"),
                        FontSize = 9.5,
                        Foreground = new SolidColorBrush(previewFg, 0.55),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    Grid.SetRow(foot, 2);

                    var content = new Grid
                    {
                        Margin = new Thickness(13, 10, 13, 12),
                        RowDefinitions = Avalonia.Controls.RowDefinitions.Parse("Auto,*,Auto"),
                        Children = { topRow, time, foot },
                    };

                    var previewCard = new Border
                    {
                        Height = 104,
                        CornerRadius = new CornerRadius(Math.Clamp(skin.Radius * 0.8, 2, 24)),
                        Background = PreviewSurface(skin, lightMode),
                        // 描边强度
                        BorderThickness = new Thickness(skin.Border switch { 0 => 0, 2 => 1.6, 3 => 1.4, _ => 1 }),
                        BorderBrush = skin.Border switch
                        {
                            3 => new SolidColorBrush(accent, 0.90),
                            4 => new SolidColorBrush(previewFg, 0.36),
                            2 => new SolidColorBrush(previewFg, 0.55),
                            1 => new SolidColorBrush(previewFg, 0.14),
                            _ => new SolidColorBrush(Colors.Transparent),
                        },
                        BoxShadow = skin.Border switch
                        {
                            // 霓虹 外发光
                            3 => new BoxShadows(
                                new BoxShadow { Blur = 16, Spread = 2, Color = Color.FromArgb(90, accent.R, accent.G, accent.B) },
                                new[] { new BoxShadow { Blur = 5, Color = Color.FromArgb(150, accent.R, accent.G, accent.B) } }),
                            // 双框
                            4 => new BoxShadows(new BoxShadow
                            {
                                OffsetY = 5,
                                Blur = 12,
                                Color = Color.FromArgb(70, 0, 0, 0),
                            }),
                            _ => skin.Shadow switch
                            {
                                2 => new BoxShadows(new BoxShadow
                                {
                                    OffsetY = 3,
                                    Blur = 2,
                                    Color = Color.FromArgb(150, 0, 0, 0),
                                }),
                                1 => new BoxShadows(new BoxShadow
                                {
                                    OffsetY = 9,
                                    Blur = 22,
                                    Color = Color.FromArgb(80, 0, 0, 0),
                                }),
                                _ => default,
                            },
                        },
                        Child = content,
                    };

                    var check = new Border
                    {
                        Width = 18,
                        Height = 18,
                        CornerRadius = new CornerRadius(9),
                        Background = new SolidColorBrush(accent),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, -6, -6, 0),
                        IsVisible = false,
                        Child = new TextBlock
                        {
                            Text = AppIcons.Check,
                            FontFamily = FAIcons.SymbolsFont,
                            FontSize = 10,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    var previewHost = new Grid { Children = { previewCard, check } };
                    if (skin.Opacity <= 0)
                    {
                        // 透明示意框
                        var outlineRadius = Math.Clamp(skin.Radius * 0.8, 4, 16);
                        previewHost.Children.Add(new Rectangle
                        {
                            Stroke = new SolidColorBrush(previewFg, 0.32),
                            StrokeThickness = 1,
                            StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 3, 3 },
                            RadiusX = outlineRadius,
                            RadiusY = outlineRadius,
                            IsHitTestVisible = false,
                        });
                    }
                    else if (skin.Border == 4)
                    {
                        // 双框外线
                        var outerRadius = Math.Clamp(skin.Radius * 0.8 + 3, 2, 26);
                        previewHost.Children.Add(new Rectangle
                        {
                            Margin = new Thickness(-3),
                            Stroke = new SolidColorBrush(Colors.Black, 0.22),
                            StrokeThickness = 3,
                            RadiusX = outerRadius,
                            RadiusY = outerRadius,
                            IsHitTestVisible = false,
                        });
                    }

                    var host = new Border
                    {
                        Padding = new Thickness(8),
                        CornerRadius = new CornerRadius(12),
                        BorderThickness = new Thickness(1),
                        BorderBrush = new SolidColorBrush(previewFg, 0.12),
                        Background = Brushes.Transparent,
                        Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                        Child = new StackPanel
                        {
                            Spacing = 5,
                            Children =
                            {
                                previewHost,
                                new TextBlock { Text = Tr(skin.NameKey), FontSize = 12.5, FontWeight = FontWeight.SemiBold },
                                new TextBlock { Text = Tr(skin.DescKey), FontSize = 10.5, Opacity = 0.55, TextWrapping = TextWrapping.Wrap },
                            },
                        },
                    };
                    hosts[i] = host;
                    checks[i] = check;
                    host.PointerEntered += (_, _) => host.Background = new SolidColorBrush(Colors.White, 0.05);
                    host.PointerExited += (_, _) => host.Background = Brushes.Transparent;
                    host.PointerReleased += (_, _) =>
                    {
                        // 清除单卡覆盖
                        if (Owner is MainWindow main)
                        {
                            main.HomeView.ComponentManager.ClearAppearanceOverrides();
                        }
                        Config.ComponentCardMaterial.Value = skin.Material;
                        Config.ComponentCardOpacity.Value = skin.Opacity;
                        Config.ComponentCardRadius.Value = skin.Radius;
                        Config.ComponentCardShadow.Value = skin.Shadow;
                        Config.ComponentCardBlur.Value = skin.Blur;
                        Config.ComponentCardBorder.Value = skin.Border;
                        // 复位可读性
                        Config.GlassScrimMode.Value = 0;
                        Config.GlassScrimStrength.Value = 24;
                        RefreshSkinMarks(hosts, checks);
                    };
                    Grid.SetColumn(host, i % columns);
                    Grid.SetRow(host, i / columns);
                    grid.Children.Add(host);
                }
            });
        }
        steps.Add(() => RefreshSkinMarks(hosts, checks));
        return grid;
    }

    // 预览底色
    private static IBrush PreviewSurface(SkinPreset skin, bool lightMode)
    {
        if (skin.Opacity <= 0)
        {
            return Brushes.Transparent;
        }
        Color top;
        Color bottom;
        if (skin.Material > 0)
        {
            // 材质示意
            top = lightMode ? Color.Parse("#F7F8FA") : Color.Parse("#7C8894");
            bottom = lightMode ? Color.Parse("#C9D2DC") : Color.Parse("#1A222C");
        }
        else if (skin.Blur > 0)
        {
            top = Color.Parse("#4A5862");
            bottom = Color.Parse("#101820");
        }
        else
        {
            // 主题卡面
            var bg = lightMode ? Colors.White : Color.FromRgb(30, 30, 30);
            top = Common.ShiftColor(bg, 0.12);
            bottom = Common.ShiftColor(bg, -0.12);
        }
        var a = (byte)Math.Round(skin.Opacity / 100.0 * 255);
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(a, top.R, top.G, top.B), 0),
                new GradientStop(Color.FromArgb(a, bottom.R, bottom.G, bottom.B), 1),
            },
        };
    }

    // 选中态
    private void RefreshSkinMarks(Border[] hosts, Border[] checks)
    {
        var accent = ParseColor(Config.ThemeColor.Value);
        var luminance = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255.0;
        var onAccent = luminance > 0.62 ? Color.FromRgb(20, 20, 20) : Colors.White;
        var edge = ThemeSense.IsDark(this) ? Colors.White : Colors.Black;
        for (var i = 0; i < hosts.Length; i++)
        {
            var s = Skins[i];
            var active = Config.ComponentCardMaterial.Value == s.Material
                && Config.ComponentCardOpacity.Value == s.Opacity
                && Config.ComponentCardRadius.Value == s.Radius
                && Config.ComponentCardShadow.Value == s.Shadow
                && Config.ComponentCardBlur.Value == s.Blur
                && Config.ComponentCardBorder.Value == s.Border;
            hosts[i].BorderBrush = active
                ? new SolidColorBrush(accent)
                : new SolidColorBrush(edge, 0.12);
            checks[i].IsVisible = active;
            checks[i].Background = new SolidColorBrush(accent);
            ((TextBlock)checks[i].Child!).Foreground = new SolidColorBrush(onAccent);
        }
    }

    // 天气

    private Control BuildWeatherPage(List<Action> steps)
    {
        var stack = MakePageStack();

        // 顶部
        var cityLabel = new TextBlock
        {
            Text = Tr("settings.weather_city_unset"),
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var refreshBtn = new Button
        {
            Width = 36,
            Height = 36,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = FAIcons.Icon(FASymbol.Redo, 16),
        };
        ToolTip.SetTip(refreshBtn, Tr("settings.weather_refresh"));
        var headerRow = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto") };
        Grid.SetColumn(cityLabel, 0);
        Grid.SetColumn(refreshBtn, 2);
        headerRow.Children.Add(cityLabel);
        headerRow.Children.Add(refreshBtn);
        stack.Children.Add(headerRow);

        var updateLabel = new TextBlock { Text = Tr("settings.weather_never_updated"), FontSize = 12, Opacity = 0.7, Margin = new Thickness(0, 2, 0, 0) };
        stack.Children.Add(updateLabel);

        // 当前天气
        var iconHost = new Border { Width = 72, Height = 72 };
        var tempLabel = new TextBlock
        {
            Text = "--°",
            FontSize = 40,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var currentRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            Margin = new Thickness(0, 14, 0, 0),
            Children = { iconHost, tempLabel },
        };
        stack.Children.Add(currentRow);

        // 四项指标
        var (windCard, windValue) = MakeMetricCard(Tr("settings.weather_wind"));
        var (aqiCard, aqiValue) = MakeMetricCard(Tr("settings.weather_aqi"));
        var (humidityCard, humidityValue) = MakeMetricCard(Tr("settings.weather_humidity"));
        var (feelsCard, feelsValue) = MakeMetricCard(Tr("settings.weather_feels"));
        var metricRow = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,*,*,*"), ColumnSpacing = 10, Margin = new Thickness(0, 16, 0, 0) };
        var metrics = new[] { windCard, aqiCard, humidityCard, feelsCard };
        for (var i = 0; i < metrics.Length; i++)
        {
            Grid.SetColumn(metrics[i], i);
            metricRow.Children.Add(metrics[i]);
        }
        stack.Children.Add(metricRow);
        stack.Children.Add(Divider(20, 4));

        Control? cityCard = null;
        Control? latLonCard = null;

        // 数据源显隐
        void ApplySourceVisibility()
        {
            if (cityCard is null || latLonCard is null)
            {
                return;
            }
            var byCity = Config.WeatherSource.Value == "city";
            cityCard.IsVisible = byCity;
            latLonCard.IsVisible = !byCity;
            UpdateCityLabel();
        }

        void UpdateCityLabel()
        {
            if (Config.WeatherSource.Value == "city")
            {
                cityLabel.Text = string.IsNullOrEmpty(Config.City.Value) ? Tr("settings.weather_city_unset") : Config.City.Value;
            }
            else
            {
                cityLabel.Text = string.Format(CultureInfo.InvariantCulture, "{0:F4}, {1:F4}", Config.Latitude.Value, Config.Longitude.Value);
            }
        }

        void ApplyData(JsonElement data)
        {
            var current = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("current", out var c) && c.ValueKind == JsonValueKind.Object
                ? c
                : default;

            // 更新时间 MM/DD HH:MM
            if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("pubTime", out var pub))
            {
                var raw = pub.GetString() ?? "";
                if (raw.Length >= 16 &&
                    DateTime.TryParse(raw[..16].Replace('T', ' '), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                {
                    updateLabel.Text = $"{dt:MM/dd HH:mm} {Tr("settings.weather_updated")}";
                }
            }

            // 当前温度
            var temp = "--";
            if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("temperature", out var t) && t.TryGetProperty("value", out var tv))
            {
                temp = FmtTemp(tv);
            }
            tempLabel.Text = temp + "°";

            // 图标
            var code = 0;
            if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("weather", out var w))
            {
                _ = int.TryParse(w.ToString(), out code);
            }
            iconHost.Child = MakeWeatherIcon(WeatherMaps.GetIcon(code), 72);

            // 四指标
            if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("wind", out var wind) &&
                wind.TryGetProperty("speed", out var speed))
            {
                windValue.Text = FmtMetric(speed);
            }
            var aqi = "--";
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("aqi", out var aqiObj) && aqiObj.TryGetProperty("aqi", out var aqiVal))
            {
                var s = aqiVal.ToString();
                aqi = string.IsNullOrEmpty(s) ? "--" : s;
            }
            aqiValue.Text = aqi;
            if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("humidity", out var hum))
            {
                humidityValue.Text = FmtMetric(hum);
            }
            if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("feelsLike", out var feels))
            {
                var unit = Config.WeatherUnit.Value == "f"
                    ? "°F"
                    : (feels.TryGetProperty("unit", out var u) ? u.GetString() : null) ?? "℃";
                feelsValue.Text = FmtTemp(feels.TryGetProperty("value", out var fv) ? fv : default) + unit;
            }

            if (Config.WeatherSource.Value == "city" && !string.IsNullOrEmpty(Config.City.Value))
            {
                cityLabel.Text = Config.City.Value;
            }
        }

        void LoadCached()
        {
            var data = AppUtils.GetCachedContent("weather", ignoreExpiry: true);
            if (data is { } d)
            {
                try
                {
                    ApplyData(d);
                }
                catch (Exception ex)
                {
                    Log.Warning($"[设置/天气] 缓存应用失败: {ex.Message}");
                    UpdateCityLabel();
                }
            }
            else
            {
                UpdateCityLabel();
            }
        }

        async void Refresh()
        {
            var data = await WeatherService.FetchAllAsync();
            if (data is { ValueKind: JsonValueKind.Object } d)
            {
                AppUtils.SaveCache("weather", d, Config.WeatherUpdateInterval.Value);
                ApplyData(d);
            }
            else
            {
                Info(stack, FAInfoBarSeverity.Warning, Tr("settings.weather_fetch_failed"));
            }
        }

        refreshBtn.Click += (_, _) => Refresh();

        steps.Add(() =>
        {
            // 数据来源
            var pickCityBtn = new Button { Content = Tr("settings.weather_select_city"), MinWidth = 110 };
            pickCityBtn.Click += async (_, _) =>
            {
                var owner = TopLevel.GetTopLevel(this) as Window;
                var region = await RegionSelectorDialog.ShowAsync(owner!, Config.City.Value);
                if (string.IsNullOrEmpty(region))
                {
                    return;
                }
                Config.City.Value = region;
                Config.WeatherSource.Value = "city";
                var (lon, lat) = new RegionDatabase().GetCoordinates(region);
                if (lon is not null && lat is not null)
                {
                    Config.Longitude.Value = lon.Value;
                    Config.Latitude.Value = lat.Value;
                }
                else
                {
                    Log.Warning($"[设置/天气] 未查询到城市坐标: {region}");
                }
                UpdateCityLabel();
                Refresh();
            };
            cityCard = Card(FASymbol.MapPin, Tr("settings.weather_city"), Tr("settings.weather_city_desc"), pickCityBtn);

            // 经纬度
            var latBox = new TextBox { Text = Config.Latitude.Value.ToString(CultureInfo.InvariantCulture), Width = 110, PlaceholderText = Tr("settings.weather_latitude") };
            var lonBox = new TextBox { Text = Config.Longitude.Value.ToString(CultureInfo.InvariantCulture), Width = 110, PlaceholderText = Tr("settings.weather_longitude") };
            foreach (var (box, item) in new (TextBox, ConfigItem<double>)[] { (latBox, Config.Latitude), (lonBox, Config.Longitude) })
            {
                box.PropertyChanged += (_, e) =>
                {
                    if (e.Property == TextBox.TextProperty && double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                    {
                        item.Value = v;
                    }
                };
                var captured = box;
                item.ValueChanged += v => Dispatcher.UIThread.Post(() =>
                {
                    var text = v.ToString(CultureInfo.InvariantCulture);
                    if (captured.Text != text)
                    {
                        captured.Text = text;
                    }
                });
            }
            latLonCard = Card(FASymbol.Globe, Tr("settings.weather_latlon"), Tr("settings.weather_latlon_desc"), new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { latBox, lonBox },
            });

            var sourceCard = CardCombo(FASymbol.Map, Tr("settings.weather_source"), Tr("settings.weather_source_desc"), Config.WeatherSource,
                new (string, string)[]
                {
                    (Tr("settings.weather_source_city"), "city"),
                    (Tr("settings.weather_source_coords"), "coords"),
                });

            stack.Children.Add(sourceCard);
            stack.Children.Add(cityCard);
            stack.Children.Add(latLonCard);
        });
        steps.Add(() =>
        {
            // 刷新与单位
            stack.Children.Add(CardCombo(FASymbol.RotateClockwise, Tr("settings.weather_refresh_interval"), Tr("settings.weather_refresh_interval_desc"), Config.WeatherUpdateInterval,
                new (string, string)[]
                {
                    (Tr("settings.weather_interval_never"), "never"),
                    (Tr("settings.weather_interval_5m"), "5m"),
                    (Tr("settings.weather_interval_15m"), "15m"),
                    (Tr("settings.weather_interval_30m"), "30m"),
                    (Tr("settings.weather_interval_1h"), "1h"),
                    (Tr("settings.weather_interval_3h"), "3h"),
                    (Tr("settings.weather_interval_6h"), "6h"),
                    (Tr("settings.weather_interval_12h"), "12h"),
                    (Tr("settings.weather_interval_24h"), "24h"),
                }));
            stack.Children.Add(CardCombo("E706", Tr("settings.weather_unit"), Tr("settings.weather_unit_desc"), Config.WeatherUnit,
                new (string, string)[]
                {
                    (Tr("settings.weather_unit_c"), "c"),
                    (Tr("settings.weather_unit_f"), "f"),
                }));
        });
        steps.Add(() =>
        {
            stack.Children.Add(Fold(Tr("settings.fold_advanced"),
                CardText(FASymbol.Filter, Tr("settings.weather_alert_exclude"), Tr("settings.weather_alert_exclude_desc"), Config.WeatherAlertExcluded)));
        });
        steps.Add(() =>
        {
            Config.WeatherSource.ValueChanged += _ => Dispatcher.UIThread.Post(ApplySourceVisibility);
            Config.City.ValueChanged += _ => Dispatcher.UIThread.Post(UpdateCityLabel);
            Config.WeatherUnit.ValueChanged += _ => Dispatcher.UIThread.Post(LoadCached);

            ApplySourceVisibility();
            LoadCached();
        });
        return stack;
    }

    private static (Border Card, TextBlock Value) MakeMetricCard(string title)
    {
        var titleLabel = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var dash = new Border
        {
            Width = 24,
            Height = 2,
            CornerRadius = new CornerRadius(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 2),
            Background = new SolidColorBrush(Color.FromArgb(140, 128, 128, 128)),
        };
        var value = new TextBlock
        {
            Text = "--",
            FontSize = 18,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var card = new Border
        {
            Height = 108,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(30, 128, 128, 128)),
            Padding = new Thickness(14, 12, 14, 12),
            Child = new StackPanel
            {
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { titleLabel, dash, value },
            },
        };
        return (card, value);
    }

    private static string FmtTemp(JsonElement raw)
    {
        var text = raw.ValueKind == JsonValueKind.Undefined ? "" : (raw.ValueKind == JsonValueKind.String ? raw.GetString() : raw.ToString());
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
        {
            return string.IsNullOrEmpty(text) ? "--" : text;
        }
        if (Config.WeatherUnit.Value == "f")
        {
            v = v * 9.0 / 5.0 + 32.0;
        }
        return ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
    }

    private static string FmtMetric(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object)
        {
            return "--";
        }
        var v = obj.TryGetProperty("value", out var vv) ? vv.ToString() : "--";
        var u = obj.TryGetProperty("unit", out var uu) ? uu.GetString() ?? "" : "";
        if (string.IsNullOrEmpty(v))
        {
            v = "--";
        }
        return $"{v} {u}".Trim();
    }

    private static readonly Dictionary<string, Avalonia.Svg.Skia.SvgSource> WeatherIconCache = new();
    private static readonly HashSet<string> WeatherIconLoading = new();
    private static event Action<string, Avalonia.Svg.Skia.SvgSource?>? WeatherIconReady;

    // 天气图标
    private static Control? MakeWeatherIcon(string iconName, double size)
    {
        try
        {
            var path = WeatherMaps.GetWeatherIconPath(iconName);
            if (!File.Exists(path))
            {
                return null;
            }
            var svg = new Avalonia.Svg.Skia.Svg(new Uri(path)) { Width = size, Height = size };
            if (WeatherIconCache.TryGetValue(path, out var cached))
            {
                svg.SvgSource = cached;
                return svg;
            }
            void OnReady(string readyPath, Avalonia.Svg.Skia.SvgSource? source)
            {
                if (readyPath != path)
                {
                    return;
                }
                WeatherIconReady -= OnReady;
                if (source is not null)
                {
                    svg.SvgSource = source;
                }
            }
            WeatherIconReady += OnReady;
            if (WeatherIconLoading.Add(path))
            {
                Task.Run(() =>
                {
                    try
                    {
                        var watch = System.Diagnostics.Stopwatch.StartNew();
                        var source = Avalonia.Svg.Skia.SvgSource.Load(path, null);
                        GlimpseonMain.JankLog($"[JANK] WeatherIcon load {watch.ElapsedMilliseconds}ms {iconName}");
                        Dispatcher.UIThread.Post(() =>
                        {
                            WeatherIconLoading.Remove(path);
                            WeatherIconCache[path] = source;
                            WeatherIconReady?.Invoke(path, source);
                        });
                    }
                    catch (Exception e)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            WeatherIconLoading.Remove(path);
                            Log.Debug($"[设置/天气] 图标渲染失败 {iconName}: {e.Message}");
                            WeatherIconReady?.Invoke(path, null);
                        });
                    }
                });
            }
            return svg;
        }
        catch (Exception e)
        {
            Log.Debug($"[设置/天气] 图标渲染失败 {iconName}: {e.Message}");
            return null;
        }
    }

    // 网格


    // 日志

    private void AppendLogSection(StackPanel stack)
    {
        stack.Children.Add(SectionHeader(AppIcons.ListLines, Tr("settings.log")));
        var logHost = new StackPanel();
        stack.Children.Add(logHost);
        var disableCard = CardSwitch(FASymbol.Dismiss, Tr("settings.disable_log"), Tr("settings.disable_log_desc"), Config.DisableLog);
        var levelCard = CardCombo(FASymbol.Code, Tr("settings.log_level"), Tr("settings.log_level_desc"), Config.LogVerbosity,
            new (string, LogVerbosity)[]
            {
                ("Debug", LogVerbosity.Debug),
                ("Info", LogVerbosity.Info),
                ("Warning", LogVerbosity.Warning),
                ("Error", LogVerbosity.Error),
            });
        var maxCountCard = CardSpin(FASymbol.List, Tr("settings.log_max_count"), Tr("settings.log_max_count_desc"), Config.LogMaxCount, 10, 500);
        var maxDaysCard = CardSpin(FASymbol.CalendarWeek, Tr("settings.log_max_days"), Tr("settings.log_max_days_desc"), Config.LogMaxDays, 30, 365);

        void ApplyEnabled()
        {
            var enabled = !Config.DisableLog.Value;
            levelCard.IsEnabled = enabled;
            maxCountCard.IsEnabled = enabled;
            maxDaysCard.IsEnabled = enabled;
        }
        ApplyEnabled();
        Config.DisableLog.ValueChanged += _ => Dispatcher.UIThread.Post(ApplyEnabled);

        logHost.Children.Add(CardButton(FASymbol.Delete, Tr("settings.clear_log"), Tr("settings.clear_log_desc"), Tr("settings.clear_log_button"),
            () => _ = ClearLogsAsync(logHost)));
        logHost.Children.Add(Fold(Tr("settings.fold_log_options"),
            disableCard,
            levelCard,
            maxCountCard,
            maxDaysCard));
    }

    /// <summary>清空日志</summary>
    private async Task ClearLogsAsync(Panel host)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null)
        {
            return;
        }
        if (!await Common.Confirm(owner, Tr("settings.clear_log"), Tr("settings.clear_log_confirm")))
        {
            Log.Debug("[设置/日志] 清理日志已取消");
            return;
        }
        try
        {
            if (!Directory.Exists(Paths.DataLog))
            {
                Info(host, FAInfoBarSeverity.Informational, Tr("settings.log_dir_not_exist"));
                return;
            }
            var files = Directory.GetFiles(Paths.DataLog, "*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();
            var current = files.FirstOrDefault();
            var deleted = 0;
            foreach (var file in files)
            {
                if (file == current)
                {
                    continue;
                }
                try
                {
                    File.Delete(file);
                    deleted++;
                }
                catch (IOException e)
                {
                    Log.Warning($"[设置/日志] 删除失败 {file}: {e.Message}");
                }
            }
            if (deleted > 0)
            {
                Info(host, FAInfoBarSeverity.Success, AppUtils.Tr("settings.clear_log_success", ("count", deleted)));
            }
            else
            {
                Info(host, FAInfoBarSeverity.Informational, Tr("settings.no_logs_to_clear"));
            }
        }
        catch (Exception e)
        {
            Log.Error($"[设置/日志] 清理日志失败: {e.Message}");
            Info(host, FAInfoBarSeverity.Error, AppUtils.Tr("settings.clear_log_failed", ("error", e.Message)));
        }
    }

    // 提醒

    private void AppendReminderSection(StackPanel stack)
    {
        stack.Children.Add(SectionHeader(AppIcons.Megaphone, Tr("settings.reminder")));

        // 存储
        var notifyCard = CardSwitch(FASymbol.SaveLocal, Tr("settings.storage_full_notify"), Tr("settings.storage_full_notify_desc"), Config.StorageFullNotify);
        var thresholdCard = CardSpin(FASymbol.Ruler, Tr("settings.storage_full_threshold"), Tr("settings.storage_full_threshold_desc"), Config.StorageFullThreshold, 5, 50);
        var checkCard = CardButton(FASymbol.Refresh, Tr("settings.storage_full_checknow_title"), Tr("settings.storage_full_checknow_desc"), Tr("settings.storage_full_checknow_button"), StorageMonitor.Check);

        // 内存
        var memNotifyCard = CardSwitch(FASymbol.Scan, Tr("settings.resource_memory_notify"), Tr("settings.resource_memory_notify_desc"), Config.ResourceMemoryNotify);
        var memThresholdCard = CardSpin(FASymbol.Calculator, Tr("settings.resource_memory_threshold"), Tr("settings.resource_memory_threshold_desc"), Config.ResourceMemoryThreshold, 50, 100);

        // CPU
        var cpuNotifyCard = CardSwitch(FASymbol.Target, Tr("settings.resource_cpu_notify"), Tr("settings.resource_cpu_notify_desc"), Config.ResourceCpuNotify);
        var cpuThresholdCard = CardSpin(FASymbol.TwoBars, Tr("settings.resource_cpu_threshold"), Tr("settings.resource_cpu_threshold_desc"), Config.ResourceCpuThreshold, 50, 100);

        // 联动禁用
        void ApplyEnabled()
        {
            var storage = Config.StorageFullNotify.Value;
            var memory = Config.ResourceMemoryNotify.Value;
            var cpu = Config.ResourceCpuNotify.Value;
            thresholdCard.IsEnabled = storage;
            checkCard.IsEnabled = storage;
            memThresholdCard.IsEnabled = memory;
            cpuThresholdCard.IsEnabled = cpu;
        }
        ApplyEnabled();
        Config.StorageFullNotify.ValueChanged += _ => Dispatcher.UIThread.Post(ApplyEnabled);
        Config.ResourceMemoryNotify.ValueChanged += _ => Dispatcher.UIThread.Post(ApplyEnabled);
        Config.ResourceCpuNotify.ValueChanged += _ => Dispatcher.UIThread.Post(ApplyEnabled);

        stack.Children.Add(notifyCard);
        stack.Children.Add(thresholdCard);
        stack.Children.Add(checkCard);
        stack.Children.Add(memNotifyCard);
        stack.Children.Add(memThresholdCard);
        stack.Children.Add(cpuNotifyCard);
        stack.Children.Add(cpuThresholdCard);
    }

    // 存储

    private void AppendStorageSection(StackPanel stack)
    {
        stack.Children.Add(SectionHeader(AppIcons.Folder, Tr("settings.storage.title"), true));
        var drivesPanel = new StackPanel();
        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(30, 128, 128, 128)),
            Background = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)),
            Padding = new Thickness(14, 4, 14, 4),
            Child = drivesPanel,
        });

        // 应用数据
        stack.Children.Add(SectionHeader(AppIcons.Document, Tr("settings.storage.app_data")));

        var totalValue = MakeMetricValue();
        var ratioValue = MakeMetricValue();
        var freeValue = MakeMetricValue();
        var overview = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,*,*") };
        overview.Children.Add(MakeMetricColumn(Tr("settings.storage.total"), totalValue, 0));
        overview.Children.Add(MakeMetricColumn(Tr("settings.storage.used_ratio"), ratioValue, 1));
        overview.Children.Add(MakeMetricColumn(Tr("settings.storage.free"), freeValue, 2));

        var dataBarGrid = new Grid();
        var dataBar = new Border
        {
            Height = 16,
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Background = new SolidColorBrush(Color.FromArgb(28, 128, 128, 128)),
            Child = dataBarGrid,
        };

        var legendPanel = new WrapPanel { Margin = new Thickness(0, -4, 0, 0) };

        var detailPanel = new StackPanel();
        var sizeTexts = new Dictionary<string, TextBlock>();
        for (var i = 0; i < DataUsageService.Categories.Length; i++)
        {
            var cat = DataUsageService.Categories[i];
            var size = new TextBlock
            {
                Text = "-",
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.8,
            };
            sizeTexts[cat.Key] = size;
            var row = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto"),
                MinHeight = 36,
            };
            var dot = new Ellipse
            {
                Width = 9,
                Height = 9,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = ParseBrush(cat.ColorHex),
            };
            var name = new TextBlock
            {
                Text = Tr(cat.NameKey),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            Grid.SetColumn(dot, 0);
            Grid.SetColumn(name, 1);
            Grid.SetColumn(size, 2);
            row.Children.Add(dot);
            row.Children.Add(name);
            row.Children.Add(size);
            detailPanel.Children.Add(row);
            if (i < DataUsageService.Categories.Length - 1)
            {
                detailPanel.Children.Add(new Border
                {
                    Height = 1,
                    Background = new SolidColorBrush(Color.FromArgb(18, 128, 128, 128)),
                });
            }
        }

        var cleanHost = new StackPanel();
        var cleanBtn = new Button
        {
            Content = Tr("settings.storage.clean_all"),
            MinWidth = 120,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        cleanBtn.Click += (_, _) => _ = CleanAllAsync(cleanHost);

        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(30, 128, 128, 128)),
            Background = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)),
            Padding = new Thickness(20, 16, 20, 16),
            Child = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    overview,
                    dataBar,
                    legendPanel,
                    new Border
                    {
                        Height = 1,
                        Background = new SolidColorBrush(Color.FromArgb(18, 128, 128, 128)),
                        Margin = new Thickness(0, 2, 0, 2),
                    },
                    detailPanel,
                    cleanBtn,
                },
            },
        };
        stack.Children.Add(card);
        stack.Children.Add(cleanHost);

        async Task ScanStorageAsync()
        {
            cleanBtn.IsEnabled = false;
            try
            {
                var drives = await Task.Run(DataUsageService.ScanDrives);
                var sizes = await Task.Run(DataUsageService.ScanSizes);
                var appDrive = DataUsageService.GetAppDrive();
                var threshold = Config.StorageFullThreshold.Value;
                var accent = Common.ParseAccentColor(Config.ThemeColor.Value);

                drivesPanel.Children.Clear();
                if (drives.Count == 0)
                {
                    drivesPanel.Children.Add(new TextBlock
                    {
                        Text = Tr("settings.storage.no_drives"),
                        Opacity = 0.6,
                        Margin = new Thickness(0, 10, 0, 10),
                    });
                }
                for (var i = 0; i < drives.Count; i++)
                {
                    drivesPanel.Children.Add(MakeDriveRow(drives[i], accent, threshold));
                    if (i < drives.Count - 1)
                    {
                        drivesPanel.Children.Add(new Border
                        {
                            Height = 1,
                            Background = new SolidColorBrush(Color.FromArgb(18, 128, 128, 128)),
                            Margin = new Thickness(34, 0, 0, 0),
                        });
                    }
                }

                var appTotal = sizes.Values.Sum();
                totalValue.Text = DataUsageService.FormatBytes(appTotal);
                if (appDrive is not null)
                {
                    ratioValue.Text = $"{appTotal * 100.0 / appDrive.TotalBytes:F2}%";
                    freeValue.Text = DataUsageService.FormatBytes(appDrive.FreeBytes);
                }
                else
                {
                    ratioValue.Text = "-";
                    freeValue.Text = "-";
                }

                // 构成条
                dataBarGrid.Children.Clear();
                dataBarGrid.ColumnDefinitions = new ColumnDefinitions();
                foreach (var cat in DataUsageService.Categories)
                {
                    var size = sizes.TryGetValue(cat.Key, out var s) ? s : 0;
                    sizeTexts[cat.Key].Text = DataUsageService.FormatBytes(size);
                    if (size <= 0)
                    {
                        continue;
                    }
                    dataBarGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(size, GridUnitType.Star)));
                    var seg = new Border { Background = ParseBrush(cat.ColorHex) };
                    Grid.SetColumn(seg, dataBarGrid.Children.Count);
                    dataBarGrid.Children.Add(seg);
                }

                legendPanel.Children.Clear();
                foreach (var cat in DataUsageService.Categories)
                {
                    var item = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Margin = new Thickness(0, 2, 16, 2),
                    };
                    item.Children.Add(new Border
                    {
                        Width = 10,
                        Height = 10,
                        CornerRadius = new CornerRadius(3),
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = ParseBrush(cat.ColorHex),
                    });
                    item.Children.Add(new TextBlock
                    {
                        Text = Tr(cat.NameKey),
                        FontSize = 12,
                        Opacity = 0.75,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    legendPanel.Children.Add(item);
                }
            }
            catch (Exception e)
            {
                Log.Warning($"[设置/空间] 扫描失败: {e.Message}");
                Info(stack, FAInfoBarSeverity.Error, Tr("settings.storage.scan_failed"));
            }
            finally
            {
                cleanBtn.IsEnabled = true;
            }
        }

        async Task CleanAllAsync(Panel host)
        {
            if (!await Common.Confirm(this, Tr("settings.storage.clean_all"), Tr("settings.storage.clean_all_confirm")))
            {
                return;
            }
            cleanBtn.IsEnabled = false;
            var deleted = await Task.Run(DataUsageService.CleanAll);
            Info(host, FAInfoBarSeverity.Success, AppUtils.Tr("settings.storage.clean_done", ("count", deleted)));
            await ScanStorageAsync();
        }

        /// <summary>单盘一行</summary>
        Control MakeDriveRow(DriveUsage d, Color accent, double threshold)
        {
            var low = d.FreePercent < threshold;
            var usedBrush = low ? new SolidColorBrush(Color.Parse("#E81123")) : new SolidColorBrush(accent);
            var trackBrush = new SolidColorBrush(Color.FromArgb(28, 128, 128, 128));

            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(d.UsedBytes, GridUnitType.Star)));
            barGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(Math.Max(1, d.FreeBytes), GridUnitType.Star)));
            var usedSeg = new Border { Background = usedBrush };
            Grid.SetColumn(usedSeg, 0);
            barGrid.Children.Add(usedSeg);
            var freeSeg = new Border { Background = trackBrush };
            Grid.SetColumn(freeSeg, 1);
            barGrid.Children.Add(freeSeg);
            var bar = new Border
            {
                Height = 8,
                CornerRadius = new CornerRadius(4),
                ClipToBounds = true,
                Background = trackBrush,
                Child = barGrid,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 12, 0),
            };

            var badge = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromArgb(34, 128, 128, 128)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = d.Letter,
                    FontSize = 12,
                    FontWeight = FontWeight.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            // 卷标重复则显示文件系统
            var name = new TextBlock
            {
                Text = string.Equals(d.Label, d.Letter, StringComparison.OrdinalIgnoreCase) ? d.Format : d.Label,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                MaxWidth = 190,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            var stats = new TextBlock
            {
                FontSize = 12,
                Opacity = 0.78,
                VerticalAlignment = VerticalAlignment.Center,
            };
            stats.Inlines ??= new InlineCollection();
            stats.Inlines.Add(new Run(
                $"{Tr("settings.storage.used")} {DataUsageService.FormatBytes(d.UsedBytes)} / {DataUsageService.FormatBytes(d.TotalBytes)} · "));
            var freeRun = new Run($"{Tr("settings.storage.free")} {DataUsageService.FormatBytes(d.FreeBytes)}");
            if (low)
            {
                freeRun.Foreground = new SolidColorBrush(Color.Parse("#E81123"));
            }
            stats.Inlines.Add(freeRun);

            var row = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("Auto,Auto,*,Auto"),
                MinHeight = 34,
            };
            Grid.SetColumn(badge, 0);
            Grid.SetColumn(name, 1);
            Grid.SetColumn(bar, 2);
            Grid.SetColumn(stats, 3);
            row.Children.Add(badge);
            row.Children.Add(name);
            row.Children.Add(bar);
            row.Children.Add(stats);
            return row;
        }

        _ = ScanStorageAsync();
    }

    private static TextBlock MakeMetricValue() => new()
    {
        Text = "-",
        FontSize = 20,
        FontWeight = FontWeight.SemiBold,
    };

    private static StackPanel MakeMetricColumn(string title, TextBlock value, int column)
    {
        var col = new StackPanel
        {
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new TextBlock { Text = title, FontSize = 13, Opacity = 0.65 },
                value,
            },
        };
        Grid.SetColumn(col, column);
        return col;
    }

    private static IBrush ParseBrush(string hex) => new SolidColorBrush(Color.Parse(hex));

    // 隐私

    private void AppendPrivacySection(StackPanel stack)
    {
        stack.Children.Add(SectionHeader(AppIcons.Lock, Tr("settings.privacy")));
        stack.Children.Add(Note(Tr("settings.privacy_note")));

        var crashCard = CardSwitch(FASymbol.ReportHacked, Tr("settings.crash_upload"), Tr("settings.crash_upload_desc"), Config.CrashUpload);
        var usageCard = CardSwitch(FASymbol.Account, Tr("settings.usage_upload"), Tr("settings.usage_upload_desc"), Config.UsageUpload);

        stack.Children.Add(crashCard);
        stack.Children.Add(usageCard);
        // 匿名 ID 可复制
        stack.Children.Add(new SelectableTextBlock
        {
            Text = $"{Tr("settings.anonymous_id")} {Telemetry.TelemetryId}",
            FontSize = 12,
            Opacity = 0.7,
            Margin = new Thickness(2, 2, 0, 10),
        });
    }

    // AI

    private Control BuildAiPage()
    {
        var stack = MakePageStack();
        stack.Children.Add(new TextBlock
        {
            Text = Tr("settings.ai.note"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 22,
            Opacity = 0.72,
            Margin = new Thickness(0, 0, 0, 18),
        });
        stack.Children.Add(CardSwitch("E99A", Tr("settings.ai.enabled"), Tr("settings.ai.enabled_desc"), Config.AiEnabled));

        var providers = new (string Id, string Label)[]
        {
            ("default", Tr("settings.ai.provider_default")),
            ("zhipu", Tr("settings.ai.provider_zhipu")),
            ("deepseek", Tr("settings.ai.provider_deepseek")),
            ("custom", Tr("settings.ai.provider_custom")),
        };
        var providerCombo = new ComboBox { MinWidth = 200 };
        providerCombo.ItemsSource = providers.Select(p => p.Label).ToList();
        var currentProvider = Config.AiProvider.Value;
        providerCombo.SelectedIndex = Math.Max(0, Array.FindIndex(providers, p => p.Id == currentProvider));

        var baseUrlBox = new TextBox { Width = 260 };
        var keyBox = new TextBox { Width = 190, PasswordChar = '●', RevealPassword = false };
        var modelBox = new TextBox { Width = 260 };
        var promptBox = new TextBox { Width = 260, Height = 90, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };

        void LoadSlot(string p)
        {
            var (b, k, m, t) = AiService.Slot(p);
            baseUrlBox.Text = b.Value;
            keyBox.Text = k.Value;
            modelBox.Text = m.Value;
            promptBox.Text = t.Value;
        }

        void SaveSlot(string p)
        {
            var (b, k, m, t) = AiService.Slot(p);
            b.Value = baseUrlBox.Text ?? "";
            k.Value = keyBox.Text ?? "";
            m.Value = modelBox.Text ?? "";
            t.Value = promptBox.Text ?? "";
        }

        LoadSlot(currentProvider);

        baseUrlBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                AiService.Slot(currentProvider).BaseUrl.Value = baseUrlBox.Text ?? "";
            }
        };
        keyBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                AiService.Slot(currentProvider).Key.Value = keyBox.Text ?? "";
            }
        };
        modelBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                AiService.Slot(currentProvider).Model.Value = modelBox.Text ?? "";
            }
        };
        promptBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                AiService.Slot(currentProvider).Prompt.Value = promptBox.Text ?? "";
            }
        };

        providerCombo.SelectionChanged += (_, _) =>
        {
            var p = providers[Math.Max(0, providerCombo.SelectedIndex)].Id;
            if (p == currentProvider)
            {
                return;
            }
            SaveSlot(currentProvider);
            currentProvider = p;
            Config.AiProvider.Value = p;
            LoadSlot(p);
        };

        stack.Children.Add(Card(FASymbol.Globe, Tr("settings.ai.provider"), Tr("settings.ai.provider_desc"), providerCombo));
        stack.Children.Add(Card(FASymbol.World, Tr("settings.ai.base_url"), Tr("settings.ai.base_url_desc"), baseUrlBox));
        stack.Children.Add(Card("E191", Tr("settings.ai.api_key"), Tr("settings.ai.api_key_desc"), keyBox));
        stack.Children.Add(Card("E70F", Tr("settings.ai.model"), Tr("settings.ai.model_desc"), modelBox));

        var testBtn = new Button { Content = Tr("settings.ai.test"), MinWidth = 110 };
        stack.Children.Add(Card("E9D9", Tr("settings.ai.test"), Tr("settings.ai.test_desc"), testBtn));

        stack.Children.Add(Fold(Tr("settings.fold_advanced"),
            CardSpin("E945", Tr("settings.ai.temperature"), Tr("settings.ai.temperature_desc"), Config.AiTemperature, 0, 2, 0.1),
            CardSpin("E8A5", Tr("settings.ai.max_tokens"), Tr("settings.ai.max_tokens_desc"), Config.AiMaxTokens, 64, 8192),
            CardSpin("E823", Tr("settings.ai.timeout"), Tr("settings.ai.timeout_desc"), Config.AiTimeout, 5, 300),
            Card("E8BD", Tr("settings.ai.system_prompt"), Tr("settings.ai.system_prompt_desc"), promptBox)));

        testBtn.Click += async (_, _) =>
        {
            testBtn.IsEnabled = false;
            var original = (string)testBtn.Content!;
            testBtn.Content = Tr("settings.ai.testing");
            var prompt = AiService.Slot(currentProvider).Prompt.Value.Trim();
            if (prompt.Length == 0)
            {
                prompt = "你好";
            }
            var result = await AiService.ChatAsync(prompt);
            testBtn.Content = original;
            testBtn.IsEnabled = true;
            if (result.Ok)
            {
                var reply = result.Content.Length > 120 ? result.Content[..120] + "…" : result.Content;
                Info(stack, FAInfoBarSeverity.Success, AppUtils.Tr("settings.ai.test_ok", ("ms", result.LatencyMs), ("reply", reply)), persist: true);
            }
            else
            {
                Info(stack, FAInfoBarSeverity.Error, AppUtils.Tr("settings.ai.test_fail", ("error", result.Error)), persist: true);
            }
        };
        return stack;
    }

    // 维护

    private Control BuildMaintenancePage(List<Action> steps)
    {
        var stack = MakePageStack();
        steps.Add(() => AppendStorageSection(stack));
        steps.Add(() => AppendReminderSection(stack));
        steps.Add(() => AppendPrivacySection(stack));
        steps.Add(() => AppendLogSection(stack));

        steps.Add(() =>
        {
            stack.Children.Add(SectionHeader(AppIcons.Download, Tr("settings.group_update")));
            var actionHost = new StackPanel();
            stack.Children.Add(actionHost);
            actionHost.Children.Add(CardCombo(FASymbol.Globe, Tr("settings.github_source"), Tr("settings.github_source_desc"), Config.DownloadSource,
                DownloadSources.Sources
                    .Select(kv => (Tr(kv.Value.NameKey), kv.Key))
                    .ToArray()));

            // 配置导入/导出
            var exportBtn = new Button { Content = Tr("settings.export_button"), MinWidth = 90 };
            var importBtn = new Button { Content = Tr("settings.import_button"), MinWidth = 90 };
            exportBtn.Click += (_, _) => _ = ExportConfigAsync(actionHost);
            importBtn.Click += (_, _) => _ = ImportConfigAsync(actionHost);
            var ioRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { exportBtn, importBtn },
            };
            actionHost.Children.Add(Card(FASymbol.SaveAs, Tr("settings.config_import_export"), Tr("settings.config_import_export_desc"), ioRow));
        });
        steps.Add(() =>
        {
            stack.Children.Add(SectionHeader(AppIcons.Refresh, Tr("settings.group_maint")));
            var resetHost = new StackPanel();
            stack.Children.Add(resetHost);
            resetHost.Children.Add(CardButton(FASymbol.Undo, Tr("settings.reset_default"), Tr("settings.reset_default_desc"), Tr("settings.reset_default_button"),
                () => _ = ResetDefaultAsync(resetHost)));
        });
        steps.Add(() =>
        {
            stack.Children.Add(Fold(Tr("settings.group_dev"),
                CardSwitch(FASymbol.Switch, Tr("settings.allow_multiple_instances"), Tr("settings.allow_multiple_instances_desc"), Config.AllowMultipleInstances),
                CardSwitch(FASymbol.Video, Tr("settings.gpu_acceleration"), Tr("settings.gpu_acceleration_desc"), Config.EnableGpuAcceleration),
                CardSwitch(FASymbol.Flag, Tr("settings.debug_mode"), Tr("settings.debug_mode_desc"), Config.DebugMode)));
        });
        return stack;
    }

    // 插件

    private enum MarketLoadState
    {
        Idle,
        Loading,
        Fresh,
        Stale,
        Failed,
    }

    private Panel? _pluginsPageHost;
    private List<MarketPlugin>? _lastMarketPlugins;
    private MarketLoadState _marketState = MarketLoadState.Idle;
    private bool _isMarketTab;
    private string? _downloadingPluginId;
    private double _downloadPercent = -1;
    private TextBlock? _detailProgressText;

    private TextBox? _pluginsSearchBox;
    private StackPanel? _installedListHost;
    private StackPanel? _marketListHost;
    private Panel? _pluginsDetailHost;
    private string? _selectedLocalId;
    private string? _selectedMarketId;
    private Avalonia.Controls.Primitives.TabStrip? _pluginsTabStrip;
    private Avalonia.Controls.Primitives.TabStripItem? _pluginsInstalledTab;

    private readonly Dictionary<string, PluginListItemUi> _localItems = new();
    private readonly Dictionary<string, PluginListItemUi> _marketItems = new();
    private bool _pluginsRefreshDirty;
    private int _pluginsRefreshVersion;

    private bool PluginsPageVisible => _installedListHost is { } host && TopLevel.GetTopLevel(host) is not null;

    /// <summary>市场刷新</summary>
    private void MarkPluginsDirty()
    {
        _pluginsRefreshDirty = true;
        if (PluginsPageVisible)
        {
            SchedulePluginsRefresh();
        }
    }

    /// <summary>合并刷新</summary>
    private void SchedulePluginsRefresh()
    {
        if (!PluginsPageVisible)
        {
            _pluginsRefreshDirty = true;
            return;
        }
        _pluginsRefreshDirty = false;
        var version = ++_pluginsRefreshVersion;
        Dispatcher.UIThread.Post(() => RunPluginsRefreshAsync(version), DispatcherPriority.Background);
    }

    private async void RunPluginsRefreshAsync(int version)
    {
        try
        {
            GlimpseonMain.JankLog($"[JANK] PluginsRefresh start v={version} t={GlimpseonMain.JankNow}");
            if (version != _pluginsRefreshVersion || !PluginsPageVisible)
            {
                GlimpseonMain.JankLog($"[JANK] PluginsRefresh skip-a v={version} t={GlimpseonMain.JankNow}");
                return;
            }
            var swR = System.Diagnostics.Stopwatch.StartNew();
            RefreshCatalog();
            GlimpseonMain.JankLog($"[JANK] PluginsRefresh catalog {swR.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
            await Task.Delay(24);
            if (version != _pluginsRefreshVersion || !PluginsPageVisible)
            {
                GlimpseonMain.JankLog($"[JANK] PluginsRefresh skip-b v={version} t={GlimpseonMain.JankNow}");
                return;
            }
            swR.Restart();
            RenderMarketList();
            GlimpseonMain.JankLog($"[JANK] PluginsRefresh market {swR.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
            await Task.Delay(24);
            if (version != _pluginsRefreshVersion || !PluginsPageVisible)
            {
                GlimpseonMain.JankLog($"[JANK] PluginsRefresh skip-c v={version} t={GlimpseonMain.JankNow}");
                return;
            }
            swR.Restart();
            RebuildPluginList();
            GlimpseonMain.JankLog($"[JANK] PluginsRefresh installed {swR.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
        }
        catch (Exception e)
        {
            Log.Warning($"[设置/插件] 刷新失败: {e.Message}");
        }
    }

    private bool _pluginsBodyReady;

    private Control BuildPluginsPage(List<Action> steps)
    {
        // 铺满内容区
        var page = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        page.Children.Add(PageTitle(Tr("settings.plugins.title")));
        // 信息宿主
        var infoHost = new StackPanel { Margin = new Thickness(12, 0, 18, 0) };
        Grid.SetRow(infoHost, 1);
        page.Children.Add(infoHost);
        var bodyHost = new Panel { Margin = new Thickness(12, 0, 18, 20) };
        Grid.SetRow(bodyHost, 2);
        page.Children.Add(bodyHost);

        // 列表与详情宿主
        _installedListHost = new StackPanel { Spacing = 2, IsVisible = false };
        _marketListHost = new StackPanel { Spacing = 2 };
        _pluginsDetailHost = new Panel { MinHeight = 360, Margin = new Thickness(4, 0, 0, 0) };
        _isMarketTab = true;
        _pluginsBodyReady = false;
        var lists = new Panel();
        lists.Children.Add(_installedListHost);
        lists.Children.Add(_marketListHost);
        var left = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        root.Children.Add(left);
        Button? moreBtnRef = null;

        _pluginsPageHost = infoHost;
        // 页面预构建
        page.AttachedToVisualTree += (_, _) => OnPluginsPageAttached();

        // 搜索框
        steps.Add(() =>
        {
            var searchBox = new TextBox
            {
                PlaceholderText = Tr("settings.plugins.search"),
                MinHeight = 34,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6),
            };
            var searchIcon = GlyphIcon('\uE721', 14);
            searchIcon.Opacity = 0.6;
            searchIcon.Margin = new Thickness(8, 0, 0, 0);
            searchIcon.VerticalAlignment = VerticalAlignment.Center;
            searchBox.InnerLeftContent = searchIcon;
            searchBox.PropertyChanged += (_, e) =>
            {
                if (e.Property.Name == nameof(TextBox.Text))
                {
                    if (_isMarketTab)
                    {
                        RenderMarketList();
                    }
                    else
                    {
                        RebuildPluginList();
                    }
                }
            };
            _pluginsSearchBox = searchBox;
            left.Children.Add(searchBox);
        });
        // 切换栏
        steps.Add(() =>
        {
            var marketTab = new Avalonia.Controls.Primitives.TabStripItem { Content = Tr("settings.plugins.tab_market"), FontSize = 15 };
            var installedTab = new Avalonia.Controls.Primitives.TabStripItem { Content = Tr("settings.plugins.tab_installed"), FontSize = 15 };
            var tabStrip = new Avalonia.Controls.Primitives.TabStrip { VerticalAlignment = VerticalAlignment.Center };
            tabStrip.Items.Add(marketTab);
            tabStrip.Items.Add(installedTab);
            tabStrip.SelectedItem = marketTab;
            _pluginsTabStrip = tabStrip;
            _pluginsInstalledTab = installedTab;
            tabStrip.SelectionChanged += (_, _) =>
            {
                _isMarketTab = tabStrip.SelectedItem == marketTab;
                if (_installedListHost is not null)
                {
                    _installedListHost.IsVisible = !_isMarketTab;
                }
                if (_marketListHost is not null)
                {
                    _marketListHost.IsVisible = _isMarketTab;
                }
                if (_isMarketTab)
                {
                    if (_lastMarketPlugins is { Count: > 0 })
                    {
                        RenderMarketList();
                    }
                    EnsureMarketLoaded();
                }
                else
                {
                    RebuildPluginList();
                }
            };
            var refreshBtn = MakeToolButton(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    FAIcons.IconCenter(FASymbol.Sync, 13),
                    new TextBlock { Text = Tr("settings.plugins.market_refresh"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                },
            }, null);
            refreshBtn.Click += (_, _) =>
            {
                if (_isMarketTab)
                {
                    _ = FetchMarketIndexAsync(refreshMeta: true);
                }
                else
                {
                    RefreshCatalog();
                    RebuildPluginList();
                }
            };
            var moreBtn = MakeToolButton(GlyphIcon('\uE712', 14), Tr("settings.plugins.more"));
            moreBtnRef = moreBtn;
            var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 0, 0, 4) };
            toolbar.Children.Add(tabStrip);
            Grid.SetColumn(refreshBtn, 1);
            refreshBtn.VerticalAlignment = VerticalAlignment.Center;
            toolbar.Children.Add(refreshBtn);
            Grid.SetColumn(moreBtn, 2);
            moreBtn.VerticalAlignment = VerticalAlignment.Center;
            toolbar.Children.Add(moreBtn);
            Grid.SetRow(toolbar, 1);
            left.Children.Add(toolbar);
        });
        // 菜单与滚动区
        steps.Add(() =>
        {
            if (moreBtnRef is not null)
            {
                moreBtnRef.Flyout = BuildPluginsMoreFlyout();
            }
            var listScroll = new ScrollViewer
            {
                Content = lists,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Padding = new Thickness(0, 0, 6, 0),
            };
            Grid.SetRow(listScroll, 2);
            left.Children.Add(listScroll);
            var detailScroll = new ScrollViewer
            {
                Content = _pluginsDetailHost,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Padding = new Thickness(0, 0, 10, 0),
            };
            Grid.SetColumn(detailScroll, 1);
            root.Children.Add(detailScroll);
        });
        // 挂载并触发加载
        steps.Add(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bodyHost.Children.Add(root);
            GlimpseonMain.JankLog($"[JANK] Plugins attach {sw.ElapsedMilliseconds}ms");
        });
        steps.Add(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _pluginsBodyReady = true;
            if (TopLevel.GetTopLevel(left) is not null)
            {
                NotifyPluginsPageVisible();
            }
            GlimpseonMain.JankLog($"[JANK] Plugins notify {sw.ElapsedMilliseconds}ms");
        });
        steps.Add(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (_lastMarketPlugins is null)
            {
                _lastMarketPlugins = PluginMarket.TryGetCachedIndex();
            }
            GlimpseonMain.JankLog($"[JANK] Plugins cache {sw.ElapsedMilliseconds}ms");
        });
        steps.Add(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            RefreshCatalog();
            GlimpseonMain.JankLog($"[JANK] Plugins catalog {sw.ElapsedMilliseconds}ms");
        });
        steps.Add(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            RebuildPluginList();
            GlimpseonMain.JankLog($"[JANK] Plugins installed {sw.ElapsedMilliseconds}ms");
        });
        steps.Add(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            RenderMarketList();
            GlimpseonMain.JankLog($"[JANK] Plugins market {sw.ElapsedMilliseconds}ms");
        });
        return page;
    }

    private void OnPluginsPageAttached()
    {
        if (!_pluginsBodyReady)
        {
            return;
        }
        NotifyPluginsPageVisible();
    }

    private void NotifyPluginsPageVisible()
    {
        if (_pluginsRefreshDirty)
        {
            Dispatcher.UIThread.Post(SchedulePluginsRefresh, DispatcherPriority.Background);
        }
        if (_isMarketTab && _lastMarketPlugins is { Count: > 0 } && !_enrichStarted)
        {
            _ = EnrichMarketMetadataAsync(_lastMarketPlugins);
        }
        if (_isMarketTab)
        {
            EnsureMarketLoaded();
        }
    }

    /// <summary>市场索引</summary>
    private void EnsureMarketLoaded()
    {
        if (_marketState is MarketLoadState.Loading or MarketLoadState.Fresh)
        {
            return;
        }
        _ = FetchMarketIndexAsync();
    }

    // 目录重建
    private void RefreshCatalog() => PluginCatalog.Reload(_lastMarketPlugins);

    // 菜单
    private MenuFlyout BuildPluginsMoreFlyout()
    {
        var importItem = new MenuItem { Header = Tr("settings.plugins.install_from_local"), Icon = FAIcons.Icon(FASymbol.Download, 14) };
        importItem.Click += (_, _) => _ = ImportPluginAsync();
        var autoUpdateItem = new MenuItem
        {
            Header = Tr("settings.plugins.auto_update"),
            Icon = FAIcons.Icon(FASymbol.Sync, 14),
            ToggleType = Avalonia.Controls.MenuItemToggleType.CheckBox,
            IsChecked = Config.PluginsAutoUpdate.Value,
        };
        autoUpdateItem.Click += (_, _) => Config.PluginsAutoUpdate.Value = autoUpdateItem.IsChecked == true;
        var openFolderItem = new MenuItem { Header = Tr("settings.plugins.open_plugins_folder"), Icon = FAIcons.Icon(FASymbol.Folder, 14) };
        openFolderItem.Click += (_, _) => OpenPluginsFolder();
        var flyout = new MenuFlyout();
        flyout.Items.Add(importItem);
        flyout.Items.Add(autoUpdateItem);
        flyout.Items.Add(new Separator());
        flyout.Items.Add(openFolderItem);
        return flyout;
    }

    private void OpenPluginsFolder()
    {
        try
        {
            Directory.CreateDirectory(Paths.DataPlugins);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = Paths.DataPlugins, UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Warning($"[设置/插件] 打开插件目录失败: {e.Message}");
        }
    }

    // 已安装列表

    private void RebuildPluginList()
    {
        if (_installedListHost is null)
        {
            return;
        }
        _installedListHost.Children.Clear();
        _localItems.Clear();
        var filter = _pluginsSearchBox?.Text?.Trim();
        var items = PluginCatalog.Items
            .Where(x => x.IsLocal)
            .Where(x => string.IsNullOrEmpty(filter) || MatchFilter(x.Id, x.Name, x.Description, filter))
            .ToList();
        if (items.Count == 0)
        {
            _selectedLocalId = null;
            _installedListHost.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(filter) ? Tr("settings.plugins.empty") : Tr("settings.plugins.filter_empty"),
                FontSize = 13,
                Opacity = 0.55,
                Margin = new Thickness(6, 12, 0, 0),
            });
            if (!_isMarketTab)
            {
                RenderPluginDetail(null, false);
            }
            return;
        }
        if (_selectedLocalId is null || items.All(x => x.Id != _selectedLocalId))
        {
            _selectedLocalId = items[0].Id;
        }
        foreach (var info in items)
        {
            var item = BuildPluginItem(info, marketTab: false, selected: _selectedLocalId == info.Id);
            _localItems[info.Id] = item;
            _installedListHost.Children.Add(item.Root);
        }
        if (!_isMarketTab)
        {
            RenderPluginDetail(PluginCatalog.Find(_selectedLocalId), false);
        }
    }

    // 市场列表

    private async Task FetchMarketIndexAsync(bool refreshMeta = false)
    {
        if (_marketListHost is null || _marketState == MarketLoadState.Loading)
        {
            return;
        }
        if (refreshMeta)
        {
            PluginMetaStore.Clear();
            _enrichStarted = false;
        }
        _marketState = MarketLoadState.Loading;
        var swIdx = System.Diagnostics.Stopwatch.StartNew();
        if (PluginsPageVisible)
        {
            RenderMarketList();
        }
        List<MarketPlugin>? plugins;
        string? error;
        var stale = false;
        try
        {
            (plugins, error, stale) = await Task.Run(() => PluginMarket.FetchIndexAsync(force: true));
        }
        catch (Exception e)
        {
            Log.Error($"[设置/插件市场] 索引拉取异常: {e.Message}");
            plugins = null;
            error = "network";
        }
        swIdx.Stop();
        Log.Info($"[市场] UI 刷新完成 {swIdx.Elapsed.TotalSeconds:F2}s 条目={plugins?.Count.ToString() ?? "null"} " +
                 $"error={error ?? "-"} stale={stale}");
        _lastMarketPlugins = plugins;
        // 旧缓存 下次仍重试
        _marketState = error is not null ? MarketLoadState.Failed
            : stale ? MarketLoadState.Stale
            : MarketLoadState.Fresh;
        MarkPluginsDirty();
        if (_lastMarketPlugins is { Count: > 0 })
        {
            _ = EnrichMarketMetadataAsync(_lastMarketPlugins);
        }
    }

    private int _enrichGeneration;
    private bool _enrichStarted;

    private async Task EnrichMarketMetadataAsync(List<MarketPlugin> list)
    {
        // 新批次取代旧批次
        var generation = ++_enrichGeneration;
        _enrichStarted = true;
        PluginMetaStore.EnrichmentFinished = false;
        var swAll = System.Diagnostics.Stopwatch.StartNew();
        Log.Info($"[回源] 开始补全 {list.Count} 个插件的云端信息 (第 {generation} 代)");
        try
        {
            await Task.WhenAll(list.Select(mp => Task.Run(() => FetchMetaWithRetryAsync(mp, generation))));
        }
        finally
        {
            if (generation == _enrichGeneration)
            {
                PluginMetaStore.EnrichmentFinished = true;
            }
        }
        if (generation != _enrichGeneration)
        {
            Log.Debug($"[回源] 第 {generation} 代已被新任务取代, 不刷新 UI");
            return;
        }
        swAll.Stop();
        Log.Info($"[回源] 全部结束 耗时 {swAll.Elapsed.TotalSeconds:F2}s");
        MarkPluginsDirty();
    }

    /// <summary>单插件回源 3 次退避</summary>
    private async Task FetchMetaWithRetryAsync(MarketPlugin mp, int generation)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (generation != _enrichGeneration)
            {
                return;
            }
            if (attempt > 1)
            {
                try
                {
                    await Task.Delay(1500 * (attempt - 1));
                }
                catch
                {
                    return;
                }
            }
            var swOne = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                mp.Meta = await PluginMetaStore.GetAsync(mp, force: attempt > 1);
                swOne.Stop();
                Log.Info($"[回源] {mp.Id} {(mp.Meta is null ? "无结果" : "完成")} {swOne.ElapsedMilliseconds}ms " +
                         $"第{attempt}次 name={mp.Meta?.Name ?? "-"} version={mp.Meta?.Version ?? "-"}");
            }
            catch (Exception e)
            {
                swOne.Stop();
                Log.Warning($"[回源] {mp.Id} 异常 {swOne.ElapsedMilliseconds}ms: {e.GetType().Name}: {e.Message}");
            }
            if (mp.Meta is not null || PluginMetaStore.IsNotFound(mp.Id) || generation != _enrichGeneration)
            {
                return;
            }
        }
    }

    private void RenderMarketList()
    {
        if (_marketListHost is null)
        {
            return;
        }
        _marketListHost.Children.Clear();
        _marketItems.Clear();
        // Idle 也显示加载态
        if (_marketState is MarketLoadState.Loading or MarketLoadState.Idle)
        {
            // 进度条
            _marketListHost.Children.Add(new ProgressBar
            {
                IsIndeterminate = true,
                Margin = new Thickness(0, 2, 0, 8),
            });
            if (_isMarketTab)
            {
                RenderPluginDetail(null, true);
            }
            return;
        }
        if (_lastMarketPlugins is null)
        {
            var retry = MakeToolButton(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    FAIcons.IconCenter(FASymbol.Sync, 13),
                    new TextBlock { Text = Tr("settings.plugins.market_retry"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                },
            }, null);
            retry.Click += (_, _) => _ = FetchMarketIndexAsync(refreshMeta: true);
            _marketListHost.Children.Add(new FAInfoBar
            {
                Severity = FAInfoBarSeverity.Error,
                Message = Tr("settings.plugins.market_network_error"),
                IsOpen = true,
                IsClosable = false,
                Margin = new Thickness(0, 0, 0, 8),
            });
            _marketListHost.Children.Add(retry);
            if (_isMarketTab)
            {
                RenderPluginDetail(null, true);
            }
            return;
        }
        var filter = _pluginsSearchBox?.Text?.Trim();
        var items = PluginCatalog.Items
            .Where(x => x.IsMarket)
            .Where(x => string.IsNullOrEmpty(filter) || MatchFilter(x.Id, x.Name, x.Description, filter))
            .ToList();
        if (items.Count == 0)
        {
            _selectedMarketId = null;
            _marketListHost.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(filter) ? Tr("settings.plugins.market_empty") : Tr("settings.plugins.filter_empty"),
                FontSize = 13,
                Opacity = 0.55,
                Margin = new Thickness(6, 12, 0, 0),
            });
            if (_isMarketTab)
            {
                RenderPluginDetail(null, true);
            }
            return;
        }
        if (_selectedMarketId is null || items.All(x => x.Id != _selectedMarketId))
        {
            _selectedMarketId = items[0].Id;
        }
        foreach (var info in items)
        {
            var item = BuildPluginItem(info, marketTab: true, selected: _selectedMarketId == info.Id);
            _marketItems[info.Id] = item;
            _marketListHost.Children.Add(item.Root);
        }
        if (_isMarketTab)
        {
            RenderPluginDetail(PluginCatalog.Find(_selectedMarketId), true);
        }
    }

    // 条目
    private PluginListItemUi BuildPluginItem(PluginInfo info, bool marketTab, bool selected)
    {
        var statusIcons = new List<Control>();
        if (info.PendingRestart)
        {
            statusIcons.Add(StatusGlyph('\uE823', null, Tr("settings.plugins.restart_hint")));
        }
        if (info.IsLocal && info.Status == PluginLoadStatus.Error)
        {
            statusIcons.Add(StatusGlyph('\uE783', Color.Parse("#E81123"), Tr("settings.plugins.state_error")));
        }
        if (info.IsUpdateAvailable)
        {
            statusIcons.Add(StatusGlyph('\uE1A0', null, Tr("settings.plugins.market_updatable")));
        }
        if (info.IsIncompatible)
        {
            statusIcons.Add(StatusGlyph('\uE783', Color.Parse("#E81123"), Tr("settings.plugins.market_incompatible")));
        }

        var pendingMeta = !info.MetadataReady && !PluginMetaStore.IsNotFound(info.Id);
        return BuildPluginListItem(
            info.Id,
            info.MetaPending && string.IsNullOrEmpty(info.IconSource) ? "__skeleton__" : info.IconSource,
            info.IsLocal ? FASymbol.AllApps : FASymbol.Shop,
            pendingMeta ? "" : info.Name,
            pendingMeta ? " " : info.Description,
            dimmed: info.IsLocal && info.Status != PluginLoadStatus.Loaded,
            statusIcons,
            BuildPluginItemActions(info),
            selected,
            marketTab ? () => SelectMarketPlugin(info) : () => SelectLocalPlugin(info),
            skeleton: pendingMeta);
    }

    // 条目右下角操作
    private Control BuildPluginItemActions(PluginInfo info)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Bottom };
        if (info.IsLocal)
        {
            if (info.IsUpdateAvailable && info.Market is not null)
            {
                var market = info.Market;
                var updateBtn = MakeItemIconButton('\uE1A0', Tr("settings.plugins.market_update"), accent: true);
                updateBtn.Click += (_, _) => _ = InstallMarketPluginAsync(market);
                row.Children.Add(updateBtn);
            }
            var removeBtn = MakeItemIconButton('\uE74D', Tr("settings.plugins.uninstall"));
            removeBtn.Click += (_, _) => _ = UninstallPluginAsync(info);
            row.Children.Add(removeBtn);

            var toggle = new CheckBox
            {
                IsChecked = info.Enabled,
                Padding = new Thickness(0),
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            ToolTip.SetTip(toggle, Tr("settings.plugins.enabled"));
            toggle.IsCheckedChanged += (_, _) =>
            {
                var enabled = toggle.IsChecked == true;
                if (enabled == info.Enabled)
                {
                    return;
                }
                PluginService.SetEnabled(info.Id, enabled);
                if (info.Local is not null)
                {
                    info.Local.Enabled = enabled;
                }
                // 事件后再重建列表
                Dispatcher.UIThread.Post(async () =>
                {
                    await Common.ConfirmPendingRestartAsync(Common.ResolveActiveWindow(this),
                        AppUtils.Tr("settings.plugins.restart_hint"), AppUtils.Tr("settings.restart_required_desc"));
                    RefreshCatalog();
                    RebuildPluginList();
                    RenderMarketList();
                });
            };
            row.Children.Add(toggle);
            return row;
        }
        if (info.PendingRestart)
        {
            row.Children.Add(new TextBlock
            {
                Text = Tr("settings.plugins.restart_hint"),
                FontSize = 11,
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Bottom,
            });
            return row;
        }
        if (info.Market is not null && !info.IsIncompatible)
        {
            var market = info.Market;
            var installBtn = MakeRoundIconButton(
                FAIcons.Icon(info.IsUpdateAvailable ? FASymbol.Sync : FASymbol.Download, 14),
                Tr("settings.plugins.market_install"),
                accent: true);
            installBtn.Click += (_, _) => _ = InstallMarketPluginAsync(market);
            row.Children.Add(installBtn);
        }
        return row;
    }

    // 选中切换
    private void SelectLocalPlugin(PluginInfo info)
    {
        if (_selectedLocalId == info.Id)
        {
            return;
        }
        if (_selectedLocalId is not null && _localItems.TryGetValue(_selectedLocalId, out var prev))
        {
            prev.SetSelected(false);
        }
        _selectedLocalId = info.Id;
        if (_localItems.TryGetValue(info.Id, out var cur))
        {
            cur.SetSelected(true);
        }
        RenderPluginDetail(info, false);
    }

    private void SelectMarketPlugin(PluginInfo info)
    {
        if (_selectedMarketId == info.Id)
        {
            return;
        }
        if (_selectedMarketId is not null && _marketItems.TryGetValue(_selectedMarketId, out var prev))
        {
            prev.SetSelected(false);
        }
        _selectedMarketId = info.Id;
        if (_marketItems.TryGetValue(info.Id, out var cur))
        {
            cur.SetSelected(true);
        }
        RenderPluginDetail(info, true);
    }

    // 配置渲染
    private Control? BuildPluginConfigCard(PluginInfo info)
    {
        var dir = info.Local?.Directory;
        if (string.IsNullOrEmpty(dir))
        {
            return null;
        }
        var path = System.IO.Path.Combine(dir, "config.json");
        if (!File.Exists(path))
        {
            return null;
        }
        System.Text.Json.Nodes.JsonObject config;
        try
        {
            config = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))
                as System.Text.Json.Nodes.JsonObject
                ?? new System.Text.Json.Nodes.JsonObject();
        }
        catch
        {
            return null;
        }

        void Save()
        {
            try
            {
                var temp = path + ".tmp";
                File.WriteAllText(temp, config.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, path, true);
            }
            catch (Exception e)
            {
                Log.Warning($"[插件] 配置写入失败 {path}: {e.Message}");
            }
        }

        var rows = new StackPanel { Spacing = 0 };
        // 免责声明
        rows.Children.Add(new Border
        {
            Background = new SolidColorBrush(Colors.Gray, 0.1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(2, 0, 2, 8),
            Child = new TextBlock
            {
                Text = "数据来自小米地震预警接口。本插件仅用于教学演示，不保证预警的准确性、完整性与时效性，不构成避险建议，不可替代官方预警；正式预警请以中国地震台网发布为准。",
                FontSize = 11,
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap,
            },
        });
        rows.Children.Add(new TextBlock
        {
            Text = "修改后需重启插件或应用生效",
            FontSize = 12,
            Opacity = 0.55,
            Margin = new Thickness(2, 0, 0, 4),
        });

        var editors = new Dictionary<string, Control>(StringComparer.Ordinal);
        var declaredDefs = new Dictionary<string, System.Text.Json.Nodes.JsonObject>(StringComparer.Ordinal);
        var schema = LoadConfigSchema(dir);
        if (schema is null)
        {
            // 无 schema
            foreach (var pair in config.ToList())
            {
                AppendConfigRow(rows, editors, pair.Key, pair.Value, null, config, Save, info.Id, dir);
            }
        }
        else
        {
            var fields = schema["fields"] as System.Text.Json.Nodes.JsonObject;
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in (schema["groups"] as System.Text.Json.Nodes.JsonArray)?
                         .OfType<System.Text.Json.Nodes.JsonObject>().ToList() ?? [])
            {
                var title = group["title"]?.GetValue<string>() ?? "";
                if (group["status"]?.GetValue<bool>() == true)
                {
                    rows.Children.Add(ConfigSectionLabel(title));
                    rows.Children.Add(BuildPluginStatus(dir));
                    continue;
                }
                var names = (group["fields"] as System.Text.Json.Nodes.JsonArray)?
                    .Select(n => n?.GetValue<string>())
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Select(n => n!)
                    .Where(n => fields?[n] is not null)
                    .ToList() ?? [];
                if (names.Count == 0)
                {
                    continue;
                }
                rows.Children.Add(ConfigSectionLabel(title));
                foreach (var name in names)
                {
                    var def = fields![name] as System.Text.Json.Nodes.JsonObject;
                    declared.Add(name);
                    if (def is not null)
                    {
                        declaredDefs[name] = def;
                    }
                    AppendConfigRow(rows, editors, name, config[name], def, config, Save, info.Id, dir);
                }
            }
            // 未声明字段
            var rest = config.Select(p => p.Key).Where(k => !declared.Contains(k)).ToList();
            if (rest.Count > 0)
            {
                rows.Children.Add(ConfigSectionLabel("其他"));
                foreach (var key in rest)
                {
                    AppendConfigRow(rows, editors, key, config[key], null, config, Save, info.Id, dir);
                }
            }
        }

        // 开关联动
        foreach (var (key, def) in declaredDefs)
        {
            var dep = def["enabledWhen"]?.GetValue<string>();
            if (string.IsNullOrEmpty(dep)
                || !editors.TryGetValue(dep, out var source)
                || !editors.TryGetValue(key, out var target)
                || source is not ToggleSwitch toggle)
            {
                continue;
            }
            void Apply() => target.IsEnabled = toggle.IsChecked == true;
            Apply();
            toggle.IsCheckedChanged += (_, _) => Apply();
        }

        return new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = new SolidColorBrush(Colors.Gray, 0.16),
            Padding = new Thickness(0, 10, 0, 0),
            Margin = new Thickness(4, 0, 4, 0),
            Child = rows,
        };
    }

    private static System.Text.Json.Nodes.JsonObject? LoadConfigSchema(string dir)
    {
        var path = System.IO.Path.Combine(dir, "config.schema.json");
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))
                as System.Text.Json.Nodes.JsonObject;
        }
        catch (Exception e)
        {
            Log.Warning($"[插件] schema 解析失败 {path}: {e.Message}");
            return null;
        }
    }

    private static TextBlock ConfigSectionLabel(string title) => new()
    {
        Text = title,
        FontSize = 13,
        FontWeight = FontWeight.SemiBold,
        Opacity = 0.9,
        Margin = new Thickness(2, 14, 0, 6),
    };

    // 配置行
    private void AppendConfigRow(StackPanel rows, Dictionary<string, Control> editors, string key,
        System.Text.Json.Nodes.JsonNode? value, System.Text.Json.Nodes.JsonObject? def,
        System.Text.Json.Nodes.JsonObject config, Action save, string pluginId, string pluginDir)
    {
        // 动作项
        if (def?["type"]?.GetValue<string>() == "action")
        {
            AppendActionRow(rows, key, def, pluginId, pluginDir);
            return;
        }
        // 默认值
        if (value is null && def?["default"] is { } fallback)
        {
            config[key] = fallback.DeepClone();
            value = config[key];
            save();
        }
        var label = def?["label"]?.GetValue<string>() ?? ConfigLabel(key);
        var desc = def?["desc"]?.GetValue<string>();
        var unit = def?["unit"]?.GetValue<string>();
        var format = def?["format"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(unit))
        {
            label = $"{label}（{unit}）";
        }

        Control editor;
        if (def?["type"]?.GetValue<string>() == "bool"
            || (value is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<bool>(out _)))
        {
            var flag = value is System.Text.Json.Nodes.JsonValue f && f.TryGetValue<bool>(out var b) && b;
            var toggle = new ToggleSwitch { IsChecked = flag, OnContent = "", OffContent = "", MinWidth = 48 };
            toggle.IsCheckedChanged += (_, _) =>
            {
                config[key] = toggle.IsChecked == true;
                save();
            };
            editor = toggle;
        }
        else if (def?["type"]?.GetValue<string>() == "number"
            || (value is System.Text.Json.Nodes.JsonValue jn && jn.TryGetValue<double>(out _)))
        {
            var number = value is System.Text.Json.Nodes.JsonValue n && n.TryGetValue<double>(out var d) ? d : 0;
            var spin = new NumericUpDown
            {
                Value = (decimal)number,
                Minimum = (decimal)(def?["min"]?.GetValue<double>() ?? 0),
                Maximum = (decimal)(def?["max"]?.GetValue<double>() ?? 100000),
                Increment = (decimal)(def?["step"]?.GetValue<double>() ?? 1),
                FormatString = format,
                Width = 168,
            };
            spin.ValueChanged += (_, _) =>
            {
                if (spin.Value is { } v)
                {
                    config[key] = (double)v;
                    save();
                }
            };
            editor = spin;
        }
        else
        {
            var box = new TextBox { Text = value?.ToString() ?? "", Width = 200 };
            box.LostFocus += (_, _) =>
            {
                config[key] = box.Text ?? "";
                save();
            };
            editor = box;
        }
        editors[key] = editor;

        var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock { Text = label, FontSize = 13 });
        if (!string.IsNullOrWhiteSpace(desc))
        {
            textCol.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 11,
                Opacity = 0.5,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 360,
            });
        }

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(2, 9, 2, 9),
        };
        Grid.SetColumn(textCol, 0);
        Grid.SetColumn(editor, 1);
        row.Children.Add(textCol);
        row.Children.Add(editor);
        if (rows.Children.Count > 1 && rows.Children[^1] is not TextBlock)
        {
            rows.Children.Add(new Border
            {
                Height = 1,
                Background = new SolidColorBrush(Colors.Gray, 0.12),
            });
        }
        rows.Children.Add(row);
    }

    // 动作按钮
    private void AppendActionRow(StackPanel rows, string key,
        System.Text.Json.Nodes.JsonObject def, string pluginId, string pluginDir)
    {
        var command = def["command"]?.GetValue<string>() ?? key;
        var idleText = def["buttonText"]?.GetValue<string>() ?? "执行";
        var activeText = def["activeText"]?.GetValue<string>() ?? "中断";
        var statusKey = def["activeStatusKey"]?.GetValue<string>();
        var label = def["label"]?.GetValue<string>() ?? command;
        var desc = def["desc"]?.GetValue<string>();

        var loaded = PluginService.Plugins
            .FirstOrDefault(p => string.Equals(p.Manifest.Id, pluginId, StringComparison.Ordinal))
            ?.Status == PluginLoadStatus.Loaded;
        if (!loaded)
        {
            desc = "插件未加载，按钮不可用";
        }

        var btn = new Button { Content = idleText, MinWidth = 110, IsEnabled = loaded };
        Log.Info($"[插件] 配置动作按钮 {pluginId}:{command} 可用={loaded}");
        void Sync()
        {
            if (string.IsNullOrEmpty(statusKey))
            {
                return;
            }
            btn.Content = ReadStatusFlag(pluginDir, statusKey) ? activeText : idleText;
        }
        Sync();
        btn.Click += (_, _) =>
        {
            PluginService.SendCommand(pluginId, command);
            Sync();
        };

        // 状态刷新
        if (loaded && !string.IsNullOrEmpty(statusKey))
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => Sync();
            btn.AttachedToVisualTree += (_, _) => timer.Start();
            btn.DetachedFromVisualTree += (_, _) => timer.Stop();
        }

        var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock { Text = label, FontSize = 13 });
        if (!string.IsNullOrWhiteSpace(desc))
        {
            textCol.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 11,
                Opacity = 0.5,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 360,
            });
        }

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(2, 9, 2, 9),
        };
        Grid.SetColumn(textCol, 0);
        Grid.SetColumn(btn, 1);
        row.Children.Add(textCol);
        row.Children.Add(btn);
        if (rows.Children.Count > 1 && rows.Children[^1] is not TextBlock)
        {
            rows.Children.Add(new Border
            {
                Height = 1,
                Background = new SolidColorBrush(Colors.Gray, 0.12),
            });
        }
        rows.Children.Add(row);
    }

    // 读取状态
    private static bool ReadStatusFlag(string dir, string key)
    {
        try
        {
            var path = System.IO.Path.Combine(dir, "status.json");
            if (!File.Exists(path))
            {
                return false;
            }
            return System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))
                   is System.Text.Json.Nodes.JsonObject status
                   && status[key] is System.Text.Json.Nodes.JsonValue value
                   && value.TryGetValue<bool>(out var flag)
                   && flag;
        }
        catch
        {
            return false;
        }
    }

    // 运行状态
    private Control BuildPluginStatus(string dir)
    {
        // 定时刷新
        var host = new ContentControl();
        void Refresh() => host.Content = BuildPluginStatusContent(dir);
        Refresh();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Refresh();
        host.AttachedToVisualTree += (_, _) => timer.Start();
        host.DetachedFromVisualTree += (_, _) => timer.Stop();
        return host;
    }

    private Control BuildPluginStatusContent(string dir)
    {
        var items = new List<(string Label, string Value)>();
        var path = System.IO.Path.Combine(dir, "status.json");
        try
        {
            if (File.Exists(path)
                && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))
                    is System.Text.Json.Nodes.JsonObject status)
            {
                foreach (var pair in status)
                {
                    var text = pair.Value is System.Text.Json.Nodes.JsonValue value
                               && value.TryGetValue<bool>(out var flag)
                        ? (flag ? "是" : "否")
                        : pair.Value?.ToString() ?? "—";
                    items.Add((ConfigStatusLabel(pair.Key), text));
                }
            }
        }
        catch (Exception e)
        {
            Log.Debug($"[插件] status 读取失败 {path}: {e.Message}");
        }
        if (items.Count == 0)
        {
            items.Add(("运行状态", "插件尚未上报"));
        }

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto"),
        };
        for (var i = 0; i < items.Count && i < 6; i++)
        {
            var cell = new StackPanel
            {
                Spacing = 2,
                Margin = new Thickness(2, 6, 2, 6),
                Children =
                {
                    new TextBlock { Text = items[i].Label, FontSize = 11, Opacity = 0.5 },
                    new TextBlock
                    {
                        Text = items[i].Value,
                        FontSize = 13,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 1,
                    },
                },
            };
            Grid.SetColumn(cell, i % 2);
            Grid.SetRow(cell, i / 2);
            grid.Children.Add(cell);
        }
        return grid;
    }

    private static string ConfigStatusLabel(string key) => key switch
    {
        "state" => "运行状态",
        "position" => "监测位置",
        "pollAt" => "最近轮询",
        "lastEvent" => "最近事件",
        "lastError" => "最近错误",
        "testActive" => "演练状态",
        _ => key,
    };

    private static string ConfigLabel(string key) => key switch
    {
        "latitude" => "纬度",
        "longitude" => "经度",
        "intensityThreshold" => "烈度阈值",
        "drill" => "演练模式",
        "drillOnce" => "启动时演练一次",
        "drillEvery" => "演练间隔秒数",
        "pollSeconds" => "轮询秒数",
        _ => key,
    };

    // 详情
    private int _detailRenderVersion;

    private void RenderPluginDetail(PluginInfo? info, bool marketTab)
    {
        var version = ++_detailRenderVersion;
        var host = _pluginsDetailHost;
        if (host is null)
        {
            return;
        }
        host.Children.Clear();
        _detailProgressText = null;
        if (info is null)
        {
            host.Children.Add(MakeDetailEmptyState());
            return;
        }
        if (!info.MetadataReady && !PluginMetaStore.IsNotFound(info.Id))
        {
            host.Children.Add(BuildDetailSkeleton());
            return;
        }
        var root = new StackPanel { Spacing = 12 };
        host.Children.Add(root);
        DispatcherTimer.RunOnce(() => BuildPluginDetailHeaderChunk(root, info, version), TimeSpan.FromMilliseconds(10), DispatcherPriority.Background);
    }

    private void BuildPluginDetailHeaderChunk(StackPanel root, PluginInfo info, int version)
    {
        if (version != _detailRenderVersion)
        {
            return;
        }
        var swDetail = System.Diagnostics.Stopwatch.StartNew();
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(4, 8, 4, 0) };
        var chip = MakeIconChip(
            info.MetaPending && string.IsNullOrEmpty(info.IconSource) ? "__skeleton__" : info.IconSource,
            info.IsLocal ? FASymbol.AllApps : FASymbol.Shop, 60);
        chip.VerticalAlignment = VerticalAlignment.Top;
        chip.Margin = new Thickness(0, 0, 8, 0);
        header.Children.Add(chip);

        var textCol = new StackPanel { Spacing = 4 };
        var displayName = string.IsNullOrWhiteSpace(info.Name) ? info.Id : info.Name;
        textCol.Children.Add(new TextBlock { Text = displayName, FontSize = 24, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
        // 元信息行
        var meta = new WrapPanel { Orientation = Orientation.Horizontal };
        void AddMetaText(string? t)
        {
            if (string.IsNullOrEmpty(t))
            {
                return;
            }
            meta.Children.Add(new TextBlock { Text = t, FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
        }
        void AddMetaSep()
        {
            if (meta.Children.Count > 0)
            {
                meta.Children.Add(new TextBlock { Text = "|", FontSize = 12, Opacity = 0.35, Margin = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
            }
        }
        var ver = info.IsLocal ? info.LocalVersion : info.MarketVersion;
        AddMetaText(string.IsNullOrEmpty(ver) ? null : ver);
        // 仅 http(s) 才给主页入口
        if (PluginFs.IsHttpUrl(info.Homepage))
        {
            AddMetaSep();
            var homepage = info.Homepage;
            var link = new TextBlock
            {
                Text = Tr("settings.plugins.homepage_link"),
                FontSize = 12,
                Foreground = AccentBrush(),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            };
            link.PointerPressed += (_, _) =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = homepage, UseShellExecute = true });
                }
                catch (Exception e)
                {
                    Log.Warning($"[设置/插件] 打开主页失败: {e.Message}");
                }
            };
            meta.Children.Add(link);
        }
        if (!string.IsNullOrEmpty(info.Author))
        {
            AddMetaSep();
            AddMetaText(info.Author);
        }
        textCol.Children.Add(meta);
        Grid.SetColumn(textCol, 1);
        header.Children.Add(textCol);

        // 头部菜单
        if (info.IsLocal && info.Directory is not null)
        {
            var moreBtn = MakeToolButton(GlyphIcon('\uE712', 14), Tr("settings.plugins.more"));
            moreBtn.VerticalAlignment = VerticalAlignment.Top;
            var openItem = new MenuItem { Header = Tr("settings.plugins.open_folder"), Icon = FAIcons.Icon(FASymbol.Folder, 14) };
            openItem.Click += (_, _) =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = info.Directory, UseShellExecute = true });
                }
                catch (Exception e)
                {
                    Log.Warning($"[设置/插件] 打开目录失败: {e.Message}");
                }
            };
            var uninstallItem = new MenuItem { Header = Tr("settings.plugins.uninstall"), Icon = FAIcons.Icon(FASymbol.Dismiss, 14) };
            uninstallItem.Click += (_, _) => _ = UninstallPluginAsync(info);
            var flyout = new MenuFlyout();
            flyout.Items.Add(openItem);
            flyout.Items.Add(uninstallItem);
            moreBtn.Flyout = flyout;
            Grid.SetColumn(moreBtn, 2);
            header.Children.Add(moreBtn);
        }
        root.Children.Add(header);
        // 下载进度
        if (_downloadingPluginId == info.Id)
        {
            var dlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(4, 0, 0, 0) };
            dlRow.Children.Add(new FAProgressRing { Width = 16, Height = 16, IsIndeterminate = true });
            _detailProgressText = new TextBlock
            {
                Text = _downloadPercent < 0
                    ? Tr("settings.plugins.market_downloading_unknown")
                    : AppUtils.Tr("settings.plugins.market_downloading", ("percent", ((int)_downloadPercent).ToString())),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            dlRow.Children.Add(_detailProgressText);
            root.Children.Add(dlRow);
        }
        GlimpseonMain.JankLog($"[JANK] PluginDetail header {swDetail.ElapsedMilliseconds}ms id={info.Id}");
        var docsHost = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        DispatcherTimer.RunOnce(() => BuildPluginDetailDocsChunk(root, docsHost, info, version), TimeSpan.FromMilliseconds(12), DispatcherPriority.Background);
    }

    private void BuildPluginDetailDocsChunk(StackPanel root, StackPanel docsHost, PluginInfo info, int version)
    {
        if (version != _detailRenderVersion)
        {
            return;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        docsHost.Children.Add(BuildReadmeContent(info));
        GlimpseonMain.JankLog($"[JANK] PluginDetail readme {sw.ElapsedMilliseconds}ms");
        DispatcherTimer.RunOnce(() => BuildPluginDetailTabsChunk(root, docsHost, info, version), TimeSpan.FromMilliseconds(12), DispatcherPriority.Background);
    }

    private void BuildPluginDetailTabsChunk(StackPanel root, StackPanel docsHost, PluginInfo info, int version)
    {
        if (version != _detailRenderVersion)
        {
            return;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Control configContent = BuildPluginConfigCard(info) is { } card
            ? new StackPanel { Margin = new Thickness(0, 4, 0, 0), Children = { card } }
            : new TextBlock
            {
                Text = Tr("settings.plugins.no_config"),
                FontSize = 13,
                Opacity = 0.6,
                Margin = new Thickness(0, 8, 0, 0),
            };
        GlimpseonMain.JankLog($"[JANK] PluginDetail config {sw.ElapsedMilliseconds}ms");
        sw.Restart();
        var docs = new TabItem
        {
            Header = Tr("settings.plugins.tab_docs"),
            Padding = new Thickness(12, 2, 12, 2),
            MinHeight = 32,
            FontSize = 13,
            Content = docsHost,
        };
        var config = new TabItem
        {
            Header = Tr("settings.plugins.tab_config"),
            Padding = new Thickness(12, 2, 12, 2),
            MinHeight = 32,
            FontSize = 13,
            Content = configContent,
        };
        root.Children.Add(new TabControl
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            Margin = new Thickness(-2, -6, -2, 0),
            ItemsSource = new[] { docs, config },
        });
        GlimpseonMain.JankLog($"[JANK] PluginDetail tabs {sw.ElapsedMilliseconds}ms");
    }

    // Markdown
    private static Control CreateMarkdownViewer(string markdown) => LightMarkdown.Render(markdown);

    private Control BuildReadmeContent(PluginInfo info)
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(4, 4, 4, 0) };
        if (info.IsLocal && info.Status == PluginLoadStatus.Error && !string.IsNullOrEmpty(info.Error))
        {
            panel.Children.Add(new FAInfoBar
            {
                Severity = FAInfoBarSeverity.Error,
                Message = info.Error,
                IsOpen = true,
                IsClosable = false,
            });
        }
        if (string.IsNullOrEmpty(info.ReadmeSource))
        {
            if (info.MetaPending)
            {
                panel.Children.Add(BuildReadmeSkeleton());
                return panel;
            }
            panel.Children.Add(new TextBlock { Text = Tr("settings.plugins.no_readme"), FontSize = 13, Opacity = 0.6 });
            return panel;
        }
        // 已缓存
        if (ReadmeCache.TryGetValue(info.ReadmeSource, out var cached))
        {
            panel.Children.Add(CreateMarkdownViewer(StripLeadingHeading(cached)));
            return panel;
        }
        // 未缓存
        var holder = new StackPanel { Spacing = 10 };
        holder.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, HorizontalAlignment = HorizontalAlignment.Stretch });
        var skeleton = BuildReadmeSkeleton();
        holder.Children.Add(skeleton);
        panel.Children.Add(holder);
        var source = info.ReadmeSource;
        _ = Task.Run(async () =>
        {
            string? doc = null;
            for (var attempt = 0; attempt < 3 && doc is null; attempt++)
            {
                if (attempt > 0)
                {
                    await Task.Delay(1500);
                }
                doc = await GetMarkdownAsync(source);
                if (ReadmeMissing.ContainsKey(source))
                {
                    break;
                }
            }
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    StopPulse(skeleton);
                    holder.Children.Clear();
                    holder.Children.Add(doc is null
                        ? new TextBlock { Text = Tr("settings.plugins.no_readme"), FontSize = 13, Opacity = 0.6 }
                        : CreateMarkdownViewer(StripLeadingHeading(doc)));
                }
                catch
                {
                }
            });
        });
        return panel;
    }

    private Control BuildDetailSkeleton()
    {
        var root = new StackPanel { Spacing = 12 };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var chip = new Border
        {
            Width = 60,
            Height = 60,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Colors.Gray, 0.14),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 8, 0),
        };
        StartPulse(chip);
        header.Children.Add(chip);
        var bars = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0) };
        var nameBar = new Border { Height = 20, Width = 180, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Colors.Gray, 0.18) };
        StartPulse(nameBar);
        var metaBar = new Border { Height = 12, Width = 260, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Colors.Gray, 0.14) };
        StartPulse(metaBar);
        bars.Children.Add(nameBar);
        bars.Children.Add(metaBar);
        Grid.SetColumn(bars, 1);
        header.Children.Add(bars);
        root.Children.Add(header);
        root.Children.Add(BuildReadmeSkeleton());
        return root;
    }

    // 详情空态
    private Control MakeDetailEmptyState()
    {
        var icon = FAIcons.Icon(FASymbol.AllApps, 40);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        return new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 10,
            Opacity = 0.5,
            Children =
            {
                icon,
                new TextBlock { Text = Tr("settings.plugins.detail_empty"), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
    }

    private async Task InstallMarketPluginAsync(MarketPlugin mp)
    {
        if (_pluginsPageHost is null)
        {
            return;
        }
        if (_downloadingPluginId is not null)
        {
            Info(_pluginsPageHost, FAInfoBarSeverity.Warning, Tr("settings.plugins.busy"));
            return;
        }
        _downloadingPluginId = mp.Id;
        _downloadPercent = -1;
        RenderMarketList();
        if (_isMarketTab && _selectedMarketId == mp.Id && PluginCatalog.Find(mp.Id) is { } selected)
        {
            RenderPluginDetail(selected, true);
        }
        try
        {
            var result = await PluginMarket.InstallFromMarketAsync(mp, pct =>
                Dispatcher.UIThread.Post(() =>
                {
                    _downloadPercent = pct;
                    if (_detailProgressText is not null)
                    {
                        _detailProgressText.Text = pct < 0
                            ? Tr("settings.plugins.market_downloading_unknown")
                            : AppUtils.Tr("settings.plugins.market_downloading",
                                ("percent", ((int)Math.Clamp(pct, 0, 100)).ToString()));
                    }
                }));
            _downloadingPluginId = null;
            if (result.Ok)
            {
                await Common.ConfirmPendingRestartAsync(Common.ResolveActiveWindow(this),
                    AppUtils.Tr("settings.plugins.import_success", ("name", result.Message)),
                    AppUtils.Tr("settings.restart_required_desc"));
            }
            else if (result.Code == PluginOperationCode.ShaMismatch)
            {
                Info(_pluginsPageHost, FAInfoBarSeverity.Error, Tr("settings.plugins.market_sha_mismatch"));
            }
            else
            {
                Info(_pluginsPageHost, FAInfoBarSeverity.Error, AppUtils.Tr("settings.plugins.import_failed", ("error", result.Message)));
            }
        }
        catch (Exception e)
        {
            _downloadingPluginId = null;
            Info(_pluginsPageHost, FAInfoBarSeverity.Error, AppUtils.Tr("settings.plugins.import_failed", ("error", e.Message)));
        }
        RefreshCatalog();
        RenderMarketList();
        RebuildPluginList();
    }

    // 通用小件

    private static Color AccentColor() => Common.ParseAccentColor(Config.ThemeColor.Value);

    private static IBrush AccentBrush() => new SolidColorBrush(AccentColor());

    // Segoe Fluent 字图标
    private static FAFontIcon GlyphIcon(char glyph, double fontSize = 16) => new()
    {
        FontFamily = FAIcons.SymbolsFont,
        Glyph = glyph.ToString(),
        FontSize = fontSize,
    };

    // 透明工具小按钮
    private static Button MakeToolButton(object content, string? tooltip)
    {
        var btn = new Button
        {
            Content = content,
            Padding = new Thickness(8, 5, 8, 5),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrEmpty(tooltip))
        {
            ToolTip.SetTip(btn, tooltip);
        }
        return btn;
    }

    // 条目右下角小按钮
    private static Button MakeItemIconButton(char glyph, string tooltip, bool accent = false)
        => MakeRoundIconButton(GlyphIcon(glyph, 14), tooltip, accent);

    // 28×28 圆形图标按钮
    private static Button MakeRoundIconButton(object content, string? tooltip, bool accent = false)
    {
        var btn = new Button
        {
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = content,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        if (accent)
        {
            btn.Classes.Add("accent");
        }
        if (!string.IsNullOrEmpty(tooltip))
        {
            ToolTip.SetTip(btn, tooltip);
        }
        return btn;
    }

    // 右上角状态小图标
    private static FAFontIcon StatusGlyph(char glyph, Color? foreground = null, string? tooltip = null)
    {
        var icon = GlyphIcon(glyph, 16);
        if (foreground is not null)
        {
            icon.Foreground = new SolidColorBrush(foreground.Value);
        }
        if (!string.IsNullOrEmpty(tooltip))
        {
            ToolTip.SetTip(icon, tooltip);
        }
        icon.VerticalAlignment = VerticalAlignment.Center;
        return icon;
    }

    // 列表条目
    private sealed class PluginListItemUi
    {
        public Border Root = null!;
        public Border Bar = null!;
        public Control Content = null!;
        public Color Accent;

        public void SetSelected(bool selected)
        {
            Bar.IsVisible = selected;
            Root.Background = selected ? new SolidColorBrush(Accent, 0.10) : Brushes.Transparent;
            Content.Margin = new Thickness(selected ? 8 : 4, 0, 0, 0);
        }
    }

    private PluginListItemUi MakeListItemRoot(bool selected, Control content)
    {
        var accent = AccentColor();
        var host = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var bar = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(accent),
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 2, 0, 2),
            IsVisible = selected,
        };
        host.Children.Add(bar);
        content.Margin = new Thickness(selected ? 8 : 4, 0, 0, 0);
        Grid.SetColumn(content, 1);
        host.Children.Add(content);
        var root = new Border
        {
            Background = selected ? new SolidColorBrush(accent, 0.10) : Brushes.Transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 11, 10, 11),
            Child = host,
        };
        return new PluginListItemUi { Root = root, Bar = bar, Content = content, Accent = accent };
    }

    // 条目主体
    private PluginListItemUi BuildPluginListItem(
        string pluginId,
        string? iconSource,
        FASymbol fallbackIcon,
        string name,
        string description,
        bool dimmed,
        List<Control> statusIcons,
        Control? bottomActions,
        bool selected,
        Action activate,
        bool skeleton = false)
    {
        var grid = new Grid
        {
            // 图标/文本/徽标/操作 四列
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            RowDefinitions = new RowDefinitions("*,*"),
        };
        var chip = MakeIconChip(iconSource, fallbackIcon, 48);
        chip.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetRowSpan(chip, 2);
        grid.Children.Add(chip);

        Control nameNode = skeleton
            ? SkeletonBar(140, 15)
            : new TextBlock { Text = name, FontSize = 16, FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(nameNode, 1);
        grid.Children.Add(nameNode);

        Control descNode = skeleton
            ? SkeletonBar(220, 11)
            : new TextBlock
            {
                Text = string.IsNullOrEmpty(description) ? pluginId : description,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
        Grid.SetColumn(descNode, 1);
        Grid.SetRow(descNode, 1);
        grid.Children.Add(descNode);

        if (statusIcons.Count > 0)
        {
            var badges = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            foreach (var b in statusIcons)
            {
                badges.Children.Add(b);
            }
            Grid.SetColumn(badges, 2);
            grid.Children.Add(badges);
        }

        if (bottomActions is not null)
        {
            bottomActions.VerticalAlignment = VerticalAlignment.Bottom;
            bottomActions.HorizontalAlignment = HorizontalAlignment.Right;
            bottomActions.Margin = new Thickness(4, 0, 0, 0);
            Grid.SetColumn(bottomActions, 3);
            Grid.SetRow(bottomActions, 0);
            Grid.SetRowSpan(bottomActions, 2);
            grid.Children.Add(bottomActions);
        }

        var item = MakeListItemRoot(selected, grid);
        if (dimmed)
        {
            item.Root.Opacity = 0.75;
        }
        item.Root.PointerReleased += (_, _) => activate();
        return item;
    }

    // 图标 chip
    private Border MakeIconChip(string? source, FASymbol fallback, double size)
    {
        var chip = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Max(6, size / 6)),
            Background = new SolidColorBrush(Colors.Gray, 0.14),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
            Child = FAIcons.IconCenter(fallback, size * 0.45),
        };
        if (source == "__skeleton__")
        {
            chip.Child = null;
            StartPulse(chip);
            return chip;
        }
        if (string.IsNullOrWhiteSpace(source))
        {
            return chip;
        }
        if (IconBitmapCache.TryGetValue(source, out var cached))
        {
            SetChipImage(chip, cached, size);
            return chip;
        }
        chip.Child = null;
        StartPulse(chip);
        LoadIconIntoChipAsync(chip, source, size);
        return chip;
    }

    // 骨架条
    private static Border SkeletonBar(double width, double height)
    {
        var bar = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Colors.Gray, 0.18),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        StartPulse(bar);
        return bar;
    }

    // 骨架动画
    private static void StartPulse(Control target)
    {
        var visual = Avalonia.Rendering.Composition.ElementComposition.GetElementVisual(target);
        if (visual is null)
        {
            return;
        }
        var anim = visual.Compositor.CreateScalarKeyFrameAnimation();
        anim.Target = "Opacity";
        anim.Duration = TimeSpan.FromSeconds(2);
        anim.IterationBehavior = Avalonia.Rendering.Composition.Animations.AnimationIterationBehavior.Forever;
        anim.InsertKeyFrame(0f, 0.5f);
        anim.InsertKeyFrame(0.5f, 0.8f, Easing.Parse("0.80, 0.00, 0.40, 1.00"));
        anim.InsertKeyFrame(1f, 0.5f, Easing.Parse("0.60, 0.00, 0.20, 1.00"));
        visual.StartAnimation("Opacity", anim);
    }

    // 内容就绪
    private static void StopPulse(Control target)
    {
        var visual = Avalonia.Rendering.Composition.ElementComposition.GetElementVisual(target);
        if (visual is not null)
        {
            var anim = visual.Compositor.CreateScalarKeyFrameAnimation();
            anim.Target = "Opacity";
            anim.Duration = TimeSpan.FromSeconds(0.01);
            anim.InsertKeyFrame(0f, 1.0f);
            visual.StartAnimation("Opacity", anim);
        }
        target.Opacity = 1;
    }

    // 说明骨架
    private static StackPanel BuildReadmeSkeleton()
    {
        var panel = new StackPanel { Spacing = 10 };
        StartPulse(panel);
        foreach (var width in new[] { 1.0, 0.92, 0.75, 0.86, 0.5 })
        {
            panel.Children.Add(new Border
            {
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Colors.Gray, 0.18),
                Width = 320 * width,
                HorizontalAlignment = HorizontalAlignment.Left,
            });
        }
        return panel;
    }

    private static void SetChipImage(Border chip, Bitmap bitmap, double size)
    {
        StopPulse(chip);
        chip.Child = new Image
        {
            Source = bitmap,
            Width = size,
            Height = size,
            Stretch = Stretch.UniformToFill,
        };
    }

    // 图标内存缓存 去重
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Bitmap> IconBitmapCache = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> IconFailures = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<byte[]?>> IconFetchTasks = new(StringComparer.Ordinal);

    private static async void LoadIconIntoChipAsync(Border chip, string source, double size)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Log.Debug($"[图标] 加载 {source} size={size}");
        var bitmap = await GetIconBitmapAsync(source);
        sw.Stop();
        Log.Debug($"[图标] {(bitmap is null ? "失败" : "完成")} {sw.ElapsedMilliseconds}ms {source}");
        if (bitmap is null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                StopPulse(chip);
                var broken = GlyphIcon('\uE9CC', 18);
                broken.Opacity = 0.4;
                broken.HorizontalAlignment = HorizontalAlignment.Center;
                broken.VerticalAlignment = VerticalAlignment.Center;
                chip.Child = broken;
            });
            return;
        }
        Dispatcher.UIThread.Post(() => SetChipImage(chip, bitmap, size));
    }

    private static async Task<Bitmap?> GetIconBitmapAsync(string source)
    {
        if (IconBitmapCache.TryGetValue(source, out var cached))
        {
            Log.Debug($"[图标] 命中内存缓存 {source} ({cached.PixelSize.Width}x{cached.PixelSize.Height})");
            return cached;
        }
        var task = IconFetchTasks.GetOrAdd(source, LoadIconBytesAsync);
        var bytes = await task;
        IconFetchTasks.TryRemove(source, out _);
        if (bytes is null)
        {
            return null;
        }
        try
        {
            var bitmap = new Bitmap(new MemoryStream(bytes));
            IconBitmapCache[source] = bitmap;
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static string IconDiskCachePath(string url)
    {
        var name = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(url)))[..24] + ".img";
        return System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Glimpseon", "iconcache", name);
    }

    // 文件直读
    private static async Task<byte[]?> LoadIconBytesAsync(string? source)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                return null;
            }
            if (System.IO.File.Exists(source))
            {
                return await File.ReadAllBytesAsync(source);
            }
            if (!PluginFs.IsHttpUrl(source))
            {
                return null;
            }
            var diskPath = IconDiskCachePath(source);
            if (File.Exists(diskPath))
            {
                try
                {
                    var cachedBytes = await File.ReadAllBytesAsync(diskPath);
                    Log.Debug($"[图标] 命中磁盘缓存 {cachedBytes.Length}B {diskPath}");
                    return cachedBytes;
                }
                catch (Exception e)
                {
                    Log.Debug($"[图标] 磁盘缓存读取失败 {diskPath}: {e.Message}");
                }
            }
            // 失败过的地址短时间内不再重试
            if (IconFailures.TryGetValue(source, out var failedAt) && DateTime.UtcNow - failedAt < TimeSpan.FromMinutes(3))
            {
                Log.Debug($"[图标] 命中失败缓存 ({(DateTime.UtcNow - failedAt).TotalSeconds:F0}s 前失败) {source}");
                return null;
            }
            Log.Debug($"[图标] 开始下载 {source}");
            var bytes = await GitHubFetch.GetBytesAsync(source);
            if (bytes is null)
            {
                IconFailures[source] = DateTime.UtcNow;
                Log.Warning($"[图标] 下载失败, 3 分钟内不再重试 {source}");
                return null;
            }
            Log.Debug($"[图标] 下载完成 {bytes.Length}B {source}");
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(diskPath)!);
                await File.WriteAllBytesAsync(diskPath, bytes);
            }
            catch
            {
            }
            IconFailures.TryRemove(source, out _);
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    // readme 缓存 并发安全
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> ReadmeCache = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<string?>> ReadmeTasks = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> ReadmeMissing = new(StringComparer.Ordinal);

    private static Task<string?> GetMarkdownAsync(string source)
        => ReadmeCache.TryGetValue(source, out var cached)
            ? Task.FromResult<string?>(cached)
            : ReadmeTasks.GetOrAdd(source, LoadMarkdownAsync);

    private static async Task<string?> LoadMarkdownAsync(string source)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                return null;
            }
            string? doc = null;
            if (PluginFs.IsHttpUrl(source))
            {
                if (ReadmeMissing.ContainsKey(source))
                {
                    return null;
                }
                var swDoc = System.Diagnostics.Stopwatch.StartNew();
                var (ok, status, text) = await GitHubFetch.TryGetStringAsync(source);
                swDoc.Stop();
                if (ok)
                {
                    doc = text;
                    Log.Info($"[说明] 加载成功 {doc!.Length} 字符 {swDoc.ElapsedMilliseconds}ms {source}");
                }
                else if (status is 404 or 410)
                {
                    ReadmeMissing[source] = true;
                    Log.Warning($"[说明] 404 没有这个文档, 视为无说明 {source}");
                }
                else
                {
                    Log.Warning($"[说明] 加载失败 (status={status}) {swDoc.ElapsedMilliseconds}ms, 将重试 {source}");
                }
            }
            else if (File.Exists(source))
            {
                doc = await File.ReadAllTextAsync(source);
            }
            if (string.IsNullOrWhiteSpace(doc))
            {
                Log.Debug($"[设置/插件] readme 取不到: {source}");
                return null;
            }
            ReadmeCache[source] = doc;
            return doc;
        }
        catch (Exception e)
        {
            Log.Warning($"[设置/插件] readme 加载失败 {source}: {e.Message}");
            return null;
        }
        finally
        {
            ReadmeTasks.TryRemove(source, out _);
        }
    }

    // 去掉 markdown 开头的一级标题
    private static string StripLeadingHeading(string markdown)
    {
        var text = markdown.TrimStart();
        if (!text.StartsWith("# ", StringComparison.Ordinal))
        {
            return markdown;
        }
        var idx = text.IndexOf('\n');
        return idx < 0 ? "" : text[(idx + 1)..].TrimStart();
    }

    private static bool MatchFilter(string id, string name, string description, string filter) =>
        name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        description.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        id.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private async Task ImportPluginAsync()
    {
        if (_pluginsPageHost is null)
        {
            return;
        }
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Glimpseon Plugin") { Patterns = ["*.gplugin", "*.zip"] }],
            });
            if (files.Count == 0)
            {
                return;
            }
            var path = files[0].Path.LocalPath;
            var result = await Task.Run(() => PluginService.InstallPackage(path));
            if (result.Ok)
            {
                await Common.ConfirmPendingRestartAsync(this,
                    AppUtils.Tr("settings.plugins.import_success", ("name", result.Message)),
                    AppUtils.Tr("settings.restart_required_desc"));
            }
            else
            {
                Info(_pluginsPageHost, FAInfoBarSeverity.Error, AppUtils.Tr("settings.plugins.import_failed", ("error", result.Message)));
            }
            RefreshCatalog();
            RebuildPluginList();
            RenderMarketList();
        }
        catch (Exception e)
        {
            Info(_pluginsPageHost, FAInfoBarSeverity.Error, AppUtils.Tr("settings.plugins.import_failed", ("error", e.Message)));
        }
    }

    private async Task UninstallPluginAsync(PluginInfo info)
    {
        if (_pluginsPageHost is null)
        {
            return;
        }
        if (!await Common.Confirm(this, Tr("settings.plugins.uninstall"),
                AppUtils.Tr("settings.plugins.uninstall_confirm", ("name", info.Name))))
        {
            return;
        }
        var result = await Task.Run(() => PluginService.Uninstall(info.Id));
        if (result.Ok && result.Code == PluginOperationCode.Pending)
        {
            Info(_pluginsPageHost, FAInfoBarSeverity.Warning,
                AppUtils.Tr("settings.plugins.uninstall_pending", ("name", info.Name)));
        }
        else if (result.Ok)
        {
            Info(_pluginsPageHost, FAInfoBarSeverity.Success, AppUtils.Tr("settings.plugins.uninstall_success", ("name", info.Name)));
        }
        else
        {
            Info(_pluginsPageHost, FAInfoBarSeverity.Error, AppUtils.Tr("settings.plugins.uninstall_failed", ("error", result.Message)));
        }
        RefreshCatalog();
        RebuildPluginList();
        RenderMarketList();
    }

    private async Task ExportConfigAsync(Panel host)
    {
        try
        {
            if (!File.Exists(Config.ConfigPath))
            {
                Info(host, FAInfoBarSeverity.Warning, Tr("settings.config_not_exist_export"));
                return;
            }
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr("settings.export_config"),
                SuggestedFileName = $"Glimpseon_Config_{DateTime.Now:yyyyMMdd_HHmmss}.json",
                FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
            });
            if (file is null)
            {
                Log.Debug("[设置/高级] 配置导出已取消");
                return;
            }
            File.Copy(Config.ConfigPath, file.Path.LocalPath, true);
            Log.Info($"[设置/高级] 配置已导出: {file.Path.LocalPath}");
            Info(host, FAInfoBarSeverity.Success, AppUtils.Tr("settings.export_success", ("path", file.Path.LocalPath)));
        }
        catch (Exception e)
        {
            Log.Error($"[设置/高级] 配置导出失败: {e.Message}");
            Info(host, FAInfoBarSeverity.Error, AppUtils.Tr("settings.export_failed", ("error", e.Message)));
        }
    }

    private async Task ImportConfigAsync(Panel host)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Tr("settings.import_config"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
            });
            if (files.Count == 0)
            {
                Log.Debug("[设置/高级] 配置导入已取消");
                return;
            }
            var path = files[0].Path.LocalPath;
            if (!File.Exists(path))
            {
                Info(host, FAInfoBarSeverity.Warning, Tr("settings.selected_file_not_exist"));
                return;
            }
            JsonObject? imported;
            try
            {
                imported = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            }
            catch (JsonException)
            {
                Info(host, FAInfoBarSeverity.Error, Tr("settings.config_json_parse_error"));
                return;
            }
            if (imported is null)
            {
                Info(host, FAInfoBarSeverity.Error, Tr("settings.config_format_error"));
                return;
            }
            if (!await Common.Confirm(this, Tr("settings.import_config"), Tr("settings.import_config_confirm")))
            {
                Log.Debug($"[设置/高级] 导入已取消: {path}");
                return;
            }
            if (File.Exists(Config.ConfigPath))
            {
                File.Copy(Config.ConfigPath, Config.ConfigPath + ".backup", true);
            }
            File.WriteAllText(Config.ConfigPath, imported.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            Config.Load();
            ApplyConfigToAllUi();
            Log.Info($"[设置/高级] 配置已导入: {path}");
            Info(host, FAInfoBarSeverity.Success, AppUtils.Tr("settings.import_success", ("path", path)));
            var owner = Common.ResolveActiveWindow(this);
            if (await Common.ConfirmRestartAsync(owner))
            {
                Log.Info("[设置] 用户确认立即重启以应用导入的配置");
                AppUtils.RequestRestart();
            }
            else
            {
                Log.Debug("[设置] 用户选择稍后重启");
            }
        }
        catch (Exception e)
        {
            Log.Error($"[设置/高级] 配置导入失败: {e.Message}");
            Info(host, FAInfoBarSeverity.Error, AppUtils.Tr("settings.import_failed", ("error", e.Message)));
        }
    }

    private async Task ResetDefaultAsync(Panel host)
    {
        try
        {
            var owner = Common.ResolveActiveWindow(this);
            if (!await Common.ConfirmRestartWithAsync(owner,
                    Tr("settings.restart_title"), Tr("settings.reset_default_confirm")))
            {
                Log.Debug("[设置/高级] 配置重置已取消");
                return;
            }
            if (File.Exists(Config.ConfigPath))
            {
                File.Delete(Config.ConfigPath);
            }
            Paths.EnsureDataDirs();
            File.WriteAllText(Config.ConfigPath, Config.DefaultCfg().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            Config.Load();
            ApplyConfigToAllUi();
            Log.Info("[设置/高级] 配置已重置为默认, 立即重启以生效");
            AppUtils.RequestRestart();
        }
        catch (Exception e)
        {
            Log.Error($"[设置/高级] 配置重置失败: {e.Message}");
            Info(host, FAInfoBarSeverity.Error, AppUtils.Tr("settings.reset_failed", ("error", e.Message)));
        }
    }
}

/// <summary>网格预览</summary>
public sealed class GridPreviewControl : Control
{
    private int _shortSideCells = 6;
    private int _insetPercent = 5;

    public GridPreviewControl()
    {
        Width = 280;
        Height = 120;
    }

    public int ShortSideCells
    {
        get => _shortSideCells;
        set
        {
            _shortSideCells = Math.Max(1, value);
            InvalidateVisual();
        }
    }

    public int InsetPercent
    {
        get => _insetPercent;
        set
        {
            _insetPercent = Math.Clamp(value, 0, 30);
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1)
        {
            return;
        }
        var dark = ThemeSense.IsDark(this);
        var bg = new SolidColorBrush(dark ? Color.FromArgb(50, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0));
        ctx.FillRectangle(bg, new Rect(0, 0, w, h), 6);

        // 内缩后区域
        var insetX = w * _insetPercent / 100.0;
        var insetY = h * _insetPercent / 100.0;
        var area = new Rect(insetX, insetY, Math.Max(0, w - insetX * 2), Math.Max(0, h - insetY * 2));
        if (area.Width <= 1 || area.Height <= 1)
        {
            return;
        }
        // 短边格子数 → 格子边长
        var cell = Math.Min(area.Height, area.Width) / _shortSideCells;
        if (cell <= 0.5)
        {
            return;
        }
        var line = new Pen(new SolidColorBrush(dark ? Color.FromArgb(120, 255, 255, 255) : Color.FromArgb(110, 0, 0, 0)), 1);
        for (var x = area.X; x <= area.Right + 0.01; x += cell)
        {
            ctx.DrawLine(line, new Point(x, area.Y), new Point(x, area.Bottom));
        }
        for (var y = area.Y; y <= area.Bottom + 0.01; y += cell)
        {
            ctx.DrawLine(line, new Point(area.X, y), new Point(area.Right, y));
        }
    }
}

/// <summary>卡片圆角预览</summary>
public sealed class CornerRadiusPreviewControl : Control
{
    private int _cardRadius = 16;
    private int _cardOpacity = 55;

    public CornerRadiusPreviewControl()
    {
        Width = 280;
        Height = 120;
    }

    public int CardRadius
    {
        get => _cardRadius;
        set
        {
            _cardRadius = Math.Clamp(value, 0, 29);
            InvalidateVisual();
        }
    }

    public int CardOpacity
    {
        get => _cardOpacity;
        set
        {
            _cardOpacity = Math.Clamp(value, 0, 100);
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1)
        {
            return;
        }
        var dark = ThemeSense.IsDark(this);
        var bg = new SolidColorBrush(dark ? Color.FromArgb(50, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0));
        ctx.FillRectangle(bg, new Rect(0, 0, w, h), 6);

        var cardRect = new Rect(w * 0.18, h * 0.18, w * 0.64, h * 0.64);
        var alpha = (byte)Math.Clamp(_cardOpacity * 255 / 100, 0, 255);
        var cardColor = dark ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 0, 0, 0);
        ctx.FillRectangle(new SolidColorBrush(cardColor), cardRect, _cardRadius);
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
