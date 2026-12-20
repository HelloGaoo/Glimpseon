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

// 局域网通知服务
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Glimpseon.Core;

public static class LanNotificationService
{
    private const int MaxHeader = 16 * 1024;
    private const int MaxBody = 64 * 1024;
    private const int MaxPinFailures = 5;
    private static readonly TimeSpan PinLockout = TimeSpan.FromSeconds(60);
    private static readonly object Gate = new();
    private static readonly object PinGate = new();
    private static readonly Dictionary<string, PinFailureState> PinFailures = new(StringComparer.Ordinal);
    private static TcpListener? _listener;
    private static CancellationTokenSource? _cts;
    private static int _restarting;
    private static bool _initialized;
    private static string? _fixedPin;
    private static string[]? _addressCache;
    private static long _addressCacheTicks;
    private static int _addressRefreshing;
    private const long AddressCacheTtlMs = 30_000;

    private sealed class PinFailureState
    {
        public int Count;
        public DateTime LockedUntilUtc;
        public DateTime LastSeenUtc;
    }

    public static bool IsRunning { get; private set; }
    public static int Port { get; private set; }
    public static string Pin { get; private set; } = "";
    public static string LastError { get; private set; } = "";

    public static IReadOnlyList<(string Id, string Label)> Voices => TtsVoices;

    public static IReadOnlyList<string> Urls
    {
        get
        {
            if (!IsRunning)
            {
                return [];
            }
            var addresses = CurrentAddresses();
            var pin = Uri.EscapeDataString(Pin);
            var list = new string[addresses.Length];
            for (var i = 0; i < addresses.Length; i++)
            {
                list[i] = $"http://{addresses[i]}:{Port}/?pin={pin}";
            }
            return list;
        }
    }

    // 本机地址缓存
    private static string[] CurrentAddresses()
    {
        var cached = Volatile.Read(ref _addressCache);
        if (cached is not null)
        {
            if (Environment.TickCount64 - Volatile.Read(ref _addressCacheTicks) >= AddressCacheTtlMs)
            {
                QueueAddressRefresh();
            }
            return cached;
        }
        return RefreshAddressCache();
    }

    private static string[] RefreshAddressCache()
    {
        try
        {
            var list = LocalAddresses().ToArray();
            Volatile.Write(ref _addressCache, list);
            Volatile.Write(ref _addressCacheTicks, Environment.TickCount64);
            return list;
        }
        catch
        {
            return ["127.0.0.1"];
        }
    }

    private static void QueueAddressRefresh()
    {
        if (Interlocked.Exchange(ref _addressRefreshing, 1) == 1)
        {
            return;
        }
        _ = Task.Run(() =>
        {
            try
            {
                RefreshAddressCache();
            }
            finally
            {
                Interlocked.Exchange(ref _addressRefreshing, 0);
            }
        });
    }

    // 音色白名单
    private static readonly (string Id, string Label)[] TtsVoices =
    [
        ("zh-CN-XiaoxiaoNeural", "晓晓 · 女声（默认）"),
        ("zh-CN-XiaoyiNeural", "晓伊 · 女声"),
        ("zh-CN-YunxiNeural", "云希 · 男声"),
        ("zh-CN-YunjianNeural", "云健 · 男声"),
        ("zh-CN-YunyangNeural", "云扬 · 男声（播报腔）"),
        ("zh-CN-YunxiaNeural", "云夏 · 少年音"),
    ];

    private static readonly string TtsVoiceOptions =
        string.Join("", TtsVoices.Select(v => $"<option value=\"{v.Id}\">{v.Label}</option>"));

