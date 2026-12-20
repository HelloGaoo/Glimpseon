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
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Glimpseon.PluginPublisher;

public sealed record GitHubUser(string Login, long Id);

public sealed record GitHubRepo(string FullName, string DefaultBranch, bool CanPush, bool Private, string HtmlUrl);

public sealed record GitHubAsset(long Id, string Name, long Size, string? Digest, string Url, string BrowserDownloadUrl);

public sealed record GitHubRelease(long Id, string TagName, string Name, string Body, string HtmlUrl, bool Draft, bool Prerelease, List<GitHubAsset> Assets);

public sealed record GitHubFile(string ContentBase64, string Sha);

public sealed class GitHubApiException : Exception
{
    public HttpStatusCode StatusCode { get; }

    public GitHubApiException(HttpStatusCode status, string message) : base(message)
    {
        StatusCode = status;
    }
}

public sealed class GitHubConflictException : Exception
{
    public GitHubConflictException(string message) : base(message) { }
}

public sealed class GitHubClient : IDisposable
{
    private readonly HttpClient _http;

    public GitHubClient(string token)
    {
        token ??= "";
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(120),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Glimpseon-PluginPublisher/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        if (token.Length > 0)
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    public async Task<GitHubUser> GetUserAsync(CancellationToken ct = default)
    {
        var node = await GetJsonAsync("https://api.github.com/user", ct).ConfigureAwait(false);
        return new GitHubUser(node["login"]?.GetValue<string>() ?? "", node["id"]?.GetValue<long>() ?? 0);
    }

    public async Task<GitHubRepo?> GetRepoAsync(string slug, CancellationToken ct = default)
    {
        try
        {
            var node = await GetJsonAsync($"https://api.github.com/repos/{slug}", ct).ConfigureAwait(false);
            var permissions = node["permissions"] as JsonObject;
            var canPush = permissions?["push"]?.GetValue<bool>() ?? true;
            return new GitHubRepo(
                node["full_name"]?.GetValue<string>() ?? slug,
                node["default_branch"]?.GetValue<string>() ?? "main",
                canPush,
                node["private"]?.GetValue<bool>() ?? false,
                node["html_url"]?.GetValue<string>() ?? "");
        }
        catch (GitHubApiException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>空仓库检测</summary>
    public async Task<bool> IsRepoEmptyAsync(string slug, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, $"https://api.github.com/repos/{slug}/commits?per_page=1");
        using var resp = await SendWithRetryAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Conflict || resp.StatusCode == HttpStatusCode.NotFound)
        {
            return true;
        }
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw BuildException(resp.StatusCode, text);
        }
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0;
        }
        catch (JsonException e)
        {
            throw new GitHubApiException(resp.StatusCode, $"解析仓库提交列表失败: {e.Message}");
        }
    }

    public async Task<GitHubRepo> CreateRepoAsync(string owner, string name, string description, string homepage, bool isPrivate, CancellationToken ct = default)
    {
        string url;
        var user = await GetUserAsync(ct).ConfigureAwait(false);
        var body = new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["homepage"] = homepage,
            ["private"] = isPrivate,
            ["auto_init"] = false,
            ["has_issues"] = true,
            ["has_wiki"] = false,
        };
        if (string.Equals(owner, user.Login, StringComparison.OrdinalIgnoreCase))
        {
            url = "https://api.github.com/user/repos";
        }
        else
        {
            url = $"https://api.github.com/orgs/{Uri.EscapeDataString(owner)}/repos";
        }
        var node = await SendJsonAsync(HttpMethod.Post, url, body, ct).ConfigureAwait(false);
        return new GitHubRepo(
            node["full_name"]?.GetValue<string>() ?? $"{owner}/{name}",
            node["default_branch"]?.GetValue<string>() ?? "main",
            true,
            node["private"]?.GetValue<bool>() ?? isPrivate,
            node["html_url"]?.GetValue<string>() ?? "");
    }

    public async Task<GitHubRelease?> GetReleaseByTagAsync(string slug, string tag, CancellationToken ct = default)
    {
        try
        {
            var node = await GetJsonAsync($"https://api.github.com/repos/{slug}/releases/tags/{Uri.EscapeDataString(tag)}", ct).ConfigureAwait(false);
            return ParseRelease(node);
        }
        catch (GitHubApiException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<GitHubRelease> CreateReleaseAsync(string slug, string tag, string name, string body, CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["tag_name"] = tag,
            ["name"] = name,
            ["body"] = body,
            ["draft"] = false,
            ["prerelease"] = false,
        };
        var node = await SendJsonAsync(HttpMethod.Post, $"https://api.github.com/repos/{slug}/releases", payload, ct).ConfigureAwait(false);
        return ParseRelease(node);
    }

    public async Task<GitHubRelease> UpdateReleaseAsync(string slug, long releaseId, string name, string body, CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["name"] = name,
            ["body"] = body,
        };
        var node = await SendJsonAsync(HttpMethod.Patch, $"https://api.github.com/repos/{slug}/releases/{releaseId}", payload, ct).ConfigureAwait(false);
        return ParseRelease(node);
    }

    public async Task DeleteAssetAsync(string slug, long assetId, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Delete, $"https://api.github.com/repos/{slug}/releases/assets/{assetId}");
        using var resp = await SendWithRetryAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<GitHubAsset> UploadAssetAsync(string slug, long releaseId, string assetName, string filePath, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(filePath, ct).ConfigureAwait(false);
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        var url = $"https://uploads.github.com/repos/{slug}/releases/{releaseId}/assets?name={Uri.EscapeDataString(assetName)}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw BuildException(resp.StatusCode, text);
        }
        return ParseAsset(JsonNode.Parse(text) as JsonObject ?? new JsonObject());
    }

    public async Task<byte[]> DownloadAssetAsync(GitHubAsset asset, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, asset.Url);
        req.Headers.Accept.Clear();
        req.Headers.Accept.ParseAdd("application/octet-stream");
        using var resp = await SendWithRetryAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    public async Task<GitHubFile?> GetFileAsync(string slug, string path, string branch, CancellationToken ct = default)
    {
        try
        {
            var node = await GetJsonAsync($"https://api.github.com/repos/{slug}/contents/{path}?ref={Uri.EscapeDataString(branch)}", ct).ConfigureAwait(false);
            var content = node["content"]?.GetValue<string>() ?? "";
            var sha = node["sha"]?.GetValue<string>() ?? "";
            return new GitHubFile(content.Replace("\n", "").Replace("\r", ""), sha);
        }
        catch (GitHubApiException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<string> PutFileAsync(string slug, string path, string base64Content, string? sha, string message, string branch, CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["message"] = message,
            ["content"] = base64Content,
            ["branch"] = branch,
        };
        if (!string.IsNullOrEmpty(sha))
        {
            payload["sha"] = sha;
        }
        try
        {
            var node = await SendJsonAsync(HttpMethod.Put, $"https://api.github.com/repos/{slug}/contents/{path}", payload, ct).ConfigureAwait(false);
            return node["commit"]?["sha"]?.GetValue<string>() ?? "";
        }
        catch (GitHubApiException e) when (e.StatusCode == HttpStatusCode.Conflict)
        {
            throw new GitHubConflictException(e.Message);
        }
    }

    public async Task<bool> PurgeJsDelivrAsync(string slug, string branch, string filePath, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://purge.jsdelivr.net/gh/{slug}@{branch}/{filePath}");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static JsonObject ParseObject(string text, HttpStatusCode status)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject ?? throw new GitHubApiException(status, "GitHub 响应不是 JSON 对象");
        }
        catch (JsonException e)
        {
            throw new GitHubApiException(status, $"GitHub 响应解析失败: {e.Message}");
        }
    }

    private async Task<JsonObject> GetJsonAsync(string url, CancellationToken ct)
    {
        using var req = CreateRequest(HttpMethod.Get, url);
        using var resp = await SendWithRetryAsync(req, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw BuildException(resp.StatusCode, text);
        }
        return ParseObject(text, resp.StatusCode);
    }

    private async Task<JsonObject> SendJsonAsync(HttpMethod method, string url, JsonObject payload, CancellationToken ct)
    {
        using var req = CreateRequest(method, url);
        req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw BuildException(resp.StatusCode, text);
        }
        return ParseObject(text, resp.StatusCode);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var req = new HttpRequestMessage(method, url);
        return req;
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(HttpRequestMessage request, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var clone = CloneRequest(request);
            try
            {
                var resp = await _http.SendAsync(clone, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (attempt < 2 && ((int)resp.StatusCode >= 500 || resp.StatusCode == HttpStatusCode.TooManyRequests))
                {
                    var wait = TimeSpan.FromMilliseconds(500 * (attempt + 1));
                    resp.Dispose();
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                    continue;
                }
                return resp;
            }
            catch (HttpRequestException) when (attempt < 2)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), ct).ConfigureAwait(false);
            }
        }
    }

    private static HttpRequestMessage CloneRequest(HttpRequestMessage request)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri);
        foreach (var header in request.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        return clone;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (!resp.IsSuccessStatusCode)
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw BuildException(resp.StatusCode, text);
        }
    }

    private static GitHubApiException BuildException(HttpStatusCode status, string body)
    {
        var message = "";
        try
        {
            var node = JsonNode.Parse(body);
            message = node?["message"]?.GetValue<string>() ?? "";
            if (node?["errors"] is JsonArray errors && errors.Count > 0)
            {
                message += " | " + errors.ToJsonString();
            }
        }
        catch
        {
            message = body.Length > 160 ? body[..160] : body;
        }
        var prefix = (int)status switch
        {
            401 => "Token 无效或已过期",
            403 => "权限不足或触发限流",
            404 => "资源不存在",
            409 => "内容冲突",
            422 => "请求参数无效或资源已存在",
            429 => "请求过于频繁",
            _ => $"GitHub API 错误 {(int)status}",
        };
        return new GitHubApiException(status, $"{prefix}: {message}".TrimEnd(':', ' '));
    }

    private static GitHubRelease ParseRelease(JsonObject node)
    {
        var assets = new List<GitHubAsset>();
        if (node["assets"] is JsonArray arr)
        {
            foreach (var item in arr.OfType<JsonObject>())
            {
                assets.Add(ParseAsset(item));
            }
        }
        return new GitHubRelease(
            node["id"]?.GetValue<long>() ?? 0,
            node["tag_name"]?.GetValue<string>() ?? "",
            node["name"]?.GetValue<string>() ?? "",
            node["body"]?.GetValue<string>() ?? "",
            node["html_url"]?.GetValue<string>() ?? "",
            node["draft"]?.GetValue<bool>() ?? false,
            node["prerelease"]?.GetValue<bool>() ?? false,
            assets);
    }

    private static GitHubAsset ParseAsset(JsonObject node)
    {
        return new GitHubAsset(
            node["id"]?.GetValue<long>() ?? 0,
            node["name"]?.GetValue<string>() ?? "",
            node["size"]?.GetValue<long>() ?? 0,
            node["digest"]?.GetValue<string>() ?? null,
            node["url"]?.GetValue<string>() ?? "",
            node["browser_download_url"]?.GetValue<string>() ?? "");
    }

    public void Dispose() => _http.Dispose();
}
