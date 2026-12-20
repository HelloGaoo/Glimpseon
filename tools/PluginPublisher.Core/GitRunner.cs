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
using System.Text.RegularExpressions;

namespace Glimpseon.PluginPublisher;

public static class RepoSlug
{
    private static readonly Regex Pattern = new(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.Compiled);

    // GitHub 地址兼容
    private static readonly Regex HttpsPattern = new(
        @"^https?://(?:[^@/\s]+@)?(?:www\.)?github\.com/(?<slug>[^/\s?#]+/[^/\s?#]+?)(?:\.git)?(?:[/?#].*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SshPattern = new(
        @"^(?:git@github\.com:|ssh://git@github\.com(?::\d+)?/)(?<slug>[^/\s]+/[^/\s]+?)(?:\.git)?/?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ShortPattern = new(
        @"^(?:www\.)?github\.com/(?<slug>[^/\s?#]+/[^/\s?#]+?)(?:\.git)?(?:[/?#].*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>仓库标识规范化</summary>
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        var text = input.Trim();
        string candidate;
        if (Pattern.IsMatch(text))
        {
            candidate = text;
        }
        else
        {
            var match = HttpsPattern.Match(text);
            if (!match.Success)
            {
                match = SshPattern.Match(text);
            }
            if (!match.Success)
            {
                match = ShortPattern.Match(text);
            }
            if (!match.Success)
            {
                return null;
            }
            candidate = match.Groups["slug"].Value;
        }
        var parts = candidate.Split('/', 2);
        if (parts.Length != 2)
        {
            return null;
        }
        var name = parts[1];
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }
        var slug = $"{parts[0]}/{name}";
        return Pattern.IsMatch(slug) ? slug : null;
    }

    public static bool TryNormalize(string? input, out string slug)
    {
        var normalized = Normalize(input);
        slug = normalized ?? "";
        return normalized is not null;
    }

    public static bool IsValid(string? slug) => Normalize(slug) is not null;

    public static (string Owner, string Name) Split(string slug)
    {
        var normalized = Normalize(slug) ?? throw new ArgumentException($"仓库格式无效: {slug}");
        var parts = normalized.Split('/', 2);
        return (parts[0], parts[1]);
    }

    // 远端解析
    public static string? FromRemoteUrl(string? url) => Normalize(url);
}

