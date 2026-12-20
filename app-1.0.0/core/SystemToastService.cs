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

// 系统通知
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Avalonia.Threading;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Glimpseon.Core;

internal sealed class SystemToastHandle
{
    private const string GroupName = "Glimpseon";

    private readonly ToastNotifier _notifier;
    private readonly string _tag;
    private NotificationRequest _request;
    private ToastNotification? _toast;
    private DispatcherTimer? _timer;
    private bool _closed;
    private bool _shown;
    private bool _acknowledged;

    public Action? Closed { get; set; }
    public bool Acknowledged => _acknowledged;

    internal SystemToastHandle(NotificationRequest request, ToastNotifier notifier)
    {
        _request = request;
        _notifier = notifier;
        _tag = SystemToastService.MakeTag(request.Id);
    }

    public bool Show()
    {
        var image = (_request.Image ?? "").Trim();
        if (SystemToastService.IsRemoteImage(image))
        {
            _ = ShowRemoteAsync(image);
            return true;
        }
        return ShowCore(SystemToastService.LocalImageUri(image));
    }

    public void Update(NotificationRequest request)
    {
        if (_closed)
        {
            return;
        }
        _request = request;
        if (!_shown)
        {
            return;
        }
        var image = (_request.Image ?? "").Trim();
        var uri = SystemToastService.IsRemoteImage(image) ? null : SystemToastService.LocalImageUri(image);
        ShowCore(uri);
    }

    public void Dismiss()
    {
        if (_closed)
        {
            return;
        }
        try
        {
            if (_toast is not null)
            {
                _notifier.Hide(_toast);
            }
        }
        catch
        {
            // 忽略
        }
        try
        {
            ToastNotificationManager.History.Remove(_tag, GroupName, SystemToastService.Aumid);
        }
        catch
        {
            // 忽略
        }
        Close();
    }

    private async Task ShowRemoteAsync(string url)
    {
        var uri = await SystemToastService.DownloadImageAsync(url).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_closed)
            {
                return;
            }
            if (!ShowCore(uri))
            {
                Close();
            }
        });
    }

    private bool ShowCore(string? imageUri)
    {
        if (_closed)
        {
            return false;
        }
        try
        {
            var xml = new XmlDocument();
            xml.LoadXml(SystemToastService.BuildToastXml(_request, imageUri));
            var seconds = Math.Clamp(_request.Duration, 3, 60);
            var toast = new ToastNotification(xml)
            {
                Tag = _tag,
                Group = GroupName,
            };
            try
            {
                toast.ExpirationTime = DateTimeOffset.Now.AddSeconds(seconds);
            }
            catch
            {
                // 忽略
            }
            toast.Activated += (_, _) => OnActivated();
            toast.Dismissed += (_, _) => Dispatcher.UIThread.Post(Close);
            toast.Failed += (_, e) =>
            {
                Log.Warning($"[系统通知] 显示失败: {e.ErrorCode}");
                Dispatcher.UIThread.Post(Close);
            };
            _toast = toast;
            _notifier.Show(toast);
            _shown = true;
            ResetTimer(seconds);
            Log.Info($"[系统通知] 已显示 {_request.Title} ({_request.Type})");
            return true;
        }
        catch (Exception e)
        {
            Log.Warning($"[系统通知] 显示异常: {e.Message}");
            return false;
        }
    }

    private void OnActivated()
    {
        if (_closed)
        {
            return;
        }
        _acknowledged = true;
        Dispatcher.UIThread.Post(Close);
    }

    private void ResetTimer(int seconds)
    {
        _timer?.Stop();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        _timer.Tick += (_, _) => Close();
        _timer.Start();
    }

    private void Close()
    {
        if (_closed)
        {
            return;
        }
        _closed = true;
        _timer?.Stop();
        _timer = null;
        _toast = null;
        try
        {
            ToastNotificationManager.History.Remove(_tag, GroupName, SystemToastService.Aumid);
        }
        catch
        {
            // 忽略
        }
        var callback = Closed;
        Closed = null;
        callback?.Invoke();
    }
}

internal static class SystemToastService
{
    public const string Aumid = "Glimpseon";
    private const string ShortcutName = "Glimpseon.lnk";
    private static readonly object Gate = new();
    private static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid AppUserModelIdFormatId = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private static bool _initialized;
    private static bool _ready;
    private static HttpClient? _http;

