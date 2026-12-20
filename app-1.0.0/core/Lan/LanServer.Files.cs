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

// 局域网文件接口
using System.IO.Compression;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Glimpseon.Core;

internal sealed partial class LanServer
{
    private void MapFiles(WebApplication app)
    {
        app.MapGet("/api/files", GetFilesAsync);
        app.MapGet("/api/files/download", DownloadInboxFileAsync);
        app.MapDelete("/api/files", DeleteFilesAsync);
        app.MapPost("/api/uploads/init", InitUploadAsync);
        app.MapGet("/api/uploads/{id}", GetUploadAsync);
        app.MapPut("/api/uploads/{id}/chunk", UploadChunkAsync);
        app.MapPost("/api/uploads/{id}/complete", CompleteUploadAsync);
        app.MapDelete("/api/uploads/{id}", CancelUploadAsync);
        app.MapGet("/s/{token}", DownloadShareAsync);
    }

    private async Task GetFilesAsync(HttpContext ctx)
    {
        _files.Maintenance();
        var files = _files.ListInbox();
        var shares = _shares.List().Select(s => new
        {
            token = s.Token,
            name = s.Name,
            isDirectory = s.IsDirectory,
            size = s.Size,
            expires = ToMs(s.ExpiresUtc),
        });
        await WriteJsonAsync(ctx, 200, new
        {
            ok = true,
            files = files.Select(f => new { name = f.Name, size = f.Size, mtime = ToMs(f.ModifiedUtc) }),
            totalBytes = files.Sum(f => f.Size),
            quotaBytes = _files.Quota,
            maxFileBytes = _files.MaxFile,
            retentionDays = (int)_files.FileRetention.TotalDays,
            shares,
        }).ConfigureAwait(false);
    }

    private async Task DownloadInboxFileAsync(HttpContext ctx)
    {
        var name = ctx.Request.Query["name"].FirstOrDefault();
        var path = _files.ResolveInboxPath(name);
        if (path is null || !File.Exists(path))
        {
            await WriteErrorAsync(ctx, 404, "文件不存在").ConfigureAwait(false);
            return;
        }
        await Results.File(path, "application/octet-stream", Path.GetFileName(path), enableRangeProcessing: true).ExecuteAsync(ctx).ConfigureAwait(false);
    }

    private async Task DeleteFilesAsync(HttpContext ctx)
    {
        var all = ctx.Request.Query["all"].FirstOrDefault();
        if (all is "1" or "true")
        {
            var removed = _files.ClearInbox();
            await WriteJsonAsync(ctx, 200, new { ok = true, removed }).ConfigureAwait(false);
            return;
        }
        var name = ctx.Request.Query["name"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(name) || !_files.DeleteInbox(name))
        {
            await WriteErrorAsync(ctx, 404, "文件不存在").ConfigureAwait(false);
            return;
        }
        await WriteJsonAsync(ctx, 200, new { ok = true, removed = 1 }).ConfigureAwait(false);
    }

