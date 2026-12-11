# 通知系统设计

> [!NOTE]
> 编写者：HelloGaoo 最后修改：2026/12/07
> 状态：P0–P4 已实现（设置页含通知分组）；P5 插件加载成功，插件详情分文档/配置两栏。三种形态已按大屏重做材质与排版，全屏启用亚克力分层。

## 1 结论

**把通知层抽成全局独立服务，是同类桌面应用的成熟做法，不是过度设计。**

核心原则：组件、插件、系统服务、自动化都只是**生产者**；通知中心是唯一的队列与调度方；角标、横幅、全屏、语音、历史是**消费者**。生产者不持有窗口、不直接操作 UI 线程、不各自实现限流。

同类项目佐证：

| 项目 | 做法 | 可借鉴点 |
| --- | --- | --- |
| ClassIsland | `INotificationHostService` + `PriorityQueue<NotificationRequest, NotificationPriority>` + `INotificationConsumer` + `NotificationPlayingTicket` | 优先级队列、来源注册、播放票据、渠道（Channel）配置 |
| ClassIsland 提醒 V2 | `NotificationProviderBase<TSettings>` + `NotificationProviderInfo` + `NotificationChannelInfo` | 提供方带设置界面、按渠道单独开关与排序 |
| v2rayN | 静态事件总线 `AppEvents` + 单例 `NoticeManager` | 业务层只调单例门面，不依赖具体 UI |
| HIS Desktop | PubSub 事件总线 + 五级通知（Info/Success/Warning/Error/Critical） | 严重度直接映射展示时长、音效、是否模态 |
| DevDash | `fingerprint` 去重 + 通知中心 + 按类型偏好 | 去重键持久化、已读未读、按通知类型开关 |

Glimpseon 的映射：通知中心承担 ClassIsland 的 HostService 角色；`PluginEventBus` 继续只管业务事件，不重复承担通知派发；公告板退化为通知历史的一个视图，不再是独立通道。

## 2 现状盘点（P0 改造前）

| 调用方 | 代码位置 | 现状 | 问题 |
| --- | --- | --- | --- |
| 通知页 | `ui/NotificationView.cs:51` | 私有 `NotificationManager` + 本地队列 + 10s 定时检查 | 只服务手动队列，插件通知不进这里 |
| 插件 | `core/Plugins.cs:278` | 静态 `NotifManager` + 500ms 限流 + 3s 文本去重 | 紧急通知会被限流丢弃；限流状态是 `PluginContext` 实例字段，只限单个插件 |
| 自动化动作 | `core/Automation.cs:519` | 每次调用 `new NotificationManager().HandleNotification(...)` | 实例无状态累积，无法取消、更新、查询 |
| 自动化朗读 | `core/Automation.cs:538` | 每次 `new NotificationManager().SpeakOnly(...)` | 与通知播报争抢播放器 |
| 公告板 | `core/Notifications.cs:42` | `Announcements` 独立 JSON + `Changed` 事件 | 与通知是两套存储，只有开关 `NotificationSyncBoard` 松散联动 |
| 插件事件 | `core/PluginEvents.cs:43` | `TimeTick` / `CourseChanged` / `ClassStateChanged` / `AppClosing` | 无通知相关事件，插件无法监听或接管通知 |

数据模型缺陷：`core/Notifications.cs:177` 的 `NotificationRequest` 只有类型、内容、时长、颜色、字号、TTS 参数。没有 Id、来源、优先级、去重键、确认状态、过期时间，因此抢占、就地更新、回溯、按来源静音都无法实现。

语音缺陷：`NotificationManager.HandleNotification`（:609）无条件 `SpeakText`，`PlayAudio`（:803）每次先 `StopPlayer`；并发调用互相掐断。当前 TTS 走 Python edge-tts 联网合成，延迟不可控，不能用于倒计时逐秒播报。

展示缺陷：`CornerPopupWindow` 的 `_activeCount` 是静态值，只在打开时计算偏移，前方窗口关闭后不重排；`FullscreenPopupWindow` 只有定时关闭，没有确认动作。

## 3 目标架构

```text
生产者                     调度核心                        消费者
组件 ─┐
插件 ─┼─> NotificationCenter ─> 策略层 ─> 优先级队列 ─> 角标 / 横幅 / 全屏 / TTS / 历史
服务 ─┤        (单例)           去重  静音             ↑
自动化 ─┘                      限流  抢占             │
                                                     └─ Cancel / Update 反向控制
```

