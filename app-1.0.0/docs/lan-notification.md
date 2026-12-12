# 局域网通知

同一 Wi-Fi 下，用手机浏览器向本机发送通知，不经过公网。

## 开启

1. 设置 → 通知 → 打开「局域网通知」。
2. 设置端口（默认 `17632`），访问码可留空自动生成。
3. 重新打开设置页，复制「访问地址」。
4. 手机与电脑连同一 Wi-Fi，打开地址即可发送。

首次监听时 Windows 可能弹出防火墙提示，需允许专用网络入站。

## 支持

- 样式：角落、横幅、全屏。
- 标题、正文、时长、级别。
- 语音播报开关。
- 手机端内置上课、安静、找人、放学快捷模板。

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
  "type": "corner",
  "duration": 8,
  "severity": "warning",
  "speak": false
}
```

`type`: `corner` / `scroll` / `fullscreen`；`severity`: `info` / `warning` / `error` / `critical`。

响应：`{"ok":true,"id":"..."}`。

## 限制

- 仅局域网，HTTP 明文，不要暴露到公网。
- 访问码错误返回 `401`；重复或过频返回 `429`。
- 电脑休眠、防火墙拦截或端口占用时不可用。
