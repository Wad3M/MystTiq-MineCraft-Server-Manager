using ASimpleMinecraftServer.Core;
using System.IO;
using Xunit;

namespace ASimpleMinecraftServer.Tests;

public class MotdAndPlayersTests
{
    [Fact]
    public void Reads_an_escaped_motd()
    {
        using var dir = new TempDir();
        dir.File("server.properties", "#Minecraft server properties\nmax-players=20\nmotd=\\u00A7aBlake \\u00A7lChaos\\: 1.20.1\nserver-port=25565\n");
        var motd = Motd.Read(dir.Path);
        Assert.Equal("§aBlake §lChaos: 1.20.1", motd);
        Assert.Equal("Blake Chaos: 1.20.1", Motd.Plain(motd));
    }

    [Fact]
    public void Writing_the_motd_keeps_the_other_lines()
    {
        using var dir = new TempDir();
        dir.File("server.properties", "#comment\nmotd=Old\nserver-port=25570\n");
        Motd.Write(dir.Path, "§6Gold é = fun");
        var lines = File.ReadAllLines(Path.Combine(dir.Path, "server.properties"));
        Assert.Equal(["#comment", @"motd=\u00A76Gold \u00E9 \= fun", "server-port=25570"], lines);
        Assert.Equal("§6Gold é = fun", Motd.Read(dir.Path));
    }

    [Fact]
    public void Missing_motd_is_added_and_default_is_minecrafts()
    {
        using var dir = new TempDir();
        Assert.Equal("A Minecraft Server", Motd.Read(dir.Path));
        dir.File("server.properties", "server-port=1\n");
        Motd.Write(dir.Path, "Hi");
        Assert.Equal("Hi", Motd.Read(dir.Path));
    }

    [Fact]
    public void Formats_colour_and_style_codes()
    {
        var segments = Motd.Format("§aGreen §lBold§r plain");
        Assert.Equal(3, segments.Count);
        Assert.Equal(new MotdSegment("Green ", "#55FF55", false, false, false, false), segments[0]);
        Assert.Equal(new MotdSegment("Bold", "#55FF55", true, false, false, false), segments[1]);
        Assert.Equal(new MotdSegment(" plain", null, false, false, false, false), segments[2]);
    }

    [Fact]
    public void Editable_form_uses_ampersands_only_for_codes()
    {
        Assert.Equal("§aTom & Jerry", Motd.FromEditable("&aTom & Jerry"));
        Assert.Equal("&aTom & Jerry", Motd.ToEditable("§aTom & Jerry"));
    }

    [Fact]
    public void Lists_everyone_who_has_joined_with_their_status()
    {
        using var dir = new TempDir();
        const string alex = "069a79f4-44e9-4726-a5be-fca90e38aaf5", steve = "853c80ef-3c37-49fd-aa49-938b674adae6", ghost = "11111111-2222-3333-4444-555555555555";
        dir.File("server.properties", "level-name=Blake\n");
        dir.File("usercache.json", $$"""[{"name":"Alex","uuid":"{{alex}}","expiresOn":"2027-01-15 10:00:00 +0000"},{"name":"Steve","uuid":"{{steve}}","expiresOn":"2026-12-01 10:00:00 +0000"}]""");
        dir.File("ops.json", $$"""[{"uuid":"{{alex}}","name":"Alex","level":4,"bypassesPlayerLimit":false}]""");
        dir.File("banned-players.json", $$"""[{"uuid":"{{steve}}","name":"Steve","created":"x","source":"Server","expires":"forever","reason":"Griefing"}]""");
        var steveFile = dir.File($"Blake/playerdata/{steve}.dat");
        File.SetLastWriteTime(steveFile, DateTime.Now.AddDays(-3));
        dir.File($"Blake/playerdata/{ghost}.dat");
        dir.File("Blake/playerdata/not-a-uuid.dat");

        var players = KnownPlayers.Read(dir.Path, ["Alex", "NewPerson"]);

        Assert.Equal(4, players.Count);
        var a = Assert.Single(players, p => p.Name == "Alex");
        Assert.True(a.Online); Assert.True(a.Operator); Assert.Equal("Online", a.Status); Assert.Equal("Now", a.LastSeenText);
        var s = Assert.Single(players, p => p.Name == "Steve");
        Assert.False(s.Online); Assert.True(s.Banned); Assert.Equal("Banned", s.Status); Assert.Equal("3 days ago", s.LastSeenText);
        Assert.Single(players, p => p.Uuid == ghost && p.Name == "11111111…" && p.Status == "Offline");
        Assert.Single(players, p => p.Name == "NewPerson" && p.Online);
        Assert.True(players[0].Online && players[1].Online); // online first
    }
}