职责边界：

- **NotificationCenter**：唯一队列、唯一 ID 分配、唯一调度时钟。线程安全，外部线程可直接提交。
- **策略层**：去重、优先级排序、来源开关、免打扰、限流、抢占。全部是纯函数 + 配置，可单测。
- **消费者**：只负责渲染与播报，不决定"该不该显示"。通过票据（Ticket）持有执行句柄，支持取消。
- **历史**：所有进入队列的通知都落盘，包括被去重的、被取消的、未读的。

## 4 数据模型

`NotificationRequest` 扩展字段（全部给默认值，旧调用零改动）：

| 字段 | 类型 | 说明 | 默认 |
| --- | --- | --- | --- |
| `Id` | string | 唯一标识，由中心分配 | 自动生成 |
| `Source` | string | 来源标识，如 `clock`、`plugin:com.hellogaaoo.earthquake` | `"system"` |
| `SourceId` | string | 来源内子标识，如组件实例 ID | `""` |
| `Channel` | string | 渠道，供用户按类型开关与排序 | `"default"` |
| `Priority` | enum | `Low` / `Normal` / `High` / `Emergency` | `Normal` |
| `Severity` | enum | `Info` / `Success` / `Warning` / `Error` / `Critical` | `Info` |
| `Title` | string | 标题，角标与全屏显示 | `""` |
| `Content` | string | 正文 | `""` |
| `DedupeKey` | string | 去重键，空则退化为来源+标题+正文 | `""` |
| `RequireAck` | bool | 是否需要用户确认 | `false` |
| `CreatedAt` / `ExpiresAt` | DateTime? | 创建与过期时间 | 自动 / `null` |
| `Duration` | int | 展示秒数 | `5` |
| `Type` | string | `corner` / `scroll` / `fullscreen` | `corner` |
| `SpeakPolicy` | enum | `None` / `Once` | `None` |
| `Slots` | JsonObject | 通用槽位数据，中心按 7.5 协议渲染 | `null` |

**槽位协议**：`Slots` 是唯一由渲染器解释的结构化载荷，六个槽位如下。`Title` / `Content` / `Actions` 是扁平兼容写法，提交时归一化到槽位。

| 槽位 | 类型 | 必填 | 渲染位置 | 约束 |
| --- | --- | --- | --- | --- |
| `headline` | string | 是 | 全屏主区左 / 角标标题 / 横幅正文 | ≤12 汉字 |
| `subline` | string | 否 | `headline` 下方 | ≤16 汉字 |
| `metric` | {value, unit, label, progress?} | 否 | 全屏主区中 | value ≤8 字符；progress 0–1 |
| `facts` | [{label, value}] | 否 | 全屏信息带 | ≤6 项；label ≤4 汉字；value ≤10 字符 |
| `instruction` | string | 否 | 行动条左 | ≤20 汉字 |


**优先级与严重度分离**：`Severity` 决定外观（图标、色条、时长、音效），`Priority` 决定排队与抢占。地震预警是 `Severity=Critical` + `Priority=Emergency`；"作业已提交"是 `Severity=Success` + `Priority=Low`。

兼容性：`BgColor` / `BgAlpha` / `TextColor` / `FontSize` / `FontWeight` / `Speed` / `TtsVoice` / `TtsRate` / `TtsVolume` 保留，作为调用方覆盖项；不提供时由 `Style` + `Severity` 按第 7 节令牌推导。

渠道（Channel）：`Source` 下区分告警类型，例如插件 `plugin:com.hellogaaoo.earthquake` 含 `alert` 与 `drill`。命名规则：`<source>.<channel>`，插件渠道必须带插件前缀；设置页暂未提供按渠道开关。

## 5 对外 API

核心门面（组件、服务、自动化统一使用）：

```csharp
NotificationCenter.Instance.Submit(NotificationRequest req) -> string id
NotificationCenter.Instance.Update(string id, NotificationRequest patch) -> bool
NotificationCenter.Instance.Cancel(string id, string reason) -> bool
NotificationCenter.Instance.History(int skip, int take) -> IReadOnlyList<NotificationRecord>
NotificationCenter.Instance.Subscribe(INotificationConsumer consumer, int priority)
```

