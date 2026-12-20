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
namespace Glimpseon.PluginPublisher;

public enum PublishLogLevel
{
    Info,
    Step,
    Success,
    Warning,
    Error,
}

public sealed record PublishLog(DateTime Time, PublishLogLevel Level, string Message);

public sealed record PublishProgress(int StepIndex, int StepTotal, string Step);

public sealed class PublishRequest
{
    public string PluginDirectory { get; init; } = "";
    public string SdkProjectPath { get; init; } = "";
    public string Version { get; init; } = "";
    public string GitHubToken { get; init; } = "";
    public string RepoSlug { get; init; } = "";
    public string Branch { get; init; } = "main";
    public string IndexRepo { get; init; } = "HelloGaoo/Glimpseon-Plugins";
    public string IndexBranch { get; init; } = "main";
    public string CommitMessage { get; init; } = "SDK更新";
    public string ReleaseTitle { get; init; } = "";
    public string ReleaseNotes { get; init; } = "SDK更新";
    public string AssetName { get; init; } = "";
    public string ArtifactDirectory { get; init; } = "";
    public bool DryRun { get; init; }
    public bool CreateRepoIfMissing { get; init; }
    public bool AllowExistingVersion { get; init; }
    public bool UpdateIndex { get; init; } = true;
    public bool PurgeCdn { get; init; } = true;
}

public sealed class PublishResult
{
    public bool DryRun { get; init; }
    public string PluginId { get; init; } = "";
    public string PluginName { get; init; } = "";
    public string Version { get; init; } = "";
    public string RepoSlug { get; init; } = "";
    public string Tag { get; init; } = "";
    public string PackagePath { get; init; } = "";
    public string AssetName { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public long PackageSize { get; init; }
    public string ReleaseUrl { get; init; } = "";
    public string DownloadUrl { get; init; } = "";
    public bool RepoCreated { get; init; }
    public bool ReleaseCreated { get; init; }
    public bool AssetUploaded { get; init; }
    public bool IndexUpdated { get; init; }
    public string IndexCommitSha { get; init; } = "";
    public List<string> Warnings { get; init; } = [];
}

public sealed class PublishException : Exception
{
    public string Step { get; }

    public PublishException(string step, string message, Exception? inner = null) : base(message, inner)
    {
        Step = step;
    }
}

public sealed record PluginManifestInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public int ApiVersion { get; init; }
    public string Entrance { get; init; } = "";
    public string Readme { get; init; } = "";
    public string Icon { get; init; } = "";
    public string Description { get; init; } = "";
    public string Homepage { get; init; } = "";
    public string Author { get; init; } = "";
}
