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

// 窗口预热
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Glimpseon.Core;

namespace Glimpseon.UI;

internal static class WindowWarmShow
{
    private static readonly ConditionalWeakTable<Window, object> RevealedWindows = new();
    private static readonly ConditionalWeakTable<Window, object> ClosedWindows = new();
    private static readonly ConditionalWeakTable<Window, object> TrackedWindows = new();

    public static void Track(Window window)
    {
        if (TrackedWindows.TryGetValue(window, out _))
        {
            return;
        }
        TrackedWindows.Add(window, new object());
        window.Closed += (_, _) =>
        {
            ClosedWindows.AddOrUpdate(window, new object());
            RevealedWindows.Remove(window);
        };
    }

    internal static bool IsClosed(Window window) => ClosedWindows.TryGetValue(window, out _);

    internal static bool IsRevealed(Window window) => !IsClosed(window) && RevealedWindows.TryGetValue(window, out _);

    internal static void MarkRevealed(Window window)
    {
        if (!IsClosed(window))
        {
            RevealedWindows.AddOrUpdate(window, new object());
        }
    }

    public static void ActivateOrShow(Window window, Window? owner)
    {
        Track(window);
        if (IsClosed(window))
        {
            return;
        }
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        try
        {
            if (!window.IsVisible)
            {
                if (owner is not null && window.Owner is null)
                {
                    window.Show(owner);
                }
                else
                {
                    window.Show();
                }
                MarkRevealed(window);
            }
            window.Activate();
        }
        catch (Exception e)
        {
            Log.Warning($"[窗口] 显示失败: {e.Message}");
        }
    }

    public static async Task ShowCenteredAsync(Window window, Window? owner = null, int warmTicks = 3)
    {
        Track(window);
        if (IsClosed(window))
        {
            return;
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        object? deferredContent = null;
        try
        {
            if (!window.IsVisible)
            {
                var screens = window.Screens;
                var primaryScreen = screens.Primary;
                var maxRight = screens.All.Count > 0 ? screens.All.Max(s => s.Bounds.Right) : primaryScreen?.Bounds.Right ?? 1920;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.ShowActivated = false;
                if (window is SettingsWindow or ScheduleWindow)
                {
                    deferredContent = window.Content;
                }
                if (deferredContent is not null)
                {
                    window.Content = null;
                }
                var showWatch = System.Diagnostics.Stopwatch.StartNew();
                if (owner is not null)
                {
                    window.Show(owner);
                }
                else
                {
                    window.Show();
                }
                GlimpseonMain.JankLog($"[JANK] WarmShow {window.GetType().Name} showSync {showWatch.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
                if (deferredContent is not null)
                {
                    showWatch.Restart();
                    window.Content = deferredContent;
                    deferredContent = null;
                    GlimpseonMain.JankLog($"[JANK] WarmShow {window.GetType().Name} attachContent {showWatch.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
                }
                window.Position = new PixelPoint(maxRight + 200, 0);
            }
            await WaitTicksAsync(warmTicks);
            if (IsClosed(window) || !window.IsVisible)
            {
                return;
            }
            GlimpseonMain.JankLog($"[JANK] WarmShow {window.GetType().Name} offscreen {watch.ElapsedMilliseconds}ms cs={window.ClientSize}");
            var primary = window.Screens.Primary;
            var wa = primary?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
            var scale = owner?.RenderScaling > 0 ? owner.RenderScaling : primary?.Scaling ?? 1;
            var fs = window.FrameSize;
            var fw = fs is { Width: > 0 } ? (int)Math.Round(fs.Value.Width) : (int)Math.Round((window.Width > 0 ? window.Width : 900) * scale);
            var fh = fs is { Height: > 0 } ? (int)Math.Round(fs.Value.Height) : (int)Math.Round((window.Height > 0 ? window.Height : 600) * scale);
            int tx;
            int ty;
            var ofs = owner?.FrameSize;
            if (owner is not null && ofs is { Width: > 0 })
            {
                tx = owner.Position.X + ((int)Math.Round(ofs.Value.Width) - fw) / 2;
                ty = owner.Position.Y + ((int)Math.Round(ofs.Value.Height) - fh) / 2;
            }
            else
            {
                tx = wa.X + (wa.Width - fw) / 2;
                ty = wa.Y + (wa.Height - fh) / 2;
            }
            window.Position = new PixelPoint(tx, ty);
            window.ShowActivated = true;
            window.Activate();
            await WaitTicksAsync(2);
            if (IsClosed(window) || !window.IsVisible)
            {
                return;
            }
            MarkRevealed(window);
            GlimpseonMain.JankLog($"[JANK] WarmShow {window.GetType().Name} revealed {watch.ElapsedMilliseconds}ms pos={window.Position} fs={window.FrameSize}");
        }
        catch (Exception e)
        {
            Log.Warning($"[窗口] 预热显示失败: {e.Message}");
            if (deferredContent is not null)
            {
                if (!IsClosed(window))
                {
                    try
                    {
                        window.Content = deferredContent;
                    }
                    catch (Exception restoreError)
                    {
                        Log.Warning($"[窗口] 内容恢复失败: {restoreError.Message}");
                    }
                }
                deferredContent = null;
            }
            if (IsClosed(window))
            {
                return;
            }
            window.ShowActivated = true;
            try
            {
                if (!window.IsVisible)
                {
                    if (owner is not null && window.Owner is null)
                    {
                        window.Show(owner);
                    }
                    else
                    {
                        window.Show();
                    }
                }
                else if (window.Screens.Primary is { } area)
                {
                    window.Position = new PixelPoint(area.WorkingArea.X + 80, area.WorkingArea.Y + 80);
                }
                window.Activate();
                if (window.IsVisible)
                {
                    MarkRevealed(window);
                }
            }
            catch (Exception showError)
            {
                Log.Warning($"[窗口] 显示失败: {showError.Message}");
            }
        }
    }

    internal static Task WaitTicksAsync(int ticks)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            if (++count < ticks)
            {
                return;
            }
            timer.Stop();
            tcs.TrySetResult();
        };
        timer.Start();
        return tcs.Task;
    }
}