组件直接使用 `NotificationCenter.Instance`，不引入额外门面。

插件上下文新增（保持旧接口可用）：

| API | 说明 |
| --- | --- |
| `Context.Notify(NotificationRequest req)` | 结构化提交，返回 Id |
| `Context.UpdateNotification(string id, NotificationRequest patch)` | 就地刷新，用于倒计时/进度 |
| `Context.CancelNotification(string id)` | 取消 |

旧接口处置：

- `PluginContext.ShowNotification(string, int, string, bool)` 保留，内部转为 `Submit`，标记 `Obsolete` 但不删除。
- `SpeakOnly` 保留，转为 `SpeakPolicy` 的纯语音请求，进入同一 TTS 队列。
- `new NotificationManager().HandleNotification(...)` 的调用点逐步替换；类本身暂不删除，改为委托给中心。
- `Announcements` 保留作为公告板数据源，但写入改为订阅通知历史的 `Critical`/`Error` 渠道，不再由插件单独调用。

## 6 生命周期与规则

1. **提交**：任意线程调用 `Submit`，中心校验内容非空、来源已注册、字段范围合法；不合法直接返回错误原因，不进队列。
2. **分配身份**：生成 Id，写入 `CreatedAt`，补齐默认值。
3. **去重**：按 `DedupeKey`（默认 `Source|SourceId|Channel|Title|Content`）+ TTL（默认 3 秒）判断；同一事件的不同更新按 `Id` 走 `Update`。
4. **策略过滤**：来源开关 → 静音 → 免打扰时段。紧急级别豁免静音与免打扰，但仍受全局并发上限约束。
5. **入队**：`Priority` 降序，同级按 `CreatedAt` 升序。`Emergency` 置顶。
6. **抢占**：`Emergency` 显示时，正在展示的 `Low`/`Normal` 收起并重新入队；全屏层同时只保留一个 `Emergency`，后来的同组事件走 `Update`。
7. **展示**：消费者拉取票据，按票据控制遮罩与详情两段时序；图标、色条、文案由 `Severity` 推导。
8. **更新与取消**：`Update` 只改内容与倒计时，不新增历史；`Cancel` 立即收起并写一条 `cancelled` 记录。
9. **确认与过期**：`RequireAck` 的通知必须点"知道了"；窗口聚焦时 Esc 等价；到期未确认写为未读历史。所有通知最终落 `data/user/notifications.json`，保留最近 200 条。

限流规则：只限制非紧急通知。每来源每分钟最多 20 条，全局同时展示最多 4 个角标、1 个横幅、1 个全屏。超限时不丢弃，转为"有 N 条通知被折叠"的汇总角标。

TTS 规则：单通道队列，`Emergency` 可打断普通播报。倒计时数字使用本地离线语音，联网 edge-tts 仅用于普通文本；同一 Id 的倒计时更新复用一个语音通道，不重复启动合成进程。

## 7 大屏 Fluent 布局规范

设计目标：通知在 65–98 英寸教室一体机上、最远 3–10 m 座位可读。当前"简陋"的根因不是缺装饰，而是三条：字号写死像素、信息只有一层、桌面小窗口的几何直接放大到全屏。改造原则是**按屏幕比例定尺寸、按距离定字号、按层级分区块**，视觉语言复用 Fluent 的材质、描边与动效，不另做皮肤。

### 7.1 人因基线

| 依据 | 结论 | 本项目取值 |
| --- | --- | --- |
| Windows 版式指南 | 按有效像素（DIP）设计，10 英尺大屏与近屏同等清晰；最小 14px 半粗 / 12px 常规；标题半粗、正文常规、默认左对齐 | 字号全部按 DIP，禁止按物理分辨率硬编码；标题 `SemiBold`，正文 `Normal` |
| Fluent 几何 | 控件约 4epx、浮层约 8epx，间距取 4epx 倍数 | 通知卡 16、内块 8，间距只用 4/8/12/16/24 |
| Fluent 材质 | Mica 为窗口底、Acrylic 为轻 dismiss 浮层、Smoke 为模态遮罩；材质缺失需纯色回退 | 全屏用 Smoke 遮罩 + Acrylic 卡，角标用 Acrylic；不支持时纯色 + 1px 描边 |
| 教室显示匹配 | 最远观看距离 ÷ 6 = 最小有效屏高；细节 ÷ 4；屏幕边缘 5% 易被裁切 | 安全区 5%，重要内容不贴边 |
| 课件与标牌可读性 | 字高约为最远距离的 1/150–1/200；10 m 后排字高 5–6.7 cm；正文对比度 ≥4.5:1，重点 ≥7:1 | 字号按距离分档放大，大屏档对比度目标 7:1 |
| Xbox / TV 10 英尺 | 主文本 ≥15epx，非关键 ≥12epx；交互元素 ≥32epx 高；内容密度低 | 元信息下限 16 / 20 / 29 DIP，按钮触控区 ≥44 DIP |
| Motion | 83/167/250/333ms，连贯、可打断 | 进场 250ms ease-out cubic，悬停 167ms，紧急脉冲 1.5s 且 ≤3Hz |

