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

// 主程序
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Fluid.Avalonia.Acrylic;
using System.Text.Json;
using Glimpseon.Core;
using Glimpseon.Core.Services;
using Glimpseon.Core.Win32;
using Glimpseon.UI;

namespace Glimpseon;

internal static class GlimpseonMain
{
    internal static System.Diagnostics.Stopwatch? JankWatch { get; set; }

    internal static long JankNow => JankWatch?.ElapsedMilliseconds ?? 0;

    // 诊断开关
    internal static bool JankTraceEnabled { get; } =
        IsEnvTrue("GLIMPSEON_JANK") || Environment.GetEnvironmentVariable("GLIMPSEON_PERF_SCRIPT") == "1";

    private static bool IsEnvTrue(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    // 帧间隔采集
    internal static readonly List<(long At, long Ms)> GapEvents = new();

    internal static int JankGapThreshold { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("GLIMPSEON_JANK_GAP"), out var gap) && gap >= 16 ? gap : 40;

    internal static void JankLog(string message)
    {
        if (JankTraceEnabled)
        {
            Log.Info(message);
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        Paths.EnsureDataDirs();
        Config.Load();
        CrashHandler.Init();
        if (args.Length >= 2 && args[0] == "--crash-handler")
        {
            return CrashHandler.Run(args[1]);
        }
        CrashHandler.Spawn();
        var ret = BuildAvaloniaApp(Config.EnableGpuAcceleration.Value).StartWithClassicDesktopLifetime(args);
        if (AppUtils.IsRestartPending())
        {
            CrashHandler.MarkExit("restart");
            Log.Info($"[重启] 待重启标记 exit_code={ret}");
            AppUtils.RestartSelf();
        }
        return ret;
    }

    public static AppBuilder BuildAvaloniaApp(bool gpuEnabled = true) => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .UseAcrylicPerformanceDefaults()
        // 字体先于窗口登记
        .ConfigureFonts(fontManager =>
        {
            fontManager.AddFontCollection(new HarmonyFontCollection());
            fontManager.AddFontCollection(new ClockFontCollection());
        })
        .With(new Win32PlatformOptions
        {
            RenderingMode = gpuEnabled
                ? [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software]
                : [Win32RenderingMode.Software],
        })
        .LogToTrace();

    public static async Task RunStartupAsync(ClassicDesktopStyleApplicationLifetime lifetime)
    {
        try
        {
            var bootT0 = DateTime.Now;
            StartupMetrics.Begin();

            Paths.EnsureDataDirs();
            Log.InitExceptionHooks();
            // 启动界面沿用配置主题
            ApplyConfiguredTheme();
            ThemeColorService.Initialize();

            // 崩溃退出释放互斥体
            AppDomain.CurrentDomain.ProcessExit += (_, _) => AppUtils.ReleaseSingleInstance();
            // 退出清理
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try
                {
                    LanNotificationService.Stop();
                    MediaServices.Close();
                }
                catch (Exception e)
                {
                    Log.Debug($"媒体源退出清理失败: {e.Message}");
                }
            };

            Log.Info($"APP_DIR={Paths.AppDir} 图标={Constants.AppIcon}");
            Log.Info($"版本号 {Paths.Version} 构建日期 {Paths.BuildDate}");
            Log.Info($"系统版本 {Environment.OSVersion.VersionString} 运行时 {Environment.Version}");
            Log.Info($"软件运行路径 {Paths.PackageRoot}");

            var logMaxCount = Config.DebugMode.Value ? 3 : Config.LogMaxCount.Value;
            var logMaxDays = Config.DebugMode.Value ? 1 : Config.LogMaxDays.Value;
            Log.Configure(Config.DisableLog.Value, AppUtils.ToLogLevel(Config.LogVerbosity.Value), logMaxCount, logMaxDays);
            StartupMetrics.Mark("logs");
            SystemToastService.Initialize();
            // 写日志路径指针 供崩溃接管进程定位本会话日志
            CrashHandler.WriteLogPointer();

            Telemetry.Init();

            AppUtils.InitTranslation();
            AppUtils.ApplyLanguageFromConfig();
            LanNotificationService.Initialize();
            StartupMetrics.Mark("services");

            Common.ApplyAccentColor(Common.ParseAccentColor(Config.ThemeColor.Value));

            if (Config.DebugMode.Value)
            {
                var failures = Config.SelfCheckAll();
                if (failures.Count == 0)
                {
                    Log.Info($"[配置] {Config.ItemCount} 项 序列化正常");
                }
                else
                {
                    Log.Error($"[配置] {failures.Count} 项异常:\n  " + string.Join("\n  ", failures));
                }
            }

        // 单实例检查
        if (!AppUtils.VerifySingleInstance())
        {
            Log.Warning($"{Constants.AppName} 已运行 本实例退出");
            var host = new Window
            {
                WindowDecorations = WindowDecorations.None,
                WindowState = WindowState.Maximized,
                ShowInTaskbar = false,
                CanResize = false,
                Topmost = true,
                Background = Avalonia.Media.Brushes.Transparent,
                TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent },
            };
            host.Show();
            await Common.Alert(
                host,
                AppUtils.Tr("dialog.instance_running", ("app", Constants.AppName)),
                AppUtils.Tr("dialog.instance_running_detail", ("app", Constants.AppName)),
                AppUtils.Tr("common.cancel"));
            host.Close();
            lifetime.Shutdown();
            return;
        }
        Log.Info("单实例可启动");
        Log.Debug($"自启动启动参数检测: {AppUtils.AutoStartLaunch()}");

        // 向导
        if (WizardWindow.IsNeeded())
        {
            Log.Info("首次运行 打开设置向导");
            var wizard = new WizardWindow();
            wizard.Show();
            await WaitForWindowCloseAsync(wizard);
        }

        // 后台插件
        var pluginTask = Task.Run(PluginService.InitializePlugins);
        _ = Task.Run(() => NotificationCenter.Instance.SnapshotAll(8));
        _ = Task.Run(() =>
        {
            try
            {
                ScheduleStore.EnsureDefaults();
            }
            catch (Exception e)
            {
                Log.Warning($"[启动] 课表档案初始化失败: {e.Message}");
            }
        });

        // Splash
        var splash = new SplashWindow(Paths.Version, Paths.GetResourcePath(Constants.AppIcon));
        splash.Show();
        splash.SetProgress(0);

        // 运行环境
        splash.UpdateStatus(AppUtils.Tr("splash.initializing_fonts"));
        splash.SetProgress(3);
        await YieldUiAsync();
        AppUtils.InitializeFonts();

        splash.UpdateStatus(AppUtils.Tr("splash.cleaning_temp"));
        splash.SetProgress(5);
        await YieldUiAsync();
        _ = Task.Run(() => Downloader.CleanupTempDirectory());

        splash.UpdateStatus(AppUtils.Tr("splash.loading_config"));
        splash.SetProgress(7);
        await YieldUiAsync();
        LogConfigSummary();

        // 取色须先于预览导出
        if (ThemeColorService.IsWallpaperSource)
        {
            splash.UpdateStatus(AppUtils.Tr("splash.extracting_theme"));
            splash.SetProgress(9);
            await YieldUiAsync();
            await ThemeColorService.EnsureStartupAsync();
        }
        splash.SetProgress(10);
        await YieldUiAsync();
        StartupMetrics.Mark("theme");

        // 插件后台
        splash.UpdateStatus(AppUtils.Tr("splash.loading_plugins"));
        splash.SetProgress(12);
        await YieldUiAsync();
        await pluginTask;
        StartPluginEventTicker();
        StartupMetrics.Mark("plugins");

        // 自动化
        AutomationService.Initialize();

        // 日更包
        DailyPack.Start();
        DailyLog.SeedToday();
        splash.SetProgress(16);
        await YieldUiAsync();

        // 预览导出
        var previewDump = Environment.GetEnvironmentVariable("GLIMPSEON_DUMP_PREVIEWS");
        if (string.IsNullOrWhiteSpace(previewDump)
            && File.Exists(Path.Combine(AppContext.BaseDirectory, "DUMP_PREVIEWS")))
        {
            previewDump = Path.Combine(AppContext.BaseDirectory, "obj", "preview-new");
        }
        if (!string.IsNullOrWhiteSpace(previewDump))
        {
            var only = Environment.GetEnvironmentVariable("GLIMPSEON_DUMP_ONLY");
            var defs = (string.IsNullOrWhiteSpace(only)
                ? BuiltinComponentDefinitions.All
                : BuiltinComponentDefinitions.All.Where(d => d.Id == only)).ToArray();
            var force = IsEnvTrue("GLIMPSEON_DUMP_PREVIEWS_FORCE");
            var pending = ComponentPreviewRenderer.CountPending(previewDump, defs, force);
            if (pending == 0)
            {
                Log.Info($"[PREVIEW] 全部为最新 跳过导出 ({defs.Length} 个)");
            }
            else
            {
                splash.UpdateStatus(AppUtils.Tr("splash.exporting_previews", ("current", 0), ("total", defs.Length)));
                await YieldUiAsync();
                try
                {
                    Log.Info($"[PREVIEW] 导出 {previewDump} 待更新 {pending}/{defs.Length}");
                    var (exported, skipped) = await ComponentPreviewRenderer.DumpAllAsync(previewDump, defs, force,
                        async (processed, total) =>
                        {
                            splash.UpdateStatus(AppUtils.Tr("splash.exporting_previews", ("current", processed), ("total", total)));
                            splash.SetProgress(16 + 24.0 * processed / Math.Max(1, total));
                            await YieldUiAsync();
                        });
                    Log.Info($"[PREVIEW] 导出完成 更新 {exported} 跳过 {skipped}");
                }
                catch (Exception e)
                {
                    Log.Warning($"[PREVIEW] 导出失败: {e.Message}");
                }
            }
        }
        splash.SetProgress(40);
        await YieldUiAsync();
        StartupMetrics.Mark("preview");

        // 壁纸预解码
        var preloadWallpaperPath = WallpaperService.GetActivePath();
        Task<Bitmap?>? preloadBitmapTask = null;
        if (preloadWallpaperPath is not null)
        {
            preloadBitmapTask = Task.Run<Bitmap?>(() =>
            {
                try
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var bitmap = new Bitmap(preloadWallpaperPath);
                    JankLog($"[JANK] 壁纸后台预解码 {watch.ElapsedMilliseconds}ms");
                    return bitmap;
                }
                catch (Exception e)
                {
                    Log.Warning($"[PRELOAD] 壁纸预解码失败: {e.Message}");
                    return null;
                }
            });
        }

        // 主窗口
        splash.UpdateStatus(AppUtils.Tr("splash.creating_main_window"));
        splash.SetProgress(42);
        await YieldUiAsync();
        async Task ReportMainAsync(string stage, int current, int total)
        {
            switch (stage)
            {
                case "shell":
                    splash.SetProgress(current == 0 ? 44 : 47);
                    break;
                case "navigation":
                    splash.SetProgress(current == 0 ? 47 : 50);
                    break;
                case "home_layout":
                    splash.SetProgress(current == 0 ? 50 : 53);
                    break;
                case "home_widget":
                    splash.UpdateStatus(AppUtils.Tr("splash.loading_components", ("current", current), ("total", total)));
                    splash.SetProgress(53 + 28.0 * current / Math.Max(1, total));
                    break;
                case "home_visibility":
                    splash.SetProgress(current == 0 ? 81 : 83);
                    break;
                case "timers":
                    splash.SetProgress(current == 0 ? 83 : 87);
                    break;
                case "settings":
                    splash.SetProgress(current == 0 ? 87 : 89);
                    break;
            }
            await YieldUiAsync();
        }
        var window = new MainWindow();
        await window.InitializeAsync(ReportMainAsync);
        StartupMetrics.Mark("main");
        Log.Info("创建主窗口 完成");

        // 预加载
        splash.UpdateStatus(AppUtils.Tr("splash.preloading"));
        splash.SetProgress(90);
        await YieldUiAsync();

        // 预建关于页
        AboutView? startupAbout = null;
        if (Config.AutoCheckUpdate.Value)
        {
            var aboutWatch = System.Diagnostics.Stopwatch.StartNew();
            startupAbout = window.EnsureAboutView();
            JankLog($"[JANK] EnsureAboutView(hidden) {aboutWatch.ElapsedMilliseconds}ms");
        }

        // 界面预热
        var prewarmTask = ControlPrewarm.RunAsync(splash, window.EnsureDebugView());

        var preloadTask = PreloadWallpaperAsync(window, preloadWallpaperPath, preloadBitmapTask);
        RegisterCacheRefreshers(window);
        AppUtils.CacheRefresher.Start();
        StorageMonitor.Start();
        ResourceMonitor.Start();
        var startupTask = Task.WhenAll(preloadTask, prewarmTask);
        var finished = await Task.WhenAny(startupTask, Task.Delay(1200));
        if (finished != startupTask)
        {
            Log.Warning($"预加载超时1.2s 转后台");
        }
        StartupMetrics.Mark("preload");

        splash.SetProgress(96);
        await YieldUiAsync();
        splash.UpdateStatus(AppUtils.Tr("splash.completing_startup"));
        splash.SetProgress(100);
        // 预建悬浮球
        FloatingBallWindow? floatingBall = null;
        try
        {
            var floatWatch = System.Diagnostics.Stopwatch.StartNew();
            floatingBall = new FloatingBallWindow();
            JankLog($"[JANK] FloatingBall ctor(in splash) {floatWatch.ElapsedMilliseconds}ms");
        }
        catch (Exception e)
        {
            Log.Warning($"悬浮球初始化失败: {e.Message}");
        }
        // 预热模式
        var prewarmMode = (Environment.GetEnvironmentVariable("GLIMPSEON_PREWARM") ?? "").Trim().ToLowerInvariant();
        var directShow = prewarmMode is "direct" or "none" or "off";
        if (directShow)
        {
            await splash.WaitForProgressAsync(100);
            await YieldUiAsync();
            splash.Close();
        }
        StartupMetrics.Mark("done");
        Log.Info($"总启动耗时{(DateTime.Now - bootT0).TotalSeconds:F2}s");

        var jankWatch = new System.Diagnostics.Stopwatch();
        JankWatch = jankWatch;
        jankWatch.Start();
        if (JankTraceEnabled)
        {
            JankLog($"[JANK] ShowStart tick={Environment.TickCount64}");
            var lastTick = 0L;
            var jankTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            jankTimer.Tick += (_, _) =>
            {
                var now = jankWatch.ElapsedMilliseconds;
                if (lastTick > 0 && now - lastTick > JankGapThreshold)
                {
                    GapEvents.Add((now, now - lastTick));
                    JankLog($"[JANK] frame gap {now - lastTick}ms at t={now}");
                }
                lastTick = now;
                if (now > (PerfScript.Enabled ? PerfScript.MaxRunMs : 45000))
                {
                    jankTimer.Stop();
                }
            };
            window.Opened += (_, _) => JankLog($"[JANK] MainWindow.Opened t={jankWatch.ElapsedMilliseconds}");
            var homeLoadedForRaf = false;
            var rafRequested = false;
            window.HomeView.Loaded += (_, _) =>
            {
                homeLoadedForRaf = true;
                JankLog($"[JANK] HomeLoaded(t) t={jankWatch.ElapsedMilliseconds}");
            };
            window.HomeView.LayoutUpdated += (_, _) =>
            {
                if (homeLoadedForRaf && !rafRequested)
                {
                    rafRequested = true;
                    JankLog($"[JANK] requestRafAfterLayout t={jankWatch.ElapsedMilliseconds}");
                    window.RequestAnimationFrame(_ => JankLog($"[JANK] rafFired t={jankWatch.ElapsedMilliseconds}"));
                }
            };
            jankTimer.Start();
        }
        var showWatch = System.Diagnostics.Stopwatch.StartNew();
        var primary = window.Screens.Primary;
        var wa = primary?.WorkingArea ?? new PixelRect(0, 0, 1920, 1032);
        var sc = primary?.Scaling ?? 1;
        if (!directShow)
        {
            // 离屏预热
            var maxRight = window.Screens.All.Count > 0 ? window.Screens.All.Max(s => s.Bounds.Right) : wa.Right;
            var offscreen = new PixelPoint(maxRight + 200, wa.Y);
            window.ShowActivated = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.WindowState = WindowState.Normal;
            window.Width = Math.Round(wa.Width / sc);
            window.Height = Math.Round(wa.Height / sc);
            window.Show();
            window.Position = offscreen;
            JankLog($"[JANK] Offscreen show {showWatch.ElapsedMilliseconds}ms t={jankWatch.ElapsedMilliseconds} cs={window.ClientSize} pos={window.Position}");
            window.SwitchToHome();
            var warmTask = WaitForRenderSettledAsync(window, 6);
            if (await Task.WhenAny(warmTask, Task.Delay(4000)) != warmTask)
            {
                Log.Warning("离屏预热超时 继续显示");
            }
            JankLog($"[JANK] Offscreen settled t={jankWatch.ElapsedMilliseconds} cs={window.ClientSize} pos={window.Position}");
            var revealWatch = System.Diagnostics.Stopwatch.StartNew();
            // 移入屏幕
            var inset = (int)Math.Round(8 * sc);
            window.Position = new PixelPoint(wa.X - inset, wa.Y - inset);
            await WaitForRenderSettledAsync(window, 4);
            await splash.WaitForProgressAsync(100);
            await YieldUiAsync();
            window.ShowActivated = true;
            window.Activate();
            JankLog($"[JANK] Offscreen reveal {revealWatch.ElapsedMilliseconds}ms t={jankWatch.ElapsedMilliseconds} cs={window.ClientSize} fs={window.FrameSize} pos={window.Position}");
            splash.Close();
            showWatch = revealWatch;
            // 转最大化
            DispatcherTimer.RunOnce(() =>
            {
                try
                {
                    if (!window.IsVisible)
                    {
                        return;
                    }
                    var maxWatch = System.Diagnostics.Stopwatch.StartNew();
                    window.WindowState = WindowState.Maximized;
                    JankLog($"[JANK] Maximize after reveal {maxWatch.ElapsedMilliseconds}ms t={jankWatch.ElapsedMilliseconds} cs={window.ClientSize} fs={window.FrameSize} pos={window.Position}");
                }
                catch (Exception e)
                {
                    Log.Warning($"最大化失败: {e.Message}");
                }
            }, TimeSpan.FromMilliseconds(700));
        }
        else
        {
            window.Show();
            window.WindowState = WindowState.Maximized;
            window.SwitchToHome();
        }
        JankLog($"[JANK] Show+layout {showWatch.ElapsedMilliseconds}ms t={jankWatch.ElapsedMilliseconds} screen={window.Screens.Primary?.Bounds} wa={window.Screens.Primary?.WorkingArea} scale={window.Screens.Primary?.Scaling} rs={window.RenderScaling} cs={window.ClientSize} fs={window.FrameSize} pos={window.Position}");

        // --navtest 导航自测
        if (Environment.GetCommandLineArgs().Contains("--navtest"))
        {
            _ = window.RunNavTestAsync();
        }

        // 延后托盘
        DispatcherTimer.RunOnce(() => window.InitTrayAfterShow(), TimeSpan.FromMilliseconds(1500));

        // 延后更新
        if (startupAbout is not null)
        {
            DispatcherTimer.RunOnce(() =>
            {
                try
                {
                    var aboutWatch = System.Diagnostics.Stopwatch.StartNew();
                    startupAbout.CheckUpdateAuto();
                    JankLog($"[JANK] CheckUpdateAuto {aboutWatch.ElapsedMilliseconds}ms t={jankWatch.ElapsedMilliseconds}");
                }
                catch (Exception e)
                {
                    Log.Warning($"检查更新失败: {e.Message}");
                }
            }, TimeSpan.FromSeconds(2.5));
        }

        // 直达设置页
        var startPage = Environment.GetCommandLineArgs().Contains("--settings")
            ? "plugins"
            : Environment.GetEnvironmentVariable("GLIMPSEON_START_PAGE");
        if (!string.IsNullOrWhiteSpace(startPage))
        {
            if (startPage.Equals("debug", StringComparison.OrdinalIgnoreCase))
            {
                if (Config.DebugMode.Value)
                {
                    // 等待导航
                    Dispatcher.UIThread.Post(window.SwitchToDebug, DispatcherPriority.Background);
                }
                else
                {
                    Log.Warning("调试页需开启调试模式");
                }
            }
            else
            {
                var settings = window.OpenSettingsWindow();
                settings.ShowPage(startPage);
                var pluginId = Environment.GetEnvironmentVariable("GLIMPSEON_START_PLUGIN");
                if (!string.IsNullOrWhiteSpace(pluginId))
                {
                    settings.ShowInstalledPlugin(pluginId);
                }
            }
        }

        // 延后悬浮球
        if (floatingBall is not null)
        {
            DispatcherTimer.RunOnce(() =>
            {
                try
                {
                    var floatWatch = System.Diagnostics.Stopwatch.StartNew();
                    floatingBall.Show();
                    JankLog($"[JANK] FloatingBall.Show {floatWatch.ElapsedMilliseconds}ms t={jankWatch.ElapsedMilliseconds}");
                }
                catch (Exception e)
                {
                    Log.Warning($"悬浮球初始化失败: {e.Message}");
                }
            }, TimeSpan.FromSeconds(3.2));
        }

        var autoWatch = System.Diagnostics.Stopwatch.StartNew();
        AppUtils.SyncAutostartCfg();
        JankLog($"[JANK] SyncAutostartCfg {autoWatch.ElapsedMilliseconds}ms t={jankWatch.ElapsedMilliseconds}");

        lifetime.ShutdownMode = ShutdownMode.OnMainWindowClose;
        lifetime.MainWindow = window;
        if (PerfScript.Enabled)
        {
            _ = PerfScript.RunAsync(window);
        }
        }
        catch (Exception e)
        {
            Log.Critical($"[启动异常] {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            Native.ShowMessageBox($"{e.GetType().Name}: {e.Message}\n\n详见 data/log/ 日志", "Glimpseon 启动失败");
            lifetime.Shutdown(1);
        }
    }

