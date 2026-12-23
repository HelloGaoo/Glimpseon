# 局域网连接

同一 Wi-Fi 下，用手机浏览器与教室电脑互传通知、文件、文本并控制设备，不经过公网。

## 开启

1. 设置 → 通知 → 打开「局域网连接」。
2. 设置端口（默认 `17632`），访问码可留空自动生成。
3. 重新打开设置页，复制「访问地址」或扫码。
4. 手机与电脑连同一 Wi-Fi，打开地址即可使用全部标签页。

首次监听时 Windows 可能弹出防火墙提示，需允许专用网络入站。

## 页面标签

- **通知**：样式（角落 / 滚动 / 全屏）、标题、正文、级别、时长、语音播报与音色、快捷模板。
- **任务**：正在显示、下一个排队、最近发送记录，4 秒自动刷新。
- **文件**：手机 → 电脑上传（多文件、文件夹、拖拽；4MB 分块，失败可断点续传）；电脑收件箱列表（下载 / 删除 / 清空）；电脑分享列表（文件与压缩包）。
- **文本**：手机发送文本到电脑剪贴板；电脑端在设置页点击「发送剪贴板」同步到此处。
- **设备**：音量、静音、锁屏、熄屏、下一张壁纸（同步系统桌面与软件背景）、睡眠（需确认）、重启（需确认）、关机（需确认）。

手机端设置（`lan_pin`、`lan_sender`、`lan_form`、`lan_voice`、`lan_uploads`）保存在浏览器本地。

## 电脑端入口

设置 → 通知 → 局域网连接 下方：

- **分享文件 / 分享文件夹**：生成 `/s/{token}` 下载链接与二维码（目录自动打包为 zip，支持 Range 下载）。
- **发送剪贴板**：把电脑当前剪贴板文本同步到手机「文本」页。
- **打开收件箱**：打开 `data/lan/inbox`。

## 通知呈现

- 角落通知方式可在设置页选择：系统通知（默认，Windows Toast）或应用内通知（内置角落弹窗）。
- 系统通知模式下，系统勿扰或专注会话生效时自动回退为应用内角落弹窗，保证屏幕可见。
- 勿扰检测读取未公开的 `QuietHoursSettings` COM（`get_ActiveProfile`），不可用时回退注册表键；设置页「系统勿扰」卡片显示当前状态，可一键关闭（`put_UserSelectedProfile` 置为 `Unrestricted` 并结束专注会话；仍生效说明被自动规则保持）。
- 应用内角落卡片宽度为屏幕宽度的 22%，上限 420 DIP。

## 访问控制

- 仅接受私有网段、回环与链路本地来源；非局域网来源返回 `403`。
- 访问码通过 `X-Pin` 头传递；GET 接口兼容 `?pin=`；`/api/send` 兼容正文 `pin`。
- 连续 5 次访问码错误锁定该来源 60 秒（`429`）。
- `/s/{token}` 为 24 小时有效的随机下载凭证，不要求访问码但要先通过局域网来源检查。

## 接口

静态资源与健康检查（无需访问码）：`GET /`、`/app.css`、`/app.js`、`/manifest.webmanifest`、`/icon-192.png`、`/icon-512.png`、`/api/health`。

### 通知（兼容旧接口）

`POST /api/send`，`X-Pin` 或正文 `pin`：

```json
{ "title": "语文课", "content": "请回到座位", "type": "scroll", "duration": 10, "severity": "info", "speak": true, "voice": "zh-CN-XiaoxiaoNeural", "sender": "张老师" }
```

`GET /api/queue`，`X-Pin` 或 `?pin=`：返回 `active` / `pending` / `recent`。

### 文件

| 接口 | 说明 |
| --- | --- |
| `GET /api/files` | 收件箱列表、配额、分享列表（`X-Pin` 或 `?pin=`） |
| `GET /api/files/download?name=&pin=` | 下载收件箱文件（Range） |
| `DELETE /api/files?name=` / `?all=1` | 删除单个 / 清空收件箱（`X-Pin`） |
| `POST /api/uploads/init` | `{name,size}` → `{id,name,size,received,chunkSize}`（`X-Pin`） |
| `GET /api/uploads/{id}` | 查询已接收字节数（`X-Pin`） |
| `PUT /api/uploads/{id}/chunk?offset=N` | 顺序追加二进制分块；偏移不符返回 `409` 与 `received`（`X-Pin`） |
| `POST /api/uploads/{id}/complete` | 校验并落盘到收件箱（`X-Pin`）；同名自动加序号 |
| `DELETE /api/uploads/{id}` | 取消上传（`X-Pin`） |
| `GET /s/{token}` | 下载电脑分享的文件或目录 zip |

上传分块默认 4MB；请求体上限 16MB。

### 文本

- `GET /api/clipboard`：最近 30 条文本（`source` 为手机 / 电脑）。
- `POST /api/clipboard`：`{text}` 写入电脑剪贴板并记录（`X-Pin`）。
- `DELETE /api/clipboard`：清空记录（`X-Pin`）。

### 设备

- `GET /api/device`：音量、静音状态、主机名。
- `POST /api/device/volume`：`{level: 0-100}`。
- `POST /api/device/mute`：`{muted: true|false}`。
- `POST /api/device/action`：`{action}`，取值 `lock` / `screen-off` / `wallpaper-next` / `sleep` / `restart` / `shutdown`；`sleep`、`restart`、`shutdown` 需同时传 `confirm: true`。

## 存储与限制

- 目录：`data/lan/inbox`（收件箱）、`data/lan/.uploads`（分块临时区）、`data/lan/shares.json`（分享记录）。
- 单文件上限 2GB、收件箱总配额 10GB、收件箱文件保留 7 天；未完成的上传会话 24 小时清理；分享链接 24 小时过期。
- 上传文件名逐段清洗，去除路径穿越字符，归并重复名；目录分享按相对路径打入 zip。
- 仅局域网 HTTP 明文，不要暴露到公网；电脑休眠、防火墙拦截或端口占用时不可用。
- 当前无角色分级（权限先不管），任何持有访问码的设备均可执行全部操作；关机/重启/睡眠有页面确认与接口 `confirm` 校验。

## 运行时要求

服务端使用自托管 Kestrel（`Microsoft.AspNetCore.App` 框架引用），运行机器需安装 ASP.NET Core Runtime 10，或改用自包含发布。冷启动不加载 Kestrel，仅在开启局域网连接后懒启动。
