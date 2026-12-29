using ASimpleMinecraftServer.Models;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ASimpleMinecraftServer.Core;

/// <summary>A dependency one mod declares on another (or on Minecraft).</summary>
public sealed record ModDependency(string ModId, string VersionRange, bool Required, bool Incompatible, string Side);

/// <summary>What a mod JAR says about itself: the mod ids it provides, and what it needs.</summary>
public sealed class ModInfo
{
    public required string FileName { get; init; }
    public required string Name { get; init; }
    public string Version { get; init; } = "Unknown";
    public string Loader { get; init; } = string.Empty;
    public bool Enabled { get; init; } = true;
    public bool IsClientOnly { get; init; }
    public List<string> ModIds { get; } = [];
    /// <summary>Mod ids of libraries bundled inside the JAR (jar-in-jar), which count as installed.</summary>
    public List<string> BundledModIds { get; } = [];
    public List<ModDependency> Dependencies { get; } = [];
}

public enum ModIssueSeverity { Error, Warning }

public sealed record ModIssue(ModIssueSeverity Severity, string Mod, string Problem, string Fix)
{
    public string SeverityText => Severity == ModIssueSeverity.Error ? "Won't start" : "Warning";
}

/// <summary>
/// Checks a server's mods folder the way the mod loader will at start-up: missing required mods,
/// two JARs with the same mod id, incompatible pairs, the wrong Minecraft version or loader, and
/// client-only mods. Reads the JARs only; never changes them.
/// </summary>
public static partial class ModInspector
{
    /// <summary>Ids the loader itself provides, never installed as mods.</summary>
    private static readonly HashSet<string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    { "minecraft", "forge", "neoforge", "java", "fabricloader", "fabric-loader", "mixinextras" };