    private static async Task WaitForRenderSettledAsync(MainWindow window, int ticks)
    {
        if (!window.HomeView.IsLoaded)
        {
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
            {
                window.HomeView.Loaded -= OnLoaded;
                loaded.TrySetResult();
            }
            window.HomeView.Loaded += OnLoaded;
            await loaded.Task;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            if (++count < ticks)
            {
                return;
            }
            timer.Stop();
            tcs.TrySetResult();
        };
        timer.Start();
        await tcs.Task;
    }

    // 启动期应用主题
    internal static void ApplyConfiguredTheme()
    {
        if (Application.Current is not { } app)
        {
            return;
        }
        app.RequestedThemeVariant = Config.ThemeMode.Value switch
        {
            ThemeMode.Light => Avalonia.Styling.ThemeVariant.Light,
            ThemeMode.Dark => Avalonia.Styling.ThemeVariant.Dark,
            _ => Avalonia.Styling.ThemeVariant.Default,
        };
    }

    // 插件事件
    private static DispatcherTimer? _pluginTickTimer;
    private static string? _lastCourseSignature;
    private static string? _lastClassStateSignature;
    private static void StartPluginEventTicker()
    {
        _pluginTickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pluginTickTimer.Tick += (_, _) =>
        {
            try
            {
                var now = AppUtils.PreciseNow();
                if (PluginEventBus.HasSubscribers(PluginApi.EventTimeTick))
                {
                    PluginEventBus.RaiseTimeTick(now);
                }
                // 只有真订阅课表/时段事件时才去算课表
                var needCourse = PluginEventBus.HasSubscribers(PluginApi.EventCourseChanged);
                var needState = PluginEventBus.HasSubscribers(PluginApi.EventClassStateChanged);
                if (!needCourse && !needState)
                {
                    _lastCourseSignature = null;
                    _lastClassStateSignature = null;
                    return;
                }
                List<ScheduleRow> rows;
                try
                {
                    rows = TimetableScheduleProvider.GetTodaySchedule();
                }
                catch (Exception e)
                {
                    Log.Warning($"[插件事件] 课表计算失败: {e.Message}");
                    return;
                }

                // 当前正课行
                ScheduleRow? classRow = rows.FirstOrDefault(r => r.IsCurrent && !r.IsBreak);
                var courseSignature = classRow is null ? "" : $"{classRow.Index}|{classRow.Subject}|{classRow.StartTime}-{classRow.EndTime}";
                if (needCourse && courseSignature != _lastCourseSignature)
                {
                    _lastCourseSignature = courseSignature;
                    PluginEventBus.RaiseCourseChanged(classRow);
                }

                // 三态
                var nowTime = TimeOnly.FromDateTime(now);
                PluginClassPhase phase;
                ScheduleRow? next = null;
                var breakRemaining = 0;
                if (classRow is not null)
                {
                    phase = PluginClassPhase.Class;
                }
                else if (rows.FirstOrDefault(r => r.IsCurrent && r.IsBreak) is { } breakRow)
                {
                    phase = PluginClassPhase.Break;
                    next = rows.FirstOrDefault(r => !r.IsBreak && TimeOnly.TryParse(r.StartTime, out var st) && nowTime < st);
                    if (next is not null && TimeOnly.TryParse(next.StartTime, out var nextStart))
                    {
                        breakRemaining = Math.Max(0, (int)(nextStart.ToTimeSpan() - nowTime.ToTimeSpan()).TotalSeconds);
                    }
                }
                else
                {
                    phase = PluginClassPhase.AfterSchool;
                    next = rows.FirstOrDefault(r => !r.IsBreak && TimeOnly.TryParse(r.StartTime, out var st) && nowTime < st);
                }

                // 课间倒计时按 5s 触发
                var stateSignature = $"{phase}|{classRow?.Subject}|{next?.Index}|{breakRemaining / 5}";
                if (stateSignature != _lastClassStateSignature)
                {
                    _lastClassStateSignature = stateSignature;
                    PluginEventBus.RaiseClassStateChanged(new PluginClassState
                    {
                        Phase = phase,
                        Current = classRow,
                        Next = next,
                        BreakRemainingSeconds = breakRemaining,
                    });
                }
            }
            catch (Exception e)
            {
                Log.Warning($"[插件事件] 节拍分发异常: {e.Message}");
            }
        };
        _pluginTickTimer.Start();
        Log.Info("[插件事件] 秒级节拍已启动");
        _ = PluginMarket.AutoUpdateAsync();
    }