### 7.2 观看距离档位与动态缩放

配置键 `Other.NotificationDistance`，取值 `near` / `classroom` / `far`，默认 `classroom`。设主屏工作区高度为 `H`（DIP，见 7.3），基准字号 `B`：

| 档位 | 场景 | `B` 计算 | 标题 | 正文 | 元信息 | 紧急主数值 |
| --- | --- | --- | --- | --- | --- | --- |
| near | ≤3 m 教师机 | `clamp(H×0.020, 16, H×0.028)` | 22 | 18 | 16 | 48 |
| classroom | 3–6 m 标准教室 | `clamp(H×0.030, 20, H×0.040)` | 32 | 26 | 20 | 71 |
| far | 6–10 m 阶梯教室 | `clamp(H×0.043, 28, H×0.055)` | 46 | 37 | 29 | 102 |

表中数值为 1080p（`H=1080`、100% 缩放）下的近似值：基准 `B` 约 22 / 32 / 46 DIP，正文约 18 / 26 / 37 DIP。换算规则：标题 `B×1.0`，正文 `B×0.8`，元信息 `B×0.62`（下限 16），紧急主数值 `B×2.2`。每屏最多 3 行、每行 ≤12 个汉字；超出走"查看详情"，不缩小字号。

上限按 `H` 比例给出，不用绝对 DIP 常量。4K 教室屏 150% 缩放时 `H=1440`，classroom 档应为 43 DIP、far 档应为 62 DIP；若沿用旧的 34 / 50 固定上限，字号会被截断约 20%，远距离可读性下降。

横排文本再做宽度约束：`font = min(档位字号, (可用宽度 - 内边距×2) / 每行字数)`，防止长地名撑破卡片。

### 7.3 坐标与 DPI 修正（先修再谈样式）

`core/Notifications.cs:282` 的 `WorkingArea()` 返回 `PixelRect`（物理像素），而 `Window.Width/Height` 与 `TextBlock.FontSize` 使用 DIP。现有代码把 `wa.Width` 直接赋给 `Width`（:368、:464），在 125%/150% 缩放的 4K 大屏上窗口会超出屏幕，字号观感随之失真。

```csharp
var screen = Screens.Primary;
var px = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
var scale = screen?.Scaling ?? 1.0;      // 同类用法见 ui/FloatingBall.cs:2231
double w = px.Width / scale;             // 窗口宽高用 DIP
double h = px.Height / scale;
Position = new PixelPoint(px.X, px.Y);   // 位置用物理像素
```

`Position` 保持物理像素，`Width/Height`、字号、间距统一用 DIP，两者不再混用。

### 7.4 Fluent 视觉规则

| 项 | 规则 |
| --- | --- |
| 层级 | 三层：Smoke 遮罩（全屏）→ Acrylic 卡面 → 1px `ControlStroke` 描边；不用纯色矩形堆叠 |
| 圆角 | 卡 16、内块 8、chip 999；与 `WidgetSpace` 一致 |
| 强调 | 标题 `SemiBold`，正文 `Normal`；禁止 `Black` / 斜体当默认层级 |
| 对齐 | 正文与数据左对齐，仅图标下短标签可居中；大段文字禁止居中 |
| 数字 | 倒计时与指标用等宽数字位形；字体缺特性时用逐位 `TextBlock` 固定宽度网格，避免秒数跳动 |
| 色盲 | 等级同时用色条 + 图标 + 中文 chip 三重编码 |
| 材质回退 | 不支持透明时退回纯色 + 描边，保证可读 |

