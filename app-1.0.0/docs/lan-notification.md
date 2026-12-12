# 局域网通知

同一 Wi-Fi 下，用手机浏览器向本机发送通知，不经过公网。

## 开启

1. 设置 → 通知 → 打开「局域网通知」。
2. 设置端口（默认 `17632`），访问码可留空自动生成。
3. 重新打开设置页，复制「访问地址」。
4. 手机与电脑连同一 Wi-Fi，打开地址即可发送。

首次监听时 Windows 可能弹出防火墙提示，需允许专用网络入站。

## 支持

- 样式：角落、滚动、全屏。
- 标题、正文、时长、级别。
- 语音播报开关。
- 手机端内置上课、安静、找人、放学快捷模板。
- 默认样式滚动、级别提示、时长 10 秒、语音播报开启；选择会记住在手机浏览器本地。
- 任务列表：手机端可查看正在显示、下一个排队和最近发送记录，每 4 秒自动刷新。
- 页面适配横竖屏：竖屏用「发送 / 任务列表」标签切换，横屏自动双栏。

## 接口

`POST /api/send`

```http
Content-Type: application/json
X-Pin: 123456
```

```json
{
  "title": "语文课",
  "content": "请回到座位",
  "type": "scroll",
  "duration": 10,
  "severity": "info",
  "speak": true
}
```

`type`: `corner` / `scroll` / `fullscreen`；`severity`: `info` / `warning` / `error` / `critical`。

响应：`{"ok":true,"id":"..."}`。

`GET /api/queue`

查询局域网通知的当前状态，`X-Pin` 或 `?pin=` 传访问码：

```json
{
  "ok": true,
  "active": [{ "id": "...", "title": "语文课", "state": "shown", "type": "corner", "at": "14:31:02" }],
  "pending": [{ "id": "...", "title": "课间提醒", "state": "queued", "type": "scroll", "at": "14:31:20" }],
  "recent": [{ "id": "...", "title": "上课了", "state": "closed", "type": "corner", "at": "14:20:10" }]
}
```

`state`: `queued` / `shown` / `closed` / `acked` / `expired` / `cancelled` / `deduped` / `throttled` / `failed`。

`recent` 不含 `active` / `pending` 中已列出的条目。

## 限制

- 仅局域网，HTTP 明文，不要暴露到公网。
- 访问码错误返回 `401`；重复或过频返回 `429`。
- 电脑休眠、防火墙拦截或端口占用时不可用。
