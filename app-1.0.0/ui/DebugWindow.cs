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

// 调试窗口
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Glimpseon.Core;

namespace Glimpseon.UI;

public sealed class DebugWindow : GlimpseonWindow
{
    private static DebugWindow? _current;

    public static bool PreferredTopmost { get; set; }

    internal static bool IsOpenForPerf => _current is not null;

    private Window? _owner;

    private DebugWindow(bool topmost)
    {
        Title = $"{Constants.AppName} {AppUtils.Tr("navigation.debug")}";
        Width = 1280;
        Height = 880;
        MinWidth = 900;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = true;
        Topmost = topmost || PreferredTopmost;

        try
        {
            var iconBitmap = AppIconCache.GetBitmap();
            if (iconBitmap is not null)
            {
                Icon = iconBitmap;
            }
        }
        catch (Exception e)
        {
            Log.Debug($"[调试窗] 图标加载失败: {e.Message}");
        }

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(BuildTitleRow());
        var view = new DebugView(detached: true);
        Grid.SetRow(view, 1);
        root.Children.Add(view);
        Content = root;

        Closed += (_, _) =>
        {
            if (_owner is not null)
            {
                _owner.Closed -= OnOwnerClosed;
                _owner = null;
            }
            if (ReferenceEquals(_current, this))
            {
                _current = null;
            }
        };
    }

    public static void ShowFor(Window? owner, bool inheritTopmost)
    {
        if (_current is { } current)
        {
            if (current.WindowState == WindowState.Minimized)
            {
                current.WindowState = WindowState.Normal;
            }
            if (!current.IsVisible)
            {
                ShowWindow(current, owner);
            }
            current.Activate();
            return;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var window = new DebugWindow(inheritTopmost);
        var buildMs = sw.ElapsedMilliseconds;
        try
        {
            ShowWindow(window, owner);
        }
        catch
        {
            if (window._owner is not null)
            {
                window._owner.Closed -= window.OnOwnerClosed;
                window._owner = null;
            }
            throw;
        }
        _current = window;
        window.Activate();
        var showMs = sw.ElapsedMilliseconds - buildMs;
        if (GlimpseonMain.JankTraceEnabled)
        {
            GlimpseonMain.JankLog($"[JANK] DebugWindow open build={buildMs}ms show={showMs}ms");
        }
        Log.Info($"[调试] 弹出调试窗口 置顶={window.Topmost}");
    }

    private static void ShowWindow(DebugWindow window, Window? owner)
    {
        if (owner is not null && window.Owner is null)
        {
            if (!ReferenceEquals(window._owner, owner))
            {
                if (window._owner is not null)
                {
                    window._owner.Closed -= window.OnOwnerClosed;
                }
                window._owner = owner;
                owner.Closed += window.OnOwnerClosed;
            }
            window.Show(owner);
        }
        else
        {
            window.Show();
        }
    }

    public static void CloseIfOpen()
    {
        var window = _current;
        if (window is null)
        {
            return;
        }
        try
        {
            window.Close();
        }
        catch (Exception e)
        {
            Log.Debug($"[调试窗] 关闭失败: {e.Message}");
        }
    }

    private void OnOwnerClosed(object? sender, EventArgs e)
    {
        CloseIfOpen();
    }

    private Control BuildTitleRow()
    {
        var icon = new Image
        {
            Width = 18,
            Height = 18,
            Margin = new Thickness(0, 2, 0, 0),
        };
        try
        {
            icon.Source = AppIconCache.GetBitmap();
        }
        catch (Exception e)
        {
            Log.Debug($"[调试窗] 标题图标加载失败: {e.Message}");
        }
        var row = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"),
            Margin = new Thickness(12, 0, 0, 0),
        };
        row.Children.Add(icon);
        var title = new TextBlock
        {
            Text = $"{Constants.AppName} {AppUtils.Tr("navigation.debug")}",
            FontSize = 12,
            Margin = new Thickness(10, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.85,
        };
        Grid.SetColumn(title, 1);
        row.Children.Add(title);
        var version = new TextBlock
        {
            Text = Paths.Version,
            FontSize = 12,
            Margin = new Thickness(0, 2, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Opacity = 0.55,
        };
        Grid.SetColumn(version, 2);
        row.Children.Add(version);
        var captionSpace = new Border { Width = 140 };
        Grid.SetColumn(captionSpace, 3);
        row.Children.Add(captionSpace);
        return new Border
        {
            Height = 48,
            Margin = new Thickness(0, 0, 8, 0),
            Child = row,
        };
    }
}
