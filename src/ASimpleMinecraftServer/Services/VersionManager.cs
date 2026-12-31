using System.Text.Json;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace ASimpleMinecraftServer.Services;

/// <summary>A server JAR download plus the checksum its provider publishes (null when the provider publishes none).</summary>
public sealed record ServerDownload(string Url, string? HashAlgorithm, string? Hash);

public sealed class VersionManager(DownloadService downloads)
{
    public static readonly IReadOnlyList<string> SupportedServerTypes =
        ["Vanilla", "Paper", "Purpur", "Folia", "Fabric", "Forge", "NeoForge", "Mohist", "Youer", "Arclight", "Custom JAR"];

    private const string MohistApi = "https://api.mohistmc.com/project";
    private const string ArclightFiles = "https://files.hypoglycemia.icu/v1/files/arclight";

    private const string ForgeMaven = "https://maven.minecraftforge.net/net/minecraftforge/forge";
    private const string NeoForgeMaven = "https://maven.neoforged.net/releases/net/neoforged/neoforge";

    public async Task<IReadOnlyList<string>> GetVersionsAsync(string serverType, CancellationToken cancellationToken = default)
    {
        IEnumerable<string> versions = serverType switch
        {
            "Paper" => await GetPaperMcVersionsAsync("paper", cancellationToken),
            "Folia" => await GetPaperMcVersionsAsync("folia", cancellationToken),
            "Purpur" => await GetPurpurVersionsAsync(cancellationToken),
            "Fabric" => await GetFabricVersionsAsync(cancellationToken),
            "Forge" => (await GetMavenVersionsAsync(ForgeMaven, cancellationToken)).Select(ForgeMinecraftVersion).OfType<string>(),
            "NeoForge" => (await GetMavenVersionsAsync(NeoForgeMaven, cancellationToken)).Select(NeoForgeMinecraftVersion).OfType<string>(),
            "Mohist" => await GetMohistVersionsAsync("mohist", cancellationToken),
            "Youer" => await GetMohistVersionsAsync("youer", cancellationToken),
            "Arclight" => await GetArclightVersionsAsync(cancellationToken),
            "Custom JAR" => [],
            _ => await GetVanillaVersionsAsync(cancellationToken)
        };

        return versions
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(VersionKey)
            .ToList();
    }

    public async Task<ServerDownload> ResolveDownloadAsync(string serverType, string version, CancellationToken cancellationToken = default, string? loaderVersion = null)
    {
        return serverType switch
        {
            "Vanilla" => await ResolveVanillaAsync(version, cancellationToken),
            "Paper" => await ResolvePaperMcAsync("paper", version, cancellationToken),
            "Folia" => await ResolvePaperMcAsync("folia", version, cancellationToken),
            "Purpur" => await ResolvePurpurAsync(version, cancellationToken),
            // Fabric's meta API publishes no checksum for the server launcher; HTTPS is the only protection.
            "Fabric" => new ServerDownload(await ResolveFabricAsync(version, loaderVersion, cancellationToken), null, null),
            "Forge" => await ResolveForgeAsync(version, loaderVersion, cancellationToken),
            "NeoForge" => await ResolveNeoForgeAsync(version, loaderVersion, cancellationToken),
            "Mohist" => await ResolveMohistAsync("mohist", version, cancellationToken),
            "Youer" => await ResolveMohistAsync("youer", version, cancellationToken),
            "Arclight" => await ResolveArclightAsync(version, cancellationToken),
            _ => throw new InvalidOperationException($"No automatic download provider exists for {serverType}.")
        };
    }

    // ---- Hybrids: Mohist and Youer (MohistMC API), Arclight (its file server) ----