    private async Task InitUploadAsync(HttpContext ctx)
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
            var name = GetString(root, "name");
            var size = GetLong(root, "size", -1);
            if (size < 0)
            {
                await WriteErrorAsync(ctx, 400, "文件大小无效").ConfigureAwait(false);
                return;
            }
            var info = _files.InitUpload(name, size);
            await WriteJsonAsync(ctx, 200, new
            {
                ok = true,
                id = info.Id,
                name = info.Name,
                size = info.Size,
                received = info.Received,
                chunkSize = LanFileStore.ChunkSize,
            }).ConfigureAwait(false);
        }
    }

    private async Task GetUploadAsync(HttpContext ctx)
    {
        var id = RouteValue(ctx, "id");
        var status = _files.GetUploadStatus(id);
        if (status is null)
        {
            await WriteErrorAsync(ctx, 404, "上传会话不存在").ConfigureAwait(false);
            return;
        }
        await WriteJsonAsync(ctx, 200, new { ok = true, id = status.Id, name = status.Name, size = status.Size, received = status.Received }).ConfigureAwait(false);
    }

    private async Task UploadChunkAsync(HttpContext ctx)
    {
        var id = RouteValue(ctx, "id");
        var offset = ParseLong(ctx.Request.Query["offset"].FirstOrDefault());
        var status = await _files.AppendChunkAsync(id, offset, ctx.Request.Body, ctx.RequestAborted).ConfigureAwait(false);
        await WriteJsonAsync(ctx, 200, new { ok = true, received = status.Received }).ConfigureAwait(false);
    }

    private async Task CompleteUploadAsync(HttpContext ctx)
    {
        var id = RouteValue(ctx, "id");
        var done = await _files.CompleteUploadAsync(id, ctx.RequestAborted).ConfigureAwait(false);
        var remote = RemoteIp(ctx);
        NotificationCenter.Instance.Submit(new NotificationRequest
        {
            Type = NotifType.Corner,
            Title = "收到文件",
            Content = $"{done.Name}（{LanFileStore.FormatSize(done.Size)}）",
            Source = "lan",
            SourceId = remote,
            SourceName = "手机",
            Channel = "lan",
            Severity = NotificationSeverity.Success,
            Duration = 4,
            TtsVoice = "done",
            SpeakPolicy = NotificationSpeakPolicy.None,
            Slots = new NotificationSlots { Headline = "收到文件", Subline = done.Name },
        });
        Log.Info($"[局域网通知] {remote} 上传文件 {done.Name} ({LanFileStore.FormatSize(done.Size)})");
        await WriteJsonAsync(ctx, 200, new { ok = true, name = done.Name, size = done.Size, renamed = done.Renamed }).ConfigureAwait(false);
    }

    private async Task CancelUploadAsync(HttpContext ctx)
    {
        _files.CancelUpload(RouteValue(ctx, "id"));
        await WriteJsonAsync(ctx, 200, new { ok = true }).ConfigureAwait(false);
    }

    private async Task DownloadShareAsync(HttpContext ctx)
    {
        var share = _shares.Resolve(RouteValue(ctx, "token"));
        if (share is null)
        {
            await WriteErrorAsync(ctx, 404, "分享不存在或已过期").ConfigureAwait(false);
            return;
        }
        if (share.IsDirectory)
        {
            if (!Directory.Exists(share.Path))
            {
                await WriteErrorAsync(ctx, 404, "分享目录已不存在").ConfigureAwait(false);
                return;
            }
            await StreamDirectoryZipAsync(ctx, share);
            return;
        }
        if (!File.Exists(share.Path))
        {
            await WriteErrorAsync(ctx, 404, "分享文件已不存在").ConfigureAwait(false);
            return;
        }
        await Results.File(share.Path, "application/octet-stream", share.Name, enableRangeProcessing: true).ExecuteAsync(ctx).ConfigureAwait(false);
    }

    private static Task StreamDirectoryZipAsync(HttpContext ctx, LanShareStore.ShareRecord share)
    {
        var bodyControl = ctx.Features.Get<IHttpBodyControlFeature>();
        if (bodyControl is not null)
        {
            bodyControl.AllowSynchronousIO = true;
        }
        var zipName = share.Name + ".zip";
        ctx.Response.ContentType = "application/zip";
        ctx.Response.Headers["Content-Disposition"] = $"attachment; filename*=UTF-8''{Uri.EscapeDataString(zipName)}";
        using var zip = new ZipArchive(ctx.Response.Body, ZipArchiveMode.Create, leaveOpen: true);
        var root = Path.GetFullPath(share.Path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var file in Directory.EnumerateFiles(share.Path, "*", SearchOption.AllDirectories))
        {
            ctx.RequestAborted.ThrowIfCancellationRequested();
            var full = Path.GetFullPath(file);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var entry = $"{share.Name}/{Path.GetRelativePath(share.Path, file).Replace('\\', '/')}";
            ZipFileExtensions.CreateEntryFromFile(zip, file, entry, CompressionLevel.Fastest);
        }
        return Task.CompletedTask;
    }

    private static string RouteValue(HttpContext ctx, string key) =>
        ctx.Request.RouteValues.TryGetValue(key, out var value) ? value?.ToString() ?? "" : "";

    private static long ParseLong(string? text) => long.TryParse(text, out var value) && value >= 0 ? value : 0;

    private static long GetLong(JsonElement root, string name, long fallback) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : fallback;

    private static long ToMs(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
}