public static class GitRunner
{
    public static async Task<ProcessResult> RunAsync(string repo, IEnumerable<string> args, string? token = null, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(token))
        {
            var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"x-access-token:{token}"));
            list.Add("-c");
            list.Add($"http.extraHeader=Authorization: Basic {basic}");
        }
        list.AddRange(args);
        return await ProcessRunner.RunAsync("git", list, repo, timeout ?? TimeSpan.FromMinutes(2), null, ct).ConfigureAwait(false);
    }

    public static async Task<bool> IsRepositoryAsync(string dir, CancellationToken ct = default)
    {
        if (!Directory.Exists(dir))
        {
            return false;
        }
        var result = await RunAsync(dir, ["rev-parse", "--is-inside-work-tree"], null, ct).ConfigureAwait(false);
        return result.Ok && result.Stdout.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<string> GetCurrentBranchAsync(string repo, CancellationToken ct = default)
    {
        var result = await RunAsync(repo, ["branch", "--show-current"], null, ct).ConfigureAwait(false);
        return result.Ok ? result.Stdout.Trim() : "";
    }

    public static async Task<string?> GetRemoteUrlAsync(string repo, string remote = "origin", CancellationToken ct = default)
    {
        var result = await RunAsync(repo, ["remote", "get-url", remote], null, ct).ConfigureAwait(false);
        return result.Ok ? result.Stdout.Trim() : null;
    }

    public static async Task<bool> HasHeadAsync(string repo, CancellationToken ct = default)
    {
        var result = await RunAsync(repo, ["rev-parse", "--verify", "HEAD"], null, ct).ConfigureAwait(false);
        return result.Ok;
    }

    public static async Task<string> GetStatusAsync(string repo, CancellationToken ct = default)
    {
        var result = await RunAsync(repo, ["status", "--porcelain"], null, ct).ConfigureAwait(false);
        return result.Ok ? result.Stdout.Trim() : "";
    }

    public static async Task<bool> TagExistsAsync(string repo, string tag, CancellationToken ct = default)
    {
        var result = await RunAsync(repo, ["rev-parse", "-q", "--verify", $"refs/tags/{tag}"], null, ct).ConfigureAwait(false);
        return result.Ok;
    }

    public static async Task<string> GetTagCommitAsync(string repo, string tag, CancellationToken ct = default)
    {
        var result = await RunAsync(repo, ["rev-list", "-n", "1", tag], null, ct).ConfigureAwait(false);
        return result.Ok ? result.Stdout.Trim() : "";
    }

    public static async Task<string> GetHeadCommitAsync(string repo, CancellationToken ct = default)
    {
        var result = await RunAsync(repo, ["rev-parse", "HEAD"], null, ct).ConfigureAwait(false);
        return result.Ok ? result.Stdout.Trim() : "";
    }

    public static async Task InitAsync(string repo, string branch, CancellationToken ct = default)
    {
        var result = await RunAsync(repo, ["init", "-b", branch], null, ct).ConfigureAwait(false);
        if (!result.Ok)
        {
            throw new PublishException("Git", $"git init 失败: {result.Tail()}");
        }
    }

    public static async Task SetRemoteAsync(string repo, string slug, CancellationToken ct = default)
    {
        var existing = await GetRemoteUrlAsync(repo, "origin", ct).ConfigureAwait(false);
        var url = $"https://github.com/{slug}.git";
        var result = existing is null
            ? await RunAsync(repo, ["remote", "add", "origin", url], null, ct).ConfigureAwait(false)
            : await RunAsync(repo, ["remote", "set-url", "origin", url], null, ct).ConfigureAwait(false);
        if (!result.Ok)
        {
            throw new PublishException("Git", $"配置 origin 失败: {result.Tail()}");
        }
    }

    public static async Task CommitAsync(string repo, string message, IReadOnlyList<string> paths, bool addAll, CancellationToken ct = default)
    {
        var addArgs = new List<string> { "add" };
        if (addAll)
        {
            addArgs.Add("-A");
        }
        else
        {
            addArgs.Add("--");
            addArgs.AddRange(paths);
        }
        var add = await RunAsync(repo, addArgs, null, ct).ConfigureAwait(false);
        if (!add.Ok)
        {
            throw new PublishException("提交源码", $"git add 失败: {add.Tail()}");
        }
        var staged = await RunAsync(repo, ["diff", "--cached", "--quiet"], null, ct).ConfigureAwait(false);
        if (staged.ExitCode == 0)
        {
            return;
        }
        var commit = await RunAsync(repo, ["commit", "-m", message], null, ct).ConfigureAwait(false);
        if (!commit.Ok)
        {
            throw new PublishException("提交源码", $"git commit 失败: {commit.Tail()}");
        }
    }

    public static async Task TagAsync(string repo, string tag, string message, bool force, CancellationToken ct = default)
    {
        var args = new List<string> { "tag", "-a", tag, "-m", message };
        if (force)
        {
            args.Insert(1, "-f");
        }
        var result = await RunAsync(repo, args, null, ct).ConfigureAwait(false);
        if (!result.Ok)
        {
            throw new PublishException("创建标签", $"git tag 失败: {result.Tail()}");
        }
    }

    public static async Task PushAsync(string repo, string refspec, string token, bool force, CancellationToken ct = default)
    {
        var args = new List<string> { "push" };
        if (force)
        {
            args.Add("--force");
        }
        args.Add("origin");
        args.Add(refspec);
        var result = await RunAsync(repo, args, token, ct, TimeSpan.FromMinutes(3)).ConfigureAwait(false);
        if (!result.Ok)
        {
            throw new PublishException("推送远端", $"git push {refspec} 失败: {result.Tail()}");
        }
    }
}

public static class TokenProvider
{
    // 凭据读取
    public static async Task<string?> TryGetGitCredentialTokenAsync(CancellationToken ct = default)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "git",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("credential");
            psi.ArgumentList.Add("fill");
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc is null)
            {
                return null;
            }
            await proc.StandardInput.WriteAsync("protocol=https\nhost=github.com\n\n").ConfigureAwait(false);
            proc.StandardInput.Close();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var outputTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
            try
            {
                await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch
                {
                    // 已退出
                }
                return null;
            }
            var output = await outputTask.ConfigureAwait(false);
            foreach (var line in output.Split('\n'))
            {
                if (line.StartsWith("password=", StringComparison.Ordinal))
                {
                    var token = line["password=".Length..].Trim();
                    return token.Length > 0 ? token : null;
                }
            }
        }
        catch
        {
            // 无凭据
        }
        return null;
    }
}