    private async Task<IReadOnlyList<string>> GetMohistVersionsAsync(string project, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await downloads.GetStringAsync($"{MohistApi}/{project}/versions", token));
        return ParseMohistVersions(doc.RootElement);
    }

    /// <summary>[{"name":"1.20.1"},…] → the names.</summary>
    public static IReadOnlyList<string> ParseMohistVersions(JsonElement root) =>
        root.ValueKind != JsonValueKind.Array ? [] :
        root.EnumerateArray().Select(v => v.TryGetProperty("name", out var n) ? n.GetString() : null).OfType<string>().Where(v => v.Length > 0).ToList();

    private async Task<ServerDownload> ResolveMohistAsync(string project, string version, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await downloads.GetStringAsync($"{MohistApi}/{project}/{Uri.EscapeDataString(version)}/builds/latest", token));
        return ParseMohistBuild(project, version, doc.RootElement);
    }

    /// <summary>The latest build ({"id":1060,"file_sha256":"…"}) → its download, checked with SHA-256.</summary>
    public static ServerDownload ParseMohistBuild(string project, string version, JsonElement build)
    {
        if (!build.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number)
            throw new InvalidOperationException($"MohistMC has no {project} build for Minecraft {version}.");
        var sha = build.TryGetProperty("file_sha256", out var hash) ? hash.GetString() : null;
        if (sha is null || !Regex.IsMatch(sha, "^[0-9a-fA-F]{64}$"))
            throw new InvalidOperationException($"MohistMC didn't publish a checksum for this {project} build, so it wasn't downloaded.");
        return new ServerDownload($"{MohistApi}/{project}/{Uri.EscapeDataString(version)}/builds/{id.GetInt64()}/download", "SHA256", sha);
    }

    /// <summary>Minecraft versions Arclight has a Forge or NeoForge build for (its Fabric builds are left out).</summary>
    private async Task<IReadOnlyList<string>> GetArclightVersionsAsync(CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await downloads.GetStringAsync($"{ArclightFiles}/minecraft", token));
        var candidates = ArclightEntries(doc.RootElement).Select(e => e.Name).ToList();
        var checks = candidates.Select(async version =>
        {
            try { return (await ArclightLoadersAsync(version, token)).Count > 0 ? version : null; }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or JsonException) { return null; }
        });
        return (await Task.WhenAll(checks)).OfType<string>().ToList();
    }

    private async Task<IReadOnlyList<string>> ArclightLoadersAsync(string version, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await downloads.GetStringAsync($"{ArclightFiles}/minecraft/{Uri.EscapeDataString(version)}/loaders", token));
        return ArclightEntries(doc.RootElement).Select(e => e.Name).Where(n => n is "forge" or "neoforge").ToList();
    }

    private async Task<ServerDownload> ResolveArclightAsync(string version, CancellationToken token)
    {
        var loaders = await ArclightLoadersAsync(version, token);
        // NeoForge is where 1.20.2+ modding went; 1.20.1 and older are Forge.
        var loader = loaders.Contains("neoforge") && !loaders.Contains("forge") ? "neoforge"
            : loaders.Contains("neoforge") && ServerVersionAtLeast(version, 1, 20, 2) ? "neoforge"
            : loaders.Contains("forge") ? "forge"
            : throw new InvalidOperationException($"Arclight has no Forge or NeoForge build for Minecraft {version}.");
        foreach (var channel in new[] { "versions-stable", "versions-snapshot" })
        {
            var folder = $"{ArclightFiles}/minecraft/{Uri.EscapeDataString(version)}/loaders/{loader}/{channel}";
            JsonDocument doc;
            try { doc = JsonDocument.Parse(await downloads.GetStringAsync(folder, token)); }
            catch (System.Net.Http.HttpRequestException) { continue; }
            using (doc)
                if (PickArclightBuild(doc.RootElement) is { } build)
                    return new ServerDownload($"{folder}/{Uri.EscapeDataString(build.Name)}", build.Sha1 is null ? null : "SHA1", build.Sha1);
        }
        throw new InvalidOperationException($"Arclight has no {loader} build for Minecraft {version} yet.");
    }

    public sealed record ArclightEntry(string Name, string Type, DateTimeOffset Modified, string? Sha1);

    public static IEnumerable<ArclightEntry> ArclightEntries(JsonElement root)
    {
        if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) yield break;
        foreach (var file in files.EnumerateArray())
        {
            var name = file.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)) continue;
            var type = file.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            var modified = file.TryGetProperty("last-modified", out var m) && DateTimeOffset.TryParse(m.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when) ? when : DateTimeOffset.MinValue;
            // Objects are stored by their SHA-1: ".../v1/objects/<sha1>".
            var permlink = file.TryGetProperty("permlink", out var p) ? p.GetString() : null;
            var sha1 = permlink is not null && Regex.Match(permlink, "/objects/([0-9a-fA-F]{40})$") is { Success: true } s ? s.Groups[1].Value : null;
            yield return new ArclightEntry(name, type, modified, sha1);
        }
    }

    /// <summary>The newest downloadable build in an Arclight versions folder, or null.</summary>
    public static ArclightEntry? PickArclightBuild(JsonElement root) =>
        ArclightEntries(root).Where(e => e.Type == "object").OrderByDescending(e => e.Modified).FirstOrDefault();

    private static bool ServerVersionAtLeast(string version, int major, int minor, int patch)
    {
        var parts = Regex.Matches(version, @"\d+").Select(m => int.Parse(m.Value)).ToArray();
        int Part(int i) => i < parts.Length ? parts[i] : 0;
        return (Part(0), Part(1), Part(2)).CompareTo((major, minor, patch)) >= 0;
    }

    /// <summary>The Minecraft version of a Forge Maven version ("1.20.1-47.3.0" → "1.20.1"), or null for odd old entries.</summary>
    public static string? ForgeMinecraftVersion(string forgeVersion)
    {
        var dash = forgeVersion.IndexOf('-');
        if (dash <= 0) return null;
        var mc = forgeVersion[..dash];
        // Installers older than Minecraft 1.7 don't support --installServer.
        var match = Regex.Match(mc, @"^1\.(\d+)(\.\d+)?$");
        return match.Success && int.Parse(match.Groups[1].Value) >= 7 ? mc : null;
    }

    /// <summary>
    /// The Minecraft version a NeoForge version targets. Older NeoForge numbers drop the leading "1."
    /// ("21.1.72" → 1.21.1, "21.0.10" → 1.21); year-based ones start with it ("26.1.0.5" → 26.1, "26.1.1.2" → 26.1.1).
    /// </summary>
    public static string? NeoForgeMinecraftVersion(string neoForgeVersion)
    {
        var parts = neoForgeVersion.Split('-')[0].Split('.');
        if (parts.Length < 3 || parts.Any(p => !int.TryParse(p, out _))) return null;
        if (parts.Length >= 4) return parts[2] == "0" ? $"{parts[0]}.{parts[1]}" : $"{parts[0]}.{parts[1]}.{parts[2]}";
        // Three-part numbers 20.x–25.x; anything else (e.g. the 47.x builds of the old net.neoforged:forge) isn't this scheme.
        if (int.Parse(parts[0]) is < 20 or > 25) return null;
        return parts[1] == "0" ? $"1.{parts[0]}" : $"1.{parts[0]}.{parts[1]}";
    }

    /// <summary>The newest loader version for a Minecraft version, preferring non-beta releases.</summary>
    public static string? PickLoaderVersion(IEnumerable<string> loaderVersions, string minecraftVersion, Func<string, string?> minecraftOf)
    {
        var matching = loaderVersions.Where(v => minecraftOf(v) == minecraftVersion).ToList();
        static bool IsBeta(string v) => Regex.IsMatch(v, "(alpha|beta|pre|rc)", RegexOptions.IgnoreCase);
        return matching.Where(v => !IsBeta(v)).OrderByDescending(LoaderKey).FirstOrDefault()
               ?? matching.OrderByDescending(LoaderKey).FirstOrDefault();
    }

    private async Task<IReadOnlyList<string>> GetMavenVersionsAsync(string artifactUrl, CancellationToken token)
    {
        var xml = XDocument.Parse(await downloads.GetStringAsync($"{artifactUrl}/maven-metadata.xml", token));
        return xml.Descendants("version").Select(element => element.Value.Trim()).Where(v => v.Length > 0).ToList();
    }

    private async Task<ServerDownload> ResolveForgeAsync(string version, string? pinnedLoader, CancellationToken token)
    {
        string full;
        if (!string.IsNullOrWhiteSpace(pinnedLoader))
            full = pinnedLoader.StartsWith(version + "-", StringComparison.Ordinal) ? pinnedLoader : $"{version}-{pinnedLoader}";
        else
            full = PickLoaderVersion(await GetMavenVersionsAsync(ForgeMaven, token), version, ForgeMinecraftVersion)
                   ?? throw new InvalidOperationException($"No Forge build is available for Minecraft {version}.");
        var escaped = Uri.EscapeDataString(full);
        return await WithMavenSha1Async($"{ForgeMaven}/{escaped}/forge-{escaped}-installer.jar", token);
    }

    private async Task<ServerDownload> ResolveNeoForgeAsync(string version, string? pinnedLoader, CancellationToken token)
    {
        var chosen = !string.IsNullOrWhiteSpace(pinnedLoader)
            ? pinnedLoader
            : PickLoaderVersion(await GetMavenVersionsAsync(NeoForgeMaven, token), version, NeoForgeMinecraftVersion)
              ?? throw new InvalidOperationException($"No NeoForge build is available for Minecraft {version}.");
        var escaped = Uri.EscapeDataString(chosen);
        return await WithMavenSha1Async($"{NeoForgeMaven}/{escaped}/neoforge-{escaped}-installer.jar", token);
    }

    /// <summary>Maven publishes a .sha1 next to each file; the installer is checked against it.</summary>
    private async Task<ServerDownload> WithMavenSha1Async(string url, CancellationToken token)
    {
        var sha1 = (await downloads.GetStringAsync(url + ".sha1", token)).Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (sha1 is null || !Regex.IsMatch(sha1, "^[0-9a-fA-F]{40}$"))
            throw new InvalidOperationException("The installer's published SHA-1 checksum could not be read.");
        return new ServerDownload(url, "SHA1", sha1);
    }

    private static string LoaderKey(string version) =>
        string.Concat(Regex.Matches(version, @"\d+").Select(match => match.Value.PadLeft(8, '0')));

    private async Task<IReadOnlyList<string>> GetVanillaVersionsAsync(CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await downloads.GetStringAsync("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json", token));
        return doc.RootElement.GetProperty("versions").EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() == "release")
            .Select(item => item.GetProperty("id").GetString()!)
            .ToList();
    }

    private async Task<IReadOnlyList<string>> GetPaperMcVersionsAsync(string project, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await downloads.GetStringAsync($"https://fill.papermc.io/v3/projects/{project}", token));
        var list = new List<string>();
        foreach (var group in doc.RootElement.GetProperty("versions").EnumerateObject())
            list.AddRange(group.Value.EnumerateArray().Select(value => value.GetString()!));
        return list;
    }

    private async Task<IReadOnlyList<string>> GetPurpurVersionsAsync(CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await downloads.GetStringAsync("https://api.purpurmc.org/v2/purpur", token));
        return doc.RootElement.GetProperty("versions").EnumerateArray()
            .Select(value => value.GetString()!)
            .ToList();
    }

    private async Task<IReadOnlyList<string>> GetFabricVersionsAsync(CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await downloads.GetStringAsync("https://meta.fabricmc.net/v2/versions/game", token));
        return doc.RootElement.EnumerateArray()
            .Where(item => !item.TryGetProperty("stable", out var stable) || stable.GetBoolean())
            .Select(item => item.GetProperty("version").GetString()!)
            .ToList();
    }

    private async Task<ServerDownload> ResolvePurpurAsync(string version, CancellationToken token)
    {
        // Pin the exact build so the published MD5 matches the file downloaded.
        var escaped = Uri.EscapeDataString(version);
        using var doc = JsonDocument.Parse(await downloads.GetStringAsync($"https://api.purpurmc.org/v2/purpur/{escaped}/latest", token));
        var build = doc.RootElement.GetProperty("build").GetString();
        if (string.IsNullOrWhiteSpace(build)) throw new InvalidOperationException($"No Purpur build is available for Minecraft {version}.");
        var md5 = doc.RootElement.TryGetProperty("md5", out var hash) ? hash.GetString() : null;
        return new ServerDownload($"https://api.purpurmc.org/v2/purpur/{escaped}/{Uri.EscapeDataString(build)}/download", md5 is null ? null : "MD5", md5);
    }

    private async Task<ServerDownload> ResolveVanillaAsync(string version, CancellationToken token)
    {
        using var manifest = JsonDocument.Parse(await downloads.GetStringAsync("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json", token));
        var item = manifest.RootElement.GetProperty("versions").EnumerateArray().FirstOrDefault(value => value.GetProperty("id").GetString() == version);
        if (item.ValueKind == JsonValueKind.Undefined) throw new InvalidOperationException("Vanilla version not found.");
        using var detail = JsonDocument.Parse(await downloads.GetStringAsync(item.GetProperty("url").GetString()!, token));
        if (!detail.RootElement.GetProperty("downloads").TryGetProperty("server", out var server)) throw new InvalidOperationException("This version has no server download.");
        return new ServerDownload(server.GetProperty("url").GetString()!, "SHA1", server.GetProperty("sha1").GetString());
    }

    private async Task<ServerDownload> ResolvePaperMcAsync(string project, string version, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await downloads.GetStringAsync($"https://fill.papermc.io/v3/projects/{project}/versions/{Uri.EscapeDataString(version)}/builds", token));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidOperationException($"No {project} build is available for Minecraft {version}.");

        JsonElement chosen = default;
        foreach (var build in doc.RootElement.EnumerateArray())
        {
            if (build.GetProperty("channel").GetString()?.Equals("STABLE", StringComparison.OrdinalIgnoreCase) == true)
            {
                chosen = build;
                break;
            }
            if (chosen.ValueKind == JsonValueKind.Undefined) chosen = build;
        }
        if (chosen.ValueKind == JsonValueKind.Undefined) throw new InvalidOperationException($"No {project} build is available for Minecraft {version}.");
        var download = chosen.GetProperty("downloads").GetProperty("server:default");
        var sha256 = download.TryGetProperty("checksums", out var checksums) && checksums.TryGetProperty("sha256", out var value) ? value.GetString() : null;
        return new ServerDownload(download.GetProperty("url").GetString()!, sha256 is null ? null : "SHA256", sha256);
    }

    /// <summary>Fabric server launcher URL; uses <paramref name="pinnedLoader"/> when a modpack requires a specific loader.</summary>
    private async Task<string> ResolveFabricAsync(string version, string? pinnedLoader, CancellationToken token)
    {
        using var loaderDoc = JsonDocument.Parse(await downloads.GetStringAsync($"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(version)}", token));
        if (loaderDoc.RootElement.ValueKind != JsonValueKind.Array || loaderDoc.RootElement.GetArrayLength() == 0)
            throw new InvalidOperationException($"No Fabric loader is available for Minecraft {version}.");

        var loaderVersion = pinnedLoader ?? loaderDoc.RootElement[0].GetProperty("loader").GetProperty("version").GetString();
        if (string.IsNullOrWhiteSpace(loaderVersion)) throw new InvalidOperationException("Fabric loader version could not be resolved.");

        using var installerDoc = JsonDocument.Parse(await downloads.GetStringAsync("https://meta.fabricmc.net/v2/versions/installer", token));
        if (installerDoc.RootElement.ValueKind != JsonValueKind.Array || installerDoc.RootElement.GetArrayLength() == 0)
            throw new InvalidOperationException("Fabric installer version could not be resolved.");

        string? installerVersion = null;
        foreach (var installer in installerDoc.RootElement.EnumerateArray())
        {
            if (installer.TryGetProperty("stable", out var stable) && stable.GetBoolean())
            {
                installerVersion = installer.GetProperty("version").GetString();
                break;
            }
            installerVersion ??= installer.GetProperty("version").GetString();
        }
        if (string.IsNullOrWhiteSpace(installerVersion)) throw new InvalidOperationException("Fabric installer version could not be resolved.");

        return $"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(version)}/{Uri.EscapeDataString(loaderVersion)}/{Uri.EscapeDataString(installerVersion)}/server/jar";
    }

    /// <summary>Sort key for versions; always four parts, so 26.3 sorts above 1.21.1.</summary>
    public static long VersionKey(string version)
    {
        var numbers = Regex.Matches(version, @"\d+").Select(match => Math.Min(999, long.Parse(match.Value))).Take(4).ToList();
        while (numbers.Count < 4) numbers.Add(0);
        return numbers.Aggregate(0L, (current, number) => current * 1000 + number);
    }
}
