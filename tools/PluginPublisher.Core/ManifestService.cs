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

// 发布内核
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Glimpseon.PluginPublisher;

public enum VersionBump
{
    Patch,
    Minor,
    Major,
}

public sealed record PluginVersion(int Major, int Minor, int Patch, int Build, string Suffix) : IComparable<PluginVersion>
{
    private static readonly Regex Pattern = new(@"^(?<nums>\d+(?:\.\d+){0,3})(?:-(?<pre>[0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$", RegexOptions.Compiled);

    public static bool TryParse(string? text, out PluginVersion version)
    {
        version = new PluginVersion(0, 0, 0, 0, "");
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var match = Pattern.Match(text.Trim());
        if (!match.Success)
        {
            return false;
        }
        var nums = match.Groups["nums"].Value.Split('.').Select(int.Parse).ToArray();
        if (nums.Length == 1)
        {
            nums = [nums[0], 0, 0, 0];
        }
        else if (nums.Length == 2)
        {
            nums = [nums[0], nums[1], 0, 0];
        }
        else if (nums.Length == 3)
        {
            nums = [nums[0], nums[1], nums[2], 0];
        }
        version = new PluginVersion(nums[0], nums[1], nums[2], nums[3], match.Groups["pre"].Value);
        return true;
    }

    public int CompareTo(PluginVersion? other)
    {
        if (other is null)
        {
            return 1;
        }
        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;
        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;
        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;
        cmp = Build.CompareTo(other.Build);
        if (cmp != 0) return cmp;
        var aPre = Suffix.Length > 0;
        var bPre = other.Suffix.Length > 0;
        if (aPre != bPre)
        {
            return aPre ? -1 : 1;
        }
        return string.Compare(Suffix, other.Suffix, StringComparison.OrdinalIgnoreCase);
    }

    public string Format(int parts = 3)
    {
        var core = parts switch
        {
            4 => $"{Major}.{Minor}.{Patch}.{Build}",
            2 => $"{Major}.{Minor}",
            1 => $"{Major}",
            _ => $"{Major}.{Minor}.{Patch}",
        };
        return Suffix.Length > 0 ? $"{core}-{Suffix}" : core;
    }

    public PluginVersion Bump(VersionBump bump) => bump switch
    {
        VersionBump.Major => new PluginVersion(Major + 1, 0, 0, 0, ""),
        VersionBump.Minor => new PluginVersion(Major, Minor + 1, 0, 0, ""),
        _ => new PluginVersion(Major, Minor, Patch + 1, Build, ""),
    };
}

public static class ManifestService
{
    private static readonly Regex IdPattern = new(@"^[a-z0-9]+(\.[a-z0-9_-]+)+$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string ManifestPath(string pluginDir) => Path.Combine(pluginDir, "manifest.json");

    public static (PluginManifestInfo? Info, List<string> Errors) Load(string pluginDir)
    {
        var errors = new List<string>();
        var path = ManifestPath(pluginDir);
        if (!File.Exists(path))
        {
            errors.Add($"缺少 manifest.json: {path}");
            return (null, errors);
        }
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject;
        }
        catch (Exception e)
        {
            errors.Add($"manifest.json 解析失败: {e.Message}");
            return (null, errors);
        }
        if (root is null)
        {
            errors.Add("manifest.json 必须是对象");
            return (null, errors);
        }

        string Str(string key)
        {
            try
            {
                return root[key] is JsonValue value && value.TryGetValue<string>(out var s) ? s.Trim() : "";
            }
            catch
            {
                return "";
            }
        }
        int Int(string key)
        {
            try
            {
                return root[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;
            }
            catch
            {
                return 0;
            }
        }

        var info = new PluginManifestInfo
        {
            Id = Str("id"),
            Name = Str("name"),
            Version = Str("version"),
            ApiVersion = Int("apiVersion"),
            Entrance = Str("entrance"),
            Readme = Str("readme"),
            Icon = Str("icon"),
            Description = Str("description"),
            Homepage = Str("homepage"),
            Author = Str("author"),
        };

        if (info.Id.Length == 0)
        {
            errors.Add("manifest.id 缺少");
        }
        else if (!IdPattern.IsMatch(info.Id))
        {
            errors.Add($"manifest.id 不合法: {info.Id}（需反向域名 全小写）");
        }
        if (info.Name.Length == 0)
        {
            errors.Add("manifest.name 缺少");
        }
        if (!PluginVersion.TryParse(info.Version, out _))
        {
            errors.Add($"manifest.version 不是有效版本号: {info.Version}");
        }
        if (info.ApiVersion != 2)
        {
            errors.Add($"manifest.apiVersion 须为 2 当前为 {info.ApiVersion}");
        }
        if (info.Entrance.Length == 0 || !info.Entrance.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("manifest.entrance 须为 .dll 文件");
        }
        else
        {
            ValidateRelative(pluginDir, info.Entrance, "manifest.entrance", errors);
        }
        foreach (var (value, key) in new[] { (info.Readme, "readme"), (info.Icon, "icon") })
        {
            if (value.Length == 0 || IsHttpUrl(value))
            {
                continue;
            }
            if (!ValidateRelative(pluginDir, value, $"manifest.{key}", errors))
            {
                errors.Add($"manifest.{key} 文件不存在: {value}");
            }
        }
        if (info.Homepage.Length > 0 && !IsHttpUrl(info.Homepage))
        {
            errors.Add("manifest.homepage 须为 https 地址");
        }
        return (info, errors);
    }

    public static string SerializeManifest(JsonObject root)
    {
        return root.ToJsonString(Indented);
    }

    public static JsonObject ReadRaw(string pluginDir)
    {
        return JsonNode.Parse(File.ReadAllText(ManifestPath(pluginDir), Encoding.UTF8)) as JsonObject
               ?? throw new InvalidDataException("manifest.json 必须是对象");
    }

    public static JsonObject WithVersion(JsonObject raw, string version)
    {
        var clone = (JsonObject)raw.DeepClone();
        clone["version"] = version;
        return clone;
    }

    public static void WriteVersion(string pluginDir, string version)
    {
        var raw = ReadRaw(pluginDir);
        raw["version"] = version;
        File.WriteAllText(ManifestPath(pluginDir), SerializeManifest(raw), new UTF8Encoding(false));
    }

    public static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private static bool ValidateRelative(string root, string relative, string field, List<string> errors)
    {
        if (Path.IsPathRooted(relative))
        {
            errors.Add($"{field} 不能是绝对路径: {relative}");
            return false;
        }
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{field} 越出仓库目录: {relative}");
            return false;
        }
        return true;
    }
}
