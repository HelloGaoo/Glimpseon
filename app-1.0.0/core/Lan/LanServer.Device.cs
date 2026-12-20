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

// 局域网设备接口
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Glimpseon.Core;

internal sealed partial class LanServer
{
    private void MapDevice(WebApplication app)
    {
        app.MapGet("/api/device", DeviceStatusAsync);
        app.MapPost("/api/device/volume", SetVolumeAsync);
        app.MapPost("/api/device/mute", SetMuteAsync);
        app.MapPost("/api/device/action", DeviceActionAsync);
    }

    private static async Task DeviceStatusAsync(HttpContext ctx)
    {
        await WriteJsonAsync(ctx, 200, DeviceStatus()).ConfigureAwait(false);
    }

    private static object DeviceStatus() => new
    {
        ok = true,
        volume = LanDeviceService.VolumePercent(),
        muted = LanDeviceService.Muted(),
        host = Environment.MachineName,
    };

    private static async Task<(JsonDocument? Doc, JsonElement Root)> ReadJsonObjectAsync(HttpContext ctx)
    {
        try
        {
            var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted).ConfigureAwait(false);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                return (doc, doc.RootElement);
            }
            doc.Dispose();
        }
        catch (JsonException)
        {
            // 由调用方返回错误
        }
        return (null, default);
    }

    private static async Task SetVolumeAsync(HttpContext ctx)
    {
        var (doc, root) = await ReadJsonObjectAsync(ctx).ConfigureAwait(false);
        using (doc)
        {
            if (doc is null)
            {
                await WriteErrorAsync(ctx, 400, "JSON 格式错误").ConfigureAwait(false);
                return;
            }
            if (!root.TryGetProperty("level", out var value) || !value.TryGetInt32(out var level))
            {
                await WriteErrorAsync(ctx, 400, "音量参数无效").ConfigureAwait(false);
                return;
            }
            LanDeviceService.SetVolume(level);
            Log.Info($"[局域网通知] {RemoteIp(ctx)} 设置音量 {Math.Clamp(level, 0, 100)}");
            await WriteJsonAsync(ctx, 200, DeviceStatus()).ConfigureAwait(false);
        }
    }

    private static async Task SetMuteAsync(HttpContext ctx)
    {
        var (doc, root) = await ReadJsonObjectAsync(ctx).ConfigureAwait(false);
        using (doc)
        {
            if (doc is null)
            {
                await WriteErrorAsync(ctx, 400, "JSON 格式错误").ConfigureAwait(false);
                return;
            }
            if (!root.TryGetProperty("muted", out var value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                await WriteErrorAsync(ctx, 400, "静音参数无效").ConfigureAwait(false);
                return;
            }
            var muted = value.ValueKind == JsonValueKind.True;
            LanDeviceService.SetMute(muted);
            Log.Info($"[局域网通知] {RemoteIp(ctx)} {(muted ? "静音" : "取消静音")}");
            await WriteJsonAsync(ctx, 200, DeviceStatus()).ConfigureAwait(false);
        }
    }

    private async Task DeviceActionAsync(HttpContext ctx)
    {
        var (doc, root) = await ReadJsonObjectAsync(ctx).ConfigureAwait(false);
        using (doc)
        {
            if (doc is null)
            {
                await WriteErrorAsync(ctx, 400, "JSON 格式错误").ConfigureAwait(false);
                return;
            }
            var action = GetString(root, "action").Trim().ToLowerInvariant();
            var confirm = GetBool(root, "confirm");
            var remote = RemoteIp(ctx);
            switch (action)
            {
                case "lock":
                case "sleep":
                case "restart":
                case "shutdown":
                    if (action != "lock" && !confirm)
                    {
                        await WriteErrorAsync(ctx, 400, "该操作需要确认").ConfigureAwait(false);
                        return;
                    }
                    await WriteJsonAsync(ctx, 200, new { ok = true, action }).ConfigureAwait(false);
                    Log.Info($"[局域网通知] {remote} 设备操作 {action}");
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(500).ConfigureAwait(false);
                        if (action == "lock")
                        {
                            LanDeviceService.Lock();
                        }
                        else if (action == "sleep")
                        {
                            LanDeviceService.Sleep();
                        }
                        else if (action == "restart")
                        {
                            LanDeviceService.Restart();
                        }
                        else
                        {
                            LanDeviceService.Shutdown();
                        }
                    });
                    return;
                case "screen-off":
                    if (!LanDeviceService.ScreenOff())
                    {
                        await WriteErrorAsync(ctx, 500, "熄屏失败").ConfigureAwait(false);
                        return;
                    }
                    Log.Info($"[局域网通知] {remote} 设备操作 screen-off");
                    await WriteJsonAsync(ctx, 200, new { ok = true }).ConfigureAwait(false);
                    return;
                case "wallpaper-next":
                    var wallpaper = await LanDeviceService.NextWallpaperAsync().ConfigureAwait(false);
                    if (wallpaper is null)
                    {
                        await WriteErrorAsync(ctx, 404, "没有可切换的壁纸").ConfigureAwait(false);
                        return;
                    }
                    Log.Info($"[局域网通知] {remote} 切换壁纸 {wallpaper}");
                    await WriteJsonAsync(ctx, 200, new { ok = true, wallpaper }).ConfigureAwait(false);
                    return;
                default:
                    await WriteErrorAsync(ctx, 400, "未知操作").ConfigureAwait(false);
                    return;
            }
        }
    }
}
