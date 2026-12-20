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

// 截图工具
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// 列出顶层可见窗口标题
if (args.Length > 0 && args[0] == "--list")
{
    EnumWindows((h, _) =>
    {
        if (!IsWindowVisible(h))
        {
            return true;
        }
        var sb = new System.Text.StringBuilder(512);
        GetWindowText(h, sb, sb.Capacity);
        var title = sb.ToString();
        if (title.Length > 0)
        {
            GetWindowThreadProcessId(h, out var pid);
            Console.WriteLine($"{h} {pid} {title}");
        }
        return true;
    }, IntPtr.Zero);
    return;
}

// 点击指定屏幕坐标
if (args.Length > 2 && args[0] == "--click")
{
    var cx = int.Parse(args[1]);
    var cy = int.Parse(args[2]);
    SetCursorPos(cx, cy);
    System.Threading.Thread.Sleep(120);
    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
    System.Threading.Thread.Sleep(60);
    mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
    Console.WriteLine($"clicked {cx},{cy}");
    return;
}

// 前置指定句柄的窗口
if (args.Length > 1 && args[0] == "--focusid")
{
    var hwnd = new IntPtr(long.Parse(args[1]));
    ShowWindow(hwnd, 9);
    SetForegroundWindow(hwnd);
    Console.WriteLine($"focused id {args[1]}");
    return;
}

// 前置指定标题的窗口
if (args.Length > 1 && args[0] == "--focus")
{
    var h = FindWindow(null, args[1]);
    if (h == IntPtr.Zero)
    {
        Console.WriteLine($"not found: {args[1]}");
        return;
    }
    ShowWindow(h, 9);
    SetForegroundWindow(h);
    Console.WriteLine($"focused: {args[1]}");
    return;
}

// 采样模式 probe.png 输出纵向像素 定位窗口边界
if (args.Length > 0 && args[0] == "--probe")
{
    using var img = new Bitmap(args[1]);
    var x = args.Length > 2 ? int.Parse(args[2]) : img.Width / 2;
    Console.WriteLine($"{args[1]} {img.Width}x{img.Height} col={x}");
    for (var y = 0; y < img.Height; y += 2)
    {
        var c = img.GetPixel(x, y);
        var hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        var prev = y >= 2 ? img.GetPixel(x, y - 2) : c;
        var changed = Math.Abs(c.R - prev.R) + Math.Abs(c.G - prev.G) + Math.Abs(c.B - prev.B) > 18;
        if (changed || y < 8)
        {
            Console.WriteLine($"y={y,4} {hex}");
        }
    }
    return;
}

var path = args.Length > 0 ? args[0] : "shot.png";
var width = GetSystemMetrics(0);
var height = GetSystemMetrics(1);
using var bitmap = new Bitmap(width, height);
using var graphics = Graphics.FromImage(bitmap);
graphics.CopyFromScreen(0, 0, 0, 0, new Size(width, height));
bitmap.Save(path, ImageFormat.Png);
Console.WriteLine($"{width}x{height} -> {path}");

[DllImport("user32.dll")]
static extern int GetSystemMetrics(int index);

[DllImport("user32.dll")]
static extern IntPtr FindWindow(string? cls, string title);

[DllImport("user32.dll")]
static extern bool SetForegroundWindow(IntPtr hwnd);

[DllImport("user32.dll")]
static extern bool ShowWindow(IntPtr hwnd, int cmd);

[DllImport("user32.dll")]
static extern bool IsWindowVisible(IntPtr hwnd);

[DllImport("user32.dll", CharSet = CharSet.Unicode)]
static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int max);

[DllImport("user32.dll")]
static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);

[DllImport("user32.dll")]
static extern bool SetCursorPos(int x, int y);

[DllImport("user32.dll")]
static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

[DllImport("user32.dll")]
static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);
