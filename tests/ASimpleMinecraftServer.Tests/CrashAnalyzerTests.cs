using ASimpleMinecraftServer.Core;
using Xunit;

namespace ASimpleMinecraftServer.Tests;

public class CrashAnalyzerTests
{
    private static CrashFinding Top(string text, int memory = 0) => CrashAnalyzer.Analyze(text, memory)[0];

    [Fact]
    public void Forge_missing_dependency()
    {
        const string log = """
            [main/ERROR] [net.minecraftforge.fml.loading.ModSorter/LOADING]: Missing or unsupported mandatory dependencies:
            	Mod ID: 'geckolib', Requested by: 'alexsmobs', Expected range: '[4.2,)', Actual version: '[MISSING]'
            	Mod ID: 'citadel', Requested by: 'alexsmobs', Expected range: '[2.4.0,)', Actual version: '2.1.4'
            """;
        var findings = CrashAnalyzer.Analyze(log);
        Assert.Contains(findings, f => f.Title == "'alexsmobs' needs 'geckolib'" && f.Explanation.Contains("isn't installed"));
        Assert.Contains(findings, f => f.Title == "'alexsmobs' needs 'citadel'" && f.Explanation.Contains("2.1.4 is installed"));
    }

    [Fact]
    public void Client_only_mod_names_the_suspect_from_stack_frames()
    {
        const string report = """
            ---- Minecraft Crash Report ----
            Description: Mod loading error has occurred

            java.lang.RuntimeException: Attempted to load class net/minecraft/client/gui/screens/Screen for invalid dist DEDICATED_SERVER
            	at TRANSFORMER/minecraft@1.20.1/net.minecraft.server.Main.main(Main.java:10)
            	at TRANSFORMER/fancymenu@3.1.0/de.keksuccino.fancymenu.Foo.init(Foo.java:22)
            	at TRANSFORMER/fancymenu@3.1.0/de.keksuccino.fancymenu.Foo.bar(Foo.java:30)
            	at TRANSFORMER/forge@47.2.0/net.minecraftforge.Bar.baz(Bar.java:1)
            """;
        var top = Top(report);
        Assert.Equal("A client-only mod is on the server", top.Title);
        Assert.Contains("fancymenu", top.Explanation);
        Assert.Equal(["fancymenu"], CrashAnalyzer.Suspects(report));
    }

    [Fact]
    public void Suspected_mods_section_wins()
    {
        const string report = """
            Description: Ticking block entity

            java.lang.NullPointerException: Cannot invoke "Object.toString()" because "x" is null
            	at TRANSFORMER/create@0.5.1.f/com.simibubi.create.Thing.tick(Thing.java:5)

            Suspected Mod:
            	Create (create), Version: 0.5.1.f
            		Issue tracker URL: https://github.com/Creators-of-Create/Create/issues
            		at TRANSFORMER/create@0.5.1.f/com.simibubi.create.Thing.tick(Thing.java:5)

            -- Block entity being ticked --
            Details:
            	Name: create:mechanical_press // com.simibubi.create.PressBlockEntity
            	Block: Block{create:mechanical_press}[facing=north]
            	Block location: World: (120,64,-35), Section: (at 8,0,13 in 7,4,-3; chunk contains blocks 112,-64,-48 to 127,319,-33)
            """;
        var top = Top(report);
        Assert.Equal("Crash while updating a block", top.Title);
        Assert.Contains("create:mechanical_press", top.Explanation);
        Assert.Contains("120,64,-35", top.Explanation);
        Assert.Contains("Create (create)", top.Explanation);
        Assert.Equal("Create (create)", CrashAnalyzer.Suspects(report)[0]);
    }

    [Fact]
    public void Out_of_memory_mentions_the_limit() =>
        Assert.Contains("6 GB", Top("Exception in server tick loop\njava.lang.OutOfMemoryError: Java heap space\n", memory: 6).Explanation);

