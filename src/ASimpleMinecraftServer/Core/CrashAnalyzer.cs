using System.IO;
using System.Text.RegularExpressions;

namespace ASimpleMinecraftServer.Core;

public enum FindingSeverity { Critical, Error, Warning, Info }

/// <summary>One thing a crash report or log says went wrong, in plain words, with what to do.</summary>
public sealed record CrashFinding(FindingSeverity Severity, string Title, string Explanation, string Fix, string Evidence)
{
    public string SeverityText => Severity switch
    {
        FindingSeverity.Critical => "Crash cause",
        FindingSeverity.Error => "Error",
        FindingSeverity.Warning => "Warning",
        _ => "Info"
    };
}

/// <summary>A crash report in the server's crash-reports folder.</summary>
public sealed record CrashReportFile(string Path, DateTime Time, string Description)
{
    public string FileName => System.IO.Path.GetFileName(Path);
    public string TimeText => Time.ToString("yyyy-MM-dd HH:mm");
}

/// <summary>
/// Explains Minecraft crash reports and server logs (Vanilla, Paper, Fabric, Forge, NeoForge and
/// hybrids): what failed, which mod or plugin is most likely responsible, and what to do. Reads
/// text only.
/// </summary>
public static partial class CrashAnalyzer
{
    /// <summary>Mod ids that appear in every stack trace and never point at the culprit.</summary>
    private static readonly HashSet<string> NotSuspects = new(StringComparer.OrdinalIgnoreCase)
    { "minecraft", "forge", "neoforge", "fml", "javafml", "fmlcore", "fmlloader", "lowcodefml", "mixinextras", "mixin", "java", "fabricloader", "fabric", "unknown" };