    /// <summary>Well-known mods that only work on the game client and stop or crash a dedicated server.</summary>
    private static readonly HashSet<string> KnownClientOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "oculus", "iris", "sodium", "rubidium", "embeddium", "magnesium", "optifine", "betterf3",
        "notenoughanimations", "legendarytooltips", "toastcontrol", "fpsreducer", "entity_model_features",
        "entity_texture_features", "dynamiclightsreforged", "skinlayers3d", "presencefootsteps",
        "ambientsounds", "chat_heads", "itemphysiclite", "cherishedworlds", "drippyloadingscreen",
        "fancymenu", "loadingscreens", "mousetweaks", "betterfpsdist", "enhancedvisuals"
    };

    private const long MaxNestedJarBytes = 32 * 1024 * 1024;

    public static IReadOnlyList<ModInfo> ReadFolder(string modsFolder)
    {
        if (!Directory.Exists(modsFolder)) return [];
        return Directory.EnumerateFiles(modsFolder, "*", SearchOption.TopDirectoryOnly)
            .Where(path => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
            .Select(Read)
            .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static ModInfo Read(string path)
    {
        var enabled = path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
        var fileName = Path.GetFileName(path);
        try
        {
            using var archive = ZipFile.OpenRead(path);
            return ReadArchive(archive, fileName, enabled, nested: true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new ModInfo { FileName = fileName, Name = Path.GetFileNameWithoutExtension(enabled ? fileName : fileName[..^9]), Enabled = enabled };
        }
    }

    private static ModInfo ReadArchive(ZipArchive archive, string fileName, bool enabled, bool nested)
    {
        var fallback = Path.GetFileNameWithoutExtension(enabled ? fileName : fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? fileName[..^9] : fileName);
        ModInfo info;
        if (archive.GetEntry("fabric.mod.json") is { } fabric) info = ReadFabric(fabric, fileName, fallback, enabled);
        else if ((archive.GetEntry("META-INF/neoforge.mods.toml") ?? archive.GetEntry("META-INF/mods.toml")) is { } toml)
            info = ReadToml(toml, fileName, fallback, enabled, toml.FullName.Contains("neoforge", StringComparison.OrdinalIgnoreCase) ? "neoforge" : "forge");
        else info = new ModInfo { FileName = fileName, Name = fallback, Enabled = enabled };

        if (nested)
        {
            // Jar-in-jar: Forge/NeoForge use META-INF/jarjar/, Fabric lists META-INF/jars/.
            foreach (var entry in archive.Entries.Where(e =>
                         e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                         (e.FullName.StartsWith("META-INF/jarjar/", StringComparison.OrdinalIgnoreCase) || e.FullName.StartsWith("META-INF/jars/", StringComparison.OrdinalIgnoreCase)) &&
                         e.Length is > 0 and <= MaxNestedJarBytes))
            {
                try
                {
                    using var buffer = new MemoryStream();
                    using (var stream = entry.Open()) stream.CopyTo(buffer);
                    buffer.Position = 0;
                    using var inner = new ZipArchive(buffer, ZipArchiveMode.Read);
                    var bundled = ReadArchive(inner, entry.Name, true, nested: false);
                    info.BundledModIds.AddRange(bundled.ModIds);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException) { }
            }
        }
        return info;
    }

    /// <summary>Reads every [[mods]] and [[dependencies.*]] table of a Forge/NeoForge mods.toml.</summary>
    public static ModInfo ReadToml(Stream stream, string fileName, string fallbackName, bool enabled, string loader)
    {
        string? firstName = null, firstVersion = null;
        var clientSideOnly = false;
        var ids = new List<string>();
        var deps = new List<ModDependency>();
        string section = string.Empty;
        Dictionary<string, string> table = new(StringComparer.OrdinalIgnoreCase);

        void Flush()
        {
            if (section == "mods")
            {
                if (table.TryGetValue("modId", out var id) && id.Length > 0) ids.Add(id);
                if (firstName is null && (table.GetValueOrDefault("displayName") ?? table.GetValueOrDefault("modId")) is { Length: > 0 } n) firstName = n;
                if (firstVersion is null && table.GetValueOrDefault("version") is { Length: > 0 } v && !v.StartsWith("${", StringComparison.Ordinal)) firstVersion = v;
            }
            else if (section == "dependency" && table.TryGetValue("modId", out var depId) && depId.Length > 0)
            {
                var type = table.GetValueOrDefault("type")?.ToLowerInvariant();
                var mandatory = table.GetValueOrDefault("mandatory")?.Equals("true", StringComparison.OrdinalIgnoreCase);
                var required = type is "required" || (type is null && mandatory == true);
                deps.Add(new ModDependency(depId, table.GetValueOrDefault("versionRange") ?? string.Empty, required,
                    type is "incompatible", (table.GetValueOrDefault("side") ?? "BOTH").ToUpperInvariant()));
            }
            table = new(StringComparer.OrdinalIgnoreCase);
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith('['))
            {
                Flush();
                var header = line.Trim('[', ']', ' ');
                section = header == "mods" ? "mods" : header.StartsWith("dependencies.", StringComparison.Ordinal) ? "dependency" : "other";
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (value.StartsWith('"') || value.StartsWith('\''))
            {
                var quote = value[0];
                var end = value.IndexOf(quote, 1);
                value = end > 0 ? value[1..end] : value.Trim(quote);
            }
            else
            {
                var hash = value.IndexOf('#');
                if (hash >= 0) value = value[..hash].Trim();
            }
            if (section.Length == 0 && key == "clientSideOnly" && value.Equals("true", StringComparison.OrdinalIgnoreCase)) clientSideOnly = true;
            table[key] = value;
        }
        Flush();

        var info = new ModInfo { FileName = fileName, Name = firstName ?? fallbackName, Version = firstVersion ?? "Unknown", Loader = loader, Enabled = enabled, IsClientOnly = clientSideOnly };
        info.ModIds.AddRange(ids);
        info.Dependencies.AddRange(deps);
        return info;
    }

    private static ModInfo ReadToml(ZipArchiveEntry entry, string fileName, string fallback, bool enabled, string loader)
    {
        using var stream = entry.Open();
        return ReadToml(stream, fileName, fallback, enabled, loader);
    }

    private static ModInfo ReadFabric(ZipArchiveEntry entry, string fileName, string fallback, bool enabled)
    {
        try
        {
            using var stream = entry.Open();
            return ReadFabric(stream, fileName, fallback, enabled);
        }
        catch (JsonException) { return new ModInfo { FileName = fileName, Name = fallback, Enabled = enabled, Loader = "fabric" }; }
    }

    public static ModInfo ReadFabric(Stream stream, string fileName, string fallback, bool enabled)
    {
        using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = json.RootElement;
        string? Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var info = new ModInfo
        {
            FileName = fileName,
            Name = Text("name") ?? Text("id") ?? fallback,
            Version = Text("version") ?? "Unknown",
            Loader = "fabric",
            Enabled = enabled,
            IsClientOnly = string.Equals(Text("environment"), "client", StringComparison.OrdinalIgnoreCase)
        };
        if (Text("id") is { Length: > 0 } id) info.ModIds.Add(id);
        if (root.TryGetProperty("provides", out var provides) && provides.ValueKind == JsonValueKind.Array)
            info.ModIds.AddRange(provides.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!));

        static string Range(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "*",
            JsonValueKind.Array => string.Join(" || ", value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString())),
            _ => "*"
        };
        if (root.TryGetProperty("depends", out var depends) && depends.ValueKind == JsonValueKind.Object)
            foreach (var dep in depends.EnumerateObject())
                info.Dependencies.Add(new ModDependency(dep.Name, Range(dep.Value), true, false, "BOTH"));
        if (root.TryGetProperty("breaks", out var breaks) && breaks.ValueKind == JsonValueKind.Object)
            foreach (var dep in breaks.EnumerateObject())
                info.Dependencies.Add(new ModDependency(dep.Name, Range(dep.Value), false, true, "BOTH"));
        return info;
    }

    /// <summary>Finds what will stop the server starting (errors) or is likely wrong (warnings).</summary>
    public static IReadOnlyList<ModIssue> Check(IReadOnlyList<ModInfo> mods, string serverType, string minecraftVersion)
    {
        var issues = new List<ModIssue>();
        var enabled = mods.Where(m => m.Enabled).ToList();
        var provided = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in enabled)
            foreach (var id in mod.ModIds.Concat(mod.BundledModIds))
                provided.TryAdd(id, mod);
        // Fabric API used to be called "fabric".
        if (provided.TryGetValue("fabric-api", out var fabricApi)) provided.TryAdd("fabric", fabricApi);
        var disabledIds = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods.Where(m => !m.Enabled)) foreach (var id in mod.ModIds) disabledIds.TryAdd(id, mod);

        foreach (var group in enabled.SelectMany(m => m.ModIds.Distinct(StringComparer.OrdinalIgnoreCase).Select(id => (id, m)))
                     .GroupBy(x => x.id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            var files = group.Select(x => x.m.FileName).ToList();
            issues.Add(new ModIssue(ModIssueSeverity.Error, string.Join(", ", files), $"Mod id '{group.Key}' is in {files.Count} JARs. The loader refuses duplicate mods.", $"Keep the newest one and delete or disable the others."));
        }

        foreach (var mod in enabled)
        {
            if (mod.ModIds.Count == 0)
            {
                if (mod.Loader.Length == 0)
                    issues.Add(new ModIssue(ModIssueSeverity.Warning, mod.FileName, "No mod descriptor found. It may be a library, a plugin, or a broken download.", "If the server fails to start, remove this JAR first."));
                continue;
            }
            if (!PluginService.LoaderFits(serverType, mod.Loader))
                issues.Add(new ModIssue(ModIssueSeverity.Error, mod.Name, $"It's a {LoaderName(mod.Loader)} mod, but this server runs {serverType}.", $"Get the {serverType} version of {mod.Name}, or remove it."));
            if (mod.IsClientOnly)
                issues.Add(new ModIssue(ModIssueSeverity.Error, mod.Name, "Client-only mod: it only works in the game, and stops or crashes a dedicated server.", "Remove it from the server. Players keep it in their own game."));
            else if (mod.ModIds.Any(KnownClientOnly.Contains))
                issues.Add(new ModIssue(ModIssueSeverity.Warning, mod.Name, "Usually a client-only mod (graphics, sound or menus). It does nothing on a server and can crash it.", "Remove it from the server if the server fails to start. Players keep it in their own game."));

            foreach (var dep in mod.Dependencies)
            {
                if (dep.ModId.Equals("minecraft", StringComparison.OrdinalIgnoreCase))
                {
                    if (dep.Required && minecraftVersion.Length > 0 && InRange(minecraftVersion, dep.VersionRange, mod.Loader) == false)
                        issues.Add(new ModIssue(ModIssueSeverity.Error, mod.Name, $"Made for Minecraft {Pretty(dep.VersionRange)}, but this server is {minecraftVersion}.", $"Get the {minecraftVersion} version of {mod.Name}."));
                    continue;
                }
                if (BuiltIn.Contains(dep.ModId)) continue;
                if (dep.Side == "CLIENT") continue;
                if (dep.Incompatible && provided.TryGetValue(dep.ModId, out var clash) && !ReferenceEquals(clash, mod))
                    issues.Add(new ModIssue(ModIssueSeverity.Error, mod.Name, $"Doesn't work together with {clash.Name} ({clash.FileName}).", $"Remove one of the two."));
                else if (dep.Required && !provided.ContainsKey(dep.ModId))
                    issues.Add(disabledIds.TryGetValue(dep.ModId, out var off)
                        ? new ModIssue(ModIssueSeverity.Error, mod.Name, $"Needs '{dep.ModId}', but {off.FileName} is disabled.", $"Enable {off.Name}.")
                        : new ModIssue(ModIssueSeverity.Error, mod.Name, $"Needs the mod '{dep.ModId}'{(string.IsNullOrWhiteSpace(dep.VersionRange) || dep.VersionRange is "*" ? "" : $" ({Pretty(dep.VersionRange)})")}, which isn't installed.", $"Search for '{dep.ModId}' on the Add-ons page and install it."));
            }
        }
        return issues
            .OrderBy(i => i.Severity)
            .ThenBy(i => i.Mod, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string LoaderName(string loader) => loader switch { "fabric" => "Fabric", "forge" => "Forge", "neoforge" => "NeoForge", _ => "different loader's" };

    private static string Pretty(string range) => range.Trim();

    /// <summary>
    /// Whether <paramref name="version"/> is in a Forge (Maven, e.g. "[1.20.1,1.21)") or Fabric
    /// (e.g. ">=1.20 &lt;1.21", "~1.20.1", "1.20.x") range. Null when the range can't be read.
    /// </summary>
    public static bool? InRange(string version, string range, string loader)
    {
        range = range.Trim();
        if (range.Length == 0 || range == "*") return true;
        if (Parse(version) is not { } v) return null;
        if (range.StartsWith('[') || range.StartsWith('(')) return InMavenRange(v, range);
        if (loader != "fabric")
        {
            // A bare Maven version ("1.20.1") is only a recommendation; anything matches.
            return true;
        }
        bool? any = false;
        foreach (var alternative in range.Split("||", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var result = InFabricRange(v, alternative);
            if (result == true) return true;
            if (result is null) any = null;
        }
        return any;
    }

    private static bool? InMavenRange(int[] v, string range)
    {
        var matches = MavenRange().Matches(range);
        if (matches.Count == 0) return null;
        foreach (Match m in matches)
        {
            var lowInclusive = m.Groups[1].Value == "[";
            var low = m.Groups[2].Value.Trim();
            var hasComma = m.Groups[3].Success;
            var high = hasComma ? m.Groups[3].Value.Trim() : low;
            var highInclusive = m.Groups[4].Value == "]";
            if (low.Length > 0)
            {
                if (Parse(low) is not { } l) return null;
                var c = Compare(v, l);
                if (c < 0 || (c == 0 && !lowInclusive)) continue;
            }
            if (high.Length > 0)
            {
                if (Parse(high) is not { } h) return null;
                var c = Compare(v, h);
                if (c > 0 || (c == 0 && !highInclusive)) continue;
            }
            return true;
        }
        return false;
    }

    private static bool? InFabricRange(int[] v, string alternative)
    {
        foreach (var raw in alternative.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = raw.Trim();
            if (part == "*") continue;
            string op = "=";
            foreach (var candidate in new[] { ">=", "<=", ">", "<", "=", "~", "^" })
                if (part.StartsWith(candidate, StringComparison.Ordinal)) { op = candidate; part = part[candidate.Length..]; break; }
            // Ignore pre-release tags such as "1.21-alpha.24.20.a" or "1.20-": compare the numbers.
            var dash = part.IndexOf('-');
            if (dash > 0) part = part[..dash];
            if (part.EndsWith(".x", StringComparison.OrdinalIgnoreCase) || part.EndsWith(".*", StringComparison.Ordinal))
            {
                if (Parse(part[..^2]) is not { } prefix) return null;
                for (var i = 0; i < prefix.Length; i++)
                    if ((i < v.Length ? v[i] : 0) != prefix[i]) return false;
                continue;
            }
            if (Parse(part) is not { } target) return null;
            var c = Compare(v, target);
            var ok = op switch
            {
                ">=" => c >= 0,
                "<=" => c <= 0,
                ">" => c > 0,
                "<" => c < 0,
                "~" => c >= 0 && Compare(v, Bump(target, Math.Min(1, target.Length - 1))) < 0,
                "^" => c >= 0 && Compare(v, Bump(target, 0)) < 0,
                _ => c == 0
            };
            if (!ok) return false;
        }
        return true;
    }

    private static int[] Bump(int[] version, int index)
    {
        var result = version.Take(index + 1).ToArray();
        result[index]++;
        return result;
    }

    private static int[]? Parse(string text)
    {
        var parts = text.Trim().Split('.');
        var numbers = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], out numbers[i])) return null;
        return numbers;
    }

    private static int Compare(int[] a, int[] b)
    {
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : 0;
            var y = i < b.Length ? b[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    [GeneratedRegex(@"([\[\(])\s*([^,\]\)]*)(?:,([^\]\)]*))?\s*([\]\)])")]
    private static partial Regex MavenRange();
}
