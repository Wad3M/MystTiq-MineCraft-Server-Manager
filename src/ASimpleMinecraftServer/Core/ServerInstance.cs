using ASimpleMinecraftServer.Models;
using System.Text.RegularExpressions;

namespace ASimpleMinecraftServer.Core;

/// <summary>
/// Runtime state for one server profile: its Java process, console buffer, and online players.
/// Each profile gets its own instance so several servers can run side by side.
/// </summary>
public sealed class ServerInstance : IDisposable
{
    private const int MaxConsoleLines = 5000;

    private readonly object _consoleLock = new();
    private readonly List<string> _consoleLines = new();
    private readonly List<string> _onlinePlayers = new();

    public ServerInstance(ServerProfile profile)
    {
        Profile = profile;
        Launcher.OutputReceived += Launcher_OutputReceived;
        Launcher.Exited += Launcher_Exited;
    }

    public ServerProfile Profile { get; }
    public ServerLauncher Launcher { get; } = new();
    public DateTimeOffset? StartedAt { get; set; }
    public CrashRestartPolicy CrashRestarts { get; } = new();
    /// <summary>Cancels a pending automatic restart (set while waiting to restart after a crash).</summary>
    public CancellationTokenSource? PendingRestart { get; set; }

    public void CancelPendingRestart()
    {
        PendingRestart?.Cancel();
        PendingRestart?.Dispose();
        PendingRestart = null;
    }

    // ---- Live stats ----
    public StatsHistory Stats { get; } = new();
    /// <summary>The latest TPS/MSPT reading and when it arrived.</summary>
    public (double? Tps, double? Mspt)? LastTps { get; private set; }
    public DateTimeOffset? LastTpsAt { get; private set; }
    /// <summary>The server finished starting ("Done (…)! For help…").</summary>
    public bool IsReady { get; private set; }
    /// <summary>The server didn't recognise the TPS command, so MystTiq stops asking.</summary>
    public bool TpsUnsupported { get; private set; }
    private DateTimeOffset _statsQuietUntil;
    private DateTimeOffset _lastSampleAt;
    private DateTimeOffset _lastTpsAskAt;
    private TimeSpan _lastCpu;
    private DateTimeOffset? _lastCpuAt;
    public static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan TpsInterval = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Records CPU, memory, players and the latest TPS every 15 seconds; when
    /// <paramref name="measureTps"/>, also asks the server for its TPS once a minute.
    /// </summary>
    public void PollStats(bool measureTps)
    {
        if (!IsRunning) return;
        var now = DateTimeOffset.Now;
        if (now - _lastSampleAt < SampleInterval) return;
        _lastSampleAt = now;
        double cpuPercent = 0, memoryMb = 0;
        if (Launcher.TryGetPerformanceSnapshot(out var cpu, out var bytes))
        {
            if (_lastCpuAt is { } previous && (now - previous).TotalMilliseconds is var wall and > 0)
                cpuPercent = Math.Clamp((cpu - _lastCpu).TotalMilliseconds / (wall * Environment.ProcessorCount) * 100d, 0, 100);
            _lastCpu = cpu; _lastCpuAt = now; memoryMb = bytes / 1024d / 1024d;
        }
        var fresh = LastTpsAt is { } at && now - at < TpsInterval + SampleInterval ? LastTps : null;
        Stats.Add(new StatsSample(now, fresh?.Tps, fresh?.Mspt, cpuPercent, memoryMb, OnlinePlayers.Count));

        if (measureTps && IsReady && !TpsUnsupported && CanSendCommands && now - _lastTpsAskAt >= TpsInterval
            && TpsParser.CommandFor(Profile.Type, Profile.Version) is { } command)
        {
            _lastTpsAskAt = now;
            _statsQuietUntil = now.AddSeconds(5);
            try { Launcher.SendCommand(command); } catch (InvalidOperationException) { }
        }
    }

    private void ResetStats()
    {
        IsReady = false; TpsUnsupported = false; LastTps = null; LastTpsAt = null;
        _lastCpuAt = null; _lastSampleAt = default; _lastTpsAskAt = default;
        Stats.Clear();
    }

    /// <summary>Latest Chunky pre-generation progress seen in the console, if any.</summary>
    public PregenStatus? Pregen { get; set; }