    private static string PickTtsVoice(string voice) =>
        Array.Find(TtsVoices, v => string.Equals(v.Id, voice, StringComparison.OrdinalIgnoreCase)).Id
        ?? TtsVoices[0].Id;

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }
        _initialized = true;
        Config.LanNotifyEnabled.ValueChanged += _ => Restart();
        Config.LanNotifyPort.ValueChanged += _ => Restart();
        Config.LanNotifyPin.ValueChanged += _ => Restart();
        Restart();
    }

    public static void Restart()
    {
        if (Interlocked.Exchange(ref _restarting, 1) == 1)
        {
            return;
        }
        TcpListener? listener = null;
        CancellationTokenSource? cts = null;
        try
        {
            Stop();
            if (!Config.LanNotifyEnabled.Value)
            {
                return;
            }
            var pin = EnsurePin();
            var port = Math.Clamp(Config.LanNotifyPort.Value, 1024, 65535);
            listener = new TcpListener(IPAddress.Any, port);
            listener.Start(64);
            cts = new CancellationTokenSource();
            var ownedListener = listener;
            var ownedCts = cts;
            lock (Gate)
            {
                _listener = ownedListener;
                _cts = ownedCts;
                Pin = pin;
                Port = port;
                LastError = "";
                IsRunning = true;
            }
            // 所有权交给接受循环，失败时由本地清理
            listener = null;
            cts = null;
            _ = Task.Run(() => AcceptLoopAsync(ownedListener, ownedCts));
            QueueAddressRefresh();
            Log.Info($"[局域网通知] 监听 0.0.0.0:{port}");
        }
        catch (Exception e)
        {
            try
            {
                listener?.Stop();
            }
            catch
            {
                // 忽略
            }
            cts?.Dispose();
            lock (Gate)
            {
                _listener = null;
                _cts = null;
                IsRunning = false;
                LastError = e.Message;
            }
            Log.Warning($"[局域网通知] 启动失败: {e.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _restarting, 0);
        }
    }

    public static void Stop()
    {
        CancellationTokenSource? cts;
        TcpListener? listener;
        lock (Gate)
        {
            cts = _cts;
            listener = _listener;
            _cts = null;
            _listener = null;
            IsRunning = false;
        }
        try
        {
            cts?.Cancel();
            listener?.Stop();
        }
        catch
        {
            // 忽略
        }
        // CTS 由接受循环在客户端处理完后释放
    }

    private static string EnsurePin()
    {
        var pin = (Config.LanNotifyPin.Value ?? "").Trim();
        if (pin.Length >= 4)
        {
            _fixedPin = pin;
            return pin;
        }
        if (!string.IsNullOrEmpty(_fixedPin))
        {
            return _fixedPin;
        }
        pin = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        _fixedPin = pin;
        Config.LanNotifyPin.Value = pin;
        return pin;
    }

    private static IEnumerable<string> LocalAddresses()
    {
        var scored = new List<(int Score, string Ip)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up
                    || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }
                var name = $"{nic.Name} {nic.Description}".ToLowerInvariant();
                var isVirtual = new[]
                {
                    "vethernet", "hyper-v", "vmware", "virtualbox", "wsl", "tap-",
                    "tailscale", "zerotier", "radmin", "vpn", "docker", "loopback",
                }.Any(name.Contains);
                var hasGateway = nic.GetIPProperties().GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork
                    && !g.Address.Equals(IPAddress.Any));
                var score = nic.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Wireless80211 => 100,
                    NetworkInterfaceType.Ethernet => 80,
                    _ => 20,
                };
                if (hasGateway)
                {
                    score += 50;
                }
                if (isVirtual)
                {
                    score -= 200;
                }
                foreach (var info in nic.GetIPProperties().UnicastAddresses)
                {
                    if (info.Address.AddressFamily != AddressFamily.InterNetwork
                        || IPAddress.IsLoopback(info.Address)
                        || info.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    scored.Add((score, info.Address.ToString()));
                }
            }
        }
        catch
        {
            // 兜底本机
        }
        var list = scored
            .OrderByDescending(x => x.Score)
            .Select(x => x.Ip)
            .Distinct()
            .ToList();
        return list.Count > 0 ? list : ["127.0.0.1"];
    }

    private static async Task AcceptLoopAsync(TcpListener listener, CancellationTokenSource cts)
    {
        var token = cts.Token;
        var handlers = new List<Task>();
        var failures = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(token);
                    failures = 0;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException e)
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }
                    failures++;
                    lock (Gate)
                    {
                        LastError = e.Message;
                    }
                    Log.Warning($"[局域网通知] 接受连接失败({failures}): {e.Message}");
                    try
                    {
                        await Task.Delay(Math.Min(5000, 500 * failures), token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    continue;
                }
                handlers.RemoveAll(t => t.IsCompleted);
                handlers.Add(HandleClientAsync(client, token));
            }
        }
        finally
        {
            try
            {
                await Task.WhenAll(handlers);
            }
            catch
            {
                // 忽略
            }
            lock (Gate)
            {
                if (ReferenceEquals(_cts, cts))
                {
                    _cts = null;
                    _listener = null;
                    IsRunning = false;
                }
            }
            cts.Dispose();
        }
    }

    private static async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            client.NoDelay = true;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, timeout.Token);
                if (request is null)
                {
                    await WriteAsync(stream, 400, "Bad Request", "text/plain; charset=utf-8", "bad request", timeout.Token);
                    return;
                }
                await RouteAsync(stream, request, client, timeout.Token);
            }
            catch (OperationCanceledException)
            {
                // 超时退出
            }
            catch (Exception e)
            {
                Log.Debug($"[局域网通知] 请求失败: {e.Message}");
            }
        }
    }

    private static async Task RouteAsync(NetworkStream stream, HttpRequest request, TcpClient client, CancellationToken token)
    {
        var target = request.Target;
        var queryIndex = target.IndexOf('?');
        var path = queryIndex < 0 ? target : target[..queryIndex];
        var query = queryIndex < 0 ? "" : target[(queryIndex + 1)..];
        if (request.Method == "GET" && (path == "/" || path == "/index.html"))
        {
            await WriteAsync(stream, 200, "OK", "text/html; charset=utf-8",
                PageHtml.Replace("<!--VOICES-->", TtsVoiceOptions), token);
            return;
        }
        if (request.Method == "GET" && path == "/api/health")
        {
            var json = JsonSerializer.Serialize(new { ok = true, name = Environment.MachineName });
            await WriteAsync(stream, 200, "OK", "application/json; charset=utf-8", json, token);
            return;
        }
        if (request.Method == "GET" && path == "/api/queue")
        {
            var pin = Header(request, "X-Pin");
            if (string.IsNullOrWhiteSpace(pin))
            {
                pin = QueryValue(query, "pin");
            }
            if (!await AuthorizeAsync(stream, pin, ClientIp(client), token))
            {
                return;
            }
            var snapshot = NotificationCenter.Instance.Snapshot("lan", 30);
            await WriteJsonAsync(stream, 200, new
            {
                ok = true,
                active = snapshot.Active.Select(ToQueueItem).ToArray(),
                pending = snapshot.Pending.Select(ToQueueItem).ToArray(),
                recent = snapshot.Recent.Select(ToQueueItem).ToArray(),
            }, token);
            return;
        }
        if (request.Method == "OPTIONS")
        {
            await WriteAsync(stream, 204, "No Content", "text/plain", "", token);
            return;
        }
        if (request.Method == "POST" && path == "/api/send")
        {
            await HandleSendAsync(stream, request, client, token);
            return;
        }
        await WriteAsync(stream, 404, "Not Found", "text/plain; charset=utf-8", "not found", token);
    }

    private static async Task HandleSendAsync(NetworkStream stream, HttpRequest request, TcpClient client, CancellationToken token)
    {
        var remote = ClientIp(client);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(request.Body);
        }
        catch
        {
            await WriteJsonAsync(stream, 400, new { ok = false, error = "JSON 格式错误" }, token);
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            var pin = Header(request, "X-Pin");
            if (string.IsNullOrWhiteSpace(pin))
            {
                pin = GetString(root, "pin");
            }
            if (!await AuthorizeAsync(stream, pin, remote, token))
            {
                return;
            }

            var content = GetString(root, "content").Trim();
            if (content.Length == 0)
            {
                await WriteJsonAsync(stream, 400, new { ok = false, error = "内容不能为空" }, token);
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
            // 防注入
            var voice = PickTtsVoice(GetString(root, "voice").Trim());
            var sender = GetString(root, "sender").Trim();
            if (sender.Length == 0)
            {
                sender = "手机";
            }
            if (sender.Length > 20)
            {
                sender = sender[..20];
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
            });

            if (string.IsNullOrEmpty(id))
            {
                await WriteJsonAsync(stream, 429, new { ok = false, error = "发送过于频繁或重复" }, token);
                return;
            }
            await WriteJsonAsync(stream, 200, new { ok = true, id }, token);
            Log.Info($"[局域网通知] {remote} {title}: {content[..Math.Min(30, content.Length)]}");
        }
    }

    private static string ClientIp(TcpClient client) =>
        (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "lan";

    private static async Task<bool> AuthorizeAsync(NetworkStream stream, string pin, string remote, CancellationToken token)
    {
        if (!PinAllowed(remote))
        {
            await WriteJsonAsync(stream, 429, new { ok = false, error = "尝试次数过多，请稍后再试" }, token);
            return false;
        }
        if (PinEquals(pin))
        {
            lock (PinGate)
            {
                PinFailures.Remove(remote);
            }
            return true;
        }
        lock (PinGate)
        {
            PrunePinFailures();
            if (!PinFailures.TryGetValue(remote, out var state))
            {
                state = new PinFailureState();
                PinFailures[remote] = state;
            }
            state.Count++;
            state.LastSeenUtc = DateTime.UtcNow;
            if (state.Count >= MaxPinFailures)
            {
                state.Count = 0;
                state.LockedUntilUtc = DateTime.UtcNow.Add(PinLockout);
            }
        }
        await WriteJsonAsync(stream, 401, new { ok = false, error = "访问码错误" }, token);
        return false;
    }

    private static bool PinAllowed(string remote)
    {
        lock (PinGate)
        {
            PrunePinFailures();
            if (!PinFailures.TryGetValue(remote, out var state))
            {
                return true;
            }
            if (state.LockedUntilUtc > DateTime.UtcNow)
            {
                return false;
            }
            if (state.LockedUntilUtc != default)
            {
                state.LockedUntilUtc = default;
                state.Count = 0;
            }
            return true;
        }
    }

    // 调用方持有 PinGate
    private static void PrunePinFailures()
    {
        if (PinFailures.Count < 64)
        {
            return;
        }
        var now = DateTime.UtcNow;
        foreach (var key in PinFailures
                     .Where(p => now - p.Value.LastSeenUtc > TimeSpan.FromMinutes(10)
                                 && p.Value.LockedUntilUtc <= now)
                     .Select(p => p.Key)
                     .ToList())
        {
            PinFailures.Remove(key);
        }
    }

    private static bool PinEquals(string input)
    {
        var expected = Encoding.UTF8.GetBytes(Pin);
        var actual = Encoding.UTF8.GetBytes(input ?? "");
        return expected.Length == actual.Length
               && CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string Header(HttpRequest request, string name) =>
        request.Headers.TryGetValue(name, out var value) ? value : "";

    // 查询参数
    private static string QueryValue(string query, string name)
    {
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = eq < 0 ? pair : pair[..eq];
            if (!string.Equals(Unescape(key), name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            return eq < 0 ? "" : Unescape(pair[(eq + 1)..]);
        }
        return "";
    }

    private static string Unescape(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return text;
        }
    }

    // 队列条目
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

    private static async Task WriteJsonAsync(NetworkStream stream, int code, object payload, CancellationToken token) =>
        await WriteAsync(stream, code, code == 200 ? "OK" : "Error", "application/json; charset=utf-8",
            JsonSerializer.Serialize(payload), token);

    private static async Task WriteAsync(NetworkStream stream, int code, string reason, string contentType,
        string body, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var header = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {bytes.Length}\r\n" +
                     "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token);
        if (bytes.Length > 0)
        {
            await stream.WriteAsync(bytes, token);
        }
    }

    private static async Task<HttpRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[8192];
        using var header = new MemoryStream();
        var headerEnd = -1;
        while (headerEnd < 0 && header.Length < MaxHeader)
        {
            var read = await stream.ReadAsync(buffer, token);
            if (read == 0)
            {
                return null;
            }
            header.Write(buffer, 0, read);
            headerEnd = FindHeaderEnd(header.GetBuffer(), (int)header.Length);
        }
        if (headerEnd < 0)
        {
            return null;
        }

        var all = header.GetBuffer();
        var headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 2)
        {
            return null;
        }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0)
            {
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
            }
        }
        if (headers.TryGetValue("Transfer-Encoding", out var encoding)
            && encoding.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var length = 0;
        if (headers.TryGetValue("Content-Length", out var lengthText))
        {
            int.TryParse(lengthText, out length);
        }
        if (length < 0 || length > MaxBody)
        {
            return null;
        }

        var body = new byte[length];
        var already = (int)header.Length - headerEnd - 4;
        var copied = Math.Min(Math.Max(0, already), length);
        if (copied > 0)
        {
            Array.Copy(all, headerEnd + 4, body, 0, copied);
        }
        while (copied < length)
        {
            var read = await stream.ReadAsync(body.AsMemory(copied, length - copied), token);
            if (read == 0)
            {
                break;
            }
            copied += read;
        }
        return new HttpRequest(requestLine[0].ToUpperInvariant(), requestLine[1], headers,
            Encoding.UTF8.GetString(body, 0, copied));
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (var i = 0; i + 3 < length; i++)
        {
            if (data[i] == (byte)'\r' && data[i + 1] == (byte)'\n'
                && data[i + 2] == (byte)'\r' && data[i + 3] == (byte)'\n')
            {
                return i;
            }
        }
        return -1;
    }

    private sealed record HttpRequest(string Method, string Target, Dictionary<string, string> Headers, string Body);

    private const string PageHtml = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<title>教室通知</title>
