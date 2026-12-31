using System.Globalization;
using System.Text.RegularExpressions;

namespace ASimpleMinecraftServer.Core;

/// <summary>One reading of a running server.</summary>
public sealed record StatsSample(DateTimeOffset Time, double? Tps, double? Mspt, double CpuPercent, double MemoryMb, int Players);

/// <summary>
/// Reads TPS (ticks per second; 20 is perfect) and MSPT (milliseconds per tick; under 50 keeps
/// up) from the server's own commands: "tps" on Paper, Purpur, Spigot and hybrids, "forge tps",
/// "neoforge tps", and "tick query" on Vanilla and Fabric 1.20.3+.
/// </summary>
public static partial class TpsParser
{
    /// <summary>The command that reports TPS on this server type, or null if it has none.</summary>
    public static string? CommandFor(string serverType, string minecraftVersion)
    {
        var type = serverType.ToLowerInvariant();
        // Forge-based hybrids answer Forge's command too, which also gives MSPT.
        if (type is "forge" or "mohist" or "ketting" or "magma") return "forge tps";
        if (type is "neoforge" or "youer") return "neoforge tps";
        if (type is "paper" or "purpur" or "folia" or "paper/spigot" || Models.AddonKinds.IsHybrid(serverType)) return "tps";
        if (type is "vanilla" or "fabric") return SupportsTickQuery(minecraftVersion) ? "tick query" : null;
        return null;
    }

    /// <summary>"tick query" arrived in 1.20.3 (and every year-numbered version after 1.21).</summary>
    public static bool SupportsTickQuery(string version)
    {
        var parts = version.Split('.', '-');
        if (parts.Length < 2 || !int.TryParse(parts[0], out var major) || !int.TryParse(parts[1], out var minor)) return false;
        if (major > 1) return true;
        if (minor != 20) return minor > 20;
        return parts.Length > 2 && int.TryParse(parts[2], out var patch) && patch >= 3;
    }

    /// <summary>A TPS/MSPT reading from one console line, or null.</summary>
    public static (double? Tps, double? Mspt)? Parse(string line)
    {
        line = ColourCode().Replace(line, string.Empty).Replace("*", string.Empty);
        if (PaperTps().Match(line) is { Success: true } paper) return (Number(paper.Groups[1].Value), null);
        if (ForgeOverall().Match(line) is { Success: true } forge) return (Number(forge.Groups[2].Value), Number(forge.Groups[1].Value));
        if (NeoForgeOverall().Match(line) is { Success: true } neo) return (Number(neo.Groups[1].Value), Number(neo.Groups[2].Value));
        if (TickQuery().Match(line) is { Success: true } tick && Number(tick.Groups[1].Value) is { } mspt)
            return (Math.Min(20, 1000 / Math.Max(mspt, 50)), mspt);
        return null;
    }

    /// <summary>Lines the TPS commands print, hidden from the console while MystTiq is asking.</summary>
    public static bool IsResponseLine(string line) =>
        Parse(line) is not null
        || line.Contains("Mean tick time", StringComparison.Ordinal)
        || line.Contains(" TPS (", StringComparison.Ordinal)
        || line.Contains("The game is running normally", StringComparison.Ordinal)
        || line.Contains("Target tick rate", StringComparison.Ordinal)
        || line.Contains("Percentiles", StringComparison.Ordinal)
        || PercentileLine().IsMatch(line)
        || line.Contains("Current Memory Usage", StringComparison.Ordinal);

    /// <summary>The server didn't know the command (an older version or another server type).</summary>
    public static bool IsUnknownCommand(string line) =>
        line.Contains("Unknown or incomplete command", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Unknown command", StringComparison.OrdinalIgnoreCase)
        || line.Contains("<--[HERE]", StringComparison.Ordinal);

    private static double? Number(string text) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    [GeneratedRegex(@"§[0-9a-fk-orx]|\x1b\[[0-9;]*m", RegexOptions.IgnoreCase)] private static partial Regex ColourCode();
    [GeneratedRegex(@"TPS from last [^:]+:\s*(\d+(?:[.,]\d+)?)")] private static partial Regex PaperTps();
    [GeneratedRegex(@"Overall\s*:\s*Mean tick time:\s*(\d+(?:[.,]\d+)?)\s*ms\.?\s*Mean TPS:\s*(\d+(?:[.,]\d+)?)")] private static partial Regex ForgeOverall();
    [GeneratedRegex(@"Overall\s*:\s*(\d+(?:[.,]\d+)?)\s*TPS\s*\((\d+(?:[.,]\d+)?)\s*ms/tick\)")] private static partial Regex NeoForgeOverall();
    [GeneratedRegex(@"Average time per tick:\s*(\d+(?:[.,]\d+)?)\s*ms")] private static partial Regex TickQuery();
    [GeneratedRegex(@"P(50|95|99):\s*[\d.,]+\s*ms")] private static partial Regex PercentileLine();
}

/// <summary>The last 30 minutes of readings for one server, newest last.</summary>
public sealed class StatsHistory
{
    public const int Capacity = 120; // 120 × 15 s = 30 minutes
    private readonly Queue<StatsSample> _samples = new();
    private readonly object _lock = new();

    public void Add(StatsSample sample)
    {
        lock (_lock)
        {
            _samples.Enqueue(sample);
            while (_samples.Count > Capacity) _samples.Dequeue();
        }
    }

    public IReadOnlyList<StatsSample> Snapshot() { lock (_lock) return _samples.ToArray(); }

    public void Clear() { lock (_lock) _samples.Clear(); }
}