    public static IReadOnlyList<CrashReportFile> ListCrashReports(string serverFolder)
    {
        var folder = System.IO.Path.Combine(serverFolder, "crash-reports");
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "crash-*.txt", SearchOption.TopDirectoryOnly)
            .Select(path => new CrashReportFile(path, File.GetLastWriteTime(path), ReadDescription(path)))
            .OrderByDescending(r => r.Time)
            .ToList();
    }

    private static string ReadDescription(string path)
    {
        try
        {
            foreach (var line in ReadLinesShared(path).Take(40))
                if (line.StartsWith("Description:", StringComparison.Ordinal)) return line["Description:".Length..].Trim();
        }
        catch (IOException) { }
        return "(no description)";
    }

    /// <summary>Reads a file the server may still have open.</summary>
    public static IEnumerable<string> ReadLinesShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line) yield return line;
    }

    public static string ReadAllShared(string path) => string.Join('\n', ReadLinesShared(path));

    /// <summary>Explains a crash report or a log. The most likely cause comes first.</summary>
    public static IReadOnlyList<CrashFinding> Analyze(string text, int serverMemoryGb = 0)
    {
        var findings = new List<CrashFinding>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(FindingSeverity severity, string title, string explanation, string fix, string evidence)
        {
            if (seen.Add(title)) findings.Add(new CrashFinding(severity, title, explanation, fix, Shorten(evidence)));
        }

        var suspects = Suspects(text);
        var suspectText = suspects.Count > 0 ? string.Join(", ", suspects.Take(3)) : null;

        // ---- Start-up failures ----
        if (Match(text, EulaRegex()) is { } eula)
            Add(FindingSeverity.Critical, "EULA not accepted", "Minecraft won't start until you accept its EULA.", "Accept the EULA in MystTiq's server settings (or set eula=true in eula.txt), then start again.", eula);
        if (Match(text, BindRegex()) is { } bind)
            Add(FindingSeverity.Critical, "The port is already in use", "Another program (often another copy of this server) is already using the server's port.", "Stop the other server, or give this one a different port in Settings.", bind);
        if (ClassVersionRegex().Match(text) is { Success: true } classVersion)
        {
            var needed = int.Parse(classVersion.Groups[1].Value) - 44;
            Add(FindingSeverity.Critical, $"Needs Java {needed}", $"The server (or a mod) was built for Java {needed}, but an older Java ran it.", $"In Settings, use Download Java {needed}, or point the server at a Java {needed} install.", classVersion.Value);
        }
        if (Match(text, JarAccessRegex()) is { } jar)
            Add(FindingSeverity.Critical, "Server JAR not found", "Java couldn't open the JAR it was told to start.", "Check the server JAR in Settings. If you just updated, the file name may have changed.", jar);

        // ---- Memory and freezes ----
        if (Match(text, OutOfMemoryRegex()) is { } oom)
            Add(FindingSeverity.Critical, "Out of memory", $"The server used all the memory it's allowed{(serverMemoryGb > 0 ? $" ({serverMemoryGb} GB)" : "")}. Big modpacks often need 6–10 GB.", "Raise the server's memory in Settings, and make sure the PC has that much free RAM.", oom);
        if (Match(text, WatchdogRegex()) is { } watchdog)
            Add(FindingSeverity.Critical, "The server froze (watchdog)", "One game tick took so long that Minecraft decided the server had hung and shut it down. Usually a heavy machine, farm or chunk generation" + (suspectText is not null ? $"; the stack trace points at {suspectText}." : "."),
                "Pre-generate the world (Worlds → Pre-generate), look for huge farms near where it froze, or set max-tick-time=-1 in server.properties to stop the watchdog (the lag stays).", watchdog);

        // ---- Mod loading (Forge / NeoForge) ----
        foreach (Match m in ForgeMissingDepRegex().Matches(text))
        {
            var (dep, by, range, actual) = (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value);
            var missing = actual.Contains("MISSING", StringComparison.OrdinalIgnoreCase);
            Add(FindingSeverity.Critical, $"'{by}' needs '{dep}'",
                missing ? $"The mod '{by}' needs '{dep}' {range}, which isn't installed." : $"The mod '{by}' needs '{dep}' {range}, but {actual} is installed.",
                missing ? $"Install '{dep}' (Add-ons page), or remove '{by}'." : $"Update '{dep}' to a version in {range}, or use a '{by}' version that fits.", m.Value);
        }
        foreach (Match m in ModLoadingIssueRegex().Matches(text))
        {
            var mod = m.Groups[1].Value;
            var message = FailureMessageRegex().Match(text, m.Index) is { Success: true } f && f.Index - m.Index < 2000 ? f.Groups[1].Value.Trim() : "";
            Add(FindingSeverity.Critical, $"Mod '{mod}' failed to load", message.Length > 0 ? message : $"Forge couldn't load '{mod}'.", $"Update '{mod}' to the version made for this Minecraft version and loader, or remove it.", m.Value + (message.Length > 0 ? " " + message : ""));
        }
        if (Match(text, InvalidDistRegex()) is { } dist)
            Add(FindingSeverity.Critical, "A client-only mod is on the server", "A mod tried to use game-window code (graphics, sound or menus) that doesn't exist on a dedicated server" + (suspectText is not null ? $". Most likely: {suspectText}." : "."),
                "Remove that mod from the server's mods folder (players keep it in their game). Add-ons → Check Mods lists likely client-only mods.", dist);
        if (Match(text, DuplicateModRegex()) is { } duplicate)
            Add(FindingSeverity.Critical, "The same mod is installed twice", "Two JARs contain the same mod, usually an old and a new version.", "Add-ons → Check Mods shows which files; delete the older one.", duplicate);
        if (Match(text, NotAModRegex()) is { } notMod)
            Add(FindingSeverity.Error, "A file in mods isn't a mod for this loader", "The loader found a JAR it can't use: a plugin, a Fabric mod on Forge (or the other way round), or a broken download.", "Remove or replace the named file.", notMod);

        // ---- Fabric ----
        foreach (Match m in FabricRequiresRegex().Matches(text))
            Add(FindingSeverity.Critical, $"Fabric: {Shorten(m.Groups[1].Value, 60)} needs another mod", m.Value.Trim(), "Install the mod (and version) it names from the Add-ons page, or remove the mod that needs it.", m.Value);
        foreach (Match m in FabricWrongVersionRegex().Matches(text))
            Add(FindingSeverity.Critical, $"Fabric: {Shorten(m.Groups[1].Value, 60)} needs a different version", m.Value.Trim(), "Get the version of the mod made for this server's Minecraft (or the needed mod's) version.", m.Value);
        foreach (Match m in FabricIncompatibleRegex().Matches(text))
            Add(FindingSeverity.Critical, "Fabric: incompatible mods", m.Value.Trim(), "Remove one of the two mods, or use versions that work together.", m.Value);

        // ---- Mixins (all modded loaders) ----
        foreach (Match m in MixinFromModRegex().Matches(text).Take(3))
        {
            var mod = m.Groups[1].Value;
            if (NotSuspects.Contains(mod)) continue;
            Add(FindingSeverity.Critical, $"Mod '{mod}' couldn't patch the game", $"'{mod}' changes Minecraft's code with mixins, and one failed. It's usually the wrong version of '{mod}' for this Minecraft or loader, or it clashes with another mod that patches the same thing.",
                $"Update '{mod}', or remove it to confirm. If it's fine on its own, look for another mod doing the same job.", m.Value);
        }

        // ---- In-game crashes ----
        if (TickingRegex().Match(text) is { Success: true } ticking)
        {
            var what = ticking.Groups[1].Value.ToLowerInvariant();
            var type = (what.Contains("block") ? BlockTypeRegex() : EntityTypeRegex()).Match(text) is { Success: true } t ? t.Groups[1].Value : null;
            var where = (what.Contains("block") ? BlockLocationRegex() : EntityLocationRegex()).Match(text) is { Success: true } l ? l.Groups[1].Value.Trim() : null;
            var isBlock = what.Contains("block");
            Add(FindingSeverity.Critical, isBlock ? "Crash while updating a block" : "Crash while updating an entity",
                $"{(isBlock ? "A block" : "An entity")}{(type is not null ? $" ('{type}')" : "")}{(where is not null ? $" at {where}" : "")} crashed every time the game updated it" + (suspectText is not null ? $". The stack trace points at {suspectText}." : "."),
                "Update the mod it belongs to. If it keeps crashing, restore a backup from before it appeared, or remove that " + (isBlock ? "block" : "entity") + " with an editor such as MCA Selector.", ticking.Value);
        }
        if (Match(text, NoClassDefRegex()) is { } noClass)
            Add(FindingSeverity.Error, "A mod is missing code it needs", "A mod tried to use a class that isn't there: usually a missing library mod, or two mods built for different versions" + (suspectText is not null ? $". Involved: {suspectText}." : "."),
                "Update the mods named, and run Add-ons → Check Mods for missing dependencies.", noClass);

        // ---- Plugins (Paper, Spigot, hybrids) ----
        foreach (Match m in PluginMissingDepRegex().Matches(text))
            Add(FindingSeverity.Error, $"Plugin {m.Groups[2].Value} is missing {m.Groups[1].Value}", $"The plugin {m.Groups[2].Value} needs {m.Groups[1].Value}, which isn't installed.", $"Install {m.Groups[1].Value} on the Add-ons page, or remove {m.Groups[2].Value}.", m.Value);
        foreach (Match m in PluginLoadRegex().Matches(text).Take(5))
            Add(FindingSeverity.Error, $"Plugin {System.IO.Path.GetFileName(m.Groups[1].Value)} didn't load", "The plugin is broken, or isn't made for this server version.", "Update or remove the plugin.", m.Value);

        // ---- Performance ----
        var behind = CantKeepUpRegex().Matches(text);
        if (behind.Count > 0)
            Add(behind.Count >= 10 ? FindingSeverity.Warning : FindingSeverity.Info, $"The server fell behind {behind.Count} time(s)", "\"Can't keep up\" means some ticks took longer than they should. A few at start-up are normal; many mean lag.",
                "Pre-generate the world, lower view-distance and simulation-distance, or give the server a faster CPU. A profiler mod such as Spark finds the cause.", behind[^1].Value);

        // A crash with nothing more specific: point at the description and the suspects.
        if (findings.All(f => f.Severity != FindingSeverity.Critical) && DescriptionRegex().Match(text) is { Success: true } description)
        {
            var exception = ExceptionRegex().Match(text) is { Success: true } e ? e.Value.Trim() : "";
            Add(FindingSeverity.Critical, $"Crash: {description.Groups[1].Value.Trim()}",
                (exception.Length > 0 ? $"The error was: {Shorten(exception, 200)}. " : "") + (suspectText is not null ? $"The stack trace points at {suspectText}." : "No mod is named in the stack trace."),
                suspectText is not null ? $"Update {suspectText}, or remove it to confirm it's the cause." : "Check the mods or plugins you added last, and keep a backup before changing things.", description.Value);
        }
        else if (suspectText is not null && findings.Any(f => f.Severity == FindingSeverity.Critical) && findings.All(f => !f.Explanation.Contains(suspects[0], StringComparison.OrdinalIgnoreCase) && !f.Title.Contains(suspects[0], StringComparison.OrdinalIgnoreCase)))
            Add(FindingSeverity.Info, "Mods in the stack trace", $"These mods were running when it failed: {suspectText}.", "If the cause above doesn't name a mod, start with these.", suspectText);

        return findings.OrderBy(f => f.Severity).ToList();
    }

    /// <summary>
    /// The mods most likely involved: Forge/NeoForge "Suspected Mods", then mod ids in the
    /// "TRANSFORMER/modid@version/" stack frames, then Fabric/Quilt "Mixin … from mod x", most frequent first.
    /// </summary>
    public static IReadOnlyList<string> Suspects(string text)
    {
        var result = new List<string>();
        foreach (Match m in SuspectedModsRegex().Matches(text))
            foreach (Match mod in SuspectedEntryRegex().Matches(m.Groups[1].Value))
            {
                var label = $"{mod.Groups[1].Value.Trim()} ({mod.Groups[2].Value})";
                if (!NotSuspects.Contains(mod.Groups[2].Value) && !result.Contains(label, StringComparer.OrdinalIgnoreCase)) result.Add(label);
            }
        var frames = FrameModRegex().Matches(text)
            .Select(m => m.Groups[1].Value)
            .Where(id => !NotSuspects.Contains(id))
            .GroupBy(id => id, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key);
        foreach (var id in frames.Concat(MixinFromModRegex().Matches(text).Select(m => m.Groups[1].Value).Where(id => !NotSuspects.Contains(id))))
            if (!result.Any(r => r.Contains($"({id})", StringComparison.OrdinalIgnoreCase) || r.Equals(id, StringComparison.OrdinalIgnoreCase))) result.Add(id);
        return result;
    }

    /// <summary>One line for the console after a crash, e.g. "Likely cause: Out of memory …".</summary>
    public static string? OneLine(IReadOnlyList<CrashFinding> findings) =>
        findings.FirstOrDefault(f => f.Severity == FindingSeverity.Critical) is { } top ? $"{top.Title}. {top.Fix}" : null;

    private static string? Match(string text, Regex regex) => regex.Match(text) is { Success: true } m ? m.Value : null;

    private static string Shorten(string text, int max = 400)
    {
        text = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        while (text.Contains("  ", StringComparison.Ordinal)) text = text.Replace("  ", " ");
        return text.Length <= max ? text : text[..max] + "…";
    }

    [GeneratedRegex(@"You need to agree to the EULA[^\n]*", RegexOptions.IgnoreCase)] private static partial Regex EulaRegex();
    [GeneratedRegex(@"(FAILED TO BIND TO PORT[^\n]*|Address already in use[^\n]*)", RegexOptions.IgnoreCase)] private static partial Regex BindRegex();
    [GeneratedRegex(@"class file version (\d+)\.\d+[^\n]*")] private static partial Regex ClassVersionRegex();
    [GeneratedRegex(@"(Unable to access jarfile[^\n]*|Error: Unable to access jarfile[^\n]*)")] private static partial Regex JarAccessRegex();
    [GeneratedRegex(@"(java\.lang\.OutOfMemoryError[^\n]*|Java heap space)")] private static partial Regex OutOfMemoryRegex();
    [GeneratedRegex(@"(A single server tick took [\d.,]+ seconds[^\n]*|Considering it to be crashed, server will forcibly shutdown)")] private static partial Regex WatchdogRegex();
    [GeneratedRegex(@"Mod ID: '([^']+)', Requested by: '([^']+)', Expected range: '([^']*)', Actual version: '([^']*)'")] private static partial Regex ForgeMissingDepRegex();
    [GeneratedRegex(@"-- Mod loading issue for: ([^\s-]+) --")] private static partial Regex ModLoadingIssueRegex();
    [GeneratedRegex(@"Failure message: ([^\n]+)")] private static partial Regex FailureMessageRegex();
    [GeneratedRegex(@"(Attempted to load class [^\s]+ for invalid dist DEDICATED_SERVER[^\n]*|Cannot load class net[./]minecraft[./]client[^\n]*|Environment type SERVER is not allowed[^\n]*)", RegexOptions.IgnoreCase)] private static partial Regex InvalidDistRegex();
    [GeneratedRegex(@"(Found duplicate mods?[^\n]*|Duplicate mods found[^\n]*|DuplicateModsFoundException[^\n]*|Found \d+ mods? with duplicate ids?[^\n]*)", RegexOptions.IgnoreCase)] private static partial Regex DuplicateModRegex();
    [GeneratedRegex(@"(File [^\n]+ is not a valid mod file|[^\n]* is missing mods\.toml file|Mod file [^\n]+ is missing[^\n]*)")] private static partial Regex NotAModRegex();
    [GeneratedRegex(@"Mod '([^'\n]+)' \([^)\n]+\) [^\s]+ requires [^\n]+?, which is missing!?")] private static partial Regex FabricRequiresRegex();
    [GeneratedRegex(@"Mod '([^'\n]+)' \([^)\n]+\) [^\s]+ requires [^\n]+?, but only the wrong version is present: [^\n]+")] private static partial Regex FabricWrongVersionRegex();
    [GeneratedRegex(@"Mod '[^'\n]+' \([^)\n]+\) [^\s]+ is incompatible with [^\n]+")] private static partial Regex FabricIncompatibleRegex();
    [GeneratedRegex(@"(?:Mixin \[[^\]\n]+\] from mod|from mod) ([a-z0-9_\-]+)", RegexOptions.IgnoreCase)] private static partial Regex MixinFromModRegex();
    [GeneratedRegex(@"Description: (Ticking (?:block )?entity|Ticking block entity|Ticking entity)[^\n]*", RegexOptions.IgnoreCase)] private static partial Regex TickingRegex();
    [GeneratedRegex(@"Entity Type: ([^\s(]+)")] private static partial Regex EntityTypeRegex();
    [GeneratedRegex(@"Entity's Exact location: ([-\d.,\s]+)")] private static partial Regex EntityLocationRegex();
    [GeneratedRegex(@"Block: Block\{([^}]+)\}")] private static partial Regex BlockTypeRegex();
    [GeneratedRegex(@"Block location: World: \(([-\d,\s]+)\)")] private static partial Regex BlockLocationRegex();
    [GeneratedRegex(@"java\.lang\.(NoClassDefFoundError|ClassNotFoundException)[^\n]*")] private static partial Regex NoClassDefRegex();
    [GeneratedRegex(@"Could not load '([^']+)' in (?:folder|directory) '[^']*'[^\n]*")] private static partial Regex PluginLoadRegex();
    [GeneratedRegex(@"Unknown/missing dependency plugins: \[([^\]\n]+)\][^\n]*?to run '([^'\n]+)'")] private static partial Regex PluginMissingDepRegex();
    [GeneratedRegex(@"Can't keep up! Is the server overloaded\?[^\n]*")] private static partial Regex CantKeepUpRegex();
    [GeneratedRegex(@"^Description: ([^\n]+)", RegexOptions.Multiline)] private static partial Regex DescriptionRegex();
    [GeneratedRegex(@"^(?:[a-z][\w.$]*\.)?[A-Z]\w*(?:Exception|Error)(?::[^\n]*)?$", RegexOptions.Multiline)] private static partial Regex ExceptionRegex();
    [GeneratedRegex(@"Suspected Mods?:\s*\n((?:[ \t]+[^\n]+\n?)+)")] private static partial Regex SuspectedModsRegex();
    [GeneratedRegex(@"([^\n(]+?)\s*\(([a-z0-9_\-]+)\)", RegexOptions.IgnoreCase)] private static partial Regex SuspectedEntryRegex();
    [GeneratedRegex(@"\bat\s+(?:[A-Z\-]+)?/?([a-z0-9_\-]+)@[^/\s]+/")] private static partial Regex FrameModRegex();
}