    private static void LogConfigSummary()    {
        Log.Info($"主窗口 主题={Config.ThemeMode.Value} 颜色={Config.ThemeColor.Value} DPI={Config.DpiScale.Value} 语言={Config.Language.Value}");
        Log.Info($"日志配置 禁用={Config.DisableLog.Value} 级别={Config.LogVerbosity.Value} 条目={Config.LogMaxCount.Value} 保留={Config.LogMaxDays.Value}");
        Log.Info($"其他 关闭={Config.CloseAction.Value} 多实例={Config.AllowMultipleInstances.Value} 调试={Config.DebugMode.Value} 自启={Config.AutoStart.Value}");
        Log.Info($"下载配置 下载源={Config.DownloadSource.Value}");
        Log.Info($"壁纸配置 保存={Config.WallpaperSaveLimit.Value} 间隔={Config.AutoGetInterval.Value} 同步桌面={Config.AutoSyncToDesktop.Value} api={Config.WallpaperApi.Value}");
        Log.Info($"外观配置 背景模糊半径={Config.BackgroundBlurRadius.Value}");
        Log.Info($"时间配置 显示秒={Config.ShowClockSeconds.Value} 显示农历={Config.ShowLunarCalendar.Value}");
        Log.Info($"天气配置 城市={Config.City.Value} 间隔={Config.WeatherUpdateInterval.Value}");
        Log.Info($"学校信息配置 启用={Config.ShowSchoolInfo.Value} 学校={Config.School.Value} 班级={Config.SchoolClass.Value}");
        Log.Info($"自动配置 空闲开={Config.AutoOpenOnIdle.Value} 空闲={Config.IdleMinutes.Value} 检查更新={Config.AutoCheckUpdate.Value}");
    }

