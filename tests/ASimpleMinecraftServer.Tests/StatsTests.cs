using ASimpleMinecraftServer.Core;
using Xunit;

namespace ASimpleMinecraftServer.Tests;

public class StatsTests
{
    [Theory]
    [InlineData("[12:00:00 INFO]: §6TPS from last 1m, 5m, 15m: §a*20.0, §a19.8, §a19.9", 20.0, null)]
    [InlineData("[12:00:00 INFO]: TPS from last 1m, 5m, 15m: 14.32, 18.0, 19.5", 14.32, null)]
    // Mohist 1.20.1 (seen on a real server)
    [InlineData("[17:00:20 INFO]: TPS from last 5s, 1m, 5m: 20.0, 20.0, 20.0", 20.0, null)]
    [InlineData("[17:00:25 INFO]: Overall: Mean tick time: 3.028 ms. Mean TPS: 20.000", 20.0, 3.028)]
    [InlineData("[12:00:00] [Server thread/INFO] [minecraft/MinecraftServer]: Overall: Mean tick time: 12.345 ms. Mean TPS: 20.000", 20.0, 12.345)]
    [InlineData("[12:00:00] [Server thread/INFO] [minecraft/MinecraftServer]: Overall : Mean tick time: 80.000 ms. Mean TPS: 12.500", 12.5, 80.0)]
    [InlineData("[12:00:00] [Server thread/INFO] [minecraft/MinecraftServer]: Overall: 19.871 TPS (3.817 ms/tick)", 19.871, 3.817)]
    [InlineData("[12:00:00] [Server thread/INFO]: Average time per tick: 3.2ms (Target: 50.0ms)", 20.0, 3.2)]
    [InlineData("[12:00:00] [Server thread/INFO]: Average time per tick: 100.0ms (Target: 50.0ms)", 10.0, 100.0)]
    public void Parses_tps_from_every_server_type(string line, double tps, double? mspt)
    {
        var reading = TpsParser.Parse(line);
        Assert.NotNull(reading);
        Assert.Equal(tps, reading.Value.Tps!.Value, 3);
        if (mspt is null) Assert.Null(reading.Value.Mspt);
        else Assert.Equal(mspt.Value, reading.Value.Mspt!.Value, 3);
    }

    [Fact]
    public void Ignores_ordinary_lines_and_hides_only_replies()
    {
        Assert.Null(TpsParser.Parse("[12:00:00 INFO]: Steve joined the game"));
        Assert.True(TpsParser.IsResponseLine("[Server thread/INFO]: Dim minecraft:overworld (minecraft:overworld): Mean tick time: 1.2 ms. Mean TPS: 20.000"));
        Assert.True(TpsParser.IsResponseLine("[Server thread/INFO]: The game is running normally"));
        Assert.True(TpsParser.IsResponseLine("[Server thread/INFO]: P95: 4.1ms P99: 6.0ms, sample: 100"));
        Assert.False(TpsParser.IsResponseLine("[Server thread/INFO]: <Steve> what's the tps?"));
        Assert.True(TpsParser.IsUnknownCommand("[Server thread/INFO]: Unknown or incomplete command, see below for error"));
    }

    [Theory]
    [InlineData("Paper", "1.21.4", "tps")]
    [InlineData("Mohist", "1.20.1", "forge tps")]
    [InlineData("Youer", "1.21.1", "neoforge tps")]
    [InlineData("Arclight", "1.20.1", "tps")]
    [InlineData("Forge", "1.20.1", "forge tps")]
    [InlineData("NeoForge", "1.21.1", "neoforge tps")]
    [InlineData("Vanilla", "1.20.4", "tick query")]
    [InlineData("Fabric", "1.21", "tick query")]
    [InlineData("Fabric", "26.1", "tick query")]
    [InlineData("Vanilla", "1.20.2", null)]
    [InlineData("Fabric", "1.19.4", null)]
    [InlineData("Custom JAR", "1.21", null)]
    public void Picks_the_command(string type, string version, string? command) =>
        Assert.Equal(command, TpsParser.CommandFor(type, version));

    [Fact]
    public void History_keeps_the_last_30_minutes()
    {
        var history = new StatsHistory();
        for (var i = 0; i < StatsHistory.Capacity + 10; i++)
            history.Add(new StatsSample(DateTimeOffset.Now, 20, 5, i, 1024, 0));
        var samples = history.Snapshot();
        Assert.Equal(StatsHistory.Capacity, samples.Count);
        Assert.Equal(10, samples[0].CpuPercent);
        history.Clear();
        Assert.Empty(history.Snapshot());
    }
}
