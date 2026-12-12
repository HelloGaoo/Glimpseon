# Glimpseon 变更审计 · 2026-12-12

范围：`main@409d26c` + 暂存区，33 个文件，+1394 / −1324。
重心：新增 `core/LanNotificationService.cs`(656)、`Notifications.cs`(+253)、`Win32/Native.cs`(+54)、`SettingsWindow.axaml.cs`(+354)；删除 `ui/NotificationView.cs`(1188)。
编译状态：`dotnet build -t:Rebuild` 通过，仅 2 条既存 CS8601/CS8604 警告（不在本次改动行内）。

---

## 1 注释精简（已执行，24 处）

原则：名词化、去解释、≤10 字，实现即文档。

| 文件 | 旧 | 新 |
|---|---|---|
| GlimpseonMain.cs | 退出时清理媒体源与局域网服务 | 退出清理 |
| core/AppUtils.cs | ReadAllText 只吃掉一个 BOM…（3 行） | 剥离 BOM |
| LanNotificationService.cs | 局域网通知 手机网页发送 | 局域网通知服务 |
| 〃 | 音色白名单（同时驱动网页下拉） | 音色白名单 |
| 〃 | 退出忽略 | 忽略 |
| 〃 | 枚举失败只给 localhost | 兜底本机 |
| 〃 | 超时或退出 | 超时退出 |
| 〃 | 白名单，防命令行注入 | 防注入 |
| 〃 | 音色随「播报」展开 | 音色联动 |
| NotificationCenter.cs | 公告板同步：不再按等级过滤，所有类型的通知都写公告板 | 公告板同步 |
| NotificationLayout.cs | 基准字号（原按「观看距离」三档缩放…） | 基准字号 |
| Notifications.cs | 无边框：BorderOnly 外扩 8px | 无边框 |
| 〃 | 有发送人优先显示发送人 | 发送人优先 |
| 〃 | 显式定宽：SizeToContent 只作用高度 | 固定宽度 |
| 〃 | 优先中文音色 Language=804 | 中文音色 |
| 〃 | for (…) // SAPI 1-based | // 1-based |
| 〃 | 引擎类未注册 0x80045039 | 引擎未注册 |
| 〃 | 短数字走 SAPI，勿占 UI 线程 | 短数字走 SAPI |
| 〃 | shell 启动，规避作业对象限制 | 脱离作业对象 |
| 〃 | 先脱离作业对象启动：父进程在 Job 内时…（exit=5） | 作业对象拒绝 |
| Native.cs | 脱离作业对象启动子进程（CREATE_BREAKAWAY_FROM_JOB） | 脱离作业启动 |
| 〃 | `<summary>` 脱离作业对象启动，返回退出码；启动失败返回 -1 | `<summary>` 脱离作业对象启动 |
| SettingsWindow.axaml.cs | 向上弹，右缘对齐触发钮 | 右缘对齐 |
| 〃 | 开弹即重建，防旧码 | 重建防旧码 |
| 〃 | Footer 与 Header 同行，勿撑满宽度 | 限制行宽 |
| 〃 | 定宽，反馈不抖动 | 定宽防抖 |
| 〃 | 面板 236 | 面板宽 236 |
| 〃 | 原像素，见 CreateQr | 1:1 像素 |
| 〃 | 标注编码地址 | 编码地址 |
| 〃 | 整数倍模块，防插值糊边 | 整数模块 |

保留（已是 ≤5 字的有效信息）：`单槽浮层`、`单槽提示`、`就地反馈`、`同步侧栏选中`、`同文案去重`、`地址贴右`、`超宽折行`、`通知页`、`单行化`、`失败回退 SAPI`。

附带修掉：12 个文件被写成双 BOM（`﻿﻿// Glimpseon`、`docs/component-system.md` 的 `# 组件标题` 会因此不被识别为 H1），已归一为单 BOM。`AppUtils` 里那 3 行 BOM 解释正是这段根因的产物，现已压成一句。

---

## 2 冗余代码 / 多此一举

