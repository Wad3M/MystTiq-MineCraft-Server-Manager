using ASimpleMinecraftServer.Core;
using System.IO;
using System.IO.Compression;
using System.Text;
using Xunit;

namespace ASimpleMinecraftServer.Tests;

/// <summary>Writes NBT for tests: compounds are dictionaries, lists are (type, items).</summary>
internal static class NbtWriter
{
    public sealed record ListOf(byte Type, IReadOnlyList<object> Items);

    public static byte[] Gzip(Dictionary<string, object> root)
    {
        using var plain = new MemoryStream();
        using (var w = new BinaryWriter(plain, Encoding.UTF8, leaveOpen: true))
        {
            w.Write((byte)10); Str(w, "");
            Payload(w, root);
        }
        using var packed = new MemoryStream();
        using (var gz = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true)) gz.Write(plain.ToArray());
        return packed.ToArray();
    }

    private static byte TypeOf(object v) => v switch
    {
        sbyte => 1, short => 2, int => 3, long => 4, float => 5, double => 6, string => 8, ListOf => 9, Dictionary<string, object> => 10,
        _ => throw new ArgumentException(v.GetType().Name)
    };

    private static void Str(BinaryWriter w, string s) { var b = Encoding.UTF8.GetBytes(s); BE(w, BitConverter.GetBytes((short)b.Length)); w.Write(b); }
    private static void BE(BinaryWriter w, byte[] b) { if (BitConverter.IsLittleEndian) Array.Reverse(b); w.Write(b); }

    private static void Payload(BinaryWriter w, object v)
    {
        switch (v)
        {
            case sbyte b: w.Write((byte)b); break;
            case short s: BE(w, BitConverter.GetBytes(s)); break;
            case int i: BE(w, BitConverter.GetBytes(i)); break;
            case long l: BE(w, BitConverter.GetBytes(l)); break;
            case float f: BE(w, BitConverter.GetBytes(f)); break;
            case double d: BE(w, BitConverter.GetBytes(d)); break;
            case string s: Str(w, s); break;
            case ListOf list:
                w.Write(list.Type); BE(w, BitConverter.GetBytes(list.Items.Count));
                foreach (var item in list.Items) Payload(w, item);
                break;
            case Dictionary<string, object> c:
                foreach (var (k, value) in c) { w.Write(TypeOf(value)); Str(w, k); Payload(w, value); }
                w.Write((byte)0);
                break;
        }
    }
}

public class InventoryTests
{
    private const string Uuid = "069a79f4-44e9-4726-a5be-fca90e38aaf5";

    private static Dictionary<string, object> OldStack(string id, sbyte count, sbyte slot, Dictionary<string, object>? tag = null)
    {
        var stack = new Dictionary<string, object> { ["id"] = id, ["Count"] = count, ["Slot"] = slot };
        if (tag is not null) stack["tag"] = tag;
        return stack;
    }

    [Fact]
    public void Reads_a_1_20_1_player_with_modded_items_armour_enchantments_and_a_shulker_box()
    {
        using var dir = new TempDir();
        dir.File("server.properties", "level-name=Blake Chaos\n");
        dir.File("usercache.json", $$"""[{"name":"Blake","uuid":"{{Uuid}}","expiresOn":"2027-01-01 00:00:00 +0000"}]""");
        var sword = new Dictionary<string, object>
        {
            ["display"] = new Dictionary<string, object> { ["Name"] = """{"text":"Chaos Blade"}""" },
            ["Enchantments"] = new NbtWriter.ListOf(10, [new Dictionary<string, object> { ["id"] = "minecraft:sharpness", ["lvl"] = (short)5 }])
        };
        var shulker = new Dictionary<string, object>
        {
            ["BlockEntityTag"] = new Dictionary<string, object> { ["Items"] = new NbtWriter.ListOf(10, [OldStack("minecraft:diamond", 64, 0)]) }
        };
        var root = new Dictionary<string, object>
        {
            ["Health"] = 18.5f,
            ["XpLevel"] = 30,
            ["Dimension"] = "minecraft:the_nether",
            ["Pos"] = new NbtWriter.ListOf(6, [10.4, 64.0, -200.7]),
            ["Inventory"] = new NbtWriter.ListOf(10,
            [
                OldStack("minecraft:netherite_sword", 1, 0, sword),
                OldStack("create:wrench", 1, 9),
                OldStack("minecraft:shulker_box", 1, 10, shulker),
                OldStack("minecraft:diamond_chestplate", 1, 102),
                OldStack("minecraft:shield", 1, -106)
            ]),
            ["EnderItems"] = new NbtWriter.ListOf(10, [OldStack("minecraft:elytra", 1, 0)])
        };
        var path = Path.Combine(dir.Path, "Blake Chaos", "playerdata", Uuid + ".dat");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, NbtWriter.Gzip(root));
        dir.File("Blake Chaos/playerdata/not-a-player.dat_old");

