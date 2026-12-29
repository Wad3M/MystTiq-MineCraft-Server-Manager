using ASimpleMinecraftServer.Core;
using System.IO;
using System.IO.Compression;
using Xunit;

namespace ASimpleMinecraftServer.Tests;

public class ModInspectorTests
{
    private static string Toml(string id, string name, string mcRange = "[1.20.1,1.21)", string extra = "") => $"""
        modLoader="javafml"
        loaderVersion="[47,)"
        [[mods]]
        modId="{id}"
        version="1.0"
        displayName="{name}"
        [[dependencies.{id}]]
            modId="forge"
            mandatory=true
            versionRange="[47,)"
            side="BOTH"
        [[dependencies.{id}]]
            modId="minecraft"
            mandatory=true
            versionRange="{mcRange}"
            side="BOTH"
        {extra}
        """;

    private static string Dep(string owner, string id, string type = "required", string side = "BOTH") => $"""
        [[dependencies.{owner}]]
            modId="{id}"
            type="{type}"
            versionRange="[1,)"
            side="{side}"
        """;

    [Fact]
    public void Reads_all_mod_ids_and_dependencies()
    {
        using var dir = new TempDir();
        dir.Jar("mods/create.jar", ("META-INF/mods.toml", Toml("create", "Create", extra: Dep("create", "flywheel"))));
        var mod = Assert.Single(ModInspector.ReadFolder(Path.Combine(dir.Path, "mods")));
        Assert.Equal("Create", mod.Name);
        Assert.Equal(["create"], mod.ModIds);
        Assert.Contains(mod.Dependencies, d => d.ModId == "flywheel" && d.Required);
        Assert.Contains(mod.Dependencies, d => d.ModId == "minecraft" && d.VersionRange == "[1.20.1,1.21)");
    }

    [Fact]
    public void Flags_missing_dependency_but_not_bundled_or_client_side_ones()
    {
        using var dir = new TempDir();
        dir.Jar("mods/a.jar", ("META-INF/mods.toml", Toml("alpha", "Alpha", extra: Dep("alpha", "geckolib") + "\n" + Dep("alpha", "bundledlib") + "\n" + Dep("alpha", "clientthing", side: "CLIENT"))));
        // bundledlib ships inside a.jar? No: inside b.jar's jar-in-jar, which still counts.
        var inner = new MemoryStream();
        using (var zip = new ZipArchive(inner, ZipArchiveMode.Create, leaveOpen: true))
        using (var w = new StreamWriter(zip.CreateEntry("META-INF/mods.toml").Open()))
            w.Write("[[mods]]\nmodId=\"bundledlib\"\nversion=\"1\"\n");
        var outer = Path.Combine(dir.Path, "mods", "b.jar");
        using (var zip = ZipFile.Open(outer, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("META-INF/mods.toml").Open())) w.Write(Toml("beta", "Beta"));
            using var s = zip.CreateEntry("META-INF/jarjar/bundledlib-1.jar").Open();
            inner.Position = 0; inner.CopyTo(s);
        }

        var issues = ModInspector.Check(ModInspector.ReadFolder(Path.Combine(dir.Path, "mods")), "Forge", "1.20.1");
        var issue = Assert.Single(issues);
        Assert.Contains("geckolib", issue.Problem);
        Assert.Equal(ModIssueSeverity.Error, issue.Severity);
    }

    [Fact]
    public void Flags_duplicates_wrong_version_disabled_dependency_and_client_only()
    {
        using var dir = new TempDir();
        dir.Jar("mods/jei-1.jar", ("META-INF/mods.toml", Toml("jei", "JEI")));
        dir.Jar("mods/jei-2.jar", ("META-INF/mods.toml", Toml("jei", "JEI")));
        dir.Jar("mods/old.jar", ("META-INF/mods.toml", Toml("oldmod", "Old Mod", "[1.19.2,1.19.3)")));
        dir.Jar("mods/needs.jar", ("META-INF/mods.toml", Toml("needs", "Needs", extra: Dep("needs", "lib"))));
        dir.Jar("mods/lib.jar.disabled", ("META-INF/mods.toml", Toml("lib", "Lib")));
        dir.Jar("mods/oculus.jar", ("META-INF/mods.toml", Toml("oculus", "Oculus")));
        dir.Jar("mods/fabricmod.jar", ("fabric.mod.json", """{"id":"fab","name":"Fab","environment":"*","depends":{"minecraft":"1.20.1"}}"""));

        var issues = ModInspector.Check(ModInspector.ReadFolder(Path.Combine(dir.Path, "mods")), "Forge", "1.20.1");
        Assert.Contains(issues, i => i.Problem.Contains("'jei' is in 2 JARs"));
        Assert.Contains(issues, i => i.Mod == "Old Mod" && i.Problem.Contains("1.19.2"));
        Assert.Contains(issues, i => i.Mod == "Needs" && i.Problem.Contains("disabled"));
        Assert.Contains(issues, i => i.Mod == "Oculus" && i.Severity == ModIssueSeverity.Warning);
        Assert.Contains(issues, i => i.Mod == "Fab" && i.Problem.Contains("Fabric mod"));
        Assert.DoesNotContain(issues, i => i.Mod == "Lib");
    }

    [Fact]
    public void Forge_client_side_only_flag_is_an_error()
    {
        using var dir = new TempDir();
        dir.Jar("mods/c.jar", ("META-INF/mods.toml", "clientSideOnly=true\n" + Toml("shiny", "Shiny")));
        var issue = Assert.Single(ModInspector.Check(ModInspector.ReadFolder(Path.Combine(dir.Path, "mods")), "Forge", "1.20.1"));
        Assert.Contains("Client-only", issue.Problem);
    }

    [Theory]
    [InlineData("1.20.1", "[1.20.1,1.21)", "forge", true)]
    [InlineData("1.21", "[1.20.1,1.21)", "forge", false)]
    [InlineData("1.20", "[1.20.1,1.21)", "forge", false)]
    [InlineData("1.20.1", "[1.20.1]", "forge", true)]
    [InlineData("1.20.2", "[1.20,1.20.1],[1.20.2,)", "forge", true)]
    [InlineData("1.20.1", "1.19.2", "forge", true)]
    [InlineData("1.20.1", ">=1.20 <1.21", "fabric", true)]
    [InlineData("1.21.1", ">=1.20 <1.21", "fabric", false)]
    [InlineData("1.20.4", "~1.20.1", "fabric", true)]
    [InlineData("1.21", "~1.20.1", "fabric", false)]
    [InlineData("1.20.6", "1.20.x", "fabric", true)]
    [InlineData("1.21.1", "1.20.x", "fabric", false)]
    [InlineData("1.21.1", "1.20.1 || 1.21.1", "fabric", true)]
    [InlineData("1.21.1", ">=1.21-", "fabric", true)]
    [InlineData("1.20.1", "*", "fabric", true)]
    public void Reads_version_ranges(string version, string range, string loader, bool expected) =>
        Assert.Equal(expected, ModInspector.InRange(version, range, loader));

    [Fact]
    public void Unreadable_range_is_unknown_not_an_error() =>
        Assert.Null(ModInspector.InRange("1.20.1", "[abc,def)", "forge"));
}
