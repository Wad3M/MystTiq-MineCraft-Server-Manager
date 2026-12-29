namespace ASimpleMinecraftServer.Models;

/// <summary>What kind of add-ons a server runs: Bukkit-style plugins, Fabric/Forge/NeoForge mods, or none.</summary>
public enum AddonKind { None, Plugin, Mod }

public static class AddonKinds
{
    /// <summary>Hybrid servers (Forge or NeoForge with Bukkit plugin support) that load mods and plugins side by side.</summary>
    public static readonly IReadOnlyList<string> HybridTypes = ["Mohist", "Arclight", "Youer", "Ketting", "Magma"];

    public static bool IsHybrid(string? serverType) =>
        HybridTypes.Contains(serverType ?? string.Empty, StringComparer.OrdinalIgnoreCase);

    /// <summary>The server's main add-on kind; hybrids count as mod servers (their plugins are handled with <see cref="KindsFor"/>).</summary>
    public static AddonKind For(ServerProfile profile) => profile.Type.ToLowerInvariant() switch
    {
        "paper" or "purpur" or "folia" or "paper/spigot" => AddonKind.Plugin,
        "fabric" or "forge" or "neoforge" => AddonKind.Mod,
        _ when IsHybrid(profile.Type) => AddonKind.Mod,
        _ => AddonKind.None
    };

    /// <summary>Every add-on kind the server loads: both for hybrids, otherwise just its main kind (or none).</summary>
    public static IReadOnlyList<AddonKind> KindsFor(ServerProfile profile) =>
        IsHybrid(profile.Type) ? [AddonKind.Mod, AddonKind.Plugin]
        : For(profile) is var kind && kind != AddonKind.None ? [kind] : [];

    /// <summary>Modrinth loader names whose builds can run on this server type (for <paramref name="kind"/> on hybrids).</summary>
    public static string[] ModrinthLoaders(string serverType, AddonKind? kind = null)
    {
        if (IsHybrid(serverType))
            return kind == AddonKind.Plugin ? ["spigot", "bukkit", "paper"] : ["forge", "neoforge"];
        return serverType.ToLowerInvariant() switch
        {
            "fabric" => ["fabric"],
            "forge" => ["forge"],
            "neoforge" => ["neoforge"],
            _ => ["paper", "purpur", "folia", "spigot", "bukkit"]
        };
    }

    public static string FolderName(AddonKind kind) => kind == AddonKind.Mod ? "mods" : "plugins";
    public static string Noun(AddonKind kind) => kind == AddonKind.Mod ? "mod" : "plugin";
}
