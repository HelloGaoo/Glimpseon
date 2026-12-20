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
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Glimpseon.PluginPublisher;

public sealed record IndexEntryInfo(string Repo, string Version, string ApiVersion, string DownloadUrl, string Sha256);

public sealed record IndexUpdateOutcome(bool Changed, string CommitSha);

public static class IndexService
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static IndexEntryInfo? FindEntry(JsonObject root, string pluginId)
    {
        if (root["plugins"] is not JsonArray plugins)
        {
            return null;
        }
        foreach (var item in plugins.OfType<JsonObject>())
        {
            if ((item["id"]?.GetValue<string>() ?? "") != pluginId)
            {
                continue;
            }
            var latest = item["latest"] as JsonObject;
            return new IndexEntryInfo(
                item["repo"]?.GetValue<string>() ?? "",
                latest?["version"]?.GetValue<string>() ?? "",
                latest?["apiVersion"]?.ToString() ?? "",
                latest?["downloadUrl"]?.GetValue<string>() ?? "",
                latest?["sha256"]?.GetValue<string>() ?? "");
        }
        return null;
    }

    // 增量合并
    public static JsonObject BuildUpdatedIndex(
        JsonObject root,
        PluginManifestInfo manifest,
        string repoSlug,
        string branch,
        string version,
        string assetName,
        string sha256,
        string downloadUrl,
        DateTime publishedAtUtc,
        string manifestPath = "manifest.json")
    {
        var updated = (JsonObject)root.DeepClone();
        updated["name"] ??= "Glimpseon 插件索引";
        updated["apiVersion"] ??= 1;
        updated["updatedAt"] = publishedAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        if (updated["plugins"] is not JsonArray plugins)
        {
            plugins = new JsonArray();
            updated["plugins"] = plugins;
        }

        JsonObject? entry = null;
        foreach (var item in plugins.OfType<JsonObject>())
        {
            if ((item["id"]?.GetValue<string>() ?? "") == manifest.Id)
            {
                entry = item;
                break;
            }
        }
        var isNew = entry is null;
        if (entry is null)
        {
            entry = new JsonObject();
            plugins.Add(entry);
        }
        var oldRepo = entry["repo"]?.GetValue<string>() ?? "";
        var repoChanged = !string.Equals(oldRepo, repoSlug, StringComparison.OrdinalIgnoreCase);

        var branchName = string.IsNullOrWhiteSpace(branch) ? "main" : branch;
        entry["id"] = manifest.Id;
        entry["repo"] = repoSlug;
        entry["branch"] = branchName;
        entry["manifestPath"] = manifestPath;
        if (isNew || repoChanged || string.IsNullOrWhiteSpace(entry["homepage"]?.GetValue<string>()))
        {
            entry["homepage"] = $"https://github.com/{repoSlug}";
        }
        if (repoChanged && (entry["readmeUrl"] is JsonValue || manifest.Readme.Length > 0))
        {
            entry["readmeUrl"] = ManifestService.IsHttpUrl(manifest.Readme)
                ? manifest.Readme
                : $"https://raw.githubusercontent.com/{repoSlug}/{branchName}/{(manifest.Readme.Length > 0 ? manifest.Readme : "README.md")}";
        }

        if (entry["latest"] is not JsonObject latest)
        {
            latest = new JsonObject();
            entry["latest"] = latest;
        }
        latest["version"] = version;
        latest["apiVersion"] = manifest.ApiVersion;
        latest["asset"] = assetName;
        latest["downloadUrl"] = downloadUrl;
        latest["sha256"] = sha256;
        latest["publishedAt"] = publishedAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        return updated;
    }

    public static string SerializeIndex(JsonObject root) => root.ToJsonString(Indented) + "\n";

    public static async Task<IndexUpdateOutcome> UpdateEntryAsync(
        GitHubClient github,
        string indexRepo,
        string indexBranch,
        string commitMessage,
        PluginManifestInfo manifest,
        string pluginRepo,
        string pluginBranch,
        string version,
        string assetName,
        string sha256,
        string downloadUrl,
        Action<PublishLogLevel, string>? log,
        CancellationToken ct = default)
    {
        const int maxRetries = 3;
        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            var file = await github.GetFileAsync(indexRepo, "plugins.json", indexBranch, ct).ConfigureAwait(false)
                       ?? throw new PublishException("更新索引", $"索引仓库 {indexRepo}@{indexBranch} 缺少 plugins.json");
            JsonObject root;
            try
            {
                root = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(file.ContentBase64))) as JsonObject
                       ?? throw new PublishException("更新索引", "plugins.json 不是对象");
            }
            catch (PublishException)
            {
                throw;
            }
            catch (Exception e)
            {
                throw new PublishException("更新索引", $"plugins.json 解析失败: {e.Message}");
            }

            var before = FindEntry(root, manifest.Id);
            var now = DateTime.UtcNow;
            var updated = BuildUpdatedIndex(root, manifest, pluginRepo, pluginBranch, version, assetName, sha256, downloadUrl, now);
            var text = SerializeIndex(updated);
            var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
            try
            {
                var commitSha = await github.PutFileAsync(indexRepo, "plugins.json", base64, file.Sha, commitMessage, indexBranch, ct).ConfigureAwait(false);
                log?.Invoke(PublishLogLevel.Success, $"索引已更新 {manifest.Id} {before?.Version ?? "(新增)"} -> {version}");
                return new IndexUpdateOutcome(true, commitSha);
            }
            catch (GitHubConflictException e)
            {
                if (attempt >= maxRetries)
                {
                    throw new PublishException("更新索引", $"索引写入冲突，多次重试失败: {e.Message}");
                }
                log?.Invoke(PublishLogLevel.Warning, $"索引内容已被同时修改，重新拉取后重试 ({attempt + 1}/{maxRetries})");
                await Task.Delay(TimeSpan.FromMilliseconds(700 * (attempt + 1)), ct).ConfigureAwait(false);
            }
        }
        throw new PublishException("更新索引", "索引更新失败");
    }
}
