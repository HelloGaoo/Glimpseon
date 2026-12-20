# 启动流程

> [!NOTE]
> 编写者：HelloGaoo 最后修改：2026/12/17

从双击 Glimpseon.exe 到主窗口显示的完整时序

## 阶段 0 启动器 (Glimpseon.cs Launcher.Main)

```mermaid
flowchart TD
    A["枚举 PackageRoot/app-* 目录"] --> B{"record.json 存在 且 partial!=true 且解析成功"}
    B -->|"否"| B1["跳过该目录"]
    B -->|"是"| C["按 current 降序 > 版本号降序 取首个"]
    C --> D["启动 app-*/GlimpseonMain.exe"]
    D --> E["注入 env Glimpseon_PackageRoot / Glimpseon_AppDir"]
    E --> F["WaitForExit 转发退出码"]
```

## 阶段 1 主程序入口 (GlimpseonMain.Main)

```mermaid
flowchart TD
    A["Paths.EnsureDataDirs 建 data 子目录"] --> B["Config.Load 读 config.json 缺项补默认并落盘"]
    B --> C["BuildAvaloniaApp(gpu) AngleEgl > Software 渲染链"]
    C --> D["StartWithClassicDesktopLifetime"]
    D --> E{"App 退出后 Config.RestartPending"}
    E -->|"真"| F["AppUtils.RestartSelf 原进程重启"]
    E -->|"假"| G["返回退出码"]
```

## 阶段 2 RunStartupAsync (App.OnFrameworkInitializationCompleted 调用)

```mermaid
flowchart TD
    S1["1 Log.InitExceptionHooks 未捕获异常全量落盘 > 原生 MessageBox > 退出码 1"] --> S2["2 挂 ProcessExit 释放单实例互斥体 + MediaServices.Close"]
    S2 --> S3["3 打印运行环境 APP_DIR 版本 构建日期 系统 运行时 包根"]
    S3 --> S4["4 Log.Configure DebugMode 时 3 份 / 1 天"]
    S4 --> S5["5 InitTranslation + ApplyLanguageFromConfig > ApplyAccentColor 解析 ThemeColor"]
    S5 --> D1{"6 DebugMode"}
    D1 -->|"是"| S6["Config.SelfCheckAll 全量配置项序列化往返自检"]
    D1 -->|"否"| D2{"7 VerifySingleInstance Mutex Glimpseon_SingleInstance_Mutex_{A7F3...}"}
    S6 --> D2
    D2 -->|"失败"| F1["透明全屏提示 Common.Alert > Shutdown"]
    D2 -->|"成功"| D3{"8 WizardWindow.IsNeeded Setup_Wizard.json 缺失或 completed!=1"}
    D3 -->|"是"| W1["Show 向导 await WaitForWindowCloseAsync"]
    D3 -->|"否"| S9["9 SplashWindow 显示版本号与图标"]
    W1 --> S9
    S9 --> P1["10 字体初始化 InitializeFonts 3%"]
    P1 --> P2["11 后台 Downloader.CleanupTempDirectory + LogConfigSummary 5-7%"]
    P2 --> P3["12 取色 EnsureStartupAsync (壁纸源) 9-10%"]
    P3 --> P4["13 await 后台插件任务 > StartPluginEventTicker > AutomationService.Initialize / DailyPack.Start / DailyLog.SeedToday 12-16%"]
    P4 --> D5{"GLIMPSEON_DUMP_PREVIEWS 启用?"}
    D5 -->|"是 pending=0"| P5A["14 CountPending 全部最新 跳过 16→40%"]
    D5 -->|"是 pending>0"| P5B["14 DumpAllAsync 逐张上报 processed/total 16→40%"]
    D5 -->|"否"| P6
    P5A --> P6["15 new MainWindow > await InitializeAsync 分阶段 42→89% (见下表)"]
    P5B --> P6
    P6 --> P7["16 PreloadWallpaperAsync + RegisterCacheRefreshers + CacheRefresher/StorageMonitor/ResourceMonitor.Start > 0.6s 超时转后台 90→96%"]
    P7 --> P8["17 UpdateStatus completing_startup > SetProgress 100 > 预创建 FloatingBallWindow"]
    P8 --> P9["18 主窗口显示 默认离屏预热 (见下节) / GLIMPSEON_PREWARM=direct 直显"]
    P9 --> S17["19 InitTrayAfterShow(1.5s) / AutoCheckUpdate(2.5s) / FloatingBall.Show(3.2s) / SyncAutostartCfg / lifetime.MainWindow=window"]
    S17 -.->|"任一步异常"| X["Log.Critical + Native.ShowMessageBox > Shutdown(1)"]
```

### 主窗口分阶段 (MainWindow.InitializeAsync)

