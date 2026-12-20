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

// 命令行发布
using System.Text;

namespace Glimpseon.PluginPublisher;

internal static class CliRunner
{
    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch
        {
            // 编码忽略
        }
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                options[arg] = args[++i];
            }
            else
            {
                flags.Add(arg);
            }
        }
        string Get(string key) => options.TryGetValue(key, out var value) ? value : "";
        var dir = Get("--dir");
        if (dir.Length == 0)
        {
            Console.Error.WriteLine("用法: PluginPublisher --cli --dir <插件仓库> [--version <版本>] [--sdk <SDK工程>] [--repo 作者/仓库名称] [--branch main] [--asset <文件名>] [--message SDK更新] [--notes SDK更新] [--dry-run] [--update-existing] [--create-repo] [--no-index] [--no-purge]");
            return 2;
        }
        var dryRun = flags.Contains("--dry-run");
        var token = (Environment.GetEnvironmentVariable("GITHUB_TOKEN") ?? "").Trim();
        if (!dryRun && token.Length == 0)
        {
            token = await TokenProvider.TryGetGitCredentialTokenAsync() ?? "";
        }
        var request = new PublishRequest
        {
            PluginDirectory = dir,
            SdkProjectPath = Get("--sdk"),
            Version = Get("--version"),
            GitHubToken = token,
            RepoSlug = Get("--repo"),
            Branch = Get("--branch"),
            IndexRepo = Get("--index").Length > 0 ? Get("--index") : "HelloGaoo/Glimpseon-Plugins",
            IndexBranch = Get("--index-branch").Length > 0 ? Get("--index-branch") : "main",
            CommitMessage = Get("--message").Length > 0 ? Get("--message") : "SDK更新",
            ReleaseTitle = Get("--title"),
            ReleaseNotes = Get("--notes").Length > 0 ? Get("--notes") : "SDK更新",
            AssetName = Get("--asset"),
            ArtifactDirectory = Get("--artifact-dir"),
            DryRun = dryRun,
            CreateRepoIfMissing = flags.Contains("--create-repo"),
            AllowExistingVersion = flags.Contains("--update-existing"),
            UpdateIndex = !flags.Contains("--no-index"),
            PurgeCdn = !flags.Contains("--no-purge"),
        };
        var log = new InlineProgress<PublishLog>(entry =>
        {
            var level = entry.Level switch
            {
                PublishLogLevel.Step => "STEP",
                PublishLogLevel.Success => "OK",
                PublishLogLevel.Warning => "WARN",
                PublishLogLevel.Error => "ERROR",
                _ => "INFO",
            };
            Console.WriteLine($"{entry.Time:HH:mm:ss} [{level}] {entry.Message}");
        });
        var progress = new InlineProgress<PublishProgress>(_ => { });
        try
        {
            var result = await new PublisherService().RunAsync(request, log, progress);
            Console.WriteLine(result.DryRun
                ? $"DRY-RUN OK {result.PluginId} {result.Version} sha256={result.Sha256} package={result.PackagePath}"
                : $"PUBLISH OK {result.PluginId} {result.Version} repo={result.RepoSlug} release={result.ReleaseUrl} index={(result.IndexUpdated ? result.IndexCommitSha : "skipped")}");
            return 0;
        }
        catch (PublishException e)
        {
            Console.Error.WriteLine($"FAILED [{e.Step}] {e.Message}");
            return 1;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("CANCELED");
            return 130;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"FAILED {e.GetType().Name}: {e.Message}");
            return 1;
        }
    }

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;

        public InlineProgress(Action<T> action) => _action = action;

        public void Report(T value) => _action(value);
    }
}
