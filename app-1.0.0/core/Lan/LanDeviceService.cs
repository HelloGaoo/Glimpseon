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

// 局域网设备控制
using System.Runtime.InteropServices;
using Glimpseon.Core.Services;

namespace Glimpseon.Core;

internal static class LanDeviceService
{
    private const uint WmSysCommand = 0x0112;
    private const int ScMonitorPower = 0xF170;
    private const int MonitorOff = 2;
    private static readonly IntPtr HwndBroadcast = new(0xFFFF);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    public static int VolumePercent() => (int)Math.Round(Audio.Volume * 100);

    public static bool Muted() => Audio.Muted;

    public static void SetVolume(int percent) => Audio.SetVolume(Math.Clamp(percent, 0, 100) / 100.0);

    public static void SetMute(bool muted) => Audio.SetMute(muted);

    public static void Lock() => PowerActionService.Lock();

    public static void Sleep() => PowerActionService.Sleep();

    public static void Restart() => PowerActionService.Restart();

    public static void Shutdown() => PowerActionService.Shutdown();

    public static bool ScreenOff() => PostMessage(HwndBroadcast, WmSysCommand, new IntPtr(ScMonitorPower), new IntPtr(MonitorOff));

    public static async Task<string?> NextWallpaperAsync()
    {
        var current = WallpaperService.GetActivePath();
        var candidates = ListLocalWallpapers();
        string? next = null;
        if (candidates.Count > 0)
        {
            var index = candidates.FindIndex(f => string.Equals(f, current, StringComparison.OrdinalIgnoreCase));
            next = index >= 0
                ? candidates[(index + 1) % candidates.Count]
                : candidates.FirstOrDefault(f => !string.Equals(f, current, StringComparison.OrdinalIgnoreCase));
            if (candidates.Count == 1 && index < 0 && next is not null && string.Equals(next, current, StringComparison.OrdinalIgnoreCase))
            {
                next = null;
            }
        }
        next ??= await WallpaperService.FetchAsync().ConfigureAwait(false);
        if (next is null || !File.Exists(next) || !WallpaperService.SetDesktop(next))
        {
            return null;
        }
        WallpaperService.SaveCacheFor(next, "lan", "");
        WallpaperService.NotifyApplied(next, "lan");
        return Path.GetFileName(next);
    }

    private static List<string> ListLocalWallpapers()
    {
        var list = new List<string>();
        try
        {
            if (!Directory.Exists(Paths.WallpaperDir))
            {
                return list;
            }
            list = Directory.EnumerateFiles(Paths.WallpaperDir)
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp")
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            // 忽略扫描失败
        }
        return list;
    }
}