| 阶段 | 进度 | 实际工作 | 让出 UI |
|---|---|---|---|
| shell | 42→47 | Title / LoadWindowIcon / InitTranslation | 每阶段回调 YieldUiAsync |
| navigation | 47→50 | InitNavigation new HomeView + FAFrame / 选中主页 | 是 |
| home_layout | 50→53 | InitBackground / InitPages / InitBottomBar | 是 |
| home_widget | 53→81 | ComponentManager.LoadComponentsAsync 逐组件创建并上报 (loaded/total) | 每组件后 Yield |
| home_visibility | 81→83 | ApplyPageVisibility | 是 |
| timers | 83→87 | InitIdleDetection / InitTimeSync / InitThemeMonitor | 是 |
| settings | 87→89 | DebugMode 订阅 / InitSettingsWatch | 是 |

进度全部来自真实阶段与真实组件数量; 启动窗口只在进度动画自然到达 100 后关闭 不插入固定 Task.Delay / Thread.Sleep。

### 主窗口显示 (离屏预热)

启动画面保持可见时主窗口先在屏幕外完成布局与首帧, 再移入屏幕并关闭启动画面:

| 步骤 | 说明 |
|---|---|
| 离屏显示 | 普通窗口尺寸 = 工作区客户区, 位置在所有屏幕右侧之外 (`Screens.All.Max(Right)+200`), `ShowActivated=false` |
| 离屏预热 | `SwitchToHome` 后等待 6 个渲染节拍 (超时 4s) 完成挂载/测量/首帧 |
| 移入屏幕 | 位置改为 `(wa.X - 8*scale, wa.Y - 8*scale)` 不改变尺寸, 等 4 个渲染节拍 |
| 显形 | 等启动进度动画到 100 → `Activate()` → `splash.Close()` |
| 转最大化 | 450ms 后 `WindowState=Maximized`, 客户区尺寸不变无重排 |

- 默认即离屏预热; `GLIMPSEON_PREWARM=direct|none|off` 回退为直接 `Show` 最大化, 用于对照。
- 预热模式的可见效果: 桌面仅显示启动卡片, 主窗口出现时已带壁纸与全部卡片, 无空白帧与逐卡填充过程。
- 帧间隔/阶段耗时日志默认关闭, `GLIMPSEON_JANK=1` 时以 `[JANK]` 前缀输出。

### 子窗口预热 (WindowWarmShow)

设置 / 课程表 / 组件库窗口先离屏显示 (`ShowActivated=false`, 屏幕右侧之外) 等待 3 个渲染节拍, 再移回所属窗口居中并激活; 避免首次显示时主线程同步布局/首帧导致的可见卡顿。

## 预加载 (PreloadWallpaperAsync)

```mermaid
flowchart TD
    A{"City 有效"} -->|"是"| B["RegionDatabase.GetCoordinates 回填 Longitude/Latitude 变化才写"]
    A -->|"否"| C["后台任务按优先级取图"]
    B --> C
    C --> D{"WallpaperService.LoadCachePath 缓存命中"}
    D -->|"是"| F["后台预解码 Bitmap > UI SetWallpaperPreloaded / SetWallpaperAsync"]
    D -->|"否"| E{"Assets/wallpaper/default.jpg 存在"}
    E -->|"是"| F
    E -->|"否"| G["data/wallpaper 最近修改的 wallpaper_*.jpg"]
    G --> F
    F --> H["WallpaperView.NotifyWallpaperFetched source=cache"]
```

## 缓存刷新器 (RegisterCacheRefresher)

| Name | 间隔来源 | 开关 | Apply |
|---|---|---|---|
| weather | Weather/UpdateInterval | ShowWeather | 天气数据写缓存 |
| poetry | Poetry/UpdateInterval | ShowPoetry | 一言文本写缓存 |
| wallpaper | Wallpaper/AutoGetInterval | AutoGetInterval != never | SetWallpaperAsync + 可选 SetDesktop (SkipSave 不写内容缓存) |

配置联动 City / UpdateInterval / ShowWeather / PoetryApiUrl / WallpaperApi / AutoGetInterval 任一 ValueChanged > CacheRefresher.Invalidate 对应项

## 阶段 3 退出与重启

```mermaid
flowchart TD
    A{"CloseAction"} -->|"minimize"| B["关闭按钮最小化到托盘区"]
    A -->|"close"| C["直接退出"]
    D["设置页重启项变更 Language DpiScale LogLevel DisableLog EnableGpuAcceleration"] --> E["RequestRestart > MarkRestartPending + Shutdown"]
    E --> F["Main 尾部 RestartSelf 拉起"]
    G["更新部署完成"] --> H["生成 update_ready.bat > Shutdown > 下次启动器选择新目录 详见 Versioning.md"]
```
