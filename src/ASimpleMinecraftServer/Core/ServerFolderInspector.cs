using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ASimpleMinecraftServer.Core;

/// <summary>
/// Works out what an existing server folder contains (server JAR, server type, Minecraft version)
/// when it is added with Add Existing Server. Reads files only; never changes the folder.
/// </summary>
public static partial class ServerFolderInspector
{
    /// <summary>
    /// The server JAR to launch: server.jar if present, otherwise a JAR whose name names a
    /// known server, otherwise the first JAR. Returns "server.jar" when the folder has none.
    /// </summary>
    public static string FindServerJar(string folder)
    {
        var jars = Directory.EnumerateFiles(folder, "*.jar", SearchOption.TopDirectoryOnly)
            .Select(path => Path.GetFileName(path)!)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return jars.FirstOrDefault(name => name.Equals("server.jar", StringComparison.OrdinalIgnoreCase))
               ?? jars.FirstOrDefault(name => KnownServerJar().IsMatch(name))
               ?? jars.FirstOrDefault()
               ?? "server.jar";
    }

    /// <summary>
    /// The launcher JAR of a hybrid server (Mohist, Arclight, Youer, Ketting, Magma), which runs
    /// Forge mods and Bukkit plugins together. Null when the folder has none.
    /// </summary>
    public static string? FindHybridJar(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        return Directory.EnumerateFiles(folder, "*.jar", SearchOption.TopDirectoryOnly)
            .Select(path => Path.GetFileName(path)!)
            .Where(name => HybridJar().IsMatch(name) && !name.Contains("installer", StringComparison.OrdinalIgnoreCase))
            // The newest file wins when an update left the old launcher behind.
            .OrderByDescending(name => File.GetLastWriteTimeUtc(Path.Combine(folder, name)))
            .ThenByDescending(name => name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>What Add Existing Server launches: a hybrid JAR, then a Forge/NeoForge install, then the server JAR.</summary>
    public static string FindLaunchTarget(string folder) =>
        FindHybridJar(folder) ?? FindForgeLaunchTarget(folder) ?? FindServerJar(folder);

    /// <summary>
    /// How to start a Forge/NeoForge server installed in <paramref name="folder"/>: the
    /// "@libraries/.../win_args.txt" argument file modern installers write, or the root forge JAR
    /// older ones produce. Null when the folder holds neither.
    /// </summary>
    public static string? FindForgeLaunchTarget(string folder)
    {
        foreach (var relative in new[] { Path.Combine("libraries", "net", "neoforged", "neoforge"), Path.Combine("libraries", "net", "minecraftforge", "forge") })
        {
            var root = Path.Combine(folder, relative);
            if (!Directory.Exists(root)) continue;
            var args = Directory.EnumerateDirectories(root)
                .Select(dir => Path.Combine(dir, "win_args.txt"))
                .Where(File.Exists)
                // The newest install wins (after an update the old version's files are still there).
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ThenByDescending(path => Path.GetFileName(Path.GetDirectoryName(path)), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (args is not null) return "@" + Path.GetRelativePath(folder, args).Replace('\\', '/');
        }
        if (!Directory.Exists(folder)) return null;
        return Directory.EnumerateFiles(folder, "forge-*.jar", SearchOption.TopDirectoryOnly)
            .Select(path => Path.GetFileName(path)!)
            .Where(name => !name.Contains("installer", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(name => name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    public static string DetectServerType(string folder, string jar)
    {
        var name = jar.ToLowerInvariant();
        if (HybridJar().Match(Path.GetFileName(jar)) is { Success: true } hybrid)
            return Models.AddonKinds.HybridTypes.First(type => type.Equals(hybrid.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
        if (name.Contains("neoforged")) return "NeoForge";
        if (name.Contains("minecraftforge") || name.StartsWith("forge-", StringComparison.Ordinal)) return "Forge";
        if (name.Contains("folia")) return "Folia";
        if (name.Contains("purpur")) return "Purpur";
        if (name.Contains("paper")) return "Paper";
        if (name.Contains("fabric")) return "Fabric";
        if (File.Exists(Path.Combine(folder, ".fabric", "server", "fabric-server-launch.properties")) || Directory.Exists(Path.Combine(folder, ".fabric"))) return "Fabric";
        // Hybrids started from a renamed JAR (server.jar) are known by their config files.
        if (Directory.Exists(Path.Combine(folder, "mohist-config"))) return "Mohist";
        if (Directory.Exists(Path.Combine(folder, "youer-config"))) return "Youer";
        if (File.Exists(Path.Combine(folder, "arclight.conf"))) return "Arclight";
        if (File.Exists(Path.Combine(folder, "purpur.yml"))) return "Purpur";
        if (Directory.Exists(Path.Combine(folder, "config")) && File.Exists(Path.Combine(folder, "config", "paper-global.yml"))) return "Paper";
        if (Directory.Exists(Path.Combine(folder, "plugins"))) return "Paper/Spigot";
        return "Vanilla";
    }

    /// <summary>
    /// The Minecraft version, from Paper/Purpur's version_history.json ("... (MC: 1.21.4)") or the
    /// version.json inside a vanilla server JAR. Empty when it can't be told.
    /// </summary>
    public static string DetectVersion(string folder, string jar)
    {
        // Forge: ".../forge/1.20.1-47.3.0/win_args.txt" or "forge-1.20.1-47.3.0.jar"; NeoForge: ".../neoforge/21.1.72/win_args.txt".
        var hybrid = HybridJar().Match(Path.GetFileName(jar));
        if (hybrid.Success && hybrid.Groups[2].Success) return hybrid.Groups[2].Value;
        var forge = ForgeVersionInPath().Match(jar.Replace('\\', '/'));
        if (forge.Success) return forge.Groups[1].Value;
        var neo = NeoForgeVersionInPath().Match(jar.Replace('\\', '/'));
        if (neo.Success && Services.VersionManager.NeoForgeMinecraftVersion(neo.Groups[1].Value) is { } neoMc) return neoMc;

        try
        {
            var history = Path.Combine(folder, "version_history.json");
            if (File.Exists(history))
            {
                using var json = JsonDocument.Parse(File.ReadAllText(history));
                if (json.RootElement.TryGetProperty("currentVersion", out var current) && current.GetString() is { } text
                    && McVersionInText().Match(text) is { Success: true } match)
                    return match.Groups[1].Value;
            }
        }
        catch (JsonException) { }
        catch (IOException) { }

        try
        {
            var jarPath = Path.Combine(folder, jar);
            if (File.Exists(jarPath))
            {
                using var archive = ZipFile.OpenRead(jarPath);
                if (archive.GetEntry("version.json") is { } entry)
                {
                    using var stream = entry.Open();
                    using var json = JsonDocument.Parse(stream);
                    foreach (var key in new[] { "id", "name" })
                        if (json.RootElement.TryGetProperty(key, out var value) && value.GetString() is { Length: > 0 } version
                            && McVersion().IsMatch(version))
                            return version;
                }
            }
        }
        catch (InvalidDataException) { }
        catch (JsonException) { }
        catch (IOException) { }

        return string.Empty;
    }

    // mohist-1.20.1-xxxx-server.jar, arclight-forge-1.20.1-1.0.5.jar, youer-neoforge-1.21.1-....jar, ketting-1.20.1-...jar, magma-1.18.2-...jar
    [GeneratedRegex(@"^(mohist|arclight|youer|ketting|magma)(?:[-_](?:forge|neoforge|server|launcher))?(?:[-_](1\.\d+(?:\.\d+)?))?.*\.jar$", RegexOptions.IgnoreCase)]
    private static partial Regex HybridJar();

    [GeneratedRegex(@"forge[/-](1\.\d+(?:\.\d+)?)-")]
    private static partial Regex ForgeVersionInPath();

    [GeneratedRegex(@"neoforge/([0-9][0-9.]*[0-9](?:-[A-Za-z0-9.]+)?)/")]
    private static partial Regex NeoForgeVersionInPath();

    [GeneratedRegex(@"(paper|purpur|folia|fabric|spigot|minecraft[_-]?server|server)", RegexOptions.IgnoreCase)]
    private static partial Regex KnownServerJar();

    [GeneratedRegex(@"\(MC:\s*([0-9][0-9A-Za-z.\-]*)\)")]
    private static partial Regex McVersionInText();

    [GeneratedRegex(@"^\d+\.\d+(\.\d+)?([-.]?(pre|rc)\d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex McVersion();
}
