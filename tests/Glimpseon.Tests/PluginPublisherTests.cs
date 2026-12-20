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

// 发布内核测试
using System.Text.Json.Nodes;
using Glimpseon.PluginPublisher;
using Xunit;

namespace Glimpseon.Tests;

public class PluginPublisherTests
{
    [Theory]
    [InlineData("1.2.3", 1, 2, 3, "1.2.3")]
    [InlineData("2.0", 2, 0, 0, "2.0.0")]
    [InlineData("3", 3, 0, 0, "3.0.0")]
    [InlineData("1.2.3-beta.1", 1, 2, 3, "1.2.3-beta.1")]
    public void Version_ParsesCommonForms(string text, int major, int minor, int patch, string formatted)
    {
        Assert.True(PluginVersion.TryParse(text, out var version));
        Assert.Equal(new PluginVersion(major, minor, patch, 0, text.Contains("-beta") ? "beta.1" : ""), version);
        Assert.Equal(formatted, version.Format());
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1..2")]
    [InlineData("1.2.3.4.5")]
    [InlineData("v1.2.3")]
    public void Version_RejectsInvalid(string text)
    {
        Assert.False(PluginVersion.TryParse(text, out _));
    }

    [Fact]
    public void Version_OrdersAndBumps()
    {
        Assert.True(PluginVersion.TryParse("1.2.0", out var a));
        Assert.True(PluginVersion.TryParse("1.2.1", out var b));
        Assert.True(PluginVersion.TryParse("1.10.0", out var c));
        Assert.True(PluginVersion.TryParse("2.0.0-alpha", out var pre));
        Assert.True(b.CompareTo(a) > 0);
        Assert.True(c.CompareTo(b) > 0);
        Assert.True(pre.CompareTo(c) > 0);
        Assert.True(a.CompareTo(a) == 0);

        Assert.Equal("1.2.1", a.Bump(VersionBump.Patch).Format());
        Assert.Equal("1.3.0", a.Bump(VersionBump.Minor).Format());
        Assert.Equal("2.0.0", a.Bump(VersionBump.Major).Format());
        Assert.Equal("2.0.1", pre.Bump(VersionBump.Patch).Format());
    }

    [Theory]
    [InlineData("https://github.com/HelloGaoo/Glimpseon-Sample", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("https://github.com/HelloGaoo/Glimpseon-Sample.git", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("https://x-access-token:abc@github.com/HelloGaoo/Digit.git", "HelloGaoo/Digit")]
    [InlineData("git@github.com:HelloGaoo/Glimpseon-Earthquake.git", "HelloGaoo/Glimpseon-Earthquake")]
    [InlineData("https://gitlab.com/owner/repo", null)]
    [InlineData("", null)]
    public void RepoSlug_ParsesRemoteUrls(string url, string? expected)
    {
        Assert.Equal(expected, RepoSlug.FromRemoteUrl(url));
    }

    [Theory]
    [InlineData("HelloGaoo/Glimpseon-Sample", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("  HelloGaoo/Glimpseon-Sample  ", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("HelloGaoo/Glimpseon-Sample.git", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("https://github.com/HelloGaoo/Glimpseon-Sample", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("https://github.com/HelloGaoo/Glimpseon-Sample/", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("https://github.com/HelloGaoo/Glimpseon-Sample.git", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("http://github.com/HelloGaoo/Glimpseon-Sample", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("https://www.github.com/HelloGaoo/Glimpseon-Sample", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("https://github.com/HelloGaoo/Glimpseon-Sample/tree/main", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("https://x-access-token:abc@github.com/HelloGaoo/Glimpseon-Sample.git", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("github.com/HelloGaoo/Glimpseon-Sample", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("git@github.com:HelloGaoo/Glimpseon-Sample.git", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("ssh://git@github.com/HelloGaoo/Glimpseon-Sample.git", "HelloGaoo/Glimpseon-Sample")]
    [InlineData("https://gitlab.com/HelloGaoo/Glimpseon-Sample", null)]
    [InlineData("https://github.com/HelloGaoo", null)]
    [InlineData("nope", null)]
    [InlineData("", null)]
    public void RepoSlug_NormalizesSlugAndUrls(string input, string? expected)
    {
        Assert.Equal(expected, RepoSlug.Normalize(input));
        Assert.Equal(expected is not null, RepoSlug.IsValid(input));
        Assert.Equal(expected is not null, RepoSlug.TryNormalize(input, out _));
    }

    [Fact]
    public void RepoSlug_Split_DoesNotTrimNameCharacters()
    {
        Assert.Equal(("HelloGaoo", "Digit"), RepoSlug.Split("HelloGaoo/Digit"));
        Assert.Equal(("HelloGaoo", "repo"), RepoSlug.Split("HelloGaoo/repo.git"));
        Assert.Equal(("HelloGaoo", "Glimpseon-Sample"), RepoSlug.Split("https://github.com/HelloGaoo/Glimpseon-Sample"));
        Assert.True(RepoSlug.IsValid("a/b"));
        Assert.False(RepoSlug.IsValid("nope"));
        Assert.False(RepoSlug.IsValid(""));
    }

    [Fact]
    public void Manifest_ValidateAndVersionRewrite()
    {
        var dir = Path.Combine(Path.GetTempPath(), "publisher-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "manifest.json"), "{\"id\":\"com.example.sample\",\"name\":\"示例插件\",\"version\":\"1.0.0\",\"apiVersion\":2,\"entrance\":\"Plugin.dll\"}");
            var (info, errors) = ManifestService.Load(dir);
            Assert.Empty(errors);
            Assert.NotNull(info);
            Assert.Equal("com.example.sample", info!.Id);
            Assert.Equal(2, info.ApiVersion);

            ManifestService.WriteVersion(dir, "1.2.3");
            var (updated, errors2) = ManifestService.Load(dir);
            Assert.Empty(errors2);
            Assert.Equal("1.2.3", updated!.Version);

            File.WriteAllText(Path.Combine(dir, "manifest.json"), "{\"id\":\"Bad Id\",\"name\":\"x\",\"version\":\"1\",\"apiVersion\":1}");
            var (_, badErrors) = ManifestService.Load(dir);
            Assert.Contains(badErrors, e => e.Contains("apiVersion"));
            Assert.Contains(badErrors, e => e.Contains("id"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Index_BuildUpdated_AddsPreservesAndMigratesRepo()
    {
        var root = JsonNode.Parse("""
        {
          "name": "Glimpseon 插件索引",
          "apiVersion": 1,
          "updatedAt": "2026-01-01T00:00:00Z",
          "plugins": [
            {
              "id": "com.hellogaaoo.earthquake",
              "name": "地震预警",
              "tags": ["教学"],
              "repo": "HelloGaoo/Glimpseon-Earthquake",
              "branch": "main",
              "manifestPath": "manifest.json",
              "homepage": "https://github.com/HelloGaoo/Glimpseon-Earthquake",
              "latest": { "version": "1.0.0", "apiVersion": 1, "asset": "old.gplugin", "downloadUrl": "https://old", "sha256": "00", "publishedAt": "2026-01-01T00:00:00Z" },
              "readmeUrl": "https://raw.githubusercontent.com/HelloGaoo/Glimpseon-Earthquake/main/README.md"
            }
          ]
        }
        """)!.AsObject();
        var manifest = new PluginManifestInfo { Id = "com.hellogaaoo.earthquake", Name = "地震预警", ApiVersion = 2, Version = "1.1.0", Readme = "README.md" };
        var updated = IndexService.BuildUpdatedIndex(root, manifest, "HelloGaoo/Glimpseon-Earthquake", "main", "1.1.0", "com.hellogaaoo.earthquake.gplugin", "abc", "https://dl", new DateTime(2026, 12, 20, 8, 26, 22, DateTimeKind.Utc));
        var entry = IndexService.FindEntry(updated, manifest.Id)!;
        Assert.Equal("1.1.0", entry.Version);
        Assert.Equal("2", entry.ApiVersion);
        Assert.Equal("https://dl", entry.DownloadUrl);
        Assert.Equal("abc", entry.Sha256);
        var json = updated["plugins"]!.AsArray()[0]!.AsObject();
        Assert.Equal("地震预警", json["name"]!.GetValue<string>());
        Assert.Contains("教学", json["tags"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("2026-12-20T08:26:22Z", updated["updatedAt"]!.GetValue<string>());

        // 新增条目
        var added = IndexService.BuildUpdatedIndex(updated, new PluginManifestInfo { Id = "com.example.sample", Name = "示例", ApiVersion = 2, Readme = "README.md" },
            "HelloGaoo/Glimpseon-Sample", "main", "1.0.0", "com.example.sample.gplugin", "def", "https://dl2", new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc));
        var sample = added["plugins"]!.AsArray().OfType<JsonObject>().First(p => p["id"]!.GetValue<string>() == "com.example.sample");
        Assert.Equal("https://github.com/HelloGaoo/Glimpseon-Sample", sample["homepage"]!.GetValue<string>());
        Assert.Equal("def", sample["latest"]!["sha256"]!.GetValue<string>());

        // 仓库迁移
        var migrated = IndexService.BuildUpdatedIndex(added, manifest, "HelloGaoo/Glimpseon-New", "main", "1.2.0", "x.gplugin", "999", "https://dl3", new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc));
        var moved = migrated["plugins"]!.AsArray().OfType<JsonObject>().First(p => p["id"]!.GetValue<string>() == manifest.Id);
        Assert.Equal("HelloGaoo/Glimpseon-New", moved["repo"]!.GetValue<string>());
        Assert.Equal("https://github.com/HelloGaoo/Glimpseon-New", moved["homepage"]!.GetValue<string>());
        Assert.Equal("https://raw.githubusercontent.com/HelloGaoo/Glimpseon-New/main/README.md", moved["readmeUrl"]!.GetValue<string>());
    }

    [Fact]
    public void Index_RepoChangeFillsMissingReadmeUrl()
    {
        var root = JsonNode.Parse("""
        {
          "name": "Glimpseon 插件索引",
          "apiVersion": 1,
          "plugins": [
            {
              "id": "com.example.sample",
              "repo": "HelloGaoo/Glimpseon",
              "branch": "main",
              "manifestPath": "app-1.0.0/examples/PluginSample/manifest.json",
              "homepage": "https://github.com/HelloGaoo/Glimpseon",
              "latest": { "version": "1.1.0", "apiVersion": 2, "asset": "com.example.sample.gplugin", "downloadUrl": "https://old", "sha256": "00", "publishedAt": "2026-01-01T00:00:00Z" }
            }
          ]
        }
        """)!.AsObject();
        var manifest = new PluginManifestInfo { Id = "com.example.sample", Name = "示例插件", ApiVersion = 2, Version = "1.1.0", Readme = "README.md" };
        var updated = IndexService.BuildUpdatedIndex(root, manifest, "HelloGaoo/Glimpseon-Sample", "main", "1.1.0", "com.example.sample.gplugin", "abc", "https://dl", new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc));
        var entry = updated["plugins"]!.AsArray()[0]!.AsObject();
        Assert.Equal("HelloGaoo/Glimpseon-Sample", entry["repo"]!.GetValue<string>());
        Assert.Equal("manifest.json", entry["manifestPath"]!.GetValue<string>());
        Assert.Equal("https://github.com/HelloGaoo/Glimpseon-Sample", entry["homepage"]!.GetValue<string>());
        Assert.Equal("https://raw.githubusercontent.com/HelloGaoo/Glimpseon-Sample/main/README.md", entry["readmeUrl"]!.GetValue<string>());
    }

    [Fact]
    public void Index_SerializeRoundTrip()
    {
        var root = new JsonObject { ["name"] = "x", ["apiVersion"] = 1, ["plugins"] = new JsonArray() };
        var text = IndexService.SerializeIndex(root);
        var back = JsonNode.Parse(text)!.AsObject();
        Assert.Equal("x", back["name"]!.GetValue<string>());
        Assert.Null(IndexService.FindEntry(back, "none"));
    }
}
