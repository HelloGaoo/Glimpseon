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

// 发布工具主窗
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Glimpseon.PluginPublisher;

public partial class MainWindow : Window
{
    private readonly PublisherService _service = new();
    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _repoInfoCts;
    private string _lastRepoDir = "";
    private string _lastArtifact = "";
    private PluginManifestInfo? _manifest;

    public MainWindow()
    {
        InitializeComponent();
        LoadSettings();
        Closed += (_, _) => SaveSettings();
        Opened += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(RepoBox.Text))
            {
                await RefreshRepoInfoAsync();
            }
        };
    }

    private sealed class UiProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;

        public UiProgress(Action<T> action) => _action = action;

        public void Report(T value)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                _action(value);
            }
            else
            {
                Dispatcher.UIThread.Post(() => _action(value));
            }
        }
    }

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Glimpseon", "PluginPublisher", "settings.json");

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath) || JsonNode.Parse(File.ReadAllText(SettingsPath)) is not JsonObject node)
            {
                return;
            }
            Set(RepoBox, Str(node, "repoDir"));
            Set(RepoSlugBox, Str(node, "repoSlug"));
            Set(BranchBox, Str(node, "branch"));
            Set(SdkBox, Str(node, "sdkPath"));
            Set(IndexRepoBox, Str(node, "indexRepo"));
            Set(IndexBranchBox, Str(node, "indexBranch"));
            Set(CommitMessageBox, Str(node, "commitMessage"));
            Set(ReleaseNotesBox, Str(node, "releaseNotes"));
            Set(AssetNameBox, Str(node, "assetName"));
            NormalizeSlugBox(RepoSlugBox);
            NormalizeSlugBox(IndexRepoBox);
        }
        catch
        {
            // 设置忽略
        }

        static string Str(JsonObject obj, string key)
        {
            try
            {
                return obj[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
            }
            catch
            {
                return "";
            }
        }

        static void Set(TextBox box, string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                box.Text = value;
            }
        }
    }

    private void SaveSettings()
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath)!;
            Directory.CreateDirectory(dir);
            var node = new JsonObject
            {
                ["repoDir"] = RepoBox.Text ?? "",
                ["repoSlug"] = RepoSlugBox.Text ?? "",
                ["branch"] = BranchBox.Text ?? "",
                ["sdkPath"] = SdkBox.Text ?? "",
                ["indexRepo"] = IndexRepoBox.Text ?? "",
                ["indexBranch"] = IndexBranchBox.Text ?? "",
                ["commitMessage"] = CommitMessageBox.Text ?? "",
                ["releaseNotes"] = ReleaseNotesBox.Text ?? "",
                ["assetName"] = AssetNameBox.Text ?? "",
            };
            File.WriteAllText(SettingsPath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 保存忽略
        }
    }

    private void OnRepoSlugLostFocus(object? sender, RoutedEventArgs e) => NormalizeSlugBox(RepoSlugBox);

    private void OnIndexRepoLostFocus(object? sender, RoutedEventArgs e) => NormalizeSlugBox(IndexRepoBox);

    // 仓库标识规范化
    private static void NormalizeSlugBox(TextBox box)
    {
        var raw = (box.Text ?? "").Trim();
        if (raw.Length == 0 || !RepoSlug.TryNormalize(raw, out var slug))
        {
            return;
        }
        if (!string.Equals(raw, slug, StringComparison.Ordinal))
        {
            box.Text = slug;
        }
    }

    private async void OnRepoBoxChanged(object? sender, TextChangedEventArgs e)
    {
        _repoInfoCts?.Cancel();
        var cts = new CancellationTokenSource();
        _repoInfoCts = cts;
        try
        {
            await Task.Delay(350, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await RefreshRepoInfoAsync();
    }

    private async Task RefreshRepoInfoAsync()
    {
        var dir = (RepoBox.Text ?? "").Trim();
        if (dir.Length == 0)
        {
            RepoInfoText.Text = "未选择插件仓库";
            return;
        }
        if (!Directory.Exists(dir))
        {
            RepoInfoText.Text = $"目录不存在: {dir}";
            return;
        }
        dir = Path.GetFullPath(dir);
        var sb = new StringBuilder();
        var (manifest, errors) = ManifestService.Load(dir);
        _manifest = manifest;
        if (manifest is not null && errors.Count == 0)
        {
            sb.Append($"{manifest.Name}  |  id {manifest.Id}  |  版本 {manifest.Version}  |  apiVersion {manifest.ApiVersion}");
        }
        else
        {
            sb.Append("清单校验失败: " + string.Join("；", errors));
        }
        try
        {
            var project = PackagingService.FindProject(dir);
            sb.AppendLine();
            sb.Append($"工程: {Path.GetFileName(project)}");
            PackagingService.ValidateProject(dir, project);
        }
        catch (Exception e)
        {
            sb.AppendLine();
            sb.Append("工程: " + e.Message);
        }
        try
        {
            if (await GitRunner.IsRepositoryAsync(dir))
            {
                var branch = await GitRunner.GetCurrentBranchAsync(dir);
                var remote = await GitRunner.GetRemoteUrlAsync(dir);
                var status = await GitRunner.GetStatusAsync(dir);
                sb.AppendLine();
                sb.Append($"Git 分支 {branch}  |  远端 {RepoSlug.FromRemoteUrl(remote) ?? "(未配置 origin)"}  |  {(status.Length == 0 ? "工作区干净" : "工作区有未提交修改")}");
            }
            else
            {
                sb.AppendLine();
                sb.Append("Git: 未初始化（勾选自动创建仓库时发布将自动 git init）");
            }
        }
        catch (Exception e)
        {
            sb.AppendLine();
            sb.Append("Git 检测失败: " + e.Message);
        }
        RepoInfoText.Text = sb.ToString();

        if (dir != _lastRepoDir)
        {
            _lastRepoDir = dir;
            try
            {
                var remoteSlug = RepoSlug.FromRemoteUrl(await GitRunner.GetRemoteUrlAsync(dir));
                if (remoteSlug is not null)
                {
                    RepoSlugBox.Text = remoteSlug;
                }
                var currentBranch = await GitRunner.GetCurrentBranchAsync(dir);
                if (currentBranch.Length > 0)
                {
                    BranchBox.Text = currentBranch;
                }
            }
        catch
        {
            // 非 Git 目录
        }
            if (manifest is not null && PluginVersion.TryParse(manifest.Version, out var version))
            {
                VersionBox.Text = UpdateExistingCheck.IsChecked == true ? manifest.Version : version.Bump(VersionBump.Patch).Format();
            }
            if (string.IsNullOrWhiteSpace(SdkBox.Text) || !File.Exists(SdkBox.Text))
            {
                SdkBox.Text = DetectSdkPath(dir) ?? "";
            }
        }
    }

    private static string? DetectSdkPath(string repoDir)
    {
        var dir = new DirectoryInfo(repoDir);
        for (var i = 0; i < 3 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Glimpseon", "sdk", "Glimpseon.Sdk", "Glimpseon.Sdk.csproj");
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
            var sibling = Path.Combine(dir.FullName, "sdk", "Glimpseon.Sdk", "Glimpseon.Sdk.csproj");
            if (File.Exists(sibling))
            {
                return Path.GetFullPath(sibling);
            }
        }
        return null;
    }

    private async void OnBrowseRepo(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
        {
            return;
        }
        var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择插件仓库目录",
            AllowMultiple = false,
        });
        if (dirs.Count > 0)
        {
            RepoBox.Text = dirs[0].Path.LocalPath;
            await RefreshRepoInfoAsync();
        }
    }

    private async void OnBrowseSdk(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
        {
            return;
        }
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择 Glimpseon.Sdk.csproj",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("C# 项目") { Patterns = ["*.csproj"] }],
        });
        if (files.Count > 0)
        {
            SdkBox.Text = files[0].Path.LocalPath;
        }
    }

    private void OnBumpPatch(object? sender, RoutedEventArgs e) => Bump(VersionBump.Patch);

    private void OnBumpMinor(object? sender, RoutedEventArgs e) => Bump(VersionBump.Minor);

    private void OnBumpMajor(object? sender, RoutedEventArgs e) => Bump(VersionBump.Major);

    private void Bump(VersionBump bump)
    {
        var baseText = _manifest?.Version ?? VersionBox.Text ?? "";
        if (!string.IsNullOrWhiteSpace(VersionBox.Text) && PluginVersion.TryParse(VersionBox.Text, out var typed)
            && _manifest is not null && PluginVersion.TryParse(_manifest.Version, out var current) && typed.CompareTo(current) > 0)
        {
            baseText = VersionBox.Text!;
        }
        if (PluginVersion.TryParse(baseText, out var version))
        {
            VersionBox.Text = version.Bump(bump).Format();
        }
        else
        {
            VersionBox.Text = "1.0.0";
        }
    }

    private void OnUpdateExistingChanged(object? sender, RoutedEventArgs e)
    {
        if (_manifest is null)
        {
            return;
        }
        if (UpdateExistingCheck.IsChecked == true)
        {
            VersionBox.Text = _manifest.Version;
        }
        else if (PluginVersion.TryParse(_manifest.Version, out var version))
        {
            VersionBox.Text = version.Bump(VersionBump.Patch).Format();
        }
    }

    private async void OnReadCredential(object? sender, RoutedEventArgs e)
    {
        ReadCredBtn.IsEnabled = false;
        try
        {
            var token = await TokenProvider.TryGetGitCredentialTokenAsync();
            if (!string.IsNullOrEmpty(token))
            {
                TokenBox.Text = token;
                TokenHintText.Text = "已读取本机 Git 凭据（仅本次会话）";
            }
            else
            {
                TokenHintText.Text = "未找到本机 Git 凭据，可改填环境变量 GITHUB_TOKEN 或手动输入";
            }
        }
        finally
        {
            ReadCredBtn.IsEnabled = true;
        }
    }

    private async Task<string> ResolveTokenAsync()
    {
        var token = (TokenBox.Text ?? "").Trim();
        if (token.Length > 0)
        {
            return token;
        }
        token = (Environment.GetEnvironmentVariable("GITHUB_TOKEN") ?? "").Trim();
        if (token.Length > 0)
        {
            TokenHintText.Text = "已读取环境变量 GITHUB_TOKEN";
            return token;
        }
        token = (await TokenProvider.TryGetGitCredentialTokenAsync() ?? "").Trim();
        if (token.Length > 0)
        {
            TokenBox.Text = token;
            TokenHintText.Text = "已读取本机 Git 凭据（仅本次会话）";
        }
        return token;
    }

    private async void OnPublish(object? sender, RoutedEventArgs e)
    {
        if (_runCts is not null)
        {
            return;
        }
        var repoDir = (RepoBox.Text ?? "").Trim();
        if (repoDir.Length == 0)
        {
            AppendLog(new PublishLog(DateTime.Now, PublishLogLevel.Error, "请先选择插件仓库目录"));
            return;
        }
        NormalizeSlugBox(RepoSlugBox);
        NormalizeSlugBox(IndexRepoBox);
        var token = await ResolveTokenAsync();

        var request = new PublishRequest
        {
            PluginDirectory = repoDir,
            SdkProjectPath = (SdkBox.Text ?? "").Trim(),
            Version = (VersionBox.Text ?? "").Trim(),
            GitHubToken = token,
            RepoSlug = (RepoSlugBox.Text ?? "").Trim(),
            Branch = (BranchBox.Text ?? "").Trim(),
            IndexRepo = string.IsNullOrWhiteSpace(IndexRepoBox.Text) ? "HelloGaoo/Glimpseon-Plugins" : IndexRepoBox.Text!.Trim(),
            IndexBranch = string.IsNullOrWhiteSpace(IndexBranchBox.Text) ? "main" : IndexBranchBox.Text!.Trim(),
            CommitMessage = string.IsNullOrWhiteSpace(CommitMessageBox.Text) ? "SDK更新" : CommitMessageBox.Text!.Trim(),
            ReleaseTitle = (ReleaseTitleBox.Text ?? "").Trim(),
            ReleaseNotes = ReleaseNotesBox.Text ?? "",
            AssetName = (AssetNameBox.Text ?? "").Trim(),
            DryRun = DryRunCheck.IsChecked == true,
            CreateRepoIfMissing = CreateRepoCheck.IsChecked == true,
            AllowExistingVersion = UpdateExistingCheck.IsChecked == true,
            UpdateIndex = UpdateIndexCheck.IsChecked == true,
            PurgeCdn = PurgeCdnCheck.IsChecked == true,
        };

        _runCts = new CancellationTokenSource();
        PublishBtn.IsEnabled = false;
        CancelBtn.IsEnabled = true;
        ProgressBar.Value = 0;
        LogBox.Text = "";
        StatusText.Text = request.DryRun ? "预演中…" : "发布中…";
        var logProgress = new UiProgress<PublishLog>(AppendLog);
        var stepProgress = new UiProgress<PublishProgress>(p =>
        {
            ProgressBar.Value = p.StepIndex;
            StatusText.Text = $"[{p.StepIndex}/{p.StepTotal}] {p.Step}";
        });
        try
        {
            var result = await _service.RunAsync(request, logProgress, stepProgress, _runCts.Token);
            _lastArtifact = result.PackagePath;
            AppendLog(new PublishLog(DateTime.Now, PublishLogLevel.Success,
                result.DryRun
                    ? $"预演完成: {result.PluginId} {result.Version} ({result.PackageSize} 字节, sha256 {result.Sha256})"
                    : $"发布完成: {result.PluginId} {result.Version} -> {result.RepoSlug}"));
            AppendLog(new PublishLog(DateTime.Now, PublishLogLevel.Info, $"插件包: {result.PackagePath}"));
            if (!result.DryRun)
            {
                AppendLog(new PublishLog(DateTime.Now, PublishLogLevel.Info, $"Release: {result.ReleaseUrl}"));
                AppendLog(new PublishLog(DateTime.Now, PublishLogLevel.Info,
                    $"资产上传 {(result.AssetUploaded ? "是" : "否（内容一致）")} | 索引更新 {(result.IndexUpdated ? "是" : "否")} | 索引提交 {result.IndexCommitSha}"));
            }
            StatusText.Text = result.DryRun ? "预演完成" : "发布完成";
        }
        catch (OperationCanceledException)
        {
            AppendLog(new PublishLog(DateTime.Now, PublishLogLevel.Warning, "操作已取消"));
            StatusText.Text = "已取消";
        }
        catch (PublishException ex)
        {
            AppendLog(new PublishLog(DateTime.Now, PublishLogLevel.Error, $"失败 [{ex.Step}]: {ex.Message}"));
            StatusText.Text = $"失败: {ex.Step}";
        }
        catch (Exception ex)
        {
            AppendLog(new PublishLog(DateTime.Now, PublishLogLevel.Error, $"未处理异常: {ex.GetType().Name}: {ex.Message}"));
            StatusText.Text = "失败";
        }
        finally
        {
            PublishBtn.IsEnabled = true;
            CancelBtn.IsEnabled = false;
            _runCts?.Dispose();
            _runCts = null;
            await RefreshRepoInfoAsync();
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        _runCts?.Cancel();
        StatusText.Text = "正在取消…";
    }

    private void OnOpenArtifact(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(_lastArtifact))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastArtifact}\"") { UseShellExecute = true });
                return;
            }
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Glimpseon", "PluginPublisher", "artifacts");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppendLog(new PublishLog(DateTime.Now, PublishLogLevel.Warning, $"打开产物目录失败: {ex.Message}"));
        }
    }

    private void AppendLog(PublishLog entry)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => AppendLog(entry));
            return;
        }
        var level = entry.Level switch
        {
            PublishLogLevel.Step => "步骤",
            PublishLogLevel.Success => "成功",
            PublishLogLevel.Warning => "警告",
            PublishLogLevel.Error => "错误",
            _ => "信息",
        };
        LogBox.Text += $"{entry.Time:HH:mm:ss} [{level}] {entry.Message}\n";
        LogBox.CaretIndex = LogBox.Text?.Length ?? 0;
    }
}
