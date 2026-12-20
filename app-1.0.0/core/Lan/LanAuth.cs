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

// 局域网鉴权
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Glimpseon.Core;

internal enum LanAuthResult
{
    Ok,
    Unauthorized,
    LockedOut,
}

internal static class LanAuth
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan Lockout = TimeSpan.FromSeconds(60);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, FailureState> Failures = new(StringComparer.Ordinal);

    private sealed class FailureState
    {
        public int Count;
        public DateTime LockedUntilUtc;
        public DateTime LastSeenUtc;
    }

    public static string NormalizeIp(IPAddress? address)
    {
        if (address is null)
        {
            return "lan";
        }
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        return address.ToString();
    }

    public static bool IsLanClient(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                   || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                   || (b[0] == 192 && b[1] == 168)
                   || (b[0] == 169 && b[1] == 254)
                   || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal
                   || address.IsIPv6SiteLocal
                   || (address.GetAddressBytes()[0] & 0xFE) == 0xFC;
        }
        return false;
    }

    public static LanAuthResult Verify(string remote, string? input, string expected)
    {
        lock (Gate)
        {
            Prune();
            if (Failures.TryGetValue(remote, out var state))
            {
                if (state.LockedUntilUtc > DateTime.UtcNow)
                {
                    return LanAuthResult.LockedOut;
                }
                if (state.LockedUntilUtc != default)
                {
                    state.LockedUntilUtc = default;
                    state.Count = 0;
                }
            }
        }
        if (FixedEquals(input, expected))
        {
            lock (Gate)
            {
                Failures.Remove(remote);
            }
            return LanAuthResult.Ok;
        }
        lock (Gate)
        {
            if (!Failures.TryGetValue(remote, out var state))
            {
                state = new FailureState();
                Failures[remote] = state;
            }
            state.Count++;
            state.LastSeenUtc = DateTime.UtcNow;
            if (state.Count >= MaxFailures)
            {
                state.Count = 0;
                state.LockedUntilUtc = DateTime.UtcNow.Add(Lockout);
            }
        }
        return LanAuthResult.Unauthorized;
    }

    private static bool FixedEquals(string? input, string expected)
    {
        if (string.IsNullOrEmpty(expected))
        {
            return false;
        }
        var a = Encoding.UTF8.GetBytes(expected);
        var b = Encoding.UTF8.GetBytes(input ?? "");
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static void Prune()
    {
        if (Failures.Count < 64)
        {
            return;
        }
        var now = DateTime.UtcNow;
        foreach (var key in Failures
                     .Where(p => now - p.Value.LastSeenUtc > TimeSpan.FromMinutes(10) && p.Value.LockedUntilUtc <= now)
                     .Select(p => p.Key)
                     .ToList())
        {
            Failures.Remove(key);
        }
    }
}