### 7.5 通用模板与三种形态

**渲染器只认槽位，不认业务来源。** 一套骨架通过第 4 节的六个槽位填充，地震、课程、天气、系统故障共用同一渲染组件与同一套尺寸规则。地震的"震中 / 震级 / 深度 / 震中距 / P 波倒计时"只是 `headline` + `metric` + `facts` 的一组取值，不写进骨架。

通用骨架：

```text
┌─ 安全区 ───────────────────────────────────────────┐
│ [等级] 标题                              时间        │ 状态栏
│ 图标  headline                            N 秒        │ 主视觉
│       subline                           label        │
│  ── facts ── facts ── facts ── facts ──              │ 信息带
│ instruction                                [确认]     │ 操作栏
└────────────────────────────────────────────────────┘
```

槽位映射：`headline` / `subline` / `metric` → 主视觉，`facts` → 通栏信息带，`instruction` → 操作栏。

同一骨架的四种填充：

| 场景 | headline / subline | metric | facts | instruction |
| --- | --- | --- | --- | --- |
| 地震预警 | 花莲县 / M6.2 地震 | 00:12 / P 波到达 | 震级、深度、震中距、时刻 | 就近躲避，保护头部 |
| 上课提醒 | 高一（3）班 / 第 3 节数学 | 05:00 / 距离上课 | 教室、教师、科目、节次 | 回到座位，准备教材 |
| 高温预警 | 高温橙色预警 / 今日 12:00–17:00 | 38 °C / 最高气温 | 风力、湿度、预警、来源 | 减少户外活动，注意补水 |
| 投影故障 | 投影信号中断 / HDMI 输入 1 | ERR / 状态码 | 设备、时间、影响、建议 | 切换备用输入源 |

全屏尺寸与布局（工作区宽 `W`、高 `H`，单位 DIP）：

| 项 | 公式 | 1080p / classroom 实算 |
| --- | --- | --- |
| 安全区 | `sx=max(W×0.05,32)`，`sy=max(H×0.05,32)` | 96 / 54 |
| 可用区 | `aw=W-2sx`，`ah=H-2sy` | 1728 × 972 |
| 卡片宽 | `cw=min(aw, max(aw×0.62, 32B+96))` | 1133 |
| 卡片高 | `ch=min(ah, max(ah×0.55, 7B+96))` | 535 |
| 状态行高 | `1.4B` | 45 |
| 行动条高 | `2.0B` | 65 |
| 主区高 | `ch - 状态行 - 行动条 - 1.2B` | 386 |

布局用 `Grid(Auto, *, Auto)`：状态行与行动条固定高，主区吃掉剩余高度；主区内 `Grid(1.3*, 1*, 1.25*)`，栏间距 `max(24, 0.75B)`。右栏 2×2 数据格高度随主区拉伸，每格高 `(主区高 - 间距)/2`，不按内容自然高度收缩，否则大面积留白。左栏图标 `B×1.6`，中栏主数值 `B×1.85`（单位单列 `B×0.8` 底部对齐），行动条指令 `B×0.8`，确认按钮高 ≥ `max(44, B×1.4)`。

四种屏幕的实算值：

| 屏幕 | 档位 | B | 卡片 W×H | 状态 / 主区 / 行动 |
| --- | --- | --- | --- | --- |
| 1080p 100% | classroom | 32 | 1133×535 | 45 / 386 / 65 |
| 1080p 100% | far | 46 | 1582×535 | 65 / 321 / 93 |
| 4K 150% | classroom | 43 | 1478×713 | 60 / 514 / 86 |
| 21:9 超宽 | classroom | 43 | 1920×713 | 60 / 514 / 86 |

比例退化规则：

- 内容宽 `32B+96 > aw`：数据格减到 2 项改 1×2 横排；仍超出则隐藏 `subline`。
- 宽高比 >2.2（21:9）：卡片宽封顶 `aw×0.62`，三栏比例改 `1:1:1.4`，主数值字号不随屏宽增加。
- 宽高比 <1.3（4:3 / 竖屏）：三栏改两行，上排 `headline` + `metric`，下排 `facts` 1×4。
- 工作区宽 <800 DIP：退化为紧凑全屏，隐藏数据格，只留 `headline`、`metric` 与行动条。