        var player = Assert.Single(PlayerInventoryService.ReadAll(dir.Path));
        Assert.Null(player.Error);
        Assert.Equal("Blake", player.Name);
        Assert.Equal(18.5, player.Health, 3);
        Assert.Equal(30, player.XpLevel);
        Assert.Equal("The Nether", player.Dimension);
        Assert.Equal("10, 64, -201", player.Position);

        var blade = Assert.Single(player.Items, i => i.Id == "minecraft:netherite_sword");
        Assert.Equal("Hotbar", blade.Where);
        Assert.Contains("Chaos Blade", blade.Details);
        Assert.Contains("Sharpness 5", blade.Details);
        var wrench = Assert.Single(player.Items, i => i.Id == "create:wrench");
        Assert.Equal("create", wrench.Mod);
        Assert.Equal("Wrench", wrench.Name);
        Assert.Equal("Chestplate", Assert.Single(player.Items, i => i.Id == "minecraft:diamond_chestplate").Where);
        Assert.Equal("Off-hand", Assert.Single(player.Items, i => i.Id == "minecraft:shield").Where);
        Assert.Equal("Ender chest", Assert.Single(player.Items, i => i.Id == "minecraft:elytra").Where);
        var diamonds = Assert.Single(player.Items, i => i.Id == "minecraft:diamond");
        Assert.Equal(64, diamonds.Count);
        Assert.Equal("Inside Shulker Box (Inventory)", diamonds.Where);
    }

    [Fact]
    public void Reads_the_1_21_component_format()
    {
        using var dir = new TempDir();
        var root = new Dictionary<string, object>
        {
            ["Inventory"] = new NbtWriter.ListOf(10,
            [
                new Dictionary<string, object>
                {
                    ["id"] = "minecraft:diamond_pickaxe", ["count"] = 1, ["Slot"] = (sbyte)0,
                    ["components"] = new Dictionary<string, object>
                    {
                        ["minecraft:custom_name"] = new Dictionary<string, object> { ["text"] = "Digger" },
                        ["minecraft:enchantments"] = new Dictionary<string, object> { ["minecraft:efficiency"] = 5 }
                    }
                }
            ]),
            ["equipment"] = new Dictionary<string, object> { ["head"] = new Dictionary<string, object> { ["id"] = "minecraft:turtle_helmet", ["count"] = 1 } }
        };
        var path = Path.Combine(dir.Path, "world", "playerdata", Uuid + ".dat");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, NbtWriter.Gzip(root));

        var player = Assert.Single(PlayerInventoryService.ReadAll(dir.Path));
        Assert.Equal(Uuid, player.Name); // no usercache: falls back to the UUID
        var pick = Assert.Single(player.Items, i => i.Id == "minecraft:diamond_pickaxe");
        Assert.Contains("Digger", pick.Details);
        Assert.Contains("Efficiency 5", pick.Details);
        Assert.Equal("Helmet", Assert.Single(player.Items, i => i.Id == "minecraft:turtle_helmet").Where);
    }

    [Fact]
    public void A_corrupt_file_is_reported_not_thrown()
    {
        using var dir = new TempDir();
        dir.File($"world/playerdata/{Uuid}.dat", "definitely not nbt");
        var player = Assert.Single(PlayerInventoryService.ReadAll(dir.Path));
        Assert.NotNull(player.Error);
    }

    [Fact]
    public void Rejects_impossible_lengths() =>
        Assert.Throws<InvalidDataException>(() => Nbt.Read([10, 0, 0, 7, 0, 1, (byte)'a', 0x7f, 0xff, 0xff, 0xff]));
}
