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

// 局域网剪贴板接口
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Glimpseon.Core;

internal sealed partial class LanServer
{
    private void MapClipboard(WebApplication app)
    {
        app.MapGet("/api/clipboard", GetClipboardAsync);
        app.MapPost("/api/clipboard", SetClipboardAsync);
        app.MapDelete("/api/clipboard", ClearClipboardAsync);
    }

    private static async Task GetClipboardAsync(HttpContext ctx)
    {
        var items = LanClipboardService.Snapshot().Select(e => new
        {
            id = e.Id,
            text = e.Text,
            from = e.From,
            at = e.At.ToUnixTimeMilliseconds(),
        });
        await WriteJsonAsync(ctx, 200, new { ok = true, items }).ConfigureAwait(false);
    }

    private static async Task SetClipboardAsync(HttpContext ctx)
    {
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteErrorAsync(ctx, 400, "JSON 格式错误").ConfigureAwait(false);
            return;
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                await WriteErrorAsync(ctx, 400, "JSON 格式错误").ConfigureAwait(false);
                return;
            }
            var text = GetString(root, "text");
            if (string.IsNullOrWhiteSpace(text))
            {
                await WriteErrorAsync(ctx, 400, "内容不能为空").ConfigureAwait(false);
                return;
            }
            if (!LanClipboardService.SetFromPhone(text))
            {
                await WriteErrorAsync(ctx, 500, "写入电脑剪贴板失败").ConfigureAwait(false);
                return;
            }
            Log.Info($"[局域网通知] {RemoteIp(ctx)} 发送文本到剪贴板 ({text.Length} 字)");
            await WriteJsonAsync(ctx, 200, new { ok = true }).ConfigureAwait(false);
        }
    }

    private static async Task ClearClipboardAsync(HttpContext ctx)
    {
        LanClipboardService.Clear();
        await WriteJsonAsync(ctx, 200, new { ok = true }).ConfigureAwait(false);
    }
}