    public bool IsRunning => Launcher.IsRunning;
    public bool IsRecoveredProcess => Launcher.IsAttachedProcess;
    public bool CanSendCommands => Launcher.CanSendCommands;
    public int? ProcessId => Launcher.ProcessId;
    public TimeSpan Uptime => StartedAt is null ? TimeSpan.Zero : DateTimeOffset.Now - StartedAt.Value;
    public IReadOnlyList<string> OnlinePlayers { get { lock (_onlinePlayers) return _onlinePlayers.ToArray(); } }

    public event EventHandler<string>? ConsoleLineReceived;
    public event EventHandler? PlayersChanged;
    public event EventHandler<ServerProcessExitedEventArgs>? Exited;

    public IReadOnlyList<string> ConsoleSnapshot()
    {
        lock (_consoleLock) return _consoleLines.ToArray();
    }

    public void AddConsole(string line)
    {
        lock (_consoleLock)
        {
            _consoleLines.Add($"[{DateTime.Now:HH:mm:ss}] {line}");
            if (_consoleLines.Count > MaxConsoleLines) _consoleLines.RemoveRange(0, _consoleLines.Count - MaxConsoleLines);
        }
        ConsoleLineReceived?.Invoke(this, line);
    }

    /// <summary>
    /// Sends a command and waits until the server prints a line matching <paramref name="match"/>.
    /// Returns false if no such line arrives within the timeout.
    /// </summary>
    public async Task<bool> SendAndWaitForLineAsync(string command, Func<string, bool> match, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, string line) { if (match(line)) seen.TrySetResult(); }
        Launcher.OutputReceived += Handler;
        try
        {
            Launcher.SendCommand(command);
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            try { await seen.Task.WaitAsync(timeoutSource.Token); return true; }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
        }
        finally { Launcher.OutputReceived -= Handler; }
    }

    private void Launcher_OutputReceived(object? sender, string line)
    {
        if (!IsReady && line.Contains("Done (", StringComparison.Ordinal) && line.Contains("help", StringComparison.OrdinalIgnoreCase)) IsReady = true;
        if (TpsParser.Parse(line) is { } reading) { LastTps = reading; LastTpsAt = DateTimeOffset.Now; }
        if (DateTimeOffset.Now < _statsQuietUntil)
        {
            // Replies to MystTiq's own TPS command stay out of the console.
            if (TpsParser.IsResponseLine(line)) return;
            if (TpsParser.IsUnknownCommand(line))
            {
                TpsUnsupported = true;
                AddConsole("[Manager] This server doesn't report TPS, so MystTiq won't ask again until it restarts.");
                return;
            }
        }
        AddConsole(line);
        ParsePlayerLine(line);
        if (line.Contains("[Chunky]", StringComparison.Ordinal) && ChunkyProgress.Parse(line, DateTimeOffset.Now) is { } pregen) Pregen = pregen;
    }

    private void Launcher_Exited(object? sender, ServerProcessExitedEventArgs e)
    {
        StartedAt = null;
        ResetStats();
        lock (_onlinePlayers) _onlinePlayers.Clear();
        PlayersChanged?.Invoke(this, EventArgs.Empty);
        Exited?.Invoke(this, e);
    }

    private void ParsePlayerLine(string line)
    {
        var list = Regex.Match(line, @"There are \d+ of a max of \d+ players online:?\s*(.*)$", RegexOptions.IgnoreCase);
        if (list.Success)
        {
            var names = list.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            lock (_onlinePlayers)
            {
                _onlinePlayers.Clear();
                foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n))) _onlinePlayers.Add(name);
            }
            PlayersChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        var joined = Regex.Match(line, @":\s*([^\s]+) joined the game", RegexOptions.IgnoreCase);
        if (joined.Success)
        {
            lock (_onlinePlayers) if (!_onlinePlayers.Contains(joined.Groups[1].Value)) _onlinePlayers.Add(joined.Groups[1].Value);
            PlayersChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        var left = Regex.Match(line, @":\s*([^\s]+) left the game", RegexOptions.IgnoreCase);
        if (left.Success)
        {
            lock (_onlinePlayers) _onlinePlayers.Remove(left.Groups[1].Value);
            PlayersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        CancelPendingRestart();
        Launcher.OutputReceived -= Launcher_OutputReceived;
        Launcher.Exited -= Launcher_Exited;
        Launcher.Dispose();
    }
}