| # | 位置 | 问题 |
|---|---|---|
| R1 | NotificationLayout.cs:28-31 | `maxRatio = 0.040 > ratio = 0.030`，`Math.Min(height*ratio, height*maxRatio)` 恒取前者，整个表达式等价于 `Math.Max(min, height * 0.03)`。删 `maxRatio` 与 min/max 常量名即可。 |
| R2 | LanNotificationService.cs:106 | `Math.Clamp(Config.LanNotifyPort.Value, 1024, 65535)` 与 `ConfigItem` 的 `Clamp(value)` 重复。 |
| R3 | LanNotificationService.cs:38-40 / 155 | `Stop()` 不清 `Pin` / `Port`，靠 `IsRunning` 兜底；状态机留残值。 |
| R4 | LanNotificationService.cs:304-308 | `OPTIONS` 返回 204 但不带 `Access-Control-Allow-*`。同源页面根本不发预检，此分支是死的；要真跨源则缺头等于无效。删除。 |
| R5 | LanNotificationService.cs:291 | `RouteAsync` 又 `Split('?')` 一次——`ReadRequestAsync` 已把 `requestLine[1]` 原样传入，路径/查询应只解析一次。 |
| R6 | LanNotificationService.cs:295 | 每个 GET 都对 ~6KB `PageHtml` 做一次 `Replace`，静态预生成即可。 |
| R7 | SettingsWindow.axaml.cs `FlashCopied` | `button.Content as string` 恒为 null（Content 是 StackPanel），`oldContent` 相关的 3 个分支全是死代码。 |
| R8 | SettingsWindow.axaml.cs `BuildLanAddressCard` | `TextAlignment` / `VerticalAlignment` 初始化后立刻重设；`urls` 与 `qr.Click` 里又取一次 `Urls.FirstOrDefault()`，两套数据源。 |
| R9 | SettingsWindow.axaml.cs `BuildLanQrPanel` | 形参 `string? url` 且在调用前已判空，`IsNullOrWhiteSpace(url)` 分支不可达。 |
| R10 | SettingsWindow.axaml.cs `ShowLanToast` | 每次新建 `DispatcherTimer` 不复用，反复点击堆积已 Stop 的 timer 与闭包。 |
| R11 | SettingsWindow.axaml.cs `Info()` | 去重只比 `Message`，severity 不同也会被顶掉；O(n) 遍历可换按 key 索引。 |
| R12 | Notifications.cs:1603-1622 | 3 个候选用 `List<(string,string)>` 包装，直接三行 `await` 即可，无中间集合。 |

---

## 3 逻辑问题与 Bug

### P0-1 TTS 门闸可永久占用（核心）
`Notifications.cs:1593/1639/1649` + `1706-1745`

`PlayAudioAsync` 的完成信号只由 `MediaEnded` / `MediaFailed` / 其内部 catch 三处 `TrySetResult`。而 `await PlayAudioAsync(...)` 在 `try` 内、`TtsGate.Release()` 在 `finally`。若 completion 永不完成，finally 不执行，门闸永不释放 → **此后所有播报静默**。可达路径：

- 播放卡在解码/独占音频设备，两个事件都不触发；
- `Dispatcher.UIThread.Post` 在退出流程中被丢弃（Post 无返回值、无回退），闭包根本不执行；
- `StopPlayer()` 把 `_player.Source = null` 抢在播放前，事件源被提前置空。

修法：`TtsGate.WaitAsync(TimeSpan)`；`await Task.WhenAny(completion.Task, Task.Delay(预估时长 + 5s))`；释放放 `try/finally` 的第一层。

### P0-2 子进程无超时
`Native.cs:244` + `Notifications.cs:1671`

`WaitForSingleObject(INFINITE)` 且跑在 `Task.Run` 的线程池线程上。edge-tts 遇网络黑洞可挂 60s+：门闸长期占用、线程池被吃掉。应带 15s 超时 + `TerminateProcess`。

### P0-3 成功判定用产物大小而非退出码
`Notifications.cs:1675 / 1694`

`produced > 0` 即判成功。edge-tts 断流时会留下半截 mp3（>0B）→ 判成功 → 播放 0.x 秒或触发 `MediaFailed`。这正是"偶发失败"最像的表象。应 `code == 0 && size > 4096`。

### P1-4 SpeakPolicy 与 `"done"` 哨兵语义冲突
`Notifications.cs:1427 / 1575`，`LanNotificationService.cs:402`

```csharp
if (data.SpeakPolicy != None || data.TtsVoice != "done") SpeakText(text);
```
`TtsVoice` 默认是 `zh-CN-XiaoxiaoNeural`，于是任何只设 `SpeakPolicy=None` 的请求**照样朗读**——策略被 `||` 架空。同时 `"done"` 是把"禁用"塞进音色字段的魔数。建议只判 `SpeakPolicy`，LAN 端传 `Speak ? voice : ""`，删掉 `"done"`。

### P1-5 MediaPlayer 未 Dispose
`Notifications.cs:1720 / 1773`

