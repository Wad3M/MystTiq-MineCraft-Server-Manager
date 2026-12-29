using ASimpleMinecraftServer.Core;
using ASimpleMinecraftServer.Models;
using System.IO;
using Xunit;

namespace ASimpleMinecraftServer.Tests;

public class HybridTests
{
    [Theory]
    [InlineData("mohist-1.20.1-905-server.jar", "Mohist", "1.20.1")]
    [InlineData("arclight-forge-1.20.1-1.0.5.jar", "Arclight", "1.20.1")]
    [InlineData("youer-neoforge-1.21.1-1.0.0.jar", "Youer", "1.21.1")]
    [InlineData("ketting-1.20.1-0.3.8.jar", "Ketting", "1.20.1")]
    [InlineData("Magma-1.18.2-40.2.0.jar", "Magma", "1.18.2")]
    public void Detects_hybrid_launchers(string jarName, string type, string version)
    {
        using var dir = new TempDir();
        dir.File(jarName);
        dir.File("mods/.keep");
        dir.File("plugins/.keep");

        var jar = ServerFolderInspector.FindLaunchTarget(dir.Path);
        Assert.Equal(jarName, jar);
        Assert.Equal(type, ServerFolderInspector.DetectServerType(dir.Path, jar));
        Assert.Equal(version, ServerFolderInspector.DetectVersion(dir.Path, jar));
    }

    [Fact]
    public void Hybrid_launcher_wins_over_its_forge_libraries()
    {
        using var dir = new TempDir();
        dir.File("mohist-1.20.1-905-server.jar");
        dir.File("libraries/net/minecraftforge/forge/1.20.1-47.2.0/win_args.txt");
        Assert.Equal("mohist-1.20.1-905-server.jar", ServerFolderInspector.FindLaunchTarget(dir.Path));
    }

    [Fact]
    public void Plain_forge_pack_is_still_forge()
    {
        using var dir = new TempDir();
        dir.File("libraries/net/minecraftforge/forge/1.20.1-47.3.0/win_args.txt");
        dir.File("run.bat");
        dir.File("mods/.keep");
        var jar = ServerFolderInspector.FindLaunchTarget(dir.Path);
        Assert.Equal("@libraries/net/minecraftforge/forge/1.20.1-47.3.0/win_args.txt", jar);
        Assert.Equal("Forge", ServerFolderInspector.DetectServerType(dir.Path, jar));
        Assert.Equal("1.20.1", ServerFolderInspector.DetectVersion(dir.Path, jar));
    }

    [Fact]
    public void Installer_jar_is_not_a_launcher()
    {
        using var dir = new TempDir();
        dir.File("mohist-1.20.1-installer.jar");
        Assert.Null(ServerFolderInspector.FindHybridJar(dir.Path));
    }

    [Fact]
    public void Hybrids_load_mods_and_plugins()
    {
        var profile = new ServerProfile { Type = "Mohist" };
        Assert.Equal([AddonKind.Mod, AddonKind.Plugin], AddonKinds.KindsFor(profile));
        Assert.Equal(["forge", "neoforge"], AddonKinds.ModrinthLoaders("Mohist", AddonKind.Mod));
        Assert.Contains("spigot", AddonKinds.ModrinthLoaders("Arclight", AddonKind.Plugin));
        Assert.Equal([AddonKind.Mod], AddonKinds.KindsFor(new ServerProfile { Type = "Forge" }));
        Assert.Empty(AddonKinds.KindsFor(new ServerProfile { Type = "Vanilla" }));
    }

    [Fact]
    public void Hybrid_lists_and_installs_into_both_folders()
    {
        using var dir = new TempDir();
        var profile = new ServerProfile { Type = "Mohist", Version = "1.20.1", Folder = dir.Path };
        dir.Jar("mods/examplemod.jar", ("META-INF/mods.toml", "modLoader=\"javafml\"\n[[mods]]\nmodId=\"examplemod\"\nversion=\"1.0\"\ndisplayName=\"Example Mod\"\n"));
        var pluginSource = dir.Jar("incoming/ExamplePlugin.jar", ("plugin.yml", "name: ExamplePlugin\nversion: 2.0\nmain: x.Y\n"));

        var service = new PluginService();
        var installed = service.Install(profile, pluginSource, overwrite: false, AddonKind.Plugin);
        Assert.Equal(Path.GetFullPath(Path.Combine(dir.Path, "plugins", "ExamplePlugin.jar")), Path.GetFullPath(installed.FullPath));

        var all = service.ListAll(profile);
        Assert.Contains(all, p => p.Kind == AddonKind.Mod);
        Assert.Contains(all, p => p.Kind == AddonKind.Plugin);

        // A plugin can't go into the mods folder.
        Assert.Throws<InvalidDataException>(() => service.Install(profile, pluginSource, overwrite: true, AddonKind.Mod));
    }
}
