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

// 局域网服务
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Glimpseon.Core;

internal sealed partial class LanServer : IAsyncDisposable
{
    internal const long MaxRequestBodyBytes = 16L * 1024 * 1024;

    private readonly string _pin;
    private readonly int _port;
    private readonly bool _loopbackOnly;
    private readonly LanFileStore _files;
    private readonly LanShareStore _shares;
    private WebApplication? _app;

    public int Port { get; private set; }

    public LanServer(string pin, int port, string? dataRoot = null, bool loopbackOnly = false)
    {
        _pin = pin;
        _port = port;
        _loopbackOnly = loopbackOnly;
        _files = new LanFileStore(dataRoot);
        _shares = new LanShareStore(dataRoot);
        Port = port;
    }

    public LanFileStore Files => _files;
    public LanShareStore Shares => _shares;

    public async Task<int> StartAsync(CancellationToken ct = default)
    {
        _files.EnsureDirs();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ApplicationName = "Glimpseon.Lan" });
        builder.Logging.ClearProviders();
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping);
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            o.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
            o.Listen(_loopbackOnly ? IPAddress.Loopback : IPAddress.Any, _port);
        });
        var app = builder.Build();
        app.Use(async (ctx, next) =>
        {
            if (!await GateAsync(ctx).ConfigureAwait(false))
            {
                return;
            }
            try
            {
                await next().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 客户端断开
            }
            catch (LanStoreException e)
            {
                await WriteErrorAsync(ctx, e.StatusCode, e.Message, e.Received).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Log.Warning($"[局域网] 请求异常 {ctx.Request.Method} {ctx.Request.Path}: {e.Message}");
                await WriteErrorAsync(ctx, 500, "服务器内部错误").ConfigureAwait(false);
            }
        });
        MapRoutes(app);
        try
        {
            await app.StartAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        _app = app;
        Port = ResolveBoundPort(app, _port);
        return Port;
    }

    public async ValueTask DisposeAsync()
    {
        var app = Interlocked.Exchange(ref _app, null);
        if (app is null)
        {
            return;
        }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            // 停止超时
        }
        try
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // 忽略释放异常
        }
    }

    private static int ResolveBoundPort(WebApplication app, int fallback)
    {
        try
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses;
            foreach (var address in addresses ?? [])
            {
                if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
                {
                    return uri.Port;
                }
            }
        }
        catch
        {
            // 用配置端口
        }
        return fallback;
    }

    private async Task<bool> GateAsync(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        if (!LanAuth.IsLanClient(ip))
        {
            await WriteErrorAsync(ctx, 403, "仅限局域网访问").ConfigureAwait(false);
            return false;
        }
        var path = ctx.Request.Path.Value ?? "";
        if (!path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) || path.Equals("/api/health", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (path.Equals("/api/send", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var pin = ctx.Request.Headers["X-Pin"].FirstOrDefault();
        if (string.IsNullOrEmpty(pin) && (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method)))
        {
            pin = ctx.Request.Query["pin"].FirstOrDefault();
        }
        if (string.IsNullOrEmpty(pin))
        {
            await WriteErrorAsync(ctx, 401, "访问码错误").ConfigureAwait(false);
            return false;
        }
        var result = LanAuth.Verify(LanAuth.NormalizeIp(ip), pin, _pin);
        if (result == LanAuthResult.Ok)
        {
            return true;
        }
        if (result == LanAuthResult.LockedOut)
        {
            await WriteErrorAsync(ctx, 429, "尝试次数过多，请稍后再试").ConfigureAwait(false);
        }
        else
        {
            await WriteErrorAsync(ctx, 401, "访问码错误").ConfigureAwait(false);
        }
        return false;
    }

    private void MapRoutes(WebApplication app)
    {
        app.MapGet("/", ServeIndexAsync);
        app.MapGet("/index.html", ServeIndexAsync);
        app.MapGet("/app.css", (HttpContext ctx) => ServeAssetAsync(ctx, "app.css", "text/css; charset=utf-8"));
        app.MapGet("/app.js", (HttpContext ctx) => ServeAssetAsync(ctx, "app.js", "application/javascript; charset=utf-8"));
        app.MapGet("/manifest.webmanifest", (HttpContext ctx) => ServeAssetAsync(ctx, "manifest.webmanifest", "application/manifest+json; charset=utf-8"));
        app.MapGet("/icon-192.png", (HttpContext ctx) => ServeAssetAsync(ctx, "icon-192.png", "image/png"));
        app.MapGet("/icon-512.png", (HttpContext ctx) => ServeAssetAsync(ctx, "icon-512.png", "image/png"));
        app.MapGet("/api/health", (HttpContext ctx) => WriteJsonAsync(ctx, 200, new { ok = true, name = Environment.MachineName }));
        MapNotify(app);
        MapFiles(app);
        MapClipboard(app);
        MapDevice(app);
    }

    private static async Task ServeIndexAsync(HttpContext ctx)
    {
        var html = LanAssets.ReadText("index.html").Replace("<!--VOICES-->", LanNotificationService.VoiceOptionsHtml);
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.WriteAsync(html, ctx.RequestAborted).ConfigureAwait(false);
    }

    private static async Task ServeAssetAsync(HttpContext ctx, string file, string contentType)
    {
        var bytes = LanAssets.ReadBytes(file);
        ctx.Response.ContentType = contentType;
        ctx.Response.Headers.CacheControl = "no-cache";
        await ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted).ConfigureAwait(false);
    }

    internal static async Task WriteJsonAsync(HttpContext ctx, int status, object payload)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.WriteAsJsonAsync(payload).ConfigureAwait(false);
    }

    internal static async Task WriteErrorAsync(HttpContext ctx, int status, string error, long received = -1)
    {
        if (ctx.Response.HasStarted)
        {
            return;
        }
        if (received >= 0)
        {
            await WriteJsonAsync(ctx, status, new { ok = false, error, received }).ConfigureAwait(false);
            return;
        }
        await WriteJsonAsync(ctx, status, new { ok = false, error }).ConfigureAwait(false);
    }

    internal static string RemoteIp(HttpContext ctx) => LanAuth.NormalizeIp(ctx.Connection.RemoteIpAddress);

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static int GetInt(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : fallback;

    private static bool GetBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