每次播报 new 一个 `MediaPlayer`，只做 `Pause()` + `Source = null`，从不 `Dispose()`。长跑一节课后音频会话/句柄累积，后续播放开始 `MediaFailed`。

### P1-7 Accept 循环吞异常后永久退出
`LanNotificationService.cs:252`

`SocketException` 直接 `return`，`IsRunning` 仍为 `true`，设置页继续显示地址——用户看到"已启用"但连不上。应记日志并继续（失败计数退避）。

### P1-8 CTS 提前 Dispose 竞态
`LanNotificationService.cs:148-155 / 256`

`Stop()` 里 `Cancel → Stop → Dispose`，而 Accept 循环仍在跑；对已 Dispose 的 CTS 调 `Task.Run(..., token)` 会抛 `ObjectDisposedException`。应由循环退出后再 Dispose。

### P1-9 Restart 失败不释放 listener
`LanNotificationService.cs:107-127`

`listener.Start()` 抛异常（端口占用/权限）时 catch 里没有 `Stop()/Dispose()`，Socket 靠 GC 回收。下次同端口 Restart 容易 EADDRINUSE，表现为"改端口改回去就再也起不来"。

### P1-10 配置写入混进启动流程
`LanNotificationService.cs:172`

`EnsurePin()` 里 `Config.LanNotifyPin.Value = pin` → `ConfigItem` 同步 `Invoke(ValueChanged)` → 递归 `Restart()`，当前靠 `_restarting` 守卫吞掉，属侥幸成立。副作用应上移到 `Initialize()` / 设置层。

### P1-11 相同内容被判"发送失败"
`LanNotificationService.cs:407` + `NotificationCenter` `DedupeTtl = 3s`

`DedupeKey` 含 `Title|Content`，`Submit` 返回 `""`，LAN 统一回 429「发送过于频繁或重复」。老师 3 秒内连发两条相同内容（"安静"）会看到"发送失败"。语义上应 200 + "已忽略（重复）"。

### P1-12 访问码无失败限速
`LanNotificationService.cs:339`

6 位码、`PinEquals` 常数时间比较，但无失败计数、无锁定。同一 Wi-Fi 下 10^6 空间可枚举，教室场景（学生）风险实际。建议同 IP 失败 5 次锁 60s。

### P2-13 `_restarting` 丢弃而非排队
并发改开关+端口时最后一次变更被丢弃。

### P2-14 `show_main` 移除 notification 选项的兼容缺口
`AutomationView.cs:1029`、`Automation.cs:602`：已保存动作 `page="notification"` 现在落 `default` 静默无操作，无迁移无提示。

### P2-15 文档漂移
`docs/notification-system.md:29` 仍指向已删除的 `ui/NotificationView.cs`；`:162` 仍写 `Other.NotificationDistance`；`:305/307` 把"距离档位"标为已完成。`lan-notification.md` 写"重新打开设置页复制地址"，实际卡片已有 1s 自动刷新。

---

## 4 命名与 API 引用

| # | 项 | 说明 |
|---|---|---|
| N1 | `Native.StartDetached` | 名不副实：内部 `WaitForSingleObject(INFINITE)` 直到子进程退出才返回。语义是"脱离 Job 后同步等待"，建议 `StartBreakawayAndWait` / `RunOutsideJob`。 |
| N2 | `Notifications.RunShellAsync(file, args, expectedFile)` | 已不用 shell（`CreateProcess` / `UseShellExecute`），`expectedFile` 实为输出产物。建议 `RunTtsProcessAsync(file, args, outputFile)`。 |
| N3 | `NotificationRequest.TtsVoice` | 兼任"禁用开关"（`"done"`），字段语义被污染。 |
| N4 | `LanNotificationService.HttpRequest.Path` | 实为 request-target（含 query）。按 RFC 9112 应叫 `Target`。 |
| N5 | `Pin` / `Config.LanNotifyPin` / `_fixedPin` | 同一事实三处状态，收敛为"配置 + 运行时"两处。 |
| N6 | 配置分组 | `LanNotify*` 全部挂在 `"Notification"` 组，配置表看不出归属，建议独立 `group: "LanNotify"`。 |
| N7 | `Native.CreateProcess` 声明 | 两个问题：(a) 未显式 `EntryPoint="CreateProcessW"`，依赖 CharSet 推断；(b) `lpCommandLine` 传 `string`——文档明确 `CreateProcessW` **会就地修改**该缓冲区，传托管字符串属契约违规（字面量/冻结堆会 AV、参数可能被截断）。改 `[MarshalAs(UnmanagedType.LPWStr)] StringBuilder` 或 `char[]`。这是"偶发"级隐患。 |
| N8 | `Array.Find(TtsVoices, …).Id ?? TtsVoices[0].Id` | 依赖值元组 `default` 的 `Id` 为 null 才成立，可读性差。改 `FindIndex` + 下标。 |
| N9 | zh_TW `"lan_qr_short": "二維碼"` | "二維碼"是大陆用词，繁体习惯 `QR Code` / `行動條碼`。其余（區域網路、連接埠）正确。 |
| N10 | en_US `timetable.empty_hint` | 仍为中文（既存问题，非本次引入）。 |

