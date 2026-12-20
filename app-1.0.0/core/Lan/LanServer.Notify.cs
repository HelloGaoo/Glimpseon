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

// 局域网通知接口
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Glimpseon.Core;

internal sealed partial class LanServer
{
    private void MapNotify(WebApplication app)
    {
        app.MapGet("/api/queue", GetQueueAsync);
        app.MapPost("/api/send", SendAsync);
    }

    private async Task GetQueueAsync(HttpContext ctx)
    {
        var snapshot = NotificationCenter.Instance.Snapshot("lan", 30);
        await WriteJsonAsync(ctx, 200, new
        {
            ok = true,
            active = snapshot.Active.Select(ToQueueItem).ToArray(),
            pending = snapshot.Pending.Select(ToQueueItem).ToArray(),
            recent = snapshot.Recent.Select(ToQueueItem).ToArray(),
        }).ConfigureAwait(false);
    }

    private async Task SendAsync(HttpContext ctx)
    {
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteJsonAsync(ctx, 400, new { ok = false, error = "JSON 格式错误" }).ConfigureAwait(false);
            return;
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                await WriteJsonAsync(ctx, 400, new { ok = false, error = "JSON 格式错误" }).ConfigureAwait(false);
                return;
            }
            var remote = RemoteIp(ctx);
            var pin = ctx.Request.Headers["X-Pin"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(pin))
            {
                pin = GetString(root, "pin");
            }
            var auth = LanAuth.Verify(remote, pin, _pin);
            if (auth != LanAuthResult.Ok)
            {
                var locked = auth == LanAuthResult.LockedOut;
                await WriteErrorAsync(ctx, locked ? 429 : 401, locked ? "尝试次数过多，请稍后再试" : "访问码错误").ConfigureAwait(false);
                return;
            }

            var content = GetString(root, "content").Trim();
            if (content.Length == 0)
            {
                await WriteJsonAsync(ctx, 400, new { ok = false, error = "内容不能为空" }).ConfigureAwait(false);
                return;
            }
            if (content.Length > 2000)
            {
                content = content[..2000];
            }
            var title = GetString(root, "title").Trim();
            if (title.Length == 0)
            {
                title = "局域网通知";
            }
            if (title.Length > 100)
            {
                title = title[..100];
            }
            var type = GetString(root, "type").Trim().ToLowerInvariant();
            type = type is NotifType.Fullscreen or NotifType.Scroll ? type : NotifType.Corner;
            var severity = GetString(root, "severity").Trim().ToLowerInvariant() switch
            {
                "critical" => NotificationSeverity.Critical,
                "error" => NotificationSeverity.Error,
                "success" => NotificationSeverity.Success,
                "warning" => NotificationSeverity.Warning,
                _ => NotificationSeverity.Info,
            };
            var duration = Math.Clamp(GetInt(root, "duration", 10), 1, 120);
            var speak = GetBool(root, "speak");
            var voice = LanNotificationService.PickVoice(GetString(root, "voice"));
            var sender = GetString(root, "sender").Trim();
            if (sender.Length == 0)
            {
                sender = "手机";
            }
            if (sender.Length > 20)
            {
                sender = sender[..20];
            }
            var image = GetString(root, "image").Trim();
            var buttons = new List<NotificationButton>();
            if (root.TryGetProperty("buttons", out var buttonArray) && buttonArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in buttonArray.EnumerateArray().Take(5))
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    var text = GetString(item, "text").Trim();
                    if (text.Length == 0)
                    {
                        continue;
                    }
                    buttons.Add(new NotificationButton(text, GetString(item, "action").Trim()));
                }
            }

            var id = NotificationCenter.Instance.Submit(new NotificationRequest
            {
                Type = type,
                Title = title,
                Content = content,
                Source = "lan",
                SourceId = remote,
                SourceName = sender,
                Channel = "lan",
                Severity = severity,
                Priority = type == NotifType.Fullscreen ? NotificationPriority.High : NotificationPriority.Normal,
                Duration = duration,
                TtsVoice = speak ? voice : "done",
                SpeakPolicy = speak ? NotificationSpeakPolicy.Once : NotificationSpeakPolicy.None,
                Slots = new NotificationSlots { Headline = title, Subline = content },
                Image = image,
                Buttons = buttons,
            });
            if (string.IsNullOrEmpty(id))
            {
                await WriteJsonAsync(ctx, 429, new { ok = false, error = "发送过于频繁或重复" }).ConfigureAwait(false);
                return;
            }
            await WriteJsonAsync(ctx, 200, new { ok = true, id }).ConfigureAwait(false);
            Log.Info($"[局域网通知] {remote} {title}: {content[..Math.Min(30, content.Length)]}");
        }
    }

    private static object ToQueueItem(NotificationRecord record) => new
    {
        id = record.Id,
        title = record.Title,
        content = record.Content.Length > 80 ? record.Content[..80] + "…" : record.Content,
        type = record.Type,
        state = record.State,
        at = (record.ShownAt ?? record.CreatedAt).ToString("HH:mm:ss"),
    };

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static int GetInt(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : fallback;

    private static bool GetBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