`RequireAck=true` 时聚焦窗口按 Esc 与按钮等价；未确认不自动关闭，超时转历史未读。

角标（`CornerPopupWindow`）：用 `headline` / `subline` / 来源 / 时间四个槽位。宽 `clamp(420, 屏宽×0.34, 720)` DIP，圆角 16，padding `B×0.6`，左侧 6px 等级色条；标题 `B×0.8`/`SemiBold`，正文 `B×0.7`，来源与时间 `B×0.55`（下限 18）；关闭与操作按钮触控区 ≥44×44，堆叠间距 12，最多 3 个，第 4 起折叠为"还有 N 条"；前方窗口关闭后按索引重排（修 `_activeCount` 静态计数），动画只做透明度与 Y 位移。

横幅（`ScrollBannerWindow`）：用 `headline` / 来源两个槽位。高 `clamp(88, 屏高×0.09, 160)` DIP，宽整屏，距顶 `屏高×0.05`，顶部 2px 等级色条；结构为等级 chip → 正文 → 来源，正文**始终从右向左滚动**（`Speed` 档位映射 30 + (Speed−1)×20 像素/秒），可视区用矩形几何裁剪，滚出左边界后回到右端；鼠标穿透可配，紧急级别强制可点击。

**材质**：全屏卡用 `TransparencyLevelHint = [AcrylicBlur, Blur, Transparent]`，卡面 `GlassLayer`（深色 alpha 212 / 浅色 alpha 216），遮罩 alpha 132（深）/120（浅），使卡片呈现云母透光而非纯色块；卡面叠一层顶部向下衰减的白高光渐变（深色 22/255），1px 描边，`BoxShadow` `0 24 60`。角标同结构但 alpha 238、无亚克力。横幅必须不透明（`BannerSurface` alpha 255），窗口透明层在部分环境下回退为白底。

**个别例外**：以下三类允许自定义控件，但仍须走同一个 `Submit`、同一生命周期、同一安全区/字号/对比度/确认规则：

1. 需要用户录入或选择（如调课确认要选班级），通过 `RegisterNotificationView(sourceId, factory)` 注册；
2. 富媒体：角标与横幅禁止图片，全屏最多 1 张 16:9 缩略图，放在 `facts` 下方且不挤占主数值字号；
3. 超长文本（>3 行）折叠为"查看详情"，跳转通知页或组件页，不在弹窗内缩小字号。

`Priority=Emergency` 禁止自定义外观，强制走槽位模板，保证远距离一致可读。

### 7.6 颜色与对比度

| Severity | 色条 / chip | 默认形态 | 语音 |
| --- | --- | --- | --- |
| Info | 主强调色 | 角标 | 无 |
| Success | 成功色 | 角标 | 无 |
| Warning | 警告色 | 横幅 | 一次 |
| Error | 危险色 | 角标 | 一次 |
| Critical | 危险色 | 全屏 | 倒计时 |

大屏档正文对比度目标 ≥7:1，最低 4.5:1；状态色取主题语义色，不硬编码十六进制。主题切换时重绘所有活跃窗口。禁止频闪（>3Hz），禁止只靠颜色表意。

### 7.7 动效

- 进场 250ms ease-out cubic（`1-(1-t)^3`），Y 位移 `min(24, B×0.5)`；退场 167ms。
- 角标重排 167ms，仅位移，不改尺寸。
- 紧急进度条 1.5s 缓慢脉冲，透明度 0.92–1.0；禁止闪烁、渐变背景与光晕。
- 所有动画可打断：新通知到达时当前动画立即跳到终态，再执行新指令。

### 7.8 实施顺序

P2 之前先修 7.3 的 DPI 单位混用，否则大屏缩放下任何字号规格都失真；随后按 7.2 接入距离档位，再按 7.5 重做三种形态模板。验收必须在实际教室距离与 100%/150% 缩放两种组合下各拍一组截图。

## 8 迁移计划

