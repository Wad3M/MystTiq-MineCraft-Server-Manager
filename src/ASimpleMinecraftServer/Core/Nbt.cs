using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ASimpleMinecraftServer.Core;

/// <summary>
/// A small read-only reader for Minecraft's NBT format (player .dat files). Compounds become
/// dictionaries, lists become lists, numbers and strings become .NET values.
/// </summary>
public static class Nbt
{
    private const int MaxDepth = 512;

    /// <summary>Reads a gzip-compressed (or uncompressed) NBT file. Returns the root compound.</summary>
    public static Dictionary<string, object?> ReadFile(string path)
    {
        // The server may be writing the file; read a shared copy into memory.
        byte[] bytes;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var memory = new MemoryStream())
        {
            file.CopyTo(memory);
            bytes = memory.ToArray();
        }
        return Read(bytes);
    }

    public static Dictionary<string, object?> Read(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0x1f && bytes[1] == 0x8b)
        {
            using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
            using var plain = new MemoryStream();
            gzip.CopyTo(plain);
            bytes = plain.ToArray();
        }
        var reader = new Reader(bytes);
        var type = reader.Byte();
        if (type != 10) throw new InvalidDataException("Not an NBT file (the root isn't a compound).");
        reader.String(); // root name, usually empty
        return (Dictionary<string, object?>)reader.Payload(10, 0)!;
    }

    private sealed class Reader(byte[] data)
    {
        private int _pos;

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || _pos + count > data.Length) throw new InvalidDataException("The NBT file is cut short.");
            var span = data.AsSpan(_pos, count);
            _pos += count;
            return span;
        }

        public byte Byte() => Take(1)[0];
        private short Short() => BinaryPrimitives.ReadInt16BigEndian(Take(2));
        private int Int() => BinaryPrimitives.ReadInt32BigEndian(Take(4));
        private long Long() => BinaryPrimitives.ReadInt64BigEndian(Take(8));

        public string String()
        {
            var length = (ushort)Short();
            // Java's "modified UTF-8" matches UTF-8 for everything item names use.
            return Encoding.UTF8.GetString(Take(length));
        }

        public object? Payload(byte type, int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException("The NBT file nests too deeply.");
            switch (type)
            {
                case 0: return null;
                case 1: return (sbyte)Byte();
                case 2: return Short();
                case 3: return Int();
                case 4: return Long();
                case 5: return BinaryPrimitives.ReadSingleBigEndian(Take(4));
                case 6: return BinaryPrimitives.ReadDoubleBigEndian(Take(8));
                case 7: return Take(Count(1)).ToArray();
                case 8: return String();
                case 9:
                {
                    var itemType = Byte();
                    var count = Count(1);
                    var list = new List<object?>(Math.Min(count, 4096));
                    for (var i = 0; i < count; i++) list.Add(Payload(itemType, depth + 1));
                    return list;
                }
                case 10:
                {
                    var compound = new Dictionary<string, object?>(StringComparer.Ordinal);
                    while (true)
                    {
                        var tag = Byte();
                        if (tag == 0) break;
                        var name = String();
                        compound[name] = Payload(tag, depth + 1);
                    }
                    return compound;
                }
                case 11:
                {
                    var count = Count(4);
                    var array = new int[count];
                    for (var i = 0; i < count; i++) array[i] = Int();
                    return array;
                }
                case 12:
                {
                    var count = Count(8);
                    var array = new long[count];
                    for (var i = 0; i < count; i++) array[i] = Long();
                    return array;
                }
                default: throw new InvalidDataException($"Unknown NBT tag type {type}.");
            }
        }

        /// <summary>An array length, checked against what's left so a bad file can't ask for gigabytes.</summary>
        private int Count(int elementSize)
        {
            var count = Int();
            if (count < 0 || (long)count * Math.Max(1, elementSize) > data.Length - _pos) throw new InvalidDataException("The NBT file has an impossible length.");
            return count;
        }
    }
}
