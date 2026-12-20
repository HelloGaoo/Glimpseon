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

// 局域网剪贴板
using System.Runtime.InteropServices;
using System.Text;

namespace Glimpseon.Core;

public sealed record LanClipboardEntry(string Id, string Text, string From, DateTimeOffset At);

internal static class LanClipboardService
{
    private const int HistoryLimit = 30;
    private const int MaxTextLength = 20000;
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;

    private static readonly object Gate = new();
    private static readonly List<LanClipboardEntry> History = [];

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    public static bool TrySetClipboardText(string text)
    {
        if (text.Length > MaxTextLength)
        {
            text = text[..MaxTextLength];
        }
        var bytes = Encoding.Unicode.GetBytes(text + "\0");
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(25);
                continue;
            }
            try
            {
                EmptyClipboard();
                var handle = GlobalAlloc(GmemMoveable, (UIntPtr)(uint)bytes.Length);
                if (handle == IntPtr.Zero)
                {
                    return false;
                }
                var pointer = GlobalLock(handle);
                if (pointer == IntPtr.Zero)
                {
                    GlobalFree(handle);
                    return false;
                }
                try
                {
                    Marshal.Copy(bytes, 0, pointer, bytes.Length);
                }
                finally
                {
                    GlobalUnlock(handle);
                }
                if (SetClipboardData(CfUnicodeText, handle) == IntPtr.Zero)
                {
                    GlobalFree(handle);
                    return false;
                }
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }
        return false;
    }

    public static bool SetFromPhone(string text)
    {
        var value = Normalize(text);
        if (value.Length == 0 || !TrySetClipboardText(value))
        {
            return false;
        }
        Push(value, "手机");
        return true;
    }

    public static bool PushFromPc(string? text)
    {
        var value = Normalize(text);
        if (value.Length == 0)
        {
            return false;
        }
        Push(value, "电脑");
        return true;
    }

    public static IReadOnlyList<LanClipboardEntry> Snapshot()
    {
        lock (Gate)
        {
            return History.ToList();
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            History.Clear();
        }
    }

    private static void Push(string text, string from)
    {
        lock (Gate)
        {
            History.Insert(0, new LanClipboardEntry(Guid.NewGuid().ToString("N")[..8], text, from, DateTimeOffset.Now));
            if (History.Count > HistoryLimit)
            {
                History.RemoveRange(HistoryLimit, History.Count - HistoryLimit);
            }
        }
    }

    private static string Normalize(string? text)
    {
        var value = (text ?? "").Replace("\r\n", "\n").Trim('\n');
        return value.Length > MaxTextLength ? value[..MaxTextLength] : value;
    }
}
