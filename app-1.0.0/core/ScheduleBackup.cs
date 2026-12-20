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

// 课表备份服务
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Glimpseon.Core;

public sealed record ScheduleBackupInfo(string Path, string Master, DateTime CreatedAt, string Reason, long SizeBytes);

public static class ScheduleBackupService
{
    public const string ReasonAuto = "auto";
    public const string ReasonManual = "manual";
    public const int MaxBackups = 30;

    // 自动备份间隔
    public static readonly TimeSpan AutoInterval = TimeSpan.FromMinutes(10);

    private static readonly Regex NamePattern = new(
        @"^(?<name>.*)_(?<ts>\d{8}-\d{6}-\d{3})_(?<reason>[a-z]+)\.json$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string BackupDir => Path.Combine(Paths.DataProfile, "backup", "schedule");

    public static string CreateBackup(ScheduleProfile master, string reason, DateTime? now = null)
    {
        Directory.CreateDirectory(BackupDir);
        var safeName = ScheduleStore.SanitizeName(master.Name);
        if (safeName.Length == 0)
        {
            safeName = "profile";
        }
        var stamp = (now ?? DateTime.Now).ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var reasonKey = NormalizeReason(reason);
        var path = Path.Combine(BackupDir, $"{safeName}_{stamp}_{reasonKey}.json");
        ScheduleStore.WriteJson(path, master.ExportBundle());
        Prune();
        return path;
    }

    public static string? AutoBackupIfDue(ScheduleProfile master, DateTime? now = null)
    {
        var current = now ?? DateTime.Now;
        var latest = ListBackups(master.Name).FirstOrDefault();
        if (latest is not null && current >= latest.CreatedAt && current - latest.CreatedAt < AutoInterval)
        {
            return null;
        }
        return CreateBackup(master, ReasonAuto, current);
    }

    public static ScheduleProfile RestoreBackup(string path)
    {
        var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                   ?? throw new InvalidDataException("备份文件为空");
        if (!IsBundle(node))
        {
            throw new InvalidDataException("备份格式不正确");
        }
        return ScheduleProfile.ImportBundle(node, ScheduleStore.NextMasterName());
    }

    public static bool IsBundle(JsonObject node) =>
        node["kind"]?.GetValue<string>() == "glimpseon-schedule-bundle" && node["master"] is JsonObject;

    // 按时间倒序
    public static List<ScheduleBackupInfo> ListBackups(string? masterName = null)
    {
        var list = new List<ScheduleBackupInfo>();
        if (!Directory.Exists(BackupDir))
        {
            return list;
        }
        foreach (var path in Directory.EnumerateFiles(BackupDir, "*.json"))
        {
            try
            {
                var fileName = Path.GetFileName(path);
                var match = NamePattern.Match(fileName);
                if (!match.Success)
                {
                    continue;
                }
                var master = ReadMasterName(path);
                if (master.Length == 0)
                {
                    master = match.Groups["name"].Value;
                }
                if (masterName is not null && master != masterName)
                {
                    continue;
                }
                if (!DateTime.TryParseExact(match.Groups["ts"].Value, "yyyyMMdd-HHmmss-fff",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var createdAt))
                {
                    createdAt = File.GetLastWriteTime(path);
                }
                var size = new FileInfo(path).Length;
                list.Add(new ScheduleBackupInfo(path, master, createdAt, match.Groups["reason"].Value, size));
            }
            catch (Exception e)
            {
                Log.Warning($"[备份] 读取备份信息失败 {path}: {e.Message}");
            }
        }
        return list
            .OrderByDescending(b => b.CreatedAt)
            .ThenByDescending(b => b.Path, StringComparer.Ordinal)
            .ToList();
    }

    public static int Prune(int keep = MaxBackups)
    {
        var all = ListBackups();
        var removed = 0;
        foreach (var item in all.Skip(Math.Max(1, keep)))
        {
            try
            {
                File.Delete(item.Path);
                removed++;
            }
            catch (Exception e)
            {
                Log.Warning($"[备份] 清理旧备份失败 {item.Path}: {e.Message}");
            }
        }
        return removed;
    }

    private static string ReadMasterName(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path))?["master"]?["name"]?.GetValue<string>() ?? "";
        }
        catch (Exception e)
        {
            Log.Debug($"[备份] 解析备份主档名失败 {path}: {e.Message}");
            return "";
        }
    }

    private static string NormalizeReason(string reason)
    {
        var lower = (reason ?? "").Trim().ToLowerInvariant();
        return lower is ReasonAuto or ReasonManual ? lower : ReasonManual;
    }
}
