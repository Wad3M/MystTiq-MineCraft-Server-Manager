using System.Globalization;
using System.IO;
using System.Text.Json;

namespace ASimpleMinecraftServer.Core;

/// <summary>One item stack a player has, and where it is.</summary>
public sealed record InventoryItem(string Player, string Where, string Id, int Count, string Details)
{
    /// <summary>"Diamond Sword", from "minecraft:diamond_sword".</summary>
    public string Name => FriendlyName(Id);
    /// <summary>The mod an item comes from ("create"); empty for vanilla items.</summary>
    public string Mod => Id.Contains(':') && !Id.StartsWith("minecraft:", StringComparison.Ordinal) ? Id[..Id.IndexOf(':')] : string.Empty;

    public static string FriendlyName(string id)
    {
        var path = id.Contains(':') ? id[(id.IndexOf(':') + 1)..] : id;
        var words = path.Replace('/', ' ').Split('_', ' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }
}

/// <summary>A player's saved state from world/playerdata/&lt;uuid&gt;.dat.</summary>
public sealed class PlayerSnapshot
{
    public required string Uuid { get; init; }
    public required string Name { get; init; }
    public DateTime SavedAt { get; init; }
    public double Health { get; init; }
    public int XpLevel { get; init; }
    public string Dimension { get; init; } = string.Empty;
    public string Position { get; init; } = string.Empty;
    public List<InventoryItem> Items { get; } = [];
    public string? Error { get; init; }

    public string Summary => Error is not null
        ? $"{Name}: {Error}"
        : $"{Name}  •  {Items.Count(i => !i.Where.StartsWith("Inside ", StringComparison.Ordinal))} stacks  •  Health {Health:0.#}  •  Level {XpLevel}  •  {Dimension} {Position}";
    public override string ToString() => Name;
}

/// <summary>
/// Reads players' inventories, armour and ender chests from the world's playerdata files. Works
/// for Vanilla, Paper, Fabric, Forge, NeoForge and hybrids, old (1.20.4 and before) and new item
/// formats. Read-only: the files are never changed.
/// </summary>
public static class PlayerInventoryService
{
    public static string PlayerDataFolder(string serverFolder) =>
        Path.Combine(serverFolder, ReadLevelName(serverFolder), "playerdata");

    public static IReadOnlyList<PlayerSnapshot> ReadAll(string serverFolder)
    {
        var folder = PlayerDataFolder(serverFolder);
        if (!Directory.Exists(folder)) return [];
        var names = ReadUserCache(serverFolder);
        return Directory.EnumerateFiles(folder, "*.dat", SearchOption.TopDirectoryOnly)
            .Where(path => Guid.TryParse(Path.GetFileNameWithoutExtension(path), out _))
            .Select(path => Read(path, names))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static PlayerSnapshot Read(string path, IReadOnlyDictionary<string, string>? names = null)
    {
        var uuid = Path.GetFileNameWithoutExtension(path);
        var name = names is not null && names.TryGetValue(uuid, out var known) ? known : uuid;
        try
        {
            var root = Nbt.ReadFile(path);
            var snapshot = new PlayerSnapshot
            {
                Uuid = uuid,
                Name = name,
                SavedAt = File.GetLastWriteTime(path),
                Health = Number(root.GetValueOrDefault("Health")),
                XpLevel = (int)Number(root.GetValueOrDefault("XpLevel")),
                Dimension = root.GetValueOrDefault("Dimension") is string dim ? InventoryItem.FriendlyName(dim) : string.Empty,
                Position = root.GetValueOrDefault("Pos") is List<object?> { Count: 3 } pos
                    ? string.Join(", ", pos.Select(p => Number(p).ToString("0", CultureInfo.InvariantCulture)))
                    : string.Empty
            };
            if (root.GetValueOrDefault("Inventory") is List<object?> inventory)
                foreach (var stack in inventory.OfType<Dictionary<string, object?>>())
                    AddStack(snapshot, stack, SlotName(Number(stack.GetValueOrDefault("Slot"))));
            if (root.GetValueOrDefault("EnderItems") is List<object?> ender)
                foreach (var stack in ender.OfType<Dictionary<string, object?>>())
                    AddStack(snapshot, stack, "Ender chest");
            // 1.21.5+ moved armour and the off-hand into "equipment".
            if (root.GetValueOrDefault("equipment") is Dictionary<string, object?> equipment)
                foreach (var (slot, value) in equipment)
                    if (value is Dictionary<string, object?> stack) AddStack(snapshot, stack, EquipmentName(slot));
            return snapshot;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or InvalidCastException)
        {
            return new PlayerSnapshot { Uuid = uuid, Name = name, Error = $"couldn't be read ({ex.Message})" };
        }
    }

    private static void AddStack(PlayerSnapshot snapshot, Dictionary<string, object?> stack, string where, bool nested = false)
    {
        if (stack.GetValueOrDefault("id") is not string id || id.Length == 0 || id == "minecraft:air") return;
        // Before 1.20.5: "Count" (byte) and "tag"; after: "count" (int) and "components".
        var count = (int)Number(stack.GetValueOrDefault("count") ?? stack.GetValueOrDefault("Count") ?? 1);
        var details = new List<string>();
        var tag = stack.GetValueOrDefault("tag") as Dictionary<string, object?>;
        var components = stack.GetValueOrDefault("components") as Dictionary<string, object?>;

        // A JSON string before 1.21.5, a text compound ({text:"…"}) after.
        var customName = components?.GetValueOrDefault("minecraft:custom_name") switch
        {
            string text => PlainText(text),
            Dictionary<string, object?> compound => compound.GetValueOrDefault("text") as string,
            _ => (tag?.GetValueOrDefault("display") as Dictionary<string, object?>)?.GetValueOrDefault("Name") is string old ? PlainText(old) : null
        };
        if (customName is { Length: > 0 }) details.Add($"named \"{customName}\"");

        var enchantments = new List<string>();
        // Enchanted books keep theirs in Stored… instead.
        foreach (var key in new[] { "Enchantments", "StoredEnchantments" })
            if (tag?.GetValueOrDefault(key) is List<object?> oldEnchants)
                foreach (var e in oldEnchants.OfType<Dictionary<string, object?>>())
                    if (e.GetValueOrDefault("id") is string eid) enchantments.Add($"{InventoryItem.FriendlyName(eid)} {Number(e.GetValueOrDefault("lvl")):0}");
        foreach (var key in new[] { "minecraft:enchantments", "minecraft:stored_enchantments" })
            if (components?.GetValueOrDefault(key) is Dictionary<string, object?> newEnchants)
            {
                // {levels:{…}, show_in_tooltip} until 1.21.4; just the id → level map after.
                var levels = newEnchants.GetValueOrDefault("levels") as Dictionary<string, object?> ?? newEnchants;
                foreach (var (eid, level) in levels)
                    if (level is not (Dictionary<string, object?> or null) && eid != "show_in_tooltip") enchantments.Add($"{InventoryItem.FriendlyName(eid)} {Number(level):0}");
            }
        if (enchantments.Count > 0) details.Add(string.Join(", ", enchantments));

        // Shulker boxes and other containers carried as items.
        var contents = new List<Dictionary<string, object?>>();
        if ((tag?.GetValueOrDefault("BlockEntityTag") as Dictionary<string, object?>)?.GetValueOrDefault("Items") is List<object?> oldItems)
            contents.AddRange(oldItems.OfType<Dictionary<string, object?>>());
        if (components?.GetValueOrDefault("minecraft:container") is List<object?> newItems)
            contents.AddRange(newItems.OfType<Dictionary<string, object?>>().Select(slot => slot.GetValueOrDefault("item") as Dictionary<string, object?>).OfType<Dictionary<string, object?>>());
        if (contents.Count > 0) details.Add($"holds {contents.Count} stack(s)");

        snapshot.Items.Add(new InventoryItem(snapshot.Name, where, id, count, string.Join("; ", details)));
        if (!nested)
            foreach (var inner in contents) AddStack(snapshot, inner, $"Inside {InventoryItem.FriendlyName(id)} ({where})", nested: true);
    }

    /// <summary>Slot numbers of the player inventory before 1.21.5.</summary>
    public static string SlotName(double slot) => slot switch
    {
        >= 0 and <= 8 => "Hotbar",
        >= 9 and <= 35 => "Inventory",
        100 => "Boots",
        101 => "Leggings",
        102 => "Chestplate",
        103 => "Helmet",
        -106 => "Off-hand",
        _ => "Other"
    };

    private static string EquipmentName(string slot) => slot switch
    {
        "head" => "Helmet",
        "chest" => "Chestplate",
        "legs" => "Leggings",
        "feet" => "Boots",
        "offhand" => "Off-hand",
        _ => InventoryItem.FriendlyName(slot)
    };

    /// <summary>Custom names are JSON text ({"text":"Excalibur"}) before 1.21.5; this gets the words.</summary>
    private static string PlainText(string value)
    {
        if (!value.TrimStart().StartsWith('{') && !value.TrimStart().StartsWith('"')) return value;
        try
        {
            using var json = JsonDocument.Parse(value);
            return Collect(json.RootElement);
        }
        catch (JsonException) { return value; }

        static string Collect(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.String => e.GetString() ?? string.Empty,
            JsonValueKind.Array => string.Concat(e.EnumerateArray().Select(Collect)),
            JsonValueKind.Object => (e.TryGetProperty("text", out var t) ? Collect(t) : string.Empty) + (e.TryGetProperty("extra", out var x) ? Collect(x) : string.Empty),
            _ => string.Empty
        };
    }

    private static double Number(object? value) => value switch
    {
        sbyte b => b,
        short s => s,
        int i => i,
        long l => l,
        float f => f,
        double d => d,
        _ => 0
    };

    private static Dictionary<string, string> ReadUserCache(string serverFolder)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(serverFolder, "usercache.json");
        try
        {
            if (!File.Exists(path)) return names;
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            if (json.RootElement.ValueKind != JsonValueKind.Array) return names;
            foreach (var entry in json.RootElement.EnumerateArray())
                if (entry.TryGetProperty("uuid", out var uuid) && entry.TryGetProperty("name", out var name) && uuid.GetString() is { } u && name.GetString() is { } n)
                    names.TryAdd(u, n);
        }
        catch (Exception ex) when (ex is JsonException or IOException) { }
        return names;
    }

    private static string ReadLevelName(string serverFolder)
    {
        var properties = Path.Combine(serverFolder, "server.properties");
        if (!File.Exists(properties)) return "world";
        var line = File.ReadLines(properties).FirstOrDefault(l => l.StartsWith("level-name=", StringComparison.OrdinalIgnoreCase));
        var name = line?.Split('=', 2)[1].Trim();
        return string.IsNullOrWhiteSpace(name) ? "world" : name;
    }
}
