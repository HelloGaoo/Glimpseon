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
    private static readonly object Gate = new();
    private static TcpListener? _listener;
    private static CancellationTokenSource? _cts;
    private static int _restarting;
    private static bool _initialized;
    private static string? _fixedPin;

    public static bool IsRunning { get; private set; }
    public static int Port { get; private set; }
    public static string Pin { get; private set; } = "";
    public static string LastError { get; private set; } = "";

    public static IReadOnlyList<string> Urls
    {
        get
        {
            if (!IsRunning)
            {
                return [];
            }
            var pin = Uri.EscapeDataString(Pin);
            var list = new List<string>();
            foreach (var address in LocalAddresses())
            {
                list.Add($"http://{address}:{Port}/?pin={pin}");
            }
            return list;
        }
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
        try
        {
            Stop();
            if (!Config.LanNotifyEnabled.Value)
            {
                return;
            }
            var pin = EnsurePin();
            var port = Math.Clamp(Config.LanNotifyPort.Value, 1024, 65535);
            var listener = new TcpListener(IPAddress.Any, port);
            listener.Start(64);
            var cts = new CancellationTokenSource();
            lock (Gate)
            {
                _listener = listener;
                _cts = cts;
                Pin = pin;
                Port = port;
                LastError = "";
                IsRunning = true;
            }
            _ = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
            Log.Info($"[局域网通知] 监听 0.0.0.0:{port}");
        }
        catch (Exception e)
        {
            LastError = e.Message;
            IsRunning = false;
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
        cts?.Dispose();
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

    private static async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                return;
            }
            _ = Task.Run(() => HandleClientAsync(client, token), token);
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
        var path = request.Path.Split('?', 2)[0];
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
        var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "lan";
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
            if (!PinEquals(pin))
            {
                await WriteJsonAsync(stream, 401, new { ok = false, error = "访问码错误" }, token);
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
                "info" => NotificationSeverity.Info,
                _ => NotificationSeverity.Warning,
            };
            var duration = Math.Clamp(GetInt(root, "duration", 8), 1, 120);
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

    private static bool PinEquals(string input)
    {
        var expected = Encoding.UTF8.GetBytes(Pin);
        var actual = Encoding.UTF8.GetBytes(input ?? "");
        return expected.Length == actual.Length
               && CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string Header(HttpRequest request, string name) =>
        request.Headers.TryGetValue(name, out var value) ? value : "";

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

    private sealed record HttpRequest(string Method, string Path, Dictionary<string, string> Headers, string Body);

    private const string PageHtml = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<title>教室通知</title>
<style>
:root{color-scheme:light dark;--bg:#f5f6f8;--card:#fff;--ink:#1b1c1f;--muted:#6b7280;--line:#e5e7eb;--accent:#2563eb}
@media(prefers-color-scheme:dark){:root{--bg:#111214;--card:#1c1d21;--ink:#f4f4f5;--muted:#9ca3af;--line:#2f3037;--accent:#60a5fa}}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--ink);font:16px/1.5 -apple-system,BlinkMacSystemFont,"Segoe UI",sans-serif}
.wrap{max-width:560px;margin:0 auto;padding:20px 16px 40px}
h1{font-size:22px;margin:0 0 4px}.hint{color:var(--muted);font-size:13px;margin:0 0 18px}
.card{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:14px;margin-bottom:12px}
label{display:block;font-size:13px;color:var(--muted);margin:8px 0 4px}
input,textarea,select{width:100%;padding:10px;border:1px solid var(--line);border-radius:10px;background:var(--bg);color:var(--ink);font:inherit}
textarea{min-height:96px;resize:vertical}
.row{display:flex;gap:10px}.row>*{flex:1}
.row[hidden]{display:none}
.presets{display:flex;gap:8px;flex-wrap:wrap;margin-bottom:6px}
.presets button{border:1px solid var(--line);background:var(--bg);color:var(--ink);border-radius:999px;padding:7px 12px;font-size:13px}
button.send{width:100%;padding:13px;border:0;border-radius:12px;background:var(--accent);color:#fff;font-size:16px;font-weight:600;margin-top:10px}
button.send:disabled{opacity:.5}
#toast{position:fixed;left:50%;bottom:24px;transform:translate(-50%,12px);background:rgba(20,20,22,.94);color:#fff;padding:12px 18px;border-radius:12px;font-size:14px;opacity:0;pointer-events:none;transition:.2s;z-index:9;max-width:86vw;text-align:center}
#toast.show{opacity:1;transform:translate(-50%,0)}
#toast.ok{background:#166534}
#toast.err{background:#991b1b}
</style>
</head>
<body>
<div class="wrap">
<h1>教室通知</h1>
<p class="hint">与教室电脑同一 Wi-Fi 使用。发送后大屏会立即显示。</p>
<div class="card">
<label>访问码</label>
<input id="pin" inputmode="numeric" autocomplete="one-time-code" placeholder="6 位访问码">
</div>
<div class="card">
<div class="presets">
<button data-t="上课了" data-c="请回到座位，准备上课。">上课</button>
<button data-t="安静" data-c="请保持安静，认真自习。">安静</button>
<button data-t="找人" data-c="请到办公室一趟。">找人</button>
<button data-t="放学" data-c="整理桌面，按时离校。">放学</button>
</div>
<label>发送人</label><input id="sender" maxlength="20" placeholder="例如：张老师">
<label>标题</label><input id="title" maxlength="100" placeholder="例如：语文课">
<label>内容</label><textarea id="content" maxlength="2000" placeholder="输入要显示的内容"></textarea>
<div class="row">
<div><label>样式</label><select id="type"><option value="corner">角落</option><option value="scroll">横幅</option><option value="fullscreen">全屏</option></select></div>
<div><label>时长（秒）</label><input id="duration" type="number" min="1" max="120" value="8"></div>
</div>
<div class="row">
<div><label>级别</label><select id="severity"><option value="info">提示</option><option value="warning" selected>提醒</option><option value="error">重要</option><option value="critical">紧急</option></select></div>
<div><label>语音</label><select id="speak"><option value="">关闭</option><option value="1">播报</option></select></div>
</div>
<div class="row" id="voiceRow" hidden>
<div><label>朗读音色</label><select id="voice"><!--VOICES--></select></div>
</div>
<button class="send" id="send">发送通知</button>
<div id="toast"></div>
</div>
</div>
<script>
const q=new URLSearchParams(location.search);
const pinInput=document.getElementById('pin');
pinInput.value=q.get('pin')||localStorage.getItem('lan_pin')||'';
if(pinInput.value)localStorage.setItem('lan_pin',pinInput.value);
const senderInput=document.getElementById('sender');
senderInput.value=localStorage.getItem('lan_sender')||'';
senderInput.addEventListener('change',()=>localStorage.setItem('lan_sender',senderInput.value.trim()));
document.querySelectorAll('.presets button').forEach(b=>b.onclick=()=>{
  document.getElementById('title').value=b.dataset.t;
  document.getElementById('content').value=b.dataset.c;
});
const toast=document.getElementById('toast');let toastTimer;
function showToast(text,ok=true){toast.textContent=text;toast.className='show '+(ok?'ok':'err');clearTimeout(toastTimer);toastTimer=setTimeout(()=>toast.className='',2500)}
// 音色联动
const speakSel=document.getElementById('speak');
const voiceSel=document.getElementById('voice');
const voiceRow=document.getElementById('voiceRow');
speakSel.value=localStorage.getItem('lan_speak')||'';
voiceSel.value=localStorage.getItem('lan_voice')||voiceSel.options[0].value;
function syncVoiceRow(){voiceRow.hidden=speakSel.value!=='1'}
speakSel.addEventListener('change',()=>{localStorage.setItem('lan_speak',speakSel.value);syncVoiceRow()});
voiceSel.addEventListener('change',()=>localStorage.setItem('lan_voice',voiceSel.value));
syncVoiceRow();
document.getElementById('send').onclick=async()=>{
  const pin=pinInput.value.trim();
  const content=document.getElementById('content').value.trim();
  if(!pin){showToast('请输入访问码',false);return}
  if(!content){showToast('请输入内容',false);return}
  localStorage.setItem('lan_pin',pin);
  const btn=document.getElementById('send');btn.disabled=true;showToast('发送中…');
  try{
    const r=await fetch('/api/send',{method:'POST',headers:{'Content-Type':'application/json','X-Pin':pin},body:JSON.stringify({
      sender:senderInput.value.trim(),
      title:document.getElementById('title').value.trim(),
      content,
      type:document.getElementById('type').value,
      duration:Number(document.getElementById('duration').value)||8,
      severity:document.getElementById('severity').value,
      speak:document.getElementById('speak').value==='1',
      voice:document.getElementById('voice').value
    })});
    const j=await r.json().catch(()=>({}));
    showToast(r.ok&&j.ok?'已发送':'发送失败：'+(j.error||r.status),r.ok&&j.ok);
  }catch(e){showToast('发送失败：'+e.message,false)}
  finally{btn.disabled=false}
};
</script>
</body>
</html>
""";
}