    public static bool IsReady
    {
        get
        {
            lock (Gate)
            {
                return _ready;
            }
        }
    }

    public static void Initialize()
    {
        lock (Gate)
        {
            if (_initialized)
            {
                return;
            }
            _initialized = true;
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            {
                return;
            }
            try
            {
                var hr = SetCurrentProcessExplicitAppUserModelID(Aumid);
                if (hr != 0)
                {
                    Log.Warning($"[系统通知] AUMID 设置失败: 0x{hr:X8}");
                }
                var processPath = Environment.ProcessPath ?? "";
                var exePath = Path.GetFileName(processPath).Equals("GlimpseonMain.exe", StringComparison.OrdinalIgnoreCase)
                    ? processPath
                    : Path.Combine(Paths.AppDir, "GlimpseonMain.exe");
                if (!File.Exists(exePath))
                {
                    return;
                }
                var shortcut = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Microsoft", "Windows", "Start Menu", "Programs", ShortcutName);
                EnsureShortcut(shortcut, exePath);
                _ready = true;
            }
            catch (Exception e)
            {
                Log.Warning($"[系统通知] 初始化失败: {e.Message}");
            }
        }
    }

    public static SystemToastHandle? Create(NotificationRequest request)
    {
        if (!IsReady)
        {
            return null;
        }
        if (!string.Equals(Config.NotificationCornerMode.Value, "system", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        if (SystemDnd.IsActive())
        {
            Log.Info("[系统通知] 系统勿扰已开启 回退应用内弹窗");
            return null;
        }
        try
        {
            var notifier = ToastNotificationManager.CreateToastNotifier(Aumid);
            if (notifier.Setting != NotificationSetting.Enabled)
            {
                Log.Debug($"[系统通知] 系统关闭通知: {notifier.Setting}");
                return null;
            }
            return new SystemToastHandle(request, notifier);
        }
        catch (Exception e)
        {
            Log.Warning($"[系统通知] 创建失败: {e.Message}");
            return null;
        }
    }

    internal static string BuildToastXml(NotificationRequest request, string? imageUri)
    {
        var title = string.IsNullOrWhiteSpace(request.Title) ? "Glimpseon" : request.Title.Trim();
        var body = string.IsNullOrWhiteSpace(request.Content) ? request.Slots?.Headline ?? "" : request.Content.Trim();
        var binding = new XElement("binding", new XAttribute("template", "ToastGeneric"), new XElement("text", title));
        if (body.Length > 0 && !string.Equals(body, title, StringComparison.Ordinal))
        {
            binding.Add(new XElement("text", body));
        }
        else if (string.IsNullOrWhiteSpace(body) && !string.IsNullOrWhiteSpace(request.Slots?.Subline))
        {
            binding.Add(new XElement("text", request.Slots.Subline));
        }
        var attribution = (request.SourceName ?? "").Trim();
        if (attribution.Length > 0)
        {
            binding.Add(new XElement("text", new XAttribute("placement", "attribution"), attribution));
        }
        if (!string.IsNullOrWhiteSpace(imageUri))
        {
            binding.Add(new XElement("image", new XAttribute("placement", "hero"), new XAttribute("src", imageUri)));
        }
        var toast = new XElement("toast", new XElement("visual", binding));
        var actions = BuildActions(request.Buttons);
        if (actions.Count > 0)
        {
            toast.Add(new XElement("actions", actions));
        }
        return toast.ToString(SaveOptions.DisableFormatting);
    }

    private static List<XElement> BuildActions(IReadOnlyList<NotificationButton>? buttons)
    {
        var list = new List<XElement>();
        if (buttons is null)
        {
            return list;
        }
        foreach (var button in buttons)
        {
            if (list.Count >= 5)
            {
                break;
            }
            var text = (button?.Text ?? "").Trim();
            if (text.Length == 0)
            {
                continue;
            }
            if (text.Length > 40)
            {
                text = text[..40];
            }
            var action = (button?.Action ?? "").Trim();
            if (action.Length == 0 || action.Equals("dismiss", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(ActionElement(text, "dismiss", "system"));
            }
            else if (Uri.TryCreate(action, UriKind.Absolute, out var uri)
                     && uri.Scheme is "http" or "https" or "mailto" or "tel")
            {
                list.Add(ActionElement(text, uri.AbsoluteUri, "protocol"));
            }
        }
        return list;
    }

    private static XElement ActionElement(string text, string arguments, string activationType) =>
        new("action",
            new XAttribute("content", text),
            new XAttribute("arguments", arguments),
            new XAttribute("activationType", activationType));

    internal static bool IsRemoteImage(string? image)
    {
        var text = (image ?? "").Trim();
        return text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
               || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    internal static string? LocalImageUri(string? image)
    {
        var text = (image ?? "").Trim();
        if (text.Length == 0 || IsRemoteImage(text))
        {
            return null;
        }
        try
        {
            if (!Path.IsPathRooted(text))
            {
                text = Path.Combine(Paths.AppDir, text);
            }
            var full = Path.GetFullPath(text);
            return File.Exists(full) ? new Uri(full).AbsoluteUri : null;
        }
        catch
        {
            return null;
        }
    }

    internal static async Task<string?> DownloadImageAsync(string url)
    {
        try
        {
            _http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            var media = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!media.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length == 0 || bytes.Length > 5 * 1024 * 1024)
            {
                return null;
            }
            var ext = Path.GetExtension(new Uri(url).AbsolutePath);
            if (ext.Length is < 2 or > 6)
            {
                ext = ".png";
            }
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16].ToLowerInvariant();
            var dir = Path.Combine(Paths.DataCache, "toast");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, hash + ext);
            await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
            return new Uri(path).AbsoluteUri;
        }
        catch (Exception e)
        {
            Log.Debug($"[系统通知] 图片下载失败: {e.Message}");
            return null;
        }
    }

    internal static string MakeTag(string id)
    {
        var source = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id.Trim();
        var sb = new StringBuilder(16);
        foreach (var c in source)
        {
            if (sb.Length >= 16)
            {
                break;
            }
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }
        return sb.Length == 0 ? "Glimpseon" : sb.ToString();
    }

    private static void EnsureShortcut(string shortcutPath, string exePath)
    {
        var dir = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        if (File.Exists(shortcutPath) && string.Equals(ReadShortcutTarget(shortcutPath), exePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        var clsid = Type.GetTypeFromCLSID(ShellLinkClsid);
        var instance = clsid is null ? null : Activator.CreateInstance(clsid);
        if (instance is not IShellLinkW link)
        {
            throw new InvalidOperationException("ShellLink 不可用");
        }
        link.SetPath(exePath);
        link.SetArguments("");
        link.SetWorkingDirectory(Path.GetDirectoryName(exePath) ?? "");
        link.SetDescription("Glimpseon");
        link.SetIconLocation(exePath, 0);
        var key = new PropertyKey { FormatId = AppUserModelIdFormatId, PropertyId = 5 };
        var value = new PropVariant { vt = 31, p = Marshal.StringToCoTaskMemUni(Aumid) };
        try
        {
            var store = (IPropertyStore)link;
            store.SetValue(ref key, ref value);
            store.Commit();
        }
        finally
        {
            Marshal.FreeCoTaskMem(value.p);
        }
        ((IPersistFile)link).Save(shortcutPath, true);
        Log.Info($"[系统通知] 已注册快捷方式 {shortcutPath}");
    }

    private static string? ReadShortcutTarget(string shortcutPath)
    {
        try
        {
            var clsid = Type.GetTypeFromCLSID(ShellLinkClsid);
            var instance = clsid is null ? null : Activator.CreateInstance(clsid);
            if (instance is not IShellLinkW link)
            {
                return null;
            }
            ((IPersistFile)link).Load(shortcutPath, 0);
            var sb = new StringBuilder(260);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            return sb.ToString();
        }
        catch
        {
            return null;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt;
        public ushort r1;
        public ushort r2;
        public ushort r3;
        public IntPtr p;
        public IntPtr p2;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig]
        int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        void GetCount(out uint cProps);
        void GetAt(uint iProp, out PropertyKey pkey);
        void GetValue(ref PropertyKey key, out PropVariant pv);
        void SetValue(ref PropertyKey key, ref PropVariant pv);
        void Commit();
    }
}
