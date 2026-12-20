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
using System.Text.Json.Nodes;

namespace Glimpseon.PluginPublisher;

public sealed class PublisherService
{
    private const int StepTotal = 9;

    public async Task<PublishResult> RunAsync(
        PublishRequest request,
        IProgress<PublishLog>? logProgress = null,
        IProgress<PublishProgress>? progress = null,
        CancellationToken ct = default)
    {
        var token = (request.GitHubToken ?? "").Trim();
        if (token.Length == 0)
        {
            token = (Environment.GetEnvironmentVariable("GITHUB_TOKEN") ?? "").Trim();
        }
        var logs = new List<PublishLog>();
        var warnings = new List<string>();

        void Log(PublishLogLevel level, string message)
        {
            if (token.Length > 0)
            {
                message = message.Replace(token, "***", StringComparison.Ordinal);
            }
            var entry = new PublishLog(DateTime.Now, level, message);
            lock (logs)
            {
                logs.Add(entry);
            }
            if (level == PublishLogLevel.Warning)
            {
                warnings.Add(message);
            }
            logProgress?.Report(entry);
        }

        void Step(int index, string title)
        {
            progress?.Report(new PublishProgress(index, StepTotal, title));
            Log(PublishLogLevel.Step, $"[{index}/{StepTotal}] {title}");
        }

        var repoDir = Path.GetFullPath(request.PluginDirectory ?? "");
        if (!Directory.Exists(repoDir))
        {
            throw new PublishException("校验目录", $"插件仓库目录不存在: {repoDir}");
        }

        Step(1, "校验清单与项目");
        var (manifest, errors) = ManifestService.Load(repoDir);
        if (manifest is null || errors.Count > 0)
        {
            throw new PublishException("校验清单", string.Join("；", errors));
        }
        Log(PublishLogLevel.Info, $"插件 {manifest.Name} ({manifest.Id}) 当前版本 {manifest.Version} apiVersion {manifest.ApiVersion}");
        var projectPath = PackagingService.FindProject(repoDir);
        PackagingService.ValidateProject(repoDir, projectPath);
        var sdkProject = ResolveSdkProject(repoDir, request.SdkProjectPath);
        Log(PublishLogLevel.Info, $"工程 {Path.GetFileName(projectPath)}；SDK {sdkProject}");

        Step(2, "解析目标版本与仓库");
        if (!PluginVersion.TryParse(manifest.Version, out var currentVersion))
        {
            throw new PublishException("校验清单", $"当前版本号无效: {manifest.Version}");
        }
        var versionText = (request.Version ?? "").Trim();
        if (!PluginVersion.TryParse(versionText, out var targetVersion))
        {
            throw new PublishException("校验版本", $"目标版本号无效: {versionText}");
        }
        if (targetVersion.CompareTo(currentVersion) < 0)
        {
            throw new PublishException("校验版本", $"目标版本 {versionText} 低于当前清单版本 {manifest.Version}");
        }
        var sameVersion = targetVersion.CompareTo(currentVersion) == 0;
        if (sameVersion && !request.AllowExistingVersion)
        {
            throw new PublishException("校验版本", $"版本未变化 ({versionText})，请提升版本号或勾选“更新当前版本”");
        }
        var tag = $"v{versionText}";

        var hasGit = await GitRunner.IsRepositoryAsync(repoDir, ct).ConfigureAwait(false);
        var remoteUrl = hasGit ? await GitRunner.GetRemoteUrlAsync(repoDir, "origin", ct).ConfigureAwait(false) : null;
        var remoteSlug = RepoSlug.FromRemoteUrl(remoteUrl);
        var requestSlugRaw = (request.RepoSlug ?? "").Trim();
        var requestSlug = RepoSlug.Normalize(requestSlugRaw);
        string slug;
        if (requestSlug is not null)
        {
            slug = requestSlug;
            if (!string.IsNullOrEmpty(remoteUrl) && remoteSlug is null)
            {
                throw new PublishException("校验仓库", $"origin 不是 GitHub 仓库: {remoteUrl}");
            }
            if (remoteSlug is not null && !string.Equals(remoteSlug, slug, StringComparison.OrdinalIgnoreCase))
            {
                throw new PublishException("校验仓库", $"目标仓库 {slug} 与本地 origin ({remoteSlug}) 不一致");
            }
            if (!string.Equals(requestSlugRaw, slug, StringComparison.Ordinal))
            {
                Log(PublishLogLevel.Info, $"目标仓库已规范化: {requestSlugRaw} -> {slug}");
            }
        }
        else if (remoteSlug is not null)
        {
            slug = remoteSlug;
        }
        else if (!string.IsNullOrEmpty(remoteUrl))
        {
            throw new PublishException("校验仓库", $"origin 不是 GitHub 仓库: {remoteUrl}");
        }
        else if (requestSlugRaw.Length > 0)
        {
            throw new PublishException("校验仓库", $"无法识别 GitHub 仓库: {requestSlugRaw}；请填写 作者/仓库名称，如 HelloGaoo/Glimpseon-Sample");
        }
        else
        {
            throw new PublishException("校验仓库", "无法确定目标仓库：请填写 作者/仓库名称（如 HelloGaoo/Glimpseon-Sample），或先为本地仓库配置 GitHub origin");
        }
        var (owner, repoName) = RepoSlug.Split(slug);
        Log(PublishLogLevel.Info, $"目标仓库 {slug}");

        var indexRepo = RepoSlug.Normalize(request.IndexRepo);
        if (request.UpdateIndex && indexRepo is null)
        {
            throw new PublishException("校验索引", $"索引仓库无效: {request.IndexRepo}；请填写 作者/仓库名称，如 HelloGaoo/Glimpseon-Plugins");
        }
        indexRepo ??= "HelloGaoo/Glimpseon-Plugins";
        var indexBranch = string.IsNullOrWhiteSpace(request.IndexBranch) ? "main" : request.IndexBranch.Trim();

        var branchName = (request.Branch ?? "").Trim();
        if (hasGit)
        {
            var currentBranch = await GitRunner.GetCurrentBranchAsync(repoDir, ct).ConfigureAwait(false);
            var hasHead = await GitRunner.HasHeadAsync(repoDir, ct).ConfigureAwait(false);
            if (hasHead)
            {
                if (branchName.Length == 0)
                {
                    branchName = currentBranch.Length > 0 ? currentBranch : "main";
                }
                else if (currentBranch.Length > 0 && currentBranch != branchName)
                {
                    throw new PublishException("校验仓库", $"当前分支 {currentBranch} 与目标分支 {branchName} 不一致");
                }
            }
            else if (branchName.Length == 0)
            {
                branchName = "main";
            }
            var status = await GitRunner.GetStatusAsync(repoDir, ct).ConfigureAwait(false);
            if (hasHead && status.Length > 0)
            {
                var preview = string.Join("\n", status.Split('\n').Take(6));
                throw new PublishException("校验仓库", $"工作区有未提交修改，请先提交或清理:\n{preview}");
            }
        }
        else
        {
            if (!request.CreateRepoIfMissing)
            {
                throw new PublishException("校验仓库", "目录不是 Git 仓库，请先 git init / 提交，或勾选“自动创建仓库”");
            }
            if (branchName.Length == 0)
            {
                branchName = "main";
            }
        }

        if (hasGit && await GitRunner.TagExistsAsync(repoDir, tag, ct).ConfigureAwait(false))
        {
            var tagCommit = await GitRunner.GetTagCommitAsync(repoDir, tag, ct).ConfigureAwait(false);
            var head = await GitRunner.GetHeadCommitAsync(repoDir, ct).ConfigureAwait(false);
            if (tagCommit != head && !request.AllowExistingVersion)
            {
                throw new PublishException("校验版本", $"本地标签 {tag} 已存在且不指向当前提交；请提升版本或勾选“更新当前版本”");
            }
        }

        var artifactDir = string.IsNullOrWhiteSpace(request.ArtifactDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Glimpseon", "PluginPublisher", "artifacts", manifest.Id, versionText)
            : Path.GetFullPath(request.ArtifactDirectory);
        var assetName = string.IsNullOrWhiteSpace(request.AssetName) ? $"{manifest.Id}.gplugin" : request.AssetName.Trim();
        if (!assetName.EndsWith(".gplugin", StringComparison.OrdinalIgnoreCase))
        {
            throw new PublishException("校验包名", "资产名必须以 .gplugin 结尾");
        }

        if (!request.DryRun && token.Length == 0)
        {
            throw new PublishException("校验 Token", "缺少 GitHub Token（界面输入、GITHUB_TOKEN 环境变量或本机 Git 凭据）");
        }

        GitHubClient? github = null;
        GitHubRelease? existingRelease = null;
        var repoExists = false;
        try
        {
            Step(3, request.DryRun ? "预检（预演跳过远端）" : "校验 GitHub 与远端状态");
            if (!request.DryRun)
            {
                github = new GitHubClient(token);
                GitHubUser user;
                try
                {
                    user = await github.GetUserAsync(ct).ConfigureAwait(false);
                }
                catch (GitHubApiException e)
                {
                    throw new PublishException("校验 Token", e.Message);
                }
                Log(PublishLogLevel.Info, $"Token 用户 {user.Login}");
                var repo = await github.GetRepoAsync(slug, ct).ConfigureAwait(false);
                if (repo is null)
                {
                    if (!request.CreateRepoIfMissing)
                    {
                        throw new PublishException("校验 GitHub", $"仓库 {slug} 不存在；请先在 GitHub 创建，或勾选“仓库不存在时自动创建”");
                    }
                    Log(PublishLogLevel.Info, $"仓库 {slug} 尚不存在，发布时自动创建");
                }
                else
                {
                    repoExists = true;
                    if (!repo.CanPush)
                    {
                        throw new PublishException("校验 GitHub", $"当前 Token 对 {slug} 没有推送权限");
                    }
                    if (!hasGit)
                    {
                        var emptyRemote = await github.IsRepoEmptyAsync(slug, ct).ConfigureAwait(false);
                        if (!emptyRemote)
                        {
                            throw new PublishException("校验仓库", $"GitHub 仓库 {slug} 已有提交，但本地目录不是 Git 仓库；请先 git clone https://github.com/{slug}.git 到该目录，或在本地初始化并合并远端后再发布");
                        }
                        Log(PublishLogLevel.Info, $"远端仓库 {slug} 为空，将在本地 git init 后首次推送");
                    }
                }

                if (request.UpdateIndex)
                {
                    var indexFile = await github.GetFileAsync(indexRepo, "plugins.json", indexBranch, ct).ConfigureAwait(false);
                    if (indexFile is null)
                    {
                        throw new PublishException("校验索引", $"索引仓库 {indexRepo}@{indexBranch} 缺少 plugins.json");
                    }
                    JsonObject indexRoot;
                    try
                    {
                        indexRoot = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(indexFile.ContentBase64))) as JsonObject
                                    ?? throw new PublishException("校验索引", "plugins.json 不是 JSON 对象");
                    }
                    catch (PublishException)
                    {
                        throw;
                    }
                    catch (Exception e)
                    {
                        throw new PublishException("校验索引", $"plugins.json 解析失败: {e.Message}");
                    }
                    var entry = IndexService.FindEntry(indexRoot, manifest.Id);
                    if (entry is not null)
                    {
                        if (PluginVersion.TryParse(entry.Version, out var indexVersion))
                        {
                            if (targetVersion.CompareTo(indexVersion) < 0)
                            {
                                throw new PublishException("校验版本", $"目标版本 {versionText} 低于索引当前版本 {entry.Version}");
                            }
                            if (targetVersion.CompareTo(indexVersion) == 0 && !request.AllowExistingVersion)
                            {
                                throw new PublishException("校验版本", $"索引已收录 {manifest.Id} {entry.Version}；请提升版本或勾选“更新当前版本”");
                            }
                        }
                        Log(PublishLogLevel.Info, $"索引当前版本 {entry.Version}，仓库 {entry.Repo}");
                    }
                    else
                    {
                        Log(PublishLogLevel.Info, "索引尚无此插件，将新增条目");
                    }
                }

                existingRelease = repoExists ? await github.GetReleaseByTagAsync(slug, tag, ct).ConfigureAwait(false) : null;
                if (existingRelease is not null)
                {
                    if (!request.AllowExistingVersion)
                    {
                        throw new PublishException("校验 Release", $"Release {tag} 已存在；请提升版本或勾选“更新当前版本”");
                    }
                    Log(PublishLogLevel.Info, $"Release {tag} 已存在，将覆盖更新资产");
                }
            }
        }
        catch
        {
            github?.Dispose();
            throw;
        }