| 阶段 | 内容 | 验收 |
| --- | --- | --- |
| P0 | 扩展请求模型，新增 `NotificationCenter` 单例（已完成） | 旧调用行为不变；编译 0 错误；项目无测试工程，单测未建 |
| P1 | 通知页、自动化、插件三个入口改走中心（已完成） | 三处提交进同一队列；旧窗口仍是默认消费者，取消/确认待 P2 |
| P2 | DPI 修正、距离档位、三种形态、角标重排、确认、消费者刷新、21:9 / 4:3 退化、横幅滚动（已完成） | 活动窗口 300 秒兜底超时，避免永久占用 |
| P3 | TTS 跨实例串行、播放结束再释放、倒计时数字走本地 SAPI（已完成） | 普通文本仍用 edge-tts；数字离线零延迟 |
| P4 | 历史持久化、公告板订阅、设置页通知分组（已完成） | 距离档位、同屏上限、来源限流、公告板开关均可在 GUI 修改 |
| P5 | 地震预警插件已编译到 `data/plugins/com.hellogaaoo.earthquake/` | 已验证加载与演练 |

## 9 验收清单

- [ ] 组件、插件、自动化、系统服务四类生产者都能用同一 API 发通知
- [ ] 同一 Id 可 `Update` 与 `Cancel`，全屏预警不会被第二条通知覆盖
- [ ] 紧急通知不受 500ms 限流与免打扰影响，能抢占低优先级
- [ ] 角标堆叠在前方关闭后自动重排
- [ ] 通知历史含来源、等级、去重原因、确认状态，重启后保留
- [ ] 三种形态在深浅主题下对比度达标，大屏档目标 7:1、最低 4.5:1
- [ ] 100% 与 150% 缩放下全屏窗口不越出工作区，字号按 DIP 正确换算
- [ ] 4K 屏 150% 缩放下 classroom 档 `B` 约 43 DIP，未被旧的 34 固定上限截断
- [ ] 全屏卡片占可用区宽 ≥62% / 高 ≥55%，三段按 `1.4B : * : 2.0B` 分配，数据格随主区拉伸
- [ ] 21:9、4:3 / 竖屏、窄窗口三类比例退化规则生效
- [ ] near / classroom / far 三档在 1080p 上的正文约为 18 / 26 / 37 DIP（基准 `B` 约 22 / 32 / 46）
- [ ] 全屏为状态行 + 三栏主区 + 行动条，骨架不含地震专用字段，确认按钮触控区 ≥44 DIP
- [ ] 地震、课程、天气、系统故障四类内容使用同一槽位骨架，无需为业务写专用 UI
- [ ] 缺少可选槽位时栏位不重排，同类通知位置稳定
- [ ] 自定义控件仅用于录入、富媒体与超长文本；Emergency 强制槽位模板
- [ ] 横幅始终从右向左滚动，文字被裁剪在可视区内，不压右侧来源标签
- [ ] 全屏卡面为半透明亚克力层，能透出背景且文字对比度达标；横幅与角标同样走深色卡面
- [ ] 数值与单位分号，单位字号 `B×0.8` 且底部对齐；数据格只用分隔线不用灰块
- [ ] 角标最多 3 个且关闭后自动重排
- [ ] 并发 TTS 不串音，倒计时使用本地语音
- [ ] 旧插件无需改动仍可调用 `ShowNotification`
- [ ] `apiVersion` 文档补充"0=未登记兼容"，与 `PluginApi.IsCompatible` 一致

## 10 参考

- ClassIsland 通知 API：<https://deepwiki.com/ClassIsland/ClassIsland/4.1-lessons-service>
- ClassIsland 提供方与渠道：<https://deepwiki.com/ClassIsland/ClassIsland/4.2-notification-system>
- ClassIsland 提醒 V2 开发文档：<https://docs-v1.classisland.tech/dev/notifications/>
- v2rayN 事件驱动通信：<https://deepwiki.com/2dust/v2rayN/2.5-event-driven-communication>
- DevDash 通知系统：<https://github.com/kshehadeh/devdash/blob/main/docs/notifications.md>
- Windows 版式指南（有效像素与最小字号）：<https://learn.microsoft.com/zh-cn/windows/apps/design/style/typography>
- Xbox / TV 10 英尺界面设计：<https://learn.microsoft.com/en-us/windows/uwp/design/devices/designing-for-tv>
- Fluent 2 令牌（字阶、圆角、间距）：<https://open-design.ai/design-system/microsoft-fluent?page=12>
- 教室显示尺寸与观看距离：<https://iqboard.net/zh-CN?p=15214>
- 标牌字号与观看距离公式：<https://digitalsignage.com/digital_signage/docs/guides/typography-viewing-distance>
