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
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Glimpseon.PluginPublisher;

public sealed record PackageResult(
    string PackagePath,
    string AssetName,
    string Sha256,
    long Size,
    string Version,
    PluginManifestInfo Manifest);

public static class PackagingService
{
    private const string HostAssembly = "GlimpseonMain";
    private const string SdkAssembly = "Glimpseon.Sdk";

    public static string FindProject(string pluginDir)
    {
        var projects = Directory.EnumerateFiles(pluginDir, "*.csproj", SearchOption.TopDirectoryOnly).ToList();
        if (projects.Count == 0)
        {
            throw new PublishException("校验项目", "仓库根目录未找到 .csproj");
        }
        if (projects.Count > 1)
        {
            throw new PublishException("校验项目", $"仓库根目录存在多个 .csproj: {string.Join(", ", projects.Select(Path.GetFileName))}");
        }
        return projects[0];
    }

    public static void ValidateProject(string pluginDir, string projectPath)
    {
        var text = File.ReadAllText(projectPath, Encoding.UTF8);
        if (text.Contains(HostAssembly, StringComparison.OrdinalIgnoreCase))
        {
            throw new PublishException("校验项目", "插件工程仍引用 GlimpseonMain，请改为引用 Glimpseon.Sdk");
        }
        if (!text.Contains(SdkAssembly, StringComparison.OrdinalIgnoreCase) && !text.Contains("GlimpseonSdkProject", StringComparison.Ordinal))
        {
            throw new PublishException("校验项目", "插件工程未引用 Glimpseon.Sdk");
        }
    }