三语键位完备性已校验：2045 键 × 3 完全对齐，无缺失/多余。

---

## 5 edge-tts 偶发失败：根因排序

按证据强度，不是单一原因，是几条叠加。已排除的历史根因（今天 13:48/13:59 那轮）：进程在作业对象内，普通 `CreateProcess` 被拒（`exit=5`、stderr 全空），已由 `CREATE_BREAKAWAY_FROM_JOB` + `UseShellExecute` 回退解决，连发 3/3 成功。**若失败复发，先确认 breakaway 是否真的生效**——见第 9 条。

1. **判定标准错（P0-3）** — 产物 >0B 即成功。断流会留下半截 mp3，被判成功，播放 0.x 秒或 `MediaFailed`。用户感知=“偶发没声音”。注意这是"不能重定向 stderr"换来的妥协，不是疏忽；但 `StartDetached` 本身能拿到退出码，仍可叠加 `code == 0` 判据。
2. **重试放大** — 新逻辑一次请求最多串行跑 3 个候选（venv python / PATH python / `edge-tts`），每个都打同一接口。旧逻辑失败即止；现在把"一次 403"放大成"三条 403 + 10 秒以上延迟"，越忙越失败。
3. **微软侧 `Sec-MS-GEC` 时间校验** — edge-tts 6.x 用本机时间派生校验 token，系统时间偏差 >5 分钟稳定 `403 Invalid response status`。教室机常年不校时。验证：`w32tm /query /status`，或手工跑一条 `edge-tts --text 测试 --write-media t.mp3`。
4. **PATH 里的 `python` 可能是 Microsoft Store 的 App Execution Alias stub** — 未装 Python 的机器上会拉起商店或直接失败；叠加上"无超时"，`StartDetached` 会挂住。
5. **门闸不释放（P0-1）+ 无超时（P0-2）** — 一次悬挂 → 之后全静默。这是"偶发一次后再也没声"的机制，而非同一次失败。
6. **MediaPlayer 泄漏（P1-5）** — 长跑后开始 `MediaFailed`。
7. **`CreateProcessW` 缓冲区契约（N7）** — 低概率 AV / 参数截断。
8. **`UseShellExecute = true` 回退（Notifications.cs:1683）** — `CreateNoWindow` 被忽略（控制台闪窗），且丢弃 stderr，日志只剩 exit code，403/网络错无法定位。
9. **回退路径被日志级别遮蔽（关键可观测性缺陷）** — `Native.cs:241` 的 `Log.Debug("[进程] 脱离作业启动失败: {Win32Error}")` 与 `Notifications.cs:1541/1548/1555` 全在 Debug 级，而 `Config.LogVerbosity` 默认 `Info`。于是"breakaway 被拒 → 退回 shell"这条主路径**默认一行日志都不写**，失败原因只剩 `产物 0B`。偶发问题之所以只能靠"时好时坏"来猜，根因在此。改 `Log.Warning` + 带 `Marshal.GetLastWin32Error()`。

定位手段（建议直接落进代码）：
- 失败日志提级到 Warning，并带上 `Win32 error code / exit code / 耗时 / 产物字节`；
- stderr 落盘（`2> tts_err.log`）或对 shell 路径改用 `cmd /c "... 2> err.log"`；
- `StartDetached` 换带 15s 超时的 `Process`（超时 `Kill(entireProcessTree: true)`）；
- 成功判定 `code == 0 && size > 4096`；
- 门闸 `WaitAsync(超时)` 兜底。

---

## 6 修复顺序建议

1. 成功判定 + 超时 + 门闸 finally（P0-1/2/3，三处改动，收益最大）
2. `SpeakPolicy` / `"done"` 语义清理（P1-4）
3. `MediaPlayer.Dispose()`（P1-5）
4. Accept 循环、CTS 生命周期、listener 释放（P1-7/8/9）
5. 访问码限速（P1-12）
6. 命名与冗余清理（第 2、4 节）