        using (github)
        {
            Step(4, "构建插件");
            Step(5, "打包 .gplugin");
            var package = await PackagingService.BuildAsync(repoDir, sdkProject, versionText, artifactDir, assetName, Log, ct).ConfigureAwait(false);

            var downloadUrl = $"https://github.com/{slug}/releases/download/{tag}/{package.AssetName}";
            if (request.DryRun)
            {
                Log(PublishLogLevel.Success, $"预演通过：将发布 {manifest.Id} {versionText} 到 {slug}（资产 {package.AssetName}, {package.Size} 字节）");
                Log(PublishLogLevel.Info, "预演未修改仓库、未推送远端、未创建 Release 或索引提交");
                return new PublishResult
                {
                    DryRun = true,
                    PluginId = manifest.Id,
                    PluginName = manifest.Name,
                    Version = versionText,
                    RepoSlug = slug,
                    Tag = tag,
                    PackagePath = package.PackagePath,
                    AssetName = package.AssetName,
                    Sha256 = package.Sha256,
                    PackageSize = package.Size,
                    DownloadUrl = downloadUrl,
                    Warnings = warnings,
                };
            }

            var gh = github!;
            var commitMessage = string.IsNullOrWhiteSpace(request.CommitMessage) ? "SDK更新" : request.CommitMessage.Trim();
            var repoCreated = false;

            Step(6, "提交源码");
            if (!hasGit)
            {
                await GitRunner.InitAsync(repoDir, branchName, ct).ConfigureAwait(false);
            }
            var headBefore = await GitRunner.HasHeadAsync(repoDir, ct).ConfigureAwait(false);
            if (!sameVersion)
            {
                ManifestService.WriteVersion(repoDir, versionText);
                Log(PublishLogLevel.Info, $"更新 manifest.json 版本为 {versionText}");
            }
            if (!headBefore)
            {
                await EnsureGitignoreAsync(repoDir, Log).ConfigureAwait(false);
            }
            if (!repoExists)
            {
                try
                {
                    await gh.CreateRepoAsync(owner, repoName, manifest.Description, $"https://github.com/{slug}", false, ct).ConfigureAwait(false);
                    repoCreated = true;
                    Log(PublishLogLevel.Success, $"已创建仓库 {slug}");
                }
                catch (GitHubApiException e) when (e.StatusCode == System.Net.HttpStatusCode.UnprocessableEntity)
                {
                    var existing = await gh.GetRepoAsync(slug, ct).ConfigureAwait(false);
                    if (existing is null)
                    {
                        throw new PublishException("创建仓库", e.Message);
                    }
                    Log(PublishLogLevel.Warning, $"仓库 {slug} 已存在，继续使用");
                }
            }
            if (await GitRunner.GetRemoteUrlAsync(repoDir, "origin", ct).ConfigureAwait(false) is null)
            {
                await GitRunner.SetRemoteAsync(repoDir, slug, ct).ConfigureAwait(false);
            }
            if (!headBefore)
            {
                await GitRunner.CommitAsync(repoDir, commitMessage, [], addAll: true, ct).ConfigureAwait(false);
            }
            else if (!sameVersion)
            {
                await GitRunner.CommitAsync(repoDir, commitMessage, ["manifest.json"], addAll: false, ct).ConfigureAwait(false);
            }
            var headNow = await GitRunner.GetHeadCommitAsync(repoDir, ct).ConfigureAwait(false);
            Log(PublishLogLevel.Success, $"源码已提交 {headNow[..Math.Min(7, headNow.Length)]}");

            Step(7, "推送源码与版本标签");
            await GitRunner.PushAsync(repoDir, $"HEAD:refs/heads/{branchName}", token, false, ct).ConfigureAwait(false);
            var tagExists = await GitRunner.TagExistsAsync(repoDir, tag, ct).ConfigureAwait(false);
            var moveTag = false;
            if (tagExists)
            {
                var tagCommit = await GitRunner.GetTagCommitAsync(repoDir, tag, ct).ConfigureAwait(false);
                if (tagCommit == headNow)
                {
                    Log(PublishLogLevel.Info, $"复用已有标签 {tag}");
                }
                else if (request.AllowExistingVersion)
                {
                    await GitRunner.TagAsync(repoDir, tag, commitMessage, force: true, ct).ConfigureAwait(false);
                    moveTag = true;
                    Log(PublishLogLevel.Warning, $"标签 {tag} 已移动到当前提交");
                }
                else
                {
                    throw new PublishException("创建标签", $"标签 {tag} 已存在且不指向当前提交");
                }
            }
            else
            {
                await GitRunner.TagAsync(repoDir, tag, commitMessage, force: false, ct).ConfigureAwait(false);
            }
            await GitRunner.PushAsync(repoDir, $"refs/tags/{tag}", token, moveTag, ct).ConfigureAwait(false);
            Log(PublishLogLevel.Success, $"已推送分支 {branchName} 与标签 {tag}");

            Step(8, "发布 GitHub Release");
            var releaseTitle = string.IsNullOrWhiteSpace(request.ReleaseTitle) ? tag : request.ReleaseTitle.Trim();
            var releaseNotes = request.ReleaseNotes ?? "";
            var release = existingRelease ?? await gh.GetReleaseByTagAsync(slug, tag, ct).ConfigureAwait(false);
            var releaseCreated = false;
            if (release is null)
            {
                release = await gh.CreateReleaseAsync(slug, tag, releaseTitle, releaseNotes, ct).ConfigureAwait(false);
                releaseCreated = true;
                Log(PublishLogLevel.Success, $"已创建 Release {tag}");
            }
            else
            {
                release = await gh.UpdateReleaseAsync(slug, release.Id, releaseTitle, releaseNotes, ct).ConfigureAwait(false);
                Log(PublishLogLevel.Info, $"更新已有 Release {tag}");
            }

            var assetUploaded = false;
            var current = release.Assets.Where(a => a.Name == package.AssetName).ToList();
            var upToDate = false;
            if (current.Count == 1)
            {
                var existingAsset = current[0];
                if (existingAsset.Size == package.Size && !string.IsNullOrEmpty(existingAsset.Digest)
                    && string.Equals(existingAsset.Digest, $"sha256:{package.Sha256}", StringComparison.OrdinalIgnoreCase))
                {
                    upToDate = true;
                }
                else if (existingAsset.Size == package.Size)
                {
                    try
                    {
                        var remoteBytes = await gh.DownloadAssetAsync(existingAsset, ct).ConfigureAwait(false);
                        upToDate = PackagingService.Sha256Bytes(remoteBytes) == package.Sha256;
                    }
                    catch (Exception e)
                    {
                        Log(PublishLogLevel.Warning, $"读取现有资产摘要失败，将重新上传: {e.Message}");
                    }
                }
            }
            if (upToDate)
            {
                Log(PublishLogLevel.Info, $"资产 {package.AssetName} 内容一致，跳过上传");
            }
            else
            {
                foreach (var old in current)
                {
                    await gh.DeleteAssetAsync(slug, old.Id, ct).ConfigureAwait(false);
                    Log(PublishLogLevel.Info, $"删除旧资产 {old.Name} (#{old.Id})");
                }
                await UploadAndVerifyAssetAsync(gh, slug, release.Id, package, Log, ct).ConfigureAwait(false);
                assetUploaded = true;
                Log(PublishLogLevel.Success, $"资产已上传并校验 {package.AssetName}");
            }

            var releaseUrl = release.HtmlUrl.Length > 0 ? release.HtmlUrl : $"https://github.com/{slug}/releases/tag/{tag}";

            var indexUpdated = false;
            var indexCommit = "";
            if (request.UpdateIndex)
            {
                Step(9, "更新插件索引");
                var outcome = await IndexService.UpdateEntryAsync(
                    gh,
                    indexRepo,
                    indexBranch,
                    commitMessage,
                    manifest,
                    slug,
                    branchName,
                    versionText,
                    package.AssetName,
                    package.Sha256,
                    downloadUrl,
                    Log,
                    ct).ConfigureAwait(false);
                indexUpdated = outcome.Changed;
                indexCommit = outcome.CommitSha;
                if (request.PurgeCdn)
                {
                    var purged = await gh.PurgeJsDelivrAsync(indexRepo, indexBranch, "plugins.json", ct).ConfigureAwait(false);
                    if (purged)
                    {
                        Log(PublishLogLevel.Info, "已刷新 jsDelivr 缓存");
                    }
                    else
                    {
                        Log(PublishLogLevel.Warning, "jsDelivr 缓存刷新失败（不影响发布，可手动刷新）");
                    }
                }
            }
            else
            {
                Log(PublishLogLevel.Info, "已跳过索引更新");
            }

            Log(PublishLogLevel.Success, $"发布完成 {manifest.Id} {versionText} -> {slug}");
            return new PublishResult
            {
                DryRun = false,
                PluginId = manifest.Id,
                PluginName = manifest.Name,
                Version = versionText,
                RepoSlug = slug,
                Tag = tag,
                PackagePath = package.PackagePath,
                AssetName = package.AssetName,
                Sha256 = package.Sha256,
                PackageSize = package.Size,
                ReleaseUrl = releaseUrl,
                DownloadUrl = downloadUrl,
                RepoCreated = repoCreated,
                ReleaseCreated = releaseCreated,
                AssetUploaded = assetUploaded,
                IndexUpdated = indexUpdated,
                IndexCommitSha = indexCommit,
                Warnings = warnings,
            };
        }
    }

    private static string ResolveSdkProject(string repoDir, string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var full = Path.GetFullPath(configured);
            if (!File.Exists(full))
            {
                throw new PublishException("校验 SDK", $"SDK 工程不存在: {full}");
            }
            return full;
        }
        var candidate = Path.GetFullPath(Path.Combine(repoDir, "..", "Glimpseon", "sdk", "Glimpseon.Sdk", "Glimpseon.Sdk.csproj"));
        if (File.Exists(candidate))
        {
            return candidate;
        }
        throw new PublishException("校验 SDK", "未指定 SDK 工程路径，且默认路径不存在");
    }

    private static async Task EnsureGitignoreAsync(string repoDir, Action<PublishLogLevel, string> log)
    {
        var path = Path.Combine(repoDir, ".gitignore");
        var lines = new List<string> { "bin/", "obj/", "dist/" };
        if (!File.Exists(path))
        {
            await File.WriteAllTextAsync(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false)).ConfigureAwait(false);
            log(PublishLogLevel.Info, "已生成 .gitignore");
            return;
        }
        var existing = await File.ReadAllTextAsync(path).ConfigureAwait(false);
        var existingLines = existing.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = lines.Where(l => !existingLines.Contains(l)).ToList();
        if (missing.Count == 0)
        {
            return;
        }
        await File.AppendAllTextAsync(path, "\n" + string.Join("\n", missing) + "\n", new UTF8Encoding(false)).ConfigureAwait(false);
        log(PublishLogLevel.Warning, $"已补充 .gitignore: {string.Join(", ", missing)}");
    }

    private static async Task UploadAndVerifyAssetAsync(
        GitHubClient gh,
        string slug,
        long releaseId,
        PackageResult package,
        Action<PublishLogLevel, string> log,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var asset = await gh.UploadAssetAsync(slug, releaseId, package.AssetName, package.PackagePath, ct).ConfigureAwait(false);
            if (asset.Size != package.Size)
            {
                log(PublishLogLevel.Warning, $"上传大小不一致 ({asset.Size} != {package.Size})，重试");
                await gh.DeleteAssetAsync(slug, asset.Id, ct).ConfigureAwait(false);
                continue;
            }
            if (!string.IsNullOrEmpty(asset.Digest))
            {
                if (string.Equals(asset.Digest, $"sha256:{package.Sha256}", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                log(PublishLogLevel.Warning, "上传摘要不一致，重试");
                await gh.DeleteAssetAsync(slug, asset.Id, ct).ConfigureAwait(false);
                continue;
            }
            try
            {
                var remote = await gh.DownloadAssetAsync(asset, ct).ConfigureAwait(false);
                if (PackagingService.Sha256Bytes(remote) == package.Sha256)
                {
                    return;
                }
                log(PublishLogLevel.Warning, "下载校验摘要不一致，重试");
            }
            catch (Exception e)
            {
                log(PublishLogLevel.Warning, $"资产校验请求失败: {e.Message}");
            }
            await gh.DeleteAssetAsync(slug, asset.Id, ct).ConfigureAwait(false);
        }
        throw new PublishException("上传资产", $"资产 {package.AssetName} 两次上传校验均失败");
    }
}