    public static async Task<PackageResult> BuildAsync(
        string pluginDir,
        string sdkProjectPath,
        string version,
        string artifactDirectory,
        string? assetName,
        Action<PublishLogLevel, string>? log,
        CancellationToken ct = default)
    {
        var (manifest, errors) = ManifestService.Load(pluginDir);
        if (manifest is null || errors.Count > 0)
        {
            throw new PublishException("校验清单", string.Join("；", errors));
        }
        var projectPath = FindProject(pluginDir);
        ValidateProject(pluginDir, projectPath);
        if (!File.Exists(sdkProjectPath))
        {
            throw new PublishException("校验 SDK", $"SDK 工程不存在: {sdkProjectPath}");
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "glimpseon-publisher", Guid.NewGuid().ToString("N"));
        var outDir = Path.Combine(tempRoot, "out");
        var stageDir = Path.Combine(tempRoot, "stage");
        Directory.CreateDirectory(outDir);
        Directory.CreateDirectory(stageDir);
        try
        {
            log?.Invoke(PublishLogLevel.Info, $"构建 {Path.GetFileName(projectPath)} (Release)");
            var buildArgs = new[]
            {
                "build",
                projectPath,
                "-c", "Release",
                "-o", outDir,
                "--nologo",
                "-v", "q",
                $"-p:GlimpseonSdkProject={sdkProjectPath}",
                "-p:DebugType=none",
            };
            var build = await ProcessRunner.RunAsync("dotnet", buildArgs, pluginDir, TimeSpan.FromMinutes(5), null, ct).ConfigureAwait(false);
            if (!build.Ok)
            {
                var reason = build.TimedOut ? "dotnet build 超时" : $"dotnet build 失败 (exit={build.ExitCode})";
                throw new PublishException("构建插件", $"{reason}: {build.Tail()}");
            }

            var entranceName = Path.GetFileName(manifest.Entrance);
            var entranceOut = Path.Combine(outDir, manifest.Entrance.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(entranceOut))
            {
                entranceOut = Directory.EnumerateFiles(outDir, entranceName, SearchOption.AllDirectories).FirstOrDefault() ?? "";
            }
            if (entranceOut.Length == 0 || !File.Exists(entranceOut))
            {
                throw new PublishException("构建插件", $"构建输出缺少入口程序集: {manifest.Entrance}");
            }
            ValidateAssemblyReferences(entranceOut);

            // 覆写版本
            var rawManifest = ManifestService.ReadRaw(pluginDir);
            var stamped = ManifestService.WithVersion(rawManifest, version);
            var manifestJson = ManifestService.SerializeManifest(stamped);
            File.WriteAllText(Path.Combine(stageDir, "manifest.json"), manifestJson, new UTF8Encoding(false));

            // 资源复制
            foreach (var relative in new[] { manifest.Readme, manifest.Icon })
            {
                if (relative.Length == 0 || ManifestService.IsHttpUrl(relative))
                {
                    continue;
                }
                CopyIntoStage(pluginDir, stageDir, relative);
            }
            // 配置模板
            foreach (var optional in new[] { "config.json", "config.schema.json" })
            {
                if (File.Exists(Path.Combine(pluginDir, optional)))
                {
                    CopyIntoStage(pluginDir, stageDir, optional);
                }
            }

            // 产物收集
            foreach (var file in Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(outDir, file).Replace('\\', '/');
                var fileName = Path.GetFileName(file);
                if (fileName.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
                    || fileName.StartsWith(SdkAssembly + ".", StringComparison.OrdinalIgnoreCase)
                    || fileName.StartsWith(HostAssembly, StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (relative.StartsWith("runtimes/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var destination = Path.Combine(stageDir, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, true);
            }

            // 入口复核
            var entranceStage = Path.Combine(stageDir, manifest.Entrance.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(entranceStage))
            {
                var alt = Directory.EnumerateFiles(stageDir, entranceName, SearchOption.AllDirectories).FirstOrDefault();
                if (alt is null)
                {
                    throw new PublishException("构建插件", $"打包目录缺少入口程序集: {manifest.Entrance}");
                }
                var target = Path.Combine(stageDir, manifest.Entrance);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(alt, target, true);
            }

            var entries = Directory.EnumerateFiles(stageDir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(stageDir, f).Replace('\\', '/'))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
            if (!entries.Contains("manifest.json") || !entries.Contains(manifest.Entrance))
            {
                throw new PublishException("打包", "包内缺少 manifest.json 或入口程序集");
            }

            assetName = string.IsNullOrWhiteSpace(assetName) ? $"{manifest.Id}.gplugin" : assetName.Trim();
            Directory.CreateDirectory(artifactDirectory);
            var packagePath = Path.Combine(artifactDirectory, assetName);
            if (File.Exists(packagePath))
            {
                File.Delete(packagePath);
            }
            using (var zip = ZipFile.Open(packagePath, ZipArchiveMode.Create))
            {
                foreach (var entry in entries)
                {
                    zip.CreateEntryFromFile(Path.Combine(stageDir, entry.Replace('/', Path.DirectorySeparatorChar)), entry, CompressionLevel.Optimal);
                }
            }

            var (sha, size) = Sha256File(packagePath);
            ValidatePackage(packagePath, manifest.Entrance, version);
            log?.Invoke(PublishLogLevel.Success, $"打包完成 {assetName} ({size} 字节, sha256 {sha})");

            return new PackageResult(packagePath, assetName, sha, size, version, manifest);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, true);
                }
            }
            catch
            {
                // 清理忽略
            }
        }
    }

    private static void CopyIntoStage(string repoDir, string stageDir, string relative)
    {
        var source = Path.Combine(repoDir, relative.Replace('/', Path.DirectorySeparatorChar));
        var dest = Path.Combine(stageDir, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(source))
        {
            throw new PublishException("打包", $"缺少文件: {relative}");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(source, dest, true);
    }

    // 依赖检查
    public static IReadOnlyList<string> ReadAssemblyReferences(string dllPath)
    {
        using var stream = File.OpenRead(dllPath);
        using var reader = new PEReader(stream);
        if (!reader.HasMetadata)
        {
            throw new PublishException("校验程序集", $"无法读取程序集元数据: {Path.GetFileName(dllPath)}");
        }
        var meta = reader.GetMetadataReader();
        var names = new List<string>();
        foreach (var handle in meta.AssemblyReferences)
        {
            var reference = meta.GetAssemblyReference(handle);
            names.Add(meta.GetString(reference.Name));
        }
        return names;
    }

    private static void ValidateAssemblyReferences(string dllPath)
    {
        var refs = ReadAssemblyReferences(dllPath);
        if (refs.Any(r => string.Equals(r, HostAssembly, StringComparison.OrdinalIgnoreCase)))
        {
            throw new PublishException("校验程序集", "插件仍依赖 GlimpseonMain，未完全迁移到 Glimpseon.Sdk");
        }
        if (!refs.Any(r => string.Equals(r, SdkAssembly, StringComparison.OrdinalIgnoreCase)))
        {
            throw new PublishException("校验程序集", "插件入口未引用 Glimpseon.Sdk");
        }
    }

    public static (string Sha256, long Size) Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return (Convert.ToHexString(hash).ToLowerInvariant(), stream.Length);
    }

    public static string Sha256Bytes(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static void ValidatePackage(string packagePath, string entrance, string version)
    {
        try
        {
            using var zip = ZipFile.OpenRead(packagePath);
            var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
            if (!names.Contains("manifest.json"))
            {
                throw new PublishException("校验包", "包内缺少 manifest.json");
            }
            if (!names.Contains(entrance))
            {
                throw new PublishException("校验包", $"包内缺少入口程序集: {entrance}");
            }
            var manifestEntry = zip.GetEntry("manifest.json")!;
            using var stream = manifestEntry.Open();
            var node = JsonNode.Parse(stream) as JsonObject;
            if (node?["apiVersion"]?.GetValue<int>() != 2 || node["version"]?.GetValue<string>() != version)
            {
                throw new PublishException("校验包", "包内清单版本或 apiVersion 不一致");
            }
        }
        catch (PublishException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new PublishException("校验包", $"插件包无效: {e.Message}");
        }
    }
}
