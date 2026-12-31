using System.Globalization;
using System.IO;
using System.Text.Json;

namespace ASimpleMinecraftServer.Core;

/// <summary>Someone who has joined the server, with where they stand on it.</summary>
public sealed record KnownPlayer(string Name, string Uuid, DateTime? LastSeen, bool Online, bool Operator, bool Whitelisted, bool Banned)
{
    public string Status => Online ? "Online" : Banned ? "Banned" : "Offline";
    public string LastSeenText => Online ? "Now" : LastSeen is { } seen ? Ago(DateTime.Now - seen) : "—";
    public string Roles => string.Join(", ", new[] { Operator ? "Operator" : null, Whitelisted ? "Whitelisted" : null, Banned ? "Banned" : null }.OfType<string>());
    public override string ToString() => Name;

    private static string Ago(TimeSpan span) =>
        span.TotalMinutes < 1 ? "Just now"
        : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min ago"
        : span.TotalDays < 1 ? $"{(int)span.TotalHours} h ago"
        : span.TotalDays < 60 ? $"{(int)span.TotalDays} days ago"
        : DateTime.Now.Add(-span).ToString("yyyy-MM-dd");
}

/// <summary>
/// Everyone who has ever joined a server, from its own files: usercache.json (names), the world's
/// playerdata (who has played, and when they were last saved), and the ops, whitelist and ban lists.
/// </summary>
public static class KnownPlayers
{
    public static IReadOnlyList<KnownPlayer> Read(string serverFolder, IEnumerable<string> online)
    {
        var onlineNames = new HashSet<string>(online, StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);       // uuid → name
        var cacheSeen = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);  // uuid → login, from usercache

        foreach (var entry in ReadArray(Path.Combine(serverFolder, "usercache.json")))
        {
            if (Str(entry, "uuid") is not { } uuid || Str(entry, "name") is not { } name) continue;
            names.TryAdd(uuid, name);
            // Minecraft caches a name for a month from the player's last login.
            if (Str(entry, "expiresOn") is { } expires && DateTime.TryParseExact(expires, "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until))
                cacheSeen[uuid] = until.AddMonths(-1);
        }

        var saved = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);     // uuid → playerdata saved
        var playerdata = Path.Combine(serverFolder, LevelName(serverFolder), "playerdata");
        if (Directory.Exists(playerdata))
            foreach (var file in Directory.EnumerateFiles(playerdata, "*.dat"))
            {
                var uuid = Path.GetFileNameWithoutExtension(file);
                if (Guid.TryParse(uuid, out _)) saved[uuid] = File.GetLastWriteTime(file);
            }

        var ops = ListUuids(serverFolder, "ops.json", names);
        var whitelist = ListUuids(serverFolder, "whitelist.json", names);
        var banned = ListUuids(serverFolder, "banned-players.json", names);

        var players = new Dictionary<string, KnownPlayer>(StringComparer.OrdinalIgnoreCase);
        foreach (var uuid in names.Keys.Concat(saved.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = names.TryGetValue(uuid, out var n) ? n : uuid[..Math.Min(8, uuid.Length)] + "…";
            DateTime? seen = saved.TryGetValue(uuid, out var s) ? s : cacheSeen.TryGetValue(uuid, out var c) ? c : null;
            players[uuid] = new KnownPlayer(name, uuid, seen, onlineNames.Contains(name), ops.Contains(uuid), whitelist.Contains(uuid), banned.Contains(uuid));
        }
        // Someone online who isn't in the files yet (first join, not saved).
        foreach (var name in onlineNames.Where(name => !players.Values.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))))
            players[name] = new KnownPlayer(name, string.Empty, DateTime.Now, true, false, false, false);

        return players.Values
            .OrderByDescending(p => p.Online)
            .ThenByDescending(p => p.LastSeen ?? DateTime.MinValue)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static HashSet<string> ListUuids(string serverFolder, string file, Dictionary<string, string> names)
    {
        var uuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in ReadArray(Path.Combine(serverFolder, file)))
        {
            if (Str(entry, "uuid") is not { } uuid) continue;
            uuids.Add(uuid);
            if (Str(entry, "name") is { } name) names.TryAdd(uuid, name);
        }
        return uuids;
    }

    private static string LevelName(string serverFolder)
    {
        var name = PlayerListFiles.ReadProperty(serverFolder, "level-name");
        return string.IsNullOrWhiteSpace(name) ? "world" : name;
    }

    private static string? Str(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static List<JsonElement> ReadArray(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            return json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement.EnumerateArray().Select(e => e.Clone()).ToList() : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }
}