    [Fact]
    public void Wrong_java_works_out_the_version()
    {
        var top = Top("Error: LinkageError occurred while loading main class net.minecraft.bundler.Main\n\tjava.lang.UnsupportedClassVersionError: net/minecraft/bundler/Main has been compiled by a more recent version of the Java Runtime (class file version 65.0), this version of the Java Runtime only recognizes class file versions up to 52.0");
        Assert.Equal("Needs Java 21", top.Title);
    }

    [Theory]
    [InlineData("**** FAILED TO BIND TO PORT!", "The port is already in use")]
    [InlineData("[ServerMain/WARN]: Failed to load eula.txt\n[ServerMain/INFO]: You need to agree to the EULA in order to run the server. Go to eula.txt for more info.", "EULA not accepted")]
    [InlineData("[Server Watchdog/ERROR]: A single server tick took 60.00 seconds (should be max 0.05)\n[Server Watchdog/ERROR]: Considering it to be crashed, server will forcibly shutdown.", "The server froze (watchdog)")]
    [InlineData("Error: Unable to access jarfile server.jar", "Server JAR not found")]
    public void Start_up_problems(string log, string title) => Assert.Equal(title, Top(log).Title);

    [Fact]
    public void Fabric_missing_and_wrong_version()
    {
        const string log = """
            net.fabricmc.loader.impl.FormattedException: Mod resolution encountered an incompatible mod set!
            A potential solution has been determined:
            	 - Install fabric-api, any version.
            Unmet dependency listing:
            	 - Mod 'Lithium' (lithium) 0.11.2 requires any version of fabric-api, which is missing!
            	 - Mod 'Iris' (iris) 1.7.0 requires version 1.21 of minecraft, but only the wrong version is present: 1.20.1!
            """;
        var findings = CrashAnalyzer.Analyze(log);
        Assert.Contains(findings, f => f.Title.StartsWith("Fabric: Lithium needs another mod"));
        Assert.Contains(findings, f => f.Title.StartsWith("Fabric: Iris needs a different version"));
    }

    [Fact]
    public void Mixin_failure_names_the_mod()
    {
        var top = Top("org.spongepowered.asm.mixin.transformer.throwables.MixinTransformerError: An unexpected critical error was encountered\nCaused by: org.spongepowered.asm.mixin.throwables.MixinApplyError: Mixin [betterend.mixins.common.json:ChunkMixin] from mod betterend failed injection check");
        Assert.Equal("Mod 'betterend' couldn't patch the game", top.Title);
    }

    [Fact]
    public void Paper_plugin_dependency()
    {
        const string log = """
            [12:00:01 ERROR]: Could not load 'plugins/EssentialsX.jar' in folder 'plugins'
            org.bukkit.plugin.UnknownDependencyException: Unknown/missing dependency plugins: [Vault]. Please download and install these plugins to run 'Essentials'.
            """;
        var findings = CrashAnalyzer.Analyze(log);
        Assert.Contains(findings, f => f.Title == "Plugin Essentials is missing Vault");
        Assert.Contains(findings, f => f.Title == "Plugin EssentialsX.jar didn't load");
    }

    [Fact]
    public void Lag_is_counted_and_clean_log_has_nothing()
    {
        var lag = string.Join('\n', Enumerable.Repeat("[Server thread/WARN]: Can't keep up! Is the server overloaded? Running 2500ms or 50 ticks behind", 12));
        var finding = Assert.Single(CrashAnalyzer.Analyze(lag));
        Assert.Equal(FindingSeverity.Warning, finding.Severity);
        Assert.Contains("12 time", finding.Title);
        Assert.Empty(CrashAnalyzer.Analyze("[Server thread/INFO]: Done (12.3s)! For help, type \"help\""));
    }

    [Fact]
    public void Unknown_crash_falls_back_to_description_and_exception()
    {
        var top = Top("---- Minecraft Crash Report ----\nDescription: Exception in server tick loop\n\njava.lang.IllegalStateException: Something odd\n\tat TRANSFORMER/weirdmod@1.0/com.weird.Thing.run(Thing.java:1)\n");
        Assert.Equal("Crash: Exception in server tick loop", top.Title);
        Assert.Contains("IllegalStateException", top.Explanation);
        Assert.Contains("weirdmod", top.Fix);
    }
}
