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

// 性能脚本
using System.Diagnostics;
using Avalonia.Controls;
using Glimpseon.Core;

namespace Glimpseon.UI;

internal static class PerfScript
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("GLIMPSEON_PERF_SCRIPT") == "1";

    private static int _steps;

    internal const long MaxRunMs = 600000;

    private static readonly string Only = (Environment.GetEnvironmentVariable("GLIMPSEON_PERF_ONLY") ?? "").Trim().ToLowerInvariant();

    private static readonly string[] OnlySections = Only.Split(',', ' ');

    private static bool On(string section) => Only.Length == 0 || OnlySections.Contains(section);

    public static async Task RunAsync(MainWindow window)
    {
        var total = Stopwatch.StartNew();
        try
        {
            await Task.Delay(4600);
            await WindowWarmShow.WaitTicksAsync(3);
            GlimpseonMain.JankLog($"[PERF] begin t={GlimpseonMain.JankNow}");
            await RunPagesAsync(window);
        }
        catch (Exception e)
        {
            GlimpseonMain.JankLog($"[PERF] fatal {e.GetType().Name}: {e.Message.Replace(' ', '_')}");
        }
        finally
        {
            GlimpseonMain.JankLog($"[PERF] done steps={_steps} total={total.ElapsedMilliseconds} t={GlimpseonMain.JankNow}");
            await Task.Delay(250);
            App.Lifetime?.Shutdown();
        }
    }

    private static async Task RunPagesAsync(MainWindow window)
    {
        var home = window.HomeView;
        var pageCount = home.PageCountForPerf;
        var debugSection = On("debug");
        if (On("home"))
        {
            // 首页切换
            for (var i = 1; i < pageCount; i++)
            {
                var target = i;
                await StepAsync($"home.page{target}.first", () => home.SwitchPageForPerf(target), () => home.CurrentPageForPerf == target, holdMs: 260);
                await StepAsync($"home.return.from{target}", () => home.SwitchPageForPerf(0), () => home.CurrentPageForPerf == 0, holdMs: 260);
            }
            for (var i = 1; i < pageCount; i++)
            {
                var target = i;
                await StepAsync($"home.page{target}.reload", () => home.SwitchPageForPerf(target), () => home.CurrentPageForPerf == target, holdMs: 260);
                await StepAsync($"home.return.from{target}2", () => home.SwitchPageForPerf(0), () => home.CurrentPageForPerf == 0, holdMs: 260);
            }
        }

        if (On("nav"))
        {
            // 导航页
            var navTags = new[] { "wallpaper", "automation", "download", "about", "debug" };
            foreach (var tag in navTags)
            {
                await StepAsync($"nav.{tag}.first", () => window.NavigateForPerf(tag), () => window.IsPageShownForPerf(tag), holdMs: 500);
                if (tag == "debug" && !debugSection)
                {
                    await RunDebugAsync(window);
                }
                await StepAsync($"nav.home.after-{tag}", () => window.NavigateForPerf("home"), () => window.IsPageShownForPerf("home"), holdMs: 260);
                await StepAsync($"nav.{tag}.reload", () => window.NavigateForPerf(tag), () => window.IsPageShownForPerf(tag), holdMs: 500);
                if (tag == "debug" && !debugSection)
                {
                    await RunDebugReloadAsync(window);
                }
                await StepAsync($"nav.home.after-{tag}2", () => window.NavigateForPerf("home"), () => window.IsPageShownForPerf("home"), holdMs: 260);
            }
        }
        if (debugSection)
        {
            await StepAsync("debug.open", () => window.NavigateForPerf("debug"), () => window.IsPageShownForPerf("debug"), holdMs: 500);
            await RunDebugAsync(window);
            await RunDebugReloadAsync(window);
            await StepAsync("debug.home", () => window.NavigateForPerf("home"), () => window.IsPageShownForPerf("home"), holdMs: 260);
        }
        if (On("settings"))
        {
            await RunSettingsAsync(window);
        }
        if (On("schedule"))
        {
            await RunScheduleAsync(window);
        }
        if (On("library"))
        {
            await RunLibraryAsync(window);
        }
        if (On("home") || On("nav") || On("settings") || On("schedule") || On("library"))
        {
            await StepAsync("final.home", () => window.NavigateForPerf("home"), () => window.IsPageShownForPerf("home"), holdMs: 260);
        }
    }

    private static async Task RunDebugAsync(MainWindow window)
    {
        var debug = window.DebugView;
        if (debug is null)
        {
            return;
        }
        foreach (var tab in new[] { "services", "logs", "network", "tools", "inspector" })
        {
            var target = tab;
            await StepAsync($"debug.tab.{target}.first", () => debug.SelectTabForPerf(target), () => debug.CurrentTabForPerf == target, holdMs: 420);
            await StepAsync($"debug.tab.{target}.away", () => debug.SelectTabForPerf("overview"), () => debug.CurrentTabForPerf == "overview", holdMs: 160);
            await StepAsync($"debug.tab.{target}.reload", () => debug.SelectTabForPerf(target), () => debug.CurrentTabForPerf == target, holdMs: 420);
        }
        await StepAsync("debug.tab.overview.reload", () => debug.SelectTabForPerf("inspector"), () => debug.CurrentTabForPerf == "inspector", holdMs: 160);
        await StepAsync("debug.tab.overview.back", () => debug.SelectTabForPerf("overview"), () => debug.CurrentTabForPerf == "overview", holdMs: 420);
        await StepAsync("debug.popout.open", () => debug.PopoutForPerf(), () => DebugWindow.IsOpenForPerf, holdMs: 900);
        await StepAsync("debug.popout.close", () => DebugWindow.CloseIfOpen(), () => !DebugWindow.IsOpenForPerf, holdMs: 320);
    }

    private static async Task RunDebugReloadAsync(MainWindow window)
    {
        var debug = window.DebugView;
        if (debug is null)
        {
            return;
        }
        await StepAsync("debug.reload.tab.logs", () => debug.SelectTabForPerf("logs"), () => debug.CurrentTabForPerf == "logs", holdMs: 420);
        await StepAsync("debug.reload.tab.overview", () => debug.SelectTabForPerf("overview"), () => debug.CurrentTabForPerf == "overview", holdMs: 420);
    }

    private static async Task RunSettingsAsync(MainWindow window)
    {
        SettingsWindow? settings = null;
        await StepAsync("settings.open", () => settings = window.OpenSettingsWindow(), () => settings is not null && WindowWarmShow.IsRevealed(settings), timeoutMs: 6000, holdMs: 550);
        if (settings is null)
        {
            return;
        }
        SettingsWindow? sameSettings = null;
        await StepAsync("settings.singleton", () => sameSettings = window.OpenSettingsWindow(), () => ReferenceEquals(settings, sameSettings), timeoutMs: 3000, holdMs: 260);
        var pages = new[] { "general", "notify", "time", "appearance", "weather", "ai", "maintenance", "plugins" };
        foreach (var tag in pages)
        {
            if (tag == "general")
            {
                continue;
            }
            var target = tag;
            await StepAsync($"settings.{target}.first", () => settings.ShowPage(target), () => settings.CurrentPageTag == target, timeoutMs: 5000, holdMs: 450);
        }
        foreach (var tag in pages)
        {
            var target = tag;
            var away = tag == "general" ? "notify" : "general";
            await StepAsync($"settings.{target}.away", () => settings.ShowPage(away), () => settings.CurrentPageTag == away, timeoutMs: 5000, holdMs: 160);
            await StepAsync($"settings.{target}.reload", () => settings.ShowPage(target), () => settings.CurrentPageTag == target, timeoutMs: 5000, holdMs: 450);
        }
        await StepAsync("settings.close", () => settings.Close(), () => !settings.IsVisible, timeoutMs: 3000, holdMs: 400);

        SettingsWindow? again = null;
        await StepAsync("settings.reopen", () => again = window.OpenSettingsWindow(), () => again is not null && WindowWarmShow.IsRevealed(again), timeoutMs: 6000, holdMs: 550);
        if (again is not null)
        {
            await StepAsync("settings.reopen.weather", () => again.ShowPage("weather"), () => again.CurrentPageTag == "weather", timeoutMs: 5000, holdMs: 450);
            await StepAsync("settings.reopen.plugins", () => again.ShowPage("plugins"), () => again.CurrentPageTag == "plugins", timeoutMs: 5000, holdMs: 450);
            await StepAsync("settings.reopen.general", () => again.ShowPage("general"), () => again.CurrentPageTag == "general", timeoutMs: 5000, holdMs: 450);
            await StepAsync("settings.close2", () => again.Close(), () => !again.IsVisible, timeoutMs: 3000, holdMs: 400);
        }
    }

    private static async Task RunScheduleAsync(MainWindow window)
    {
        ScheduleWindow? schedule = null;
        await StepAsync("schedule.open", () => schedule = window.OpenScheduleWindow(), () => schedule is not null && WindowWarmShow.IsRevealed(schedule), timeoutMs: 6000, holdMs: 550);
        if (schedule is null)
        {
            return;
        }
        ScheduleWindow? sameSchedule = null;
        await StepAsync("schedule.singleton", () => sameSchedule = window.OpenScheduleWindow(), () => ReferenceEquals(schedule, sameSchedule), timeoutMs: 3000, holdMs: 260);
        var tabs = new[] { "course", "time", "adjust", "duty", "roster", "subject" };
        foreach (var tag in tabs)
        {
            if (tag == "course")
            {
                continue;
            }
            var target = tag;
            await StepAsync($"schedule.{target}.first", () => schedule.SelectTabForPerf(target), () => schedule.IsTabShownForPerf(target), timeoutMs: 5000, holdMs: 450);
        }
        foreach (var tag in tabs)
        {
            var target = tag;
            var away = tag == "course" ? "time" : "course";
            await StepAsync($"schedule.{target}.away", () => schedule.SelectTabForPerf(away), () => schedule.IsTabShownForPerf(away), timeoutMs: 5000, holdMs: 160);
            await StepAsync($"schedule.{target}.reload", () => schedule.SelectTabForPerf(target), () => schedule.IsTabShownForPerf(target), timeoutMs: 5000, holdMs: 450);
        }
        await StepAsync("schedule.close", () => schedule.Close(), () => !schedule.IsVisible, timeoutMs: 3000, holdMs: 400);

        ScheduleWindow? again = null;
        await StepAsync("schedule.reopen", () => again = window.OpenScheduleWindow(), () => again is not null && WindowWarmShow.IsRevealed(again), timeoutMs: 6000, holdMs: 550);
        if (again is not null)
        {
            await StepAsync("schedule.reopen.time", () => again.SelectTabForPerf("time"), () => again.IsTabShownForPerf("time"), timeoutMs: 5000, holdMs: 450);
            await StepAsync("schedule.close2", () => again.Close(), () => !again.IsVisible, timeoutMs: 3000, holdMs: 400);
        }
    }

    private static async Task RunLibraryAsync(MainWindow window)
    {
        ComponentLibraryWindow? library = null;
        await StepAsync("library.open", () => library = window.HomeView.OpenComponentEditWindow(), () => library is not null && WindowWarmShow.IsRevealed(library), timeoutMs: 7000, holdMs: 1800);
        if (library is not null)
        {
            ComponentLibraryWindow? sameLibrary = null;
            await StepAsync("library.singleton", () => sameLibrary = window.HomeView.OpenComponentEditWindow(), () => ReferenceEquals(library, sameLibrary), timeoutMs: 3000, holdMs: 260);
            await StepAsync("library.close", () => library.Close(), () => !library.IsVisible, timeoutMs: 3000, holdMs: 400);
        }
        ComponentLibraryWindow? reopened = null;
        await StepAsync("library.reopen", () => reopened = window.HomeView.OpenComponentEditWindow(), () => reopened is not null && WindowWarmShow.IsRevealed(reopened), timeoutMs: 7000, holdMs: 1800);
        if (reopened is not null)
        {
            await StepAsync("library.reopen.close", () => reopened.Close(), () => !reopened.IsVisible, timeoutMs: 3000, holdMs: 400);
        }
    }

    private static async Task<bool> StepAsync(string name, Action action, Func<bool>? ready = null, int timeoutMs = 4000, int holdMs = 300)
    {
        await WindowWarmShow.WaitTicksAsync(2);
        var gapStart = GlimpseonMain.GapEvents.Count;
        var sw = Stopwatch.StartNew();
        var ok = true;
        var error = "";
        try
        {
            action();
        }
        catch (Exception e)
        {
            ok = false;
            error = $"{e.GetType().Name}:{e.Message.Replace(' ', '_')}";
        }
        if (ok && ready is not null)
        {
            ok = await WaitUntilAsync(ready, timeoutMs);
        }
        await WindowWarmShow.WaitTicksAsync(2);
        var ms = sw.ElapsedMilliseconds;
        if (holdMs > 0)
        {
            await Task.Delay(holdMs);
        }
        long maxGap = 0;
        var gapCount = 0;
        for (var i = gapStart; i < GlimpseonMain.GapEvents.Count; i++)
        {
            var gap = GlimpseonMain.GapEvents[i];
            if (gap.Ms > maxGap)
            {
                maxGap = gap.Ms;
            }
            gapCount++;
        }
        _steps++;
        GlimpseonMain.JankLog($"[PERF] step {name} ms={ms} maxgap={maxGap} gaps={gapCount} ok={ok} t={GlimpseonMain.JankNow}{(error.Length > 0 ? " error=" + error : "")}");
        return ok;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds >= timeoutMs)
            {
                return false;
            }
            await Task.Delay(10);
        }
        return true;
    }
}

// 课表钩子
public partial class ScheduleWindow
{
    internal void SelectTabForPerf(string tag)
    {
        FluentAvalonia.UI.Controls.FANavigationViewItem? item = tag switch
        {
            "course" => NavCourse,
            "time" => NavTime,
            "adjust" => NavAdjust,
            "duty" => NavDuty,
            "roster" => NavRoster,
            "subject" => NavSubject,
            _ => null,
        };
        if (item is not null)
        {
            Nav.SelectedItem = item;
        }
    }

    internal bool IsTabShownForPerf(string tag) =>
        _currentTag == tag && _navFrame?.Content is Control content && _pages.TryGetValue(tag, out var page) && ReferenceEquals(content, page);
}
