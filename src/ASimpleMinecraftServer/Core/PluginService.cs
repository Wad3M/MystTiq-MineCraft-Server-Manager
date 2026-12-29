using ASimpleMinecraftServer.Models;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace ASimpleMinecraftServer.Core;

/// <summary>
/// Manages a server's add-on JARs: plugins/ for Paper, Purpur and Folia, mods/ for Fabric, Forge and NeoForge.
/// </summary>
public sealed class PluginService
{
    public string GetPluginFolder(ServerProfile profile, AddonKind? kind = null) =>
        Path.Combine(profile.Folder, AddonKinds.FolderName(kind ?? AddonKinds.For(profile)));

    /// <summary>Add-ons of every kind the server loads (mods and plugins on hybrid servers).</summary>
    public IReadOnlyList<PluginRecord> ListAll(ServerProfile profile) =>
        AddonKinds.KindsFor(profile).SelectMany(kind => List(profile, kind)).ToList();

    public IReadOnlyList<PluginRecord> List(ServerProfile profile, AddonKind? kind = null)
    {
        var folder = GetPluginFolder(profile, kind);
        if (!Directory.Exists(folder)) return Array.Empty<PluginRecord>();

        var records = Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly)
            .Where(path => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                           path.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
            .Select(ReadRecord)
            .OrderByDescending(plugin => plugin.IsEnabled)
            .ThenBy(plugin => plugin.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var group in records.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            foreach (var record in group) { record.IsDuplicate = true; record.RefreshHealth(); }

        return records;
    }

    public PluginRecord Install(ServerProfile profile, string sourcePath, bool overwrite, AddonKind? kind = null)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("The selected plugin file was not found.", sourcePath);
        if (!sourcePath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only plugin JAR files can be installed.");

        var candidate = ReadRecord(sourcePath);
        if (!candidate.IsReadableJar) throw new InvalidDataException("The selected file is not a readable JAR/ZIP archive.");
        EnsureMatchesServer(profile, candidate, "selected JAR", kind);

        var folder = GetPluginFolder(profile, kind);
        Directory.CreateDirectory(folder);
        var destination = Path.Combine(folder, Path.GetFileName(sourcePath));
        if (File.Exists(destination) && !overwrite)
            throw new IOException($"{Path.GetFileName(sourcePath)} is already installed.");
        FileOperationService.CopyFileAtomically(sourcePath, destination, overwrite);
        return ReadRecord(destination);
    }


    public PluginRecord InstallDownloaded(ServerProfile profile, string temporaryPath, string destinationFileName, bool overwrite, AddonKind? kind = null)
    {
        if (!File.Exists(temporaryPath)) throw new FileNotFoundException("The downloaded plugin file was not found.", temporaryPath);
        if (!destinationFileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The catalog download is not a plugin JAR.");
        var candidate = ReadRecord(temporaryPath);
        if (!candidate.IsReadableJar) throw new InvalidDataException("The downloaded file is not a readable JAR/ZIP archive.");
        EnsureMatchesServer(profile, candidate, "downloaded JAR", kind);
        var folder = GetPluginFolder(profile, kind);
        Directory.CreateDirectory(folder);
        var destination = Path.Combine(folder, Path.GetFileName(destinationFileName));
        if (File.Exists(destination) && !overwrite) throw new IOException($"{Path.GetFileName(destination)} is already installed.");
        FileOperationService.CopyFileAtomically(temporaryPath, destination, overwrite);
        return ReadRecord(destination);
    }


    public PluginRecord ReplaceWithDownloaded(ServerProfile profile, PluginRecord installed, string temporaryPath, string destinationFileName)
    {
        if (!File.Exists(temporaryPath)) throw new FileNotFoundException("The downloaded plugin update was not found.", temporaryPath);
        var candidate = ReadRecord(temporaryPath);
        if (!candidate.IsReadableJar) throw new InvalidDataException("The downloaded update is not a readable JAR/ZIP archive.");
        EnsureMatchesServer(profile, candidate, "downloaded update", installed.Kind == AddonKind.None ? null : installed.Kind);

        var folder = Path.GetDirectoryName(installed.FullPath) ?? GetPluginFolder(profile, installed.Kind);
        Directory.CreateDirectory(folder);
        var enabledDestination = Path.Combine(folder, Path.GetFileName(destinationFileName));
        if (!enabledDestination.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The downloaded update is not a plugin JAR.");
        var destination = installed.IsEnabled ? enabledDestination : enabledDestination + ".disabled";
        var backupFolder = Path.Combine(folder, ".asms-update-backups");
        Directory.CreateDirectory(backupFolder);
        var backup = Path.Combine(backupFolder, $"{Path.GetFileName(installed.FullPath)}.{DateTime.Now:yyyyMMdd-HHmmss}.bak");
        File.Copy(installed.FullPath, backup, overwrite: false);

        try
        {
            FileOperationService.CopyFileAtomically(temporaryPath, destination, overwrite: true);
            if (!string.Equals(installed.FullPath, destination, StringComparison.OrdinalIgnoreCase) && File.Exists(installed.FullPath))
                File.Delete(installed.FullPath);
            return ReadRecord(destination);
        }
        catch
        {
            if (File.Exists(backup)) File.Copy(backup, installed.FullPath, overwrite: true);
            throw;
        }
    }

    public PluginRecord SetEnabled(PluginRecord plugin, bool enabled)
    {
        var current = plugin.FullPath;
        var target = enabled
            ? current.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? current[..^9] : current
            : current.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? current : current + ".disabled";

        if (string.Equals(current, target, StringComparison.OrdinalIgnoreCase)) return plugin;
        if (File.Exists(target)) throw new IOException($"Cannot rename the plugin because {Path.GetFileName(target)} already exists.");
        FileOperationService.MoveFileSafely(current, target);
        return ReadRecord(target);
    }

    public void Delete(PluginRecord plugin)
    {
        if (File.Exists(plugin.FullPath)) File.Delete(plugin.FullPath);
    }

    /// <summary>Refuses JARs that are not the right kind of add-on for this server.</summary>
    private static void EnsureMatchesServer(ServerProfile profile, PluginRecord candidate, string what, AddonKind? expected = null)
    {
        var kind = expected ?? AddonKinds.For(profile);
        if (expected is not null && !AddonKinds.KindsFor(profile).Contains(expected.Value)) kind = AddonKind.None;
        if (kind == AddonKind.None)
            throw new InvalidOperationException($"{profile.Type} servers don't support plugins or mods. Use a Paper, Purpur, Folia, Fabric, Forge or NeoForge server.");
        if (kind == AddonKind.Plugin && candidate.Kind != AddonKind.Plugin)
            throw new InvalidDataException(candidate.Kind == AddonKind.Mod
                ? $"The {what} is a {LoaderName(candidate.ModLoader)} mod. This server runs {profile.Type}, which uses plugins."
                : $"The {what} does not contain plugin.yml or paper-plugin.yml.");
        if (kind == AddonKind.Mod && candidate.Kind != AddonKind.Mod)
            throw new InvalidDataException(candidate.Kind == AddonKind.Plugin
                ? $"The {what} is a plugin. This server runs {profile.Type}, which uses mods."
                : $"The {what} isn't a {profile.Type} mod (it has no mod descriptor).");
        if (kind == AddonKind.Mod && !LoaderFits(profile.Type, candidate.ModLoader))
            throw new InvalidDataException($"The {what} is a {LoaderName(candidate.ModLoader)} mod, but this server runs {profile.Type}. Get the {profile.Type} version of the mod.");
        if (candidate.IsClientOnly)
            throw new InvalidDataException($"{candidate.Name} is a client-only mod. It goes in players' game folders, not on the server.");
    }

    /// <summary>Whether a mod made for <paramref name="modLoader"/> runs on this server type. Older NeoForge still reads Forge's mods.toml.</summary>
    public static bool LoaderFits(string serverType, string modLoader) => serverType.ToLowerInvariant() switch
    {
        "fabric" => modLoader == "fabric",
        "forge" => modLoader == "forge",
        "neoforge" => modLoader is "neoforge" or "forge",
        // Hybrids run on Forge (Mohist, Ketting, Magma) or NeoForge (Youer); Arclight has builds of both.
        _ when AddonKinds.IsHybrid(serverType) => modLoader is "forge" or "neoforge",
        _ => false
    };

    private static string LoaderName(string modLoader) => modLoader switch
    {
        "fabric" => "Fabric",
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        _ => "mod-loader"
    };

    private static PluginRecord ReadRecord(string path)
    {
        var enabled = path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
        var logicalFileName = enabled ? Path.GetFileName(path) : Path.GetFileName(path)[..^9];
        var fallbackName = Path.GetFileNameWithoutExtension(logicalFileName);
        var result = ReadMetadata(path);
        var metadata = result.Values;
        var info = new FileInfo(path);

        return new PluginRecord
        {
            Name = metadata.TryGetValue("name", out var name) && !string.IsNullOrWhiteSpace(name) ? name : fallbackName,
            Version = metadata.TryGetValue("version", out var version) ? version : "Unknown",
            ApiVersion = metadata.TryGetValue("api-version", out var api) ? api : "—",
            MainClass = metadata.TryGetValue("main", out var main) ? main : "—",
            Authors = First(metadata, "authors", "author"),
            Dependencies = First(metadata, "depend", "dependencies"),
            SoftDependencies = First(metadata, "softdepend", "soft-dependencies"),
            FileName = Path.GetFileName(path),
            FullPath = path,
            SizeBytes = info.Exists ? info.Length : 0,
            LastModified = info.Exists ? info.LastWriteTime : DateTime.MinValue,
            IsEnabled = enabled,
            HasDescriptor = result.HasDescriptor,
            IsReadableJar = result.IsReadable,
            Kind = result.Kind,
            ModLoader = metadata.TryGetValue("loader", out var loader) ? loader : string.Empty,
            IsClientOnly = metadata.TryGetValue("environment", out var environment) && environment.Equals("client", StringComparison.OrdinalIgnoreCase)
        };
    }

    private static string First(Dictionary<string, string> values, params string[] keys)
    {
        foreach (var key in keys) if (values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)) return value;
        return "—";
    }

    private static MetadataResult ReadMetadata(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var archive = ZipFile.OpenRead(path);
            var fabric = archive.GetEntry("fabric.mod.json");
            if (fabric is not null) return ReadFabricMetadata(fabric, values);
            var neoforge = archive.GetEntry("META-INF/neoforge.mods.toml");
            if (neoforge is not null) return ReadModsToml(neoforge, values, "neoforge");
            var forge = archive.GetEntry("META-INF/mods.toml");
            if (forge is not null) return ReadModsToml(forge, values, "forge");
            var entry = archive.Entries.FirstOrDefault(item =>
                item.FullName.Equals("plugin.yml", StringComparison.OrdinalIgnoreCase) ||
                item.FullName.Equals("paper-plugin.yml", StringComparison.OrdinalIgnoreCase));
            if (entry is null) return new(values, false, true, AddonKind.None);
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string? activeListKey = null;
            while (reader.ReadLine() is { } raw)
            {
                var trimmed = raw.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
                if (trimmed.StartsWith('-') && activeListKey is not null)
                {
                    var item = trimmed[1..].Trim().Trim('"', '\'');
                    if (item.Length > 0) values[activeListKey] = values.TryGetValue(activeListKey, out var old) ? old + ", " + item : item;
                    continue;
                }
                var colon = trimmed.IndexOf(':');
                if (colon <= 0) { activeListKey = null; continue; }
                var key = trimmed[..colon].Trim();
                if (key is not ("name" or "version" or "api-version" or "main" or "author" or "authors" or "depend" or "dependencies" or "softdepend" or "soft-dependencies"))
                { activeListKey = null; continue; }
                var value = trimmed[(colon + 1)..].Trim().Trim('"', '\'', '[', ']');
                if (value.Length > 0) values[key] = value;
                activeListKey = value.Length == 0 ? key : null;
            }
            return new(values, true, true, AddonKind.Plugin);
        }
        catch (InvalidDataException) { return new(values, false, false, AddonKind.None); }
        catch (IOException) { return new(values, false, false, AddonKind.None); }
    }

    /// <summary>Reads the first mod's displayName/modId/version from Forge or NeoForge's mods.toml.</summary>
    private static MetadataResult ReadModsToml(ZipArchiveEntry entry, Dictionary<string, string> values, string loader)
    {
        values["loader"] = loader;
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        string? Value(string line, string key)
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith(key, StringComparison.Ordinal)) return null;
            var rest = trimmed[key.Length..].TrimStart();
            if (!rest.StartsWith('=')) return null;
            var value = rest[1..].Trim();
            var hash = value.IndexOf(" #", StringComparison.Ordinal);
            if (hash >= 0) value = value[..hash].Trim();
            return value.Trim('"', '\'');
        }
        var inMods = false;
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            // Only the first [[mods]] table counts; any later table ends it.
            if (trimmed.StartsWith('[')) { if (inMods) break; inMods = trimmed == "[[mods]]"; continue; }
            if (!inMods) continue;
            if (Value(line, "displayName") is { Length: > 0 } name) values["name"] = name;
            else if (Value(line, "modId") is { Length: > 0 } id && !values.ContainsKey("name")) values["name"] = id;
            else if (Value(line, "version") is { Length: > 0 } version && !version.StartsWith("${", StringComparison.Ordinal)) values["version"] = version;
        }
        return new(values, true, true, AddonKind.Mod);
    }

    private static MetadataResult ReadFabricMetadata(ZipArchiveEntry entry, Dictionary<string, string> values)
    {
        try
        {
            using var stream = entry.Open();
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = json.RootElement;
            string? Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            values["loader"] = "fabric";
            if (Text("name") is { Length: > 0 } name) values["name"] = name;
            else if (Text("id") is { Length: > 0 } id) values["name"] = id;
            if (Text("version") is { Length: > 0 } version) values["version"] = version;
            if (Text("environment") is { Length: > 0 } environment) values["environment"] = environment;
            if (root.TryGetProperty("authors", out var authors) && authors.ValueKind == JsonValueKind.Array)
                values["authors"] = string.Join(", ", authors.EnumerateArray().Select(a => a.ValueKind == JsonValueKind.String ? a.GetString() : a.TryGetProperty("name", out var n) ? n.GetString() : null).Where(a => !string.IsNullOrWhiteSpace(a)));
            if (root.TryGetProperty("depends", out var depends) && depends.ValueKind == JsonValueKind.Object)
                values["depend"] = string.Join(", ", depends.EnumerateObject().Select(d => d.Name).Where(d => d is not ("minecraft" or "java" or "fabricloader")));
            return new(values, true, true, AddonKind.Mod);
        }
        catch (JsonException) { return new(values, false, true, AddonKind.None); }
    }

    private sealed record MetadataResult(Dictionary<string, string> Values, bool HasDescriptor, bool IsReadable, AddonKind Kind);
}
