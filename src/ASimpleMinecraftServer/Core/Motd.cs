using System.IO;
using System.Text;

namespace ASimpleMinecraftServer.Core;

/// <summary>A run of MOTD text with its Minecraft formatting.</summary>
public sealed record MotdSegment(string Text, string? Colour, bool Bold, bool Italic, bool Underline, bool Strikethrough);

/// <summary>
/// The server list message (motd in server.properties). server.properties is a Java properties
/// file, so § is stored as \u00A7; these read and write it the way Minecraft does.
/// </summary>
public static class Motd
{
    public const int MaxLength = 59; // what fits on one line of the server list

    private static readonly Dictionary<char, string> Colours = new()
    {
        ['0'] = "#000000", ['1'] = "#0000AA", ['2'] = "#00AA00", ['3'] = "#00AAAA",
        ['4'] = "#AA0000", ['5'] = "#AA00AA", ['6'] = "#FFAA00", ['7'] = "#AAAAAA",
        ['8'] = "#555555", ['9'] = "#5555FF", ['a'] = "#55FF55", ['b'] = "#55FFFF",
        ['c'] = "#FF5555", ['d'] = "#FF55FF", ['e'] = "#FFFF55", ['f'] = "#FFFFFF",
    };

    /// <summary>The MOTD as Minecraft reads it (escapes undone), or "A Minecraft Server" when unset.</summary>
    public static string Read(string serverFolder)
    {
        var path = Path.Combine(serverFolder, "server.properties");
        if (!File.Exists(path)) return "A Minecraft Server";
        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith("motd", StringComparison.Ordinal)) continue;
            var rest = trimmed[4..].TrimStart();
            if (rest.Length == 0 || (rest[0] != '=' && rest[0] != ':')) continue;
            return Unescape(rest[1..].TrimStart());
        }
        return "A Minecraft Server";
    }

    /// <summary>Sets the MOTD, keeping every other line of server.properties as it was.</summary>
    public static void Write(string serverFolder, string motd)
    {
        var path = Path.Combine(serverFolder, "server.properties");
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
        var entry = "motd=" + Escape(motd.ReplaceLineEndings(" "));
        var index = lines.FindIndex(l => l.TrimStart() is var t && t.StartsWith("motd", StringComparison.Ordinal) && t[4..].TrimStart() is var r && r.Length > 0 && (r[0] == '=' || r[0] == ':'));
        if (index >= 0) lines[index] = entry; else lines.Add(entry);
        File.WriteAllLines(path, lines);
    }

    /// <summary>Java properties unescaping: \uXXXX, \t \n \r \f, and \x for any other x.</summary>
    public static string Unescape(string value)
    {
        var text = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c != '\\' || i == value.Length - 1) { text.Append(c); continue; }
            var next = value[++i];
            switch (next)
            {
                case 'u' when i + 4 < value.Length && ushort.TryParse(value.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out var code):
                    text.Append((char)code); i += 4; break;
                case 't': text.Append('\t'); break;
                case 'n': text.Append('\n'); break;
                case 'r': text.Append('\r'); break;
                case 'f': text.Append('\f'); break;
                default: text.Append(next); break;
            }
        }
        return text.ToString();
    }

    /// <summary>Java properties escaping for a value; anything outside printable ASCII becomes \uXXXX.</summary>
    public static string Escape(string value)
    {
        var text = new StringBuilder(value.Length + 8);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '\\': text.Append(@"\\"); break;
                case '=' or ':' or '#' or '!': text.Append('\\').Append(c); break;
                case ' ' when i == 0: text.Append(@"\ "); break;
                case < ' ' or > '~': text.Append($"\\u{(int)c:X4}"); break;
                default: text.Append(c); break;
            }
        }
        return text.ToString();
    }

    /// <summary>
    /// Typing § is awkward, so the editor uses &amp;: "&amp;aGreen" ⇄ "§aGreen". Only &amp; followed by a
    /// formatting code is changed, so "Tom &amp; Jerry" stays as it is.
    /// </summary>
    public static string FromEditable(string text) => System.Text.RegularExpressions.Regex.Replace(text, "&([0-9a-fk-orA-FK-OR])", "§$1");
    public static string ToEditable(string motd) => System.Text.RegularExpressions.Regex.Replace(motd, "§([0-9a-fk-orA-FK-OR])", "&$1");

    /// <summary>Splits the MOTD into runs by its §-codes, for showing it the way the server list does.</summary>
    public static IReadOnlyList<MotdSegment> Format(string motd)
    {
        var segments = new List<MotdSegment>();
        string? colour = null; bool bold = false, italic = false, underline = false, strike = false;
        var text = new StringBuilder();
        void Flush()
        {
            if (text.Length == 0) return;
            segments.Add(new MotdSegment(text.ToString(), colour, bold, italic, underline, strike));
            text.Clear();
        }
        for (var i = 0; i < motd.Length; i++)
        {
            if (motd[i] == '§' && i + 1 < motd.Length)
            {
                var code = char.ToLowerInvariant(motd[++i]);
                Flush();
                if (Colours.TryGetValue(code, out var hex)) { colour = hex; bold = italic = underline = strike = false; }
                else if (code == 'l') bold = true;
                else if (code == 'o') italic = true;
                else if (code == 'n') underline = true;
                else if (code == 'm') strike = true;
                else if (code == 'r') { colour = null; bold = italic = underline = strike = false; }
                // §k (obfuscated) is shown as plain text.
                continue;
            }
            text.Append(motd[i] == '\n' ? ' ' : motd[i]);
        }
        Flush();
        return segments;
    }

    /// <summary>The MOTD without its formatting codes.</summary>
    public static string Plain(string motd) => string.Concat(Format(motd).Select(s => s.Text));
}
