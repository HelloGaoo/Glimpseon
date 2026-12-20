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

// 局域网服务门面
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Glimpseon.Core;

public static class LanNotificationService
{
    private const long AddressCacheTtlMs = 30_000;
    private static readonly object Gate = new();
    private static readonly SemaphoreSlim ApplyLock = new(1, 1);
    private static readonly (string Id, string Label)[] TtsVoices =
    [
        ("zh-CN-XiaoxiaoNeural", "晓晓 · 女声（默认）"),
        ("zh-CN-XiaoyiNeural", "晓伊 · 女声"),
        ("zh-CN-YunxiNeural", "云希 · 男声"),
        ("zh-CN-YunjianNeural", "云健 · 男声"),
        ("zh-CN-YunyangNeural", "云扬 · 男声（播报腔）"),
        ("zh-CN-YunxiaNeural", "云夏 · 少年音"),
    ];

    private static LanServer? _server;
    private static int _generation;
    private static volatile bool _stopRequested;
    private static bool _initialized;
    private static string? _fixedPin;
    private static string[]? _addressCache;
    private static long _addressCacheTicks;
    private static int _addressRefreshing;

    public static bool IsRunning { get; private set; }
    public static int Port { get; private set; }
    public static string Pin { get; private set; } = "";
    public static string LastError { get; private set; } = "";

    public static IReadOnlyList<(string Id, string Label)> Voices => TtsVoices;

    internal static string VoiceOptionsHtml =>
        string.Join("", TtsVoices.Select(v => $"<option value=\"{v.Id}\">{WebUtility.HtmlEncode(v.Label)}</option>"));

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

    public static string InboxDirectory => System.IO.Path.Combine(Paths.DataLan, "inbox");

    internal static string PickVoice(string voice)
    {
        foreach (var item in TtsVoices)
        {
            if (string.Equals(item.Id, voice, StringComparison.OrdinalIgnoreCase))
            {
                return item.Id;
            }
        }
        return TtsVoices[0].Id;
    }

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
        _stopRequested = false;
        var gen = Interlocked.Increment(ref _generation);
        _ = Task.Run(() => ApplyAsync(gen));
    }

    public static void Stop()
    {
        _stopRequested = true;
        Interlocked.Increment(ref _generation);
        _ = Task.Run(async () =>
        {
            await ApplyLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_stopRequested)
                {
                    await StopCurrentAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                ApplyLock.Release();
            }
        });
    }

    public static IReadOnlyList<LanShareInfo>? ShareFiles(IEnumerable<string> paths, TimeSpan? ttl = null)
    {
        LanServer? server;
        lock (Gate)
        {
            server = _server;
        }
        if (server is null || !IsRunning)
        {
            return null;
        }
        var records = server.Shares.Create(paths, ttl);
        var host = CurrentAddresses().FirstOrDefault() ?? "127.0.0.1";
        var port = Port;
        return records.Select(r => new LanShareInfo(r.Name, $"http://{host}:{port}/s/{r.Token}", r.Size, r.IsDirectory, r.ExpiresUtc)).ToList();
    }

    public static bool PushClipboard(string? text) => LanClipboardService.PushFromPc(text);

    private static async Task ApplyAsync(int gen)
    {
        await ApplyLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (gen != Volatile.Read(ref _generation) || _stopRequested)
            {
                return;
            }
            await StopCurrentAsync().ConfigureAwait(false);
            if (gen != Volatile.Read(ref _generation) || _stopRequested || !Config.LanNotifyEnabled.Value)
            {
                return;
            }
            var pin = EnsurePin();
            if (gen != Volatile.Read(ref _generation) || _stopRequested)
            {
                return;
            }
            var port = Math.Clamp(Config.LanNotifyPort.Value, 1024, 65535);
            var server = new LanServer(pin, port);
            try
            {
                var bound = await server.StartAsync().ConfigureAwait(false);
                if (gen != Volatile.Read(ref _generation) || _stopRequested)
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                    return;
                }
                lock (Gate)
                {
                    _server = server;
                    Pin = pin;
                    Port = bound;
                    LastError = "";
                    IsRunning = true;
                }
                QueueAddressRefresh();
                Log.Info($"[局域网通知] 监听 0.0.0.0:{bound}");
            }
            catch (Exception e)
            {
                await server.DisposeAsync().ConfigureAwait(false);
                lock (Gate)
                {
                    _server = null;
                    IsRunning = false;
                    LastError = e.Message;
                }
                Log.Warning($"[局域网通知] 启动失败: {e.Message}");
            }
        }
        finally
        {
            ApplyLock.Release();
        }
    }

    private static async Task StopCurrentAsync()
    {
        LanServer? server;
        lock (Gate)
        {
            server = _server;
            _server = null;
            IsRunning = false;
        }
        if (server is null)
        {
            return;
        }
        try
        {
            await server.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Log.Debug($"[局域网通知] 停止失败: {e.Message}");
        }
    }

    private static string EnsurePin()
    {
        lock (Gate)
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
    }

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
}
