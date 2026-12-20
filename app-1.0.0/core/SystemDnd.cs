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

// 系统勿扰
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Glimpseon.Core;

public sealed record DndChangeResult(bool WasActive, bool StillActive, string Error)
{
    public bool Ok => Error.Length == 0;
}

public static class SystemDnd
{
    public const string OffProfile = "Microsoft.QuietHoursProfile.Unrestricted";
    public const string PriorityProfile = "Microsoft.QuietHoursProfile.PriorityOnly";

    private const string NotifySettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private const string FocusAssistKey = @"Software\Microsoft\Windows\CurrentVersion\FocusAssist";
    private const string QuietHoursKey = @"Software\Microsoft\Windows\CurrentVersion\QuietHours";

    public static bool IsActive() => IsRestricted(ReadActiveProfile());

    public static bool IsRestricted(string? profile) =>
        !string.IsNullOrWhiteSpace(profile)
        && !string.Equals(profile.Trim(), OffProfile, StringComparison.OrdinalIgnoreCase);

    // 生效配置
    public static string ReadActiveProfile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return OffProfile;
        }
        try
        {
            using var client = QuietHoursClient.Open();
            if (client is not null)
            {
                var profile = client.GetActiveProfile();
                if (profile.Length > 0)
                {
                    return profile;
                }
            }
        }
        catch (Exception e)
        {
            Log.Debug($"[系统通知] 勿扰状态读取失败 回退注册表: {e.Message}");
        }
        return ReadRegistryProfile();
    }

    // 关闭勿扰
    public static DndChangeResult TurnOff()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new(false, false, "");
        }
        if (!IsRestricted(ReadActiveProfile()))
        {
            return new(false, false, "");
        }
        try
        {
            using var client = QuietHoursClient.Open();
            if (client is not null)
            {
                client.SetUserProfile(OffProfile);
                var after = client.GetActiveProfile();
                if (IsRestricted(after) && client.TurnOffQuietMoment())
                {
                    after = client.GetActiveProfile();
                }
                return new(true, IsRestricted(after), "");
            }
        }
        catch (Exception e)
        {
            Log.Warning($"[系统通知] 勿扰关闭失败: {e.Message}");
            return new(true, true, e.Message);
        }
        try
        {
            WriteRegistryOff();
            return new(true, IsRestricted(ReadRegistryProfile()), "");
        }
        catch (Exception e)
        {
            Log.Warning($"[系统通知] 勿扰注册表关闭失败: {e.Message}");
            return new(true, true, e.Message);
        }
    }

    private static string ReadRegistryProfile()
    {
        try
        {
            if (ReadDword(NotifySettingsKey, "NOC_GLOBAL_SETTING_DND") == 1)
            {
                return PriorityProfile;
            }
            if (ReadDword(FocusAssistKey, "QuietHoursActive") == 1)
            {
                return PriorityProfile;
            }
            if (ReadDword(QuietHoursKey, "Enabled") == 1)
            {
                return PriorityProfile;
            }
        }
        catch (Exception e)
        {
            Log.Debug($"[系统通知] 勿扰注册表读取失败: {e.Message}");
        }
        return OffProfile;
    }

    private static int? ReadDword(string subKey, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(subKey);
        return key?.GetValue(name) is int value ? value : null;
    }

    private static void WriteRegistryOff()
    {
        WriteDword(NotifySettingsKey, "NOC_GLOBAL_SETTING_DND", 0);
        WriteDword(FocusAssistKey, "QuietHoursActive", 0);
        WriteDword(QuietHoursKey, "Enabled", 0);
    }

    private static void WriteDword(string subKey, string name, int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKey);
        key?.SetValue(name, value, RegistryValueKind.DWord);
    }

    private sealed class QuietHoursClient : IDisposable
    {
        private static readonly Guid Clsid = new("f53321fa-34f8-4b7f-b9a3-361877cb94cf");
        private readonly IQuietHoursSettings _settings;

        private QuietHoursClient(IQuietHoursSettings settings) => _settings = settings;

        public static QuietHoursClient? Open()
        {
            var type = Type.GetTypeFromCLSID(Clsid);
            if (type is null)
            {
                return null;
            }
            try
            {
                return Activator.CreateInstance(type) is IQuietHoursSettings settings
                    ? new QuietHoursClient(settings)
                    : null;
            }
            catch (COMException)
            {
                return null;
            }
        }

        public string GetActiveProfile()
        {
            Marshal.ThrowExceptionForHR(_settings.get_ActiveProfile(out var id));
            return id ?? "";
        }

        public void SetUserProfile(string id)
        {
            Marshal.ThrowExceptionForHR(_settings.put_UserSelectedProfile(id));
        }

        public bool TurnOffQuietMoment()
        {
            if (_settings.get_QuietMomentsManager(out var manager) != 0 || manager == IntPtr.Zero)
            {
                return false;
            }
            try
            {
                var moment = Marshal.GetObjectForIUnknown(manager) as IQuietMomentsManager;
                return moment?.TurnOffCurrentlyActiveQuietMoment() == 0;
            }
            catch (Exception e)
            {
                Log.Debug($"[系统通知] 专注会话关闭失败: {e.Message}");
                return false;
            }
            finally
            {
                Marshal.Release(manager);
            }
        }

        public void Dispose()
        {
            if (Marshal.IsComObject(_settings))
            {
                Marshal.FinalReleaseComObject(_settings);
            }
        }
    }

    [ComImport]
    [Guid("6bff4732-81ec-4ffb-ae67-b6c1bc29631f")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IQuietHoursSettings
    {
        [PreserveSig] int get_UserSelectedProfile([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int put_UserSelectedProfile([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int GetProfile([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr profile);
        [PreserveSig] int GetAllProfileData();
        [PreserveSig] int GetDisplayNameForProfile([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr name);
        [PreserveSig] int get_QuietMomentsManager(out IntPtr manager);
        [PreserveSig] int get_OffProfileId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int get_ActiveQuietMomentProfile([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int put_ActiveQuietMomentProfile([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int get_ActiveProfile([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int get_QuietHoursPinnedContactManager(out IntPtr manager);
        [PreserveSig] int put_QuietMomentsShowSummaryEnabled([MarshalAs(UnmanagedType.Bool)] bool enabled);
        [PreserveSig] int get_QuietMomentsShowSummaryEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
        [PreserveSig] int GetAlwaysAllowedApps(out int count, out IntPtr apps);
        [PreserveSig] int StartProcessing();
        [PreserveSig] int StopProcessing();
    }

    [ComImport]
    [Guid("b0217783-87b7-422c-b902-5c148c14f150")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IQuietMomentsManager
    {
        [PreserveSig] int GetAllQuietMomentModes();
        [PreserveSig] int GetQuietMoment();
        [PreserveSig] int TurnOffCurrentlyActiveQuietMoment();
    }
}