<style>
:root{color-scheme:light dark;--bg:#f3f4f6;--card:#fff;--ink:#17181c;--muted:#6b7280;--line:#e5e7eb;--accent:#2563eb;--ok:#15803d;--warn:#b45309;--err:#b91c1c;--radius:14px}
@media(prefers-color-scheme:dark){:root{--bg:#101113;--card:#1b1c20;--ink:#f4f4f5;--muted:#9ca3af;--line:#2d2e35;--accent:#60a5fa;--ok:#4ade80;--warn:#fbbf24;--err:#f87171}}
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
html{-webkit-text-size-adjust:100%}
body{margin:0;min-height:100vh;min-height:100dvh;background:var(--bg);color:var(--ink);font:16px/1.5 -apple-system,BlinkMacSystemFont,"Segoe UI","PingFang SC","Microsoft YaHei",sans-serif}
.wrap{max-width:1080px;margin:0 auto;padding:calc(12px + env(safe-area-inset-top)) calc(14px + env(safe-area-inset-right)) calc(16px + env(safe-area-inset-bottom)) calc(14px + env(safe-area-inset-left))}
.head{display:flex;align-items:flex-start;justify-content:space-between;gap:12px;margin-bottom:12px}
h1{font-size:20px;line-height:1.2;margin:0}
.hint{color:var(--muted);font-size:12px;margin:3px 0 0}
.conn{flex:none;font-size:12px;line-height:1;padding:7px 10px;border-radius:999px;border:1px solid var(--line);color:var(--muted);white-space:nowrap}
.conn.ok{color:var(--ok);border-color:currentColor;background:rgba(22,163,74,.12)}
.conn.err{color:var(--err);border-color:currentColor;background:rgba(220,38,38,.10)}
.tabs{display:flex;gap:6px;padding:4px;margin-bottom:12px;background:var(--card);border:1px solid var(--line);border-radius:12px}
.tab{flex:1;appearance:none;border:0;background:transparent;color:var(--muted);font:inherit;font-size:14px;font-weight:600;padding:9px 8px;border-radius:9px;cursor:pointer;transition:background .15s,color .15s}
.tab.active{background:var(--accent);color:#fff}
.badge{display:inline-block;min-width:18px;padding:0 5px;margin-left:2px;border-radius:9px;background:rgba(127,127,127,.22);font-size:11px;line-height:18px;text-align:center}
.badge[hidden]{display:none}
.tab.active .badge{background:rgba(255,255,255,.28)}
.layout{display:grid;gap:12px;grid-template-columns:minmax(0,1fr)}
.card{background:var(--card);border:1px solid var(--line);border-radius:var(--radius);padding:14px;min-width:0}
.pane-hidden{display:none}
label{display:block;font-size:13px;color:var(--muted);margin:10px 0 5px}
input,textarea,select{width:100%;padding:10px 11px;border:1px solid var(--line);border-radius:10px;background:var(--bg);color:var(--ink);font:inherit;min-height:44px}
textarea{min-height:88px;resize:vertical;line-height:1.5}
.row{display:flex;gap:10px}.row>*{flex:1;min-width:0}
.row[hidden]{display:none}
.presets{display:flex;gap:8px;flex-wrap:wrap;margin-top:2px}
.presets button{appearance:none;border:1px solid var(--line);background:var(--bg);color:var(--ink);border-radius:999px;padding:8px 13px;font:inherit;font-size:13px;min-height:38px}
.presets button.active{border-color:var(--accent);color:var(--accent);background:rgba(37,99,235,.08)}
.grid2{display:grid;grid-template-columns:1fr 1fr;gap:10px}
.grid2>*{min-width:0}
.group{margin-top:14px}
.option-grid{display:grid;grid-template-columns:1fr 1fr;gap:10px;margin-top:14px}
.option-grid .group{margin-top:0}
.group-title{font-size:12px;font-weight:600;color:var(--muted);letter-spacing:.02em;margin:0 0 7px}
.seg{display:flex;gap:6px;padding:4px;background:var(--bg);border:1px solid var(--line);border-radius:11px}
.seg button{flex:1;appearance:none;border:0;background:transparent;color:var(--muted);font:inherit;font-size:13px;font-weight:600;padding:9px 6px;border-radius:8px;cursor:pointer;transition:background .15s,color .15s}
.seg.sev button{font-size:12px;padding:9px 2px}
.seg button.active{background:var(--accent);color:#fff}
.seg.sev button.active[data-v="info"]{background:#3b82f6;color:#fff}
.seg.sev button.active[data-v="warning"]{background:#c2740b;color:#fff}
.seg.sev button.active[data-v="error"]{background:#d14040;color:#fff}
.seg.sev button.active[data-v="critical"]{background:#a91b1b;color:#fff}
.chips{display:flex;gap:8px;flex-wrap:wrap;align-items:center}
.chip{appearance:none;border:1px solid var(--line);background:var(--bg);color:var(--ink);border-radius:999px;padding:7px 13px;font:inherit;font-size:13px;min-height:36px;cursor:pointer}
.chip.active{border-color:var(--accent);color:var(--accent);background:rgba(37,99,235,.08)}
.custom-duration{display:flex;align-items:center;gap:6px;font-size:12px;color:var(--muted);margin:0}
.custom-duration input{width:64px;min-height:36px;padding:6px 8px;border-radius:9px;text-align:center}
.switch-row{display:flex;align-items:center;justify-content:space-between;gap:12px;margin-top:16px;padding-top:14px;border-top:1px solid var(--line)}
.switch-title{font-size:13px;font-weight:600}
.switch-sub{font-size:11px;color:var(--muted);margin-top:2px}
.switch{position:relative;display:inline-block;width:48px;height:28px;flex:none;margin:0}
.switch input{position:absolute;inset:0;width:100%;height:100%;min-height:0;opacity:0;margin:0;padding:0;border:0;cursor:pointer;z-index:1}
.switch span{position:absolute;inset:0;border-radius:999px;background:rgba(127,127,127,.32);transition:background .2s}
.switch span::after{content:"";position:absolute;top:3px;left:3px;width:22px;height:22px;border-radius:50%;background:#fff;box-shadow:0 1px 4px rgba(0,0,0,.25);transition:transform .2s}
.switch input:checked+span{background:var(--accent)}
.switch input:checked+span::after{transform:translateX(20px)}
.switch input:focus-visible+span{outline:2px solid var(--accent);outline-offset:2px}
#voiceRow{margin-top:2px}
.send-dock{position:sticky;bottom:calc(8px + env(safe-area-inset-bottom));z-index:2;margin-top:16px;padding-top:10px;background:linear-gradient(180deg,transparent,var(--card) 40%)}
button.send{width:100%;min-height:48px;padding:12px;border:0;border-radius:12px;background:var(--accent);color:#fff;font:inherit;font-size:16px;font-weight:600;margin-top:0;cursor:pointer}
button.send:disabled{opacity:.55}
.pane-head{display:flex;align-items:center;justify-content:space-between;gap:10px}
.pane-head h2{display:flex;align-items:center;font-size:16px;margin:0}
.live{display:inline-flex;align-items:center;gap:5px;font-size:11px;font-weight:500;color:var(--muted);margin-left:6px}
.live i{width:6px;height:6px;border-radius:50%;background:var(--ok);animation:pulse 2s infinite}
@keyframes pulse{0%,100%{opacity:.35}50%{opacity:1}}
.ghost{appearance:none;border:1px solid var(--line);background:transparent;color:var(--muted);border-radius:9px;padding:7px 11px;font:inherit;font-size:13px;min-height:36px}
.summary{display:grid;grid-template-columns:1fr 1fr;gap:8px;margin:10px 0 12px}
.sum{background:var(--bg);border:1px solid var(--line);border-radius:10px;padding:8px 10px;min-width:0}
.sum span{display:block;font-size:11px;color:var(--muted)}
.sum strong{display:block;font-size:14px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.sum.next strong{color:var(--warn)}
.tasks{display:flex;flex-direction:column;gap:8px;max-height:52dvh;overflow:auto;overscroll-behavior:contain}
.task{border:1px solid var(--line);border-left:3px solid var(--line);border-radius:11px;padding:9px 11px;background:var(--card)}
.task.shown{border-left-color:var(--accent)}
.task.queued{border-left-color:var(--warn)}
.task.expired,.task.cancelled{border-left-color:var(--warn)}
.task.deduped,.task.throttled,.task.failed{border-left-color:var(--err)}
.task.closed,.task.acked{border-left-color:rgba(127,127,127,.4)}
.task-top{display:flex;align-items:center;gap:8px;font-size:11px;color:var(--muted)}
.task-top time{margin-left:auto;font-variant-numeric:tabular-nums}
.pill{display:inline-block;padding:2px 8px;border-radius:999px;font-size:11px;font-weight:600;line-height:18px}
.pill.shown{color:#fff;background:var(--accent)}
.pill.queued{color:var(--warn);background:rgba(180,83,9,.15)}
.pill.closed,.pill.acked{color:var(--muted);background:rgba(127,127,127,.14)}
.pill.expired,.pill.cancelled{color:var(--warn);background:rgba(180,83,9,.12)}
.pill.deduped,.pill.throttled,.pill.failed{color:var(--err);background:rgba(220,38,38,.12)}
.type{color:var(--muted)}
.task-title{font-size:14px;font-weight:600;margin-top:5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.task-text{font-size:12px;color:var(--muted);margin-top:2px;overflow:hidden;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;word-break:break-all}
.empty{color:var(--muted);font-size:13px;text-align:center;padding:22px 0;margin:0}
.next-tag{color:var(--warn);font-size:11px;font-weight:600}
#toast{position:fixed;left:50%;bottom:calc(22px + env(safe-area-inset-bottom));transform:translate(-50%,12px);background:rgba(20,20,22,.94);color:#fff;padding:12px 18px;border-radius:12px;font-size:14px;opacity:0;pointer-events:none;transition:.2s;z-index:9;max-width:86vw;text-align:center}
#toast.show{opacity:1;transform:translate(-50%,0)}
#toast.ok{background:#166534}
#toast.err{background:#991b1b}
@media (max-width:359px){.grid2{grid-template-columns:1fr}.option-grid{grid-template-columns:1fr}}
@media (min-width:640px) and (orientation:landscape){
.tabs{display:none}
.layout{grid-template-columns:minmax(0,1.15fr) minmax(0,.85fr);align-items:start}
.pane-tasks.pane-hidden,.pane-compose.pane-hidden{display:block}
.tasks{max-height:calc(100dvh - 250px)}
textarea{min-height:72px}
}
@media (orientation:landscape) and (max-height:520px){
.wrap{padding-top:calc(8px + env(safe-area-inset-top))}
.head{margin-bottom:8px}
h1{font-size:18px}
.hint{display:none}
.card{padding:11px}
.group{margin-top:11px}
textarea{min-height:60px}
}
</style>
</head>
<body>
<div class="wrap">
<header class="head">
<div>
<h1>教室通知</h1>
<p class="hint">与教室电脑同一 Wi-Fi 使用，发送后大屏立即显示。</p>
</div>
<span class="conn" id="conn">未连接</span>
</header>
<div class="tabs" id="tabs">
<button class="tab active" type="button" data-pane="compose">发送通知</button>
<button class="tab" type="button" data-pane="tasks">任务列表 <span class="badge" id="taskCount" hidden>0</span></button>
</div>
<main class="layout">
<section class="pane pane-compose card" id="paneCompose">
<label for="pin">访问码</label>
<input id="pin" inputmode="numeric" autocomplete="one-time-code" placeholder="6 位访问码">
<div class="presets" id="presets">
<button type="button" data-t="上课了" data-c="请回到座位，准备上课。">上课</button>
<button type="button" data-t="安静" data-c="请保持安静，认真自习。">安静</button>
<button type="button" data-t="找人" data-c="请到办公室一趟。">找人</button>
<button type="button" data-t="放学" data-c="整理桌面，按时离校。">放学</button>
</div>
<div class="grid2">
<div><label for="sender">发送人</label><input id="sender" maxlength="20" placeholder="例如：张老师"></div>
<div><label for="title">标题</label><input id="title" maxlength="100" placeholder="例如：语文课"></div>
</div>
<label for="content">内容</label>
<textarea id="content" maxlength="2000" placeholder="输入要显示的内容"></textarea>
<div class="option-grid">
<div class="group">
<div class="group-title">通知样式</div>
<div class="seg" id="typeSeg">
<button type="button" data-v="corner">角落</button>
<button type="button" data-v="scroll" class="active">滚动</button>
<button type="button" data-v="fullscreen">全屏</button>
</div>
</div>
<div class="group">
<div class="group-title">级别</div>
<div class="seg sev" id="severitySeg">
<button type="button" data-v="info" class="active">提示</button>
<button type="button" data-v="warning">提醒</button>
<button type="button" data-v="error">重要</button>
<button type="button" data-v="critical">紧急</button>
</div>
</div>
</div>
<div class="group">
<div class="group-title">显示时长</div>
<div class="chips" id="durationChips">
<button type="button" class="chip" data-v="5">5 秒</button>
<button type="button" class="chip active" data-v="10">10 秒</button>
<button type="button" class="chip" data-v="30">30 秒</button>
<button type="button" class="chip" data-v="60">60 秒</button>
<label class="custom-duration">自定义 <input id="duration" type="number" inputmode="numeric" min="1" max="120" step="1" value="10"> 秒</label>
</div>
</div>
<div class="switch-row">
<div>
<div class="switch-title">语音播报</div>
<div class="switch-sub">发送后朗读通知内容</div>
</div>
<label class="switch"><input type="checkbox" id="speak" checked aria-label="语音播报"><span></span></label>
</div>
<div class="row" id="voiceRow">
<div><label for="voice">朗读音色</label><select id="voice"><!--VOICES--></select></div>
</div>
<div class="send-dock"><button class="send" id="send" type="button">发送通知</button></div>
</section>
<section class="pane pane-tasks card pane-hidden" id="paneTasks">
<div class="pane-head">
<h2>任务列表 <span class="live"><i></i>自动刷新</span></h2>
<button class="ghost" id="refresh" type="button">刷新</button>
</div>
<div class="summary">
<div class="sum"><span>正在显示</span><strong id="sumActive">—</strong></div>
<div class="sum next"><span>下一个</span><strong id="sumNext">—</strong></div>
</div>
<div class="tasks" id="tasks"></div>
<p class="empty" id="taskEmpty">暂无记录，发送一条试试</p>
</section>
</main>
</div>
<div id="toast" role="status" aria-live="polite"></div>
<script>
const $=id=>document.getElementById(id);
const q=new URLSearchParams(location.search);
const pinInput=$('pin');
pinInput.value=(q.get('pin')||localStorage.getItem('lan_pin')||'').trim();
if(pinInput.value)localStorage.setItem('lan_pin',pinInput.value);
const senderInput=$('sender');
senderInput.value=localStorage.getItem('lan_sender')||'';
senderInput.addEventListener('change',()=>localStorage.setItem('lan_sender',senderInput.value.trim()));
const typeSeg=$('typeSeg');
const severitySeg=$('severitySeg');
const durationInput=$('duration');
const durationChips=$('durationChips');
const speakToggle=$('speak');
const voiceSel=$('voice');
const voiceRow=$('voiceRow');
const DEFAULTS={type:'scroll',duration:'10',severity:'info',speak:true};
let saved={};
try{saved=JSON.parse(localStorage.getItem('lan_form')||'{}')||{}}catch(e){saved={}}
function activeValue(seg,fallback){const b=seg.querySelector('button.active');return b?b.dataset.v:fallback}
function setSeg(seg,value){seg.querySelectorAll('button').forEach(b=>{const on=b.dataset.v===value;b.classList.toggle('active',on);b.setAttribute('aria-pressed',on)})}
function syncDurationChips(){const v=durationInput.value;durationChips.querySelectorAll('button').forEach(b=>b.classList.toggle('active',b.dataset.v===v))}
function saveForm(){localStorage.setItem('lan_form',JSON.stringify({
  type:activeValue(typeSeg,DEFAULTS.type),
  duration:durationInput.value,
  severity:activeValue(severitySeg,DEFAULTS.severity),
  speak:speakToggle.checked
}))}
const validTypes=[...typeSeg.querySelectorAll('button')].map(b=>b.dataset.v);
const validSev=[...severitySeg.querySelectorAll('button')].map(b=>b.dataset.v);
setSeg(typeSeg,validTypes.includes(saved.type)?saved.type:DEFAULTS.type);
setSeg(severitySeg,validSev.includes(saved.severity)?saved.severity:DEFAULTS.severity);
const savedDuration=Number(saved.duration);
durationInput.value=Number.isFinite(savedDuration)&&savedDuration>=1&&savedDuration<=120?String(Math.round(savedDuration)):DEFAULTS.duration;
speakToggle.checked=typeof saved.speak==='boolean'?saved.speak:DEFAULTS.speak;
syncDurationChips();
typeSeg.querySelectorAll('button').forEach(b=>b.onclick=()=>{setSeg(typeSeg,b.dataset.v);saveForm()});
severitySeg.querySelectorAll('button').forEach(b=>b.onclick=()=>{setSeg(severitySeg,b.dataset.v);saveForm()});
durationChips.querySelectorAll('button').forEach(b=>b.onclick=()=>{durationInput.value=b.dataset.v;syncDurationChips();saveForm()});
durationInput.addEventListener('input',()=>{syncDurationChips();saveForm()});
speakToggle.addEventListener('change',()=>{syncVoiceRow();saveForm()});
if(voiceSel.options.length)voiceSel.value=localStorage.getItem('lan_voice')||voiceSel.options[0].value;
voiceSel.addEventListener('change',()=>localStorage.setItem('lan_voice',voiceSel.value));
function syncVoiceRow(){voiceRow.hidden=!speakToggle.checked}
syncVoiceRow();
document.querySelectorAll('.presets button').forEach(b=>b.onclick=()=>{
  $('title').value=b.dataset.t;
  $('content').value=b.dataset.c;
  document.querySelectorAll('.presets button').forEach(x=>x.classList.toggle('active',x===b));
  $('content').focus();
});
const toast=$('toast');let toastTimer;
function showToast(text,ok=true){toast.textContent=text;toast.className='show '+(ok?'ok':'err');clearTimeout(toastTimer);toastTimer=setTimeout(()=>toast.className='',2500)}
// 任务列表
const conn=$('conn');
const tabs=$('tabs');
const STATE_LABELS={queued:['排队中','queued'],shown:['显示中','shown'],closed:['已结束','closed'],acked:['已确认','acked'],expired:['已过期','expired'],cancelled:['已取消','cancelled'],deduped:['重复已忽略','deduped'],throttled:['发送过频','throttled'],failed:['发送失败','failed']};
const TYPE_LABELS={corner:'角落',scroll:'滚动',fullscreen:'全屏'};
let pollTimer=null,busy=false;
function setConn(cls,text){conn.className='conn'+(cls?' '+cls:'');conn.textContent=text}
function renderEmpty(text){
  $('tasks').innerHTML='';
  const empty=$('taskEmpty');empty.hidden=false;empty.textContent=text;
  $('sumActive').textContent='—';$('sumNext').textContent='—';
  $('taskCount').hidden=true;
}
function renderList(j){
  const active=j.active||[];
  const pending=j.pending||[];
  const rows=[...active,...pending.map((x,i)=>i===0?{...x,next:true}:x),...(j.recent||[])];
  const list=$('tasks');list.innerHTML='';
  rows.forEach(item=>{
    const st=STATE_LABELS[item.state]||[item.state||'未知','closed'];
    const row=document.createElement('div');row.className='task '+st[1];
    const top=document.createElement('div');top.className='task-top';
    const pill=document.createElement('span');pill.className='pill '+st[1];pill.textContent=st[0];top.appendChild(pill);
    if(item.next){const n=document.createElement('span');n.className='next-tag';n.textContent='下一个';top.appendChild(n)}
    const typeLabel=document.createElement('span');typeLabel.className='type';typeLabel.textContent=TYPE_LABELS[item.type]||item.type||'';top.appendChild(typeLabel);
    const time=document.createElement('time');time.textContent=item.at||'';top.appendChild(time);
    row.appendChild(top);
    if(item.title){const t=document.createElement('div');t.className='task-title';t.textContent=item.title;row.appendChild(t)}
    if(item.content){const c=document.createElement('div');c.className='task-text';c.textContent=item.content;row.appendChild(c)}
    list.appendChild(row);
  });
  const empty=$('taskEmpty');
  if(rows.length===0)empty.textContent='暂无记录，发送一条试试';
  empty.hidden=rows.length>0;
  $('sumActive').textContent=active.length?(active[0].title||active[0].content||'通知'):'空闲';
  $('sumNext').textContent=pending.length?(pending[0].title||pending[0].content||'通知'):'无排队';
  const count=active.length+pending.length;
  const badge=$('taskCount');badge.hidden=count===0;badge.textContent=count;
}
async function refreshTasks(silent=true){
  const pin=pinInput.value.trim();
  if(!pin){setConn('','待输入访问码');renderEmpty('输入访问码后查看任务状态');return}
  if(busy)return;
  busy=true;
  const ctrl=new AbortController();
  const timer=setTimeout(()=>ctrl.abort(),5000);
  try{
    const r=await fetch('/api/queue',{headers:{'X-Pin':pin},cache:'no-store',signal:ctrl.signal});
    const j=await r.json().catch(()=>({}));
    if(r.status===401){setConn('err','访问码错误');renderEmpty('访问码错误，请重新输入');return}
    if(!r.ok||!j.ok)throw new Error(j.error||('HTTP '+r.status));
    setConn('ok','已连接');
    renderList(j);
  }catch(e){
    setConn('err','未连接');
    if(!silent)renderEmpty(e.name==='AbortError'?'连接超时，请确认同一 Wi-Fi':'无法连接电脑，请确认在同一 Wi-Fi');
  }finally{clearTimeout(timer);busy=false}
}
function schedulePoll(){clearInterval(pollTimer);pollTimer=setInterval(()=>{if(!document.hidden)refreshTasks(true)},4000)}
pinInput.addEventListener('change',()=>{
  const pin=pinInput.value.trim();
  pinInput.value=pin;
  localStorage.setItem('lan_pin',pin);
  refreshTasks(false);
});
$('refresh').onclick=()=>refreshTasks(false);
document.addEventListener('visibilitychange',()=>{if(!document.hidden)refreshTasks(true)});
function showTab(name){
  document.querySelectorAll('.tab').forEach(b=>b.classList.toggle('active',b.dataset.pane===name));
  $('paneCompose').classList.toggle('pane-hidden',name!=='compose');
  $('paneTasks').classList.toggle('pane-hidden',name!=='tasks');
  if(name==='tasks')refreshTasks(true);
}
document.querySelectorAll('.tab').forEach(b=>b.onclick=()=>showTab(b.dataset.pane));
$('send').onclick=async()=>{
  const pin=pinInput.value.trim();
  const content=$('content').value.trim();
  const duration=Math.min(120,Math.max(1,Math.round(Number(durationInput.value)||10)));
  if(!pin){showToast('请输入访问码',false);return}
  if(!content){showToast('请输入内容',false);return}
  localStorage.setItem('lan_pin',pin);
  const btn=$('send');btn.disabled=true;showToast('发送中…');
  const ctrl=new AbortController();
  const timer=setTimeout(()=>ctrl.abort(),10000);
  try{
    const r=await fetch('/api/send',{method:'POST',headers:{'Content-Type':'application/json','X-Pin':pin},signal:ctrl.signal,body:JSON.stringify({
      sender:senderInput.value.trim(),
      title:$('title').value.trim(),
      content,
      type:activeValue(typeSeg,DEFAULTS.type),
      duration,
      severity:activeValue(severitySeg,DEFAULTS.severity),
      speak:speakToggle.checked,
      voice:voiceSel.value
    })});
    const j=await r.json().catch(()=>({}));
    const ok=r.ok&&j.ok;
    showToast(ok?'已发送':('发送失败：'+(j.error||r.status)),ok);
    if(ok){
      document.querySelectorAll('.presets button').forEach(x=>x.classList.remove('active'));
      if(getComputedStyle(tabs).display!=='none')showTab('tasks');else refreshTasks(true);
    }
  }catch(e){showToast(e.name==='AbortError'?'发送超时，请重试':('发送失败：'+e.message),false)}
  finally{clearTimeout(timer);btn.disabled=false}
};
schedulePoll();
refreshTasks(true);
</script>
</body>
</html>
""";
}
