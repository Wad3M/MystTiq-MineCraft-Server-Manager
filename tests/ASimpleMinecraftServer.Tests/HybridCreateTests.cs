using ASimpleMinecraftServer.Core;
using ASimpleMinecraftServer.Services;
using System.Text.Json;
using Xunit;

namespace ASimpleMinecraftServer.Tests;

/// <summary>Built from real api.mohistmc.com and Arclight file-server responses.</summary>
public class HybridCreateTests
{
    [Fact]
    public void Reads_mohist_versions_and_latest_build()
    {
        using var versions = JsonDocument.Parse("""[{"name":"1.20.1"},{"name":"1.21.1"},{"name":"1.7.10"}]""");
        Assert.Equal(["1.20.1", "1.21.1", "1.7.10"], VersionManager.ParseMohistVersions(versions.RootElement));

        using var build = JsonDocument.Parse("""{"id":1060,"file_sha256":"136a7f82f1108bfaaec89b3fd04f6197962dad10833d0826a18877737d67d64f","build_date":"2026-12-23T20:30:07Z","loader":{"forge_version":"47.4.32"}}""");
        var download = VersionManager.ParseMohistBuild("mohist", "1.20.1", build.RootElement);
        Assert.Equal("https://api.mohistmc.com/project/mohist/1.20.1/builds/1060/download", download.Url);
        Assert.Equal("SHA256", download.HashAlgorithm);
        Assert.Equal("136a7f82f1108bfaaec89b3fd04f6197962dad10833d0826a18877737d67d64f", download.Hash);
    }

    [Fact]
    public void Refuses_a_mohist_build_without_a_checksum()
    {
        using var build = JsonDocument.Parse("""{"id":5}""");
        Assert.Throws<InvalidOperationException>(() => VersionManager.ParseMohistBuild("mohist", "1.20.1", build.RootElement));
        using var missing = JsonDocument.Parse("""{"timestamp":"x","status":404,"error":"Not Found"}""");
        Assert.Throws<InvalidOperationException>(() => VersionManager.ParseMohistBuild("mohist", "9.9", missing.RootElement));
    }

    [Fact]
    public void Picks_the_newest_arclight_build_with_its_sha1()
    {
        using var folder = JsonDocument.Parse("""
            {"files":[
              {"key":"/a/1.0.0-3457560","last-modified":"2024-08-01T10:00:00.000Z","name":"1.0.0-3457560","permlink":"https://files.hypertention.cn/v1/objects/c922324068658f03513c1f9bf4ed199e46867910","type":"object"},
              {"key":"/a/1.0.1-8ec9529","last-modified":"2024-11-02T10:00:00.000Z","name":"1.0.1-8ec9529","permlink":"https://files.hypertention.cn/v1/objects/936be3371821964f06f43264e9256e2bbb5bccf0","type":"object"},
              {"key":"/a/latest","last-modified":"2025-01-01T10:00:00.000Z","name":"latest","type":"link"}
            ]}
            """);
        var build = VersionManager.PickArclightBuild(folder.RootElement);
        Assert.NotNull(build);
        Assert.Equal("1.0.1-8ec9529", build.Name);
        Assert.Equal("936be3371821964f06f43264e9256e2bbb5bccf0", build.Sha1);
    }

    [Theory]
    [InlineData("26.3", "1.21.1")]
    [InlineData("1.21.11", "1.21.4")]
    [InlineData("1.21", "1.20.6")]
    [InlineData("26.1.2", "26.1")]
    public void Newer_versions_sort_higher(string newer, string older) =>
        Assert.True(VersionManager.VersionKey(newer) > VersionManager.VersionKey(older));

    [Fact]
    public void Hybrids_can_be_created()
    {
        foreach (var type in new[] { "Mohist", "Youer", "Arclight" })
            Assert.Contains(type, VersionManager.SupportedServerTypes);
    }

    [Theory]
    [InlineData("mohist-config", "Mohist")]
    [InlineData("youer-config", "Youer")]
    public void Renamed_hybrid_jar_is_recognised_by_its_config(string folder, string type)
    {
        using var dir = new TempDir();
        dir.File("server.jar");
        dir.File($"{folder}/.keep");
        dir.File("plugins/.keep");
        Assert.Equal(type, ServerFolderInspector.DetectServerType(dir.Path, "server.jar"));
    }

    [Fact]
    public void Renamed_arclight_jar_is_recognised()
    {
        using var dir = new TempDir();
        dir.File("server.jar");
        dir.File("arclight.conf");
        Assert.Equal("Arclight", ServerFolderInspector.DetectServerType(dir.Path, "server.jar"));
    }
}