    private static async Task PreloadWallpaperAsync(MainWindow window, string? predecodedPath, Task<Bitmap?>? predecodedTask)
    {
        try
        {
            var cityName = Config.City.Value;
            if (!string.IsNullOrWhiteSpace(cityName))
            {
                var (lon, lat) = new RegionDatabase().GetCoordinates(cityName);
                if (lon is not null && lat is not null
                    && (Math.Abs(Config.Longitude.Value - lon.Value) > 1e-6 || Math.Abs(Config.Latitude.Value - lat.Value) > 1e-6))
                {
                    Config.Longitude.Value = lon.Value;
                    Config.Latitude.Value = lat.Value;
                    Log.Info($"[PRELOAD] 城市>坐标回填 {cityName} ({lon:F4}, {lat:F4})");
                }
            }
        }
        catch (Exception e)
        {
            Log.Warning($"[PRELOAD] 城市>坐标回填失败: {e.Message}");
        }

        await Task.Run(async () =>
        {
            Bitmap? predecoded = null;
            try
            {
                var path = WallpaperService.GetActivePath();
                if (path is null)
                {
                    Log.Warning("[PRELOAD] 无可用壁纸");
                    return;
                }
                if (predecodedTask is not null)
                {
                    try
                    {
                        predecoded = await predecodedTask;
                    }
                    catch (Exception e)
                    {
                        Log.Warning($"[PRELOAD] 壁纸预解码异常: {e.Message}");
                    }
                    if (predecoded is not null && !string.Equals(path, predecodedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        predecoded.Dispose();
                        predecoded = null;
                    }
                }
                Log.Info($"[PRELOAD] 壁纸预取 {path}");
                var bitmap = predecoded;
                predecoded = null;
                await Dispatcher.UIThread.InvokeAsync(async () => await ApplyWallpaperPreloadAsync(window, path, bitmap));
            }
            catch (Exception e)
            {
                predecoded?.Dispose();
                Log.Error($"[PRELOAD] {e.Message}");
            }
        });
    }

    private static async Task ApplyWallpaperPreloadAsync(MainWindow window, string path, Bitmap? predecoded)
    {
        if (predecoded is not null)
        {
            window.HomeView.SetWallpaperPreloaded(path, predecoded);
        }
        else
        {
            await window.HomeView.SetWallpaperAsync(path);
        }
        window.WallpaperView?.NotifyWallpaperFetched(path, AppUtils.Tr("wallpaper.source_cache"));
    }

    private static async Task ApplyWallpaperFromCacheAsync(MainWindow window, string path, string source)
    {
        try
        {
            await window.HomeView.SetWallpaperAsync(path);
            window.WallpaperView?.NotifyWallpaperFetched(path, source);
        }
        catch (Exception e)
        {
            Log.Warning($"[PRELOAD] 壁纸应用失败: {e.Message}");
        }
    }

    // 缓存
    private static void RegisterCacheRefreshers(MainWindow window)
    {
        // 天气
        AppUtils.CacheRefresher.Register(new AppUtils.CacheRefresher.Entry
        {
            Name = "weather",
            Interval = () => Config.WeatherUpdateInterval.Value,
            Enabled = () => Config.ShowWeather.Value,
            Fetch = async () =>
            {
                var data = await WeatherService.FetchAllAsync();
                return data;
            },
        });
        // 一言
        AppUtils.CacheRefresher.Register(new AppUtils.CacheRefresher.Entry
        {
            Name = "poetry",
            Interval = () => Config.PoetryUpdateInterval.Value,
            Enabled = () => Config.ShowPoetry.Value,
            Fetch = async () =>
            {
                var text = await PoetryService.GetPoetryAsync();
                return text is null ? null : JsonSerializer.SerializeToElement(text);
            },
        });
        // 壁纸
        AppUtils.CacheRefresher.Register(new AppUtils.CacheRefresher.Entry
        {
            Name = "wallpaper",
            Interval = () => Config.AutoGetInterval.Value,
            AutoEnabled = () => Config.AutoGetInterval.Value != "never",
            SkipSave = true,
            Fetch = async () =>
            {
                var path = await WallpaperService.FetchAsync();
                if (path is null)
                {
                    return null;
                }
                return AppUtils.GetCachedContent("wallpaper", ignoreExpiry: true);
            },
            Apply = data =>
            {
                if (data is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("path", out var p) && p.GetString() is { } path)
                {
                    var source = root.TryGetProperty("source", out var sEl) ? sEl.GetString() ?? "" : "";
                    _ = ApplyWallpaperFromCacheAsync(window, path, source);
                    if (Config.AutoSyncToDesktop.Value)
                    {
                        _ = Task.Run(() => WallpaperService.SetDesktop(path));
                    }
                }
            },
        });
        // 配置变更
        Config.City.ValueChanged += _ => AppUtils.CacheRefresher.Invalidate("weather");
        Config.WeatherUpdateInterval.ValueChanged += _ => AppUtils.CacheRefresher.Invalidate("weather");
        Config.ShowWeather.ValueChanged += v => { if (v) { AppUtils.CacheRefresher.Invalidate("weather"); } };
        Config.PoetryApiUrl.ValueChanged += _ => AppUtils.CacheRefresher.Invalidate("poetry");
        Config.WallpaperApi.ValueChanged += _ => AppUtils.CacheRefresher.Invalidate("wallpaper");
        Config.AutoGetInterval.ValueChanged += _ => AppUtils.CacheRefresher.Invalidate("wallpaper");
        WallpaperService.Applied += (path, source) =>
            Dispatcher.UIThread.Post(() => _ = ApplyWallpaperFromCacheAsync(window, path, source));
    }

    private static async Task YieldUiAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static async Task WaitForWindowCloseAsync(Window window)
    {
        var tcs = new TaskCompletionSource();
        window.Closed += (_, _) => tcs.TrySetResult();
        await tcs.Task;
    }
}
