using ASimpleMinecraftServer.Core;
using ASimpleMinecraftServer.Models;
using ASimpleMinecraftServer.Services;
using ASimpleMinecraftServer.UI;
using ASimpleMinecraftServer.UI.Pages;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ASimpleMinecraftServer;

public partial class PrototypeWindow : Window
{
    private const string ThemeFileName = "mystui.theme";
    private readonly Dictionary<string, string> _icons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Dashboard"]="dashboard", ["Create Server"]="create", ["Console"]="console", ["Worlds"]="worlds", ["Players"]="players_nav",
        ["Add-ons"]="plugins_nav", ["Backups"]="autobackups", ["Health"]="health", ["Settings"]="settings_nav", ["Help"]="help"
    };

    // Pages that became tabs of another page. Navigating to one opens its parent on that tab,
    // so existing Navigate("Datapacks") calls keep working.
    private static readonly Dictionary<string, (string Page, string Tab)> PageAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Plugin Packs"] = ("Add-ons", "Plugin Packs"), ["Bedrock Crossplay"] = ("Add-ons", "Bedrock Crossplay"), ["Datapacks"] = ("Add-ons", "Datapacks"), ["Resource Packs"] = ("Add-ons", "Resource Pack"),
        ["Performance"] = ("Health", "Performance"), ["Log Analyzer"] = ("Health", "Crashes & Logs"), ["Crashes"] = ("Health", "Crashes & Logs"), ["Startup Analyzer"] = ("Health", "Startup"), ["Optimization"] = ("Health", "Optimization"),
        ["Auto Backups"] = ("Backups", "Backups"), ["Scheduler"] = ("Backups", "Scheduled Tasks"),
        ["Templates"] = ("Settings", "Presets"), ["Pre-generate"] = ("Worlds", "Pre-generate"), ["Whitelist"] = ("Players", "Whitelist"), ["Operators"] = ("Players", "Operators"), ["Inventories"] = ("Players", "Inventories"), ["About"] = ("Help", "Help")
    };
    private readonly Dictionary<string, string> _selectedTabs = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeTab;
    private TabItem? _activeTabItem;

    // Maps UI icon names to files in Assets/Icons (MystCraft icon pack, see docs/icons).
    private static readonly Dictionary<string, string> IconFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dashboard"]="dashboard", ["chunk"]="chunk", ["update"]="update", ["java"]="java", ["create"]="installer", ["console"]="console", ["worlds"]="worlds", ["world_card"]="worlds",
        ["players"]="players", ["players_nav"]="players", ["plugins_nav"]="plugins", ["plugin_card"]="plugins", ["manageplugins"]="plugins",
        ["installplugins"]="install_plugin", ["datapacks"]="datapacks", ["resourcepacks"]="resourcepacks", ["templates"]="workshop", ["pluginpacks"]="modpack",
        ["migration"]="portal", ["performance"]="performance", ["health"]="health", ["loganalyzer"]="search_logs", ["startup"]="boot",
        ["optimization"]="speed", ["scheduler_nav"]="scheduler", ["tasks"]="tasks", ["autobackups"]="schedule_backup", ["settings_nav"]="settings",
        ["settings_top"]="settings", ["help"]="help", ["about"]="about", ["start"]="start", ["stop"]="stop", ["restart"]="restart",
        ["kill"]="force_stop", ["backup"]="backup", ["createbackup"]="backup", ["filemanager"]="files", ["server"]="server", ["serverinfo"]="info",
        ["page_server"]="server", ["openconsole"]="terminal", ["createworld"]="new_world", ["tps"]="tps", ["cpu"]="cpu", ["memory"]="ram",
        ["disk"]="disk", ["mspt"]="mspt", ["clock"]="time", ["signal"]="network", ["network"]="network", ["log"]="logs", ["edit"]="edit", ["viewall"]="search", ["search"]="search"
    };
    private static readonly Dictionary<string, BitmapImage> IconCache = new(StringComparer.OrdinalIgnoreCase);

    private NativeBackendController? _backend;
    private readonly Dictionary<string, Button> _toolbarButtons = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherTimer? _statusTimer;
    private bool _sidebarCollapsed;
    private AddonKind _addonView = AddonKind.Mod;
    // The dashboard rebuilds every second, so connection details live here between rebuilds.
    private IReadOnlyList<string> _lanAddresses = [];
    private IReadOnlyList<(string Network, string Address)> _overlayAddresses = [];
    private DateTimeOffset _lanAddressesAt = DateTimeOffset.MinValue;
    private string? _publicAddress;
    private bool _publicAddressLoading;
    // Sidebar pieces the collapse toggle switches between "icon + label" and "icon only".
    private readonly List<(Button Button, FrameworkElement Icon, TextBlock Label)> _navItems = new();
    private readonly List<(Expander Section, string Title)> _navSections = new();
    private bool _allowClose;
    // System tray: closing the window hides it there while servers keep running.
    private TrayIcon? _tray;
    private AppSettingsStore? _appSettingsStore;
    private AppSettings _appSettings = new();
    private bool _exitRequested;

    /// <summary>Started at Windows sign-in: go straight to the tray instead of showing the window.</summary>
    public bool StartHidden { get; init; }
    private bool _updatingServerPicker;
    private string _currentPage = "Dashboard";
    private DateTimeOffset? _lastCpuSampleAt;
    private TimeSpan _lastCpuTime;
    private double _lastCpuPercent;
    private TextBox? _consoleOutputBox;
    private DateTimeOffset _lastMaintenanceCheck = DateTimeOffset.MinValue;
    private bool _maintenanceBusy;

    /// <summary>App version from the project file (the Version property in the .csproj), e.g. "0.2.0".</summary>
    private static readonly string AppVersion = typeof(PrototypeWindow).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public PrototypeWindow()
    {
        InitializeComponent();
        Title = $"MystTiq MineCraft Server Manager v{AppVersion}";
        BannerVersionText.Text = $"v{AppVersion}";
        PrototypeStatus.Text = $"v{AppVersion} — Ready";
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            App.WriteStartupLog($"MystTiq v{AppVersion} shell loaded; initializing native backend services.");
            BuildToolbar();
            BuildNavigation();
            RestoreTheme();

            _backend = new NativeBackendController();
            _backend.StateChanged += Backend_StateChanged;
            _backend.ConsoleLineReceived += Backend_ConsoleLineReceived;
            _backend.PlayersChanged += Backend_PlayersChanged;

            _updatingServerPicker = true;
            ServerPicker.ItemsSource = _backend.Servers;
            ServerPicker.SelectedItem = _backend.SelectedServer;
            _updatingServerPicker = false;

            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _statusTimer.Tick += StatusTimer_Tick;
            _statusTimer.Start();

            Navigate("Dashboard");
            RefreshShellStatus();
            App.WriteStartupLog($"Native backend initialized. Profiles: {_backend.Servers.Count}.");
            if (_backend.StartupWarning is { } warning)
            {
                App.WriteStartupLog(warning);
                MessageBox.Show(this, warning, "Server list recovered", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            _appSettingsStore = new AppSettingsStore(_backend.DataDirectory);
            _appSettings = _appSettingsStore.Load();
            try { _tray = new TrayIcon(ShowFromTray, ExitFromTray); }
            catch (Exception trayError) { App.WriteStartupLog("System tray icon could not be created", trayError); }
            _backend.ServerCrashed += Backend_ServerCrashed;
            if (StartHidden)
            {
                ShowInTaskbar = true;
                if (_tray is not null) Hide();
                WindowState = WindowState.Normal;
            }
            _ = StartAutoStartServersAsync();
        }
        catch (Exception ex)
        {
            App.WriteStartupLog("Native backend initialization failed", ex);
            ShowStartupFailure(ex);
        }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        var exiting = _exitRequested;
        _exitRequested = false;
        if (!_allowClose && !exiting && _backend is not null && _tray is not null && _appSettings.CloseToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        if (_allowClose || _backend is null)
        {
            base.OnClosing(e);
            return;
        }

        var running = _backend.RunningServers;
        if (running.Count == 0)
        {
            CleanupBackend();
            _allowClose = true;
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        var runningNames = string.Join(", ", running.Select(p => p.Name));
        var answer = MessageBox.Show(
            running.Count == 1
                ? $"{runningNames} is still running.\n\nStop it safely and exit MystTiq?"
                : $"{running.Count} servers are still running: {runningNames}.\n\nStop them all safely and exit MystTiq?",
            "Servers are running", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Cancel) return;
        if (answer == MessageBoxResult.No)
        {
            MessageBox.Show("MystTiq cannot exit while it owns running Java processes. Stop the servers first, or use Kill if absolutely necessary.", "MystTiq", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            PrototypeStatus.Text = running.Count == 1 ? "Stopping server before exit…" : $"Stopping {running.Count} servers before exit…";
            var stuck = await _backend.StopAllGracefullyAsync(TimeSpan.FromSeconds(20));
            if (stuck.Count > 0)
            {
                var force = MessageBox.Show($"These servers did not stop within 20 seconds: {string.Join(", ", stuck.Select(p => p.Name))}.\n\nForce kill them? Unsaved world data could be lost.", "Server did not stop", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (force != MessageBoxResult.Yes) return;
                foreach (var profile in stuck) await _backend.ForceKillAsync(profile);
            }
            CleanupBackend();
            _allowClose = true;
            Close();
        }
        catch (Exception ex)
        {
            ShowError("Could not close MystTiq safely", ex);
        }
    }

    private void CleanupBackend()
    {
        _statusTimer?.Stop();
        _statusTimer = null;
        _tray?.Dispose();
        _tray = null;
        if (_backend is null) return;
        _backend.ServerCrashed -= Backend_ServerCrashed;
        _backend.StateChanged -= Backend_StateChanged;
        _backend.ConsoleLineReceived -= Backend_ConsoleLineReceived;
        _backend.PlayersChanged -= Backend_PlayersChanged;
        _backend.Dispose();
        _backend = null;
    }

    private void HideToTray()
    {
        Hide();
        if (_appSettings.TrayTipShown || _tray is null) return;
        _tray.Notify("MystTiq is still running", "Your servers keep running. Double-click the MystTiq icon to open it, or right-click it and choose Exit to quit.");
        _appSettings.TrayTipShown = true;
        SaveAppSettings();
    }

    /// <summary>Brings the window back from the tray (also used when MystTiq is launched a second time).</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitFromTray()
    {
        ShowFromTray();
        _exitRequested = true;
        Close();
    }

    private void SaveAppSettings()
    {
        try { _appSettingsStore?.Save(_appSettings); }
        catch (Exception ex) { App.WriteStartupLog("Could not save app settings", ex); }
    }

    private void Backend_ServerCrashed(object? sender, ServerProfile profile) => Dispatcher.BeginInvoke(() =>
    {
        if (IsVisible && IsActive) return;
        _tray?.Notify($"{profile.Name} crashed",
            profile.CrashRecoveryEnabled ? "MystTiq is restarting it automatically." : "Open MystTiq and check Health → Crashes & Logs to see why.", warning: true);
    });

    /// <summary>
    /// Starts servers marked "Start when MystTiq opens". Runs quietly: when a server's Java is
    /// wrong and MystTiq already downloaded the right one, that one is used; problems go to the tray.
    /// </summary>
    private async Task StartAutoStartServersAsync()
    {
        if (_backend is null) return;
        foreach (var profile in _backend.Servers.Where(p => p.AutoStart && !_backend.IsServerRunning(p)).ToList())
        {
            try
            {
                var check = await JavaDetector.ValidateAsync(profile.JavaPath, profile.Version);
                if (!check.IsValid && _backend.JavaRuntimes.FindInstalled(JavaRuntimeService.RuntimeFor(check.RequiredMajorVersion)) is { } java)
                    _backend.SetJavaPath(profile, java);
                await _backend.StartAsync(profile);
            }
            catch (Exception ex)
            {
                App.WriteStartupLog($"Auto-start of {profile.Name} failed", ex);
                _tray?.Notify($"{profile.Name} didn't start", ex.Message, warning: true);
            }
        }
    }

    /// <summary>Settings → App: tray and Windows sign-in options for MystTiq itself.</summary>
    private UIElement BuildAppSettingsPage()
    {
        var card = Card(); card.Padding = new Thickness(16);
        var stack = new StackPanel(); card.Child = stack;
        stack.Children.Add(TitleRow("settings_nav", "MystTiq"));
        var closeToTray = new CheckBox { Content = "Keep MystTiq running in the system tray when I close the window", IsChecked = _appSettings.CloseToTray, Margin = new Thickness(0, 8, 0, 0) };
        closeToTray.Click += (_, _) => { _appSettings.CloseToTray = closeToTray.IsChecked == true; SaveAppSettings(); };
        stack.Children.Add(closeToTray);
        var measureTps = new CheckBox { Content = "Measure TPS of running servers (sends the server's tps command once a minute while this window is open)", IsChecked = _appSettings.MeasureTps, Margin = new Thickness(0, 8, 0, 0) };
        measureTps.Click += (_, _) => { _appSettings.MeasureTps = measureTps.IsChecked == true; SaveAppSettings(); };
        stack.Children.Add(measureTps);
        stack.Children.Add(Muted("Servers keep running while the window is hidden. Double-click the tray icon to open MystTiq, or right-click it and choose Exit to quit (running servers are stopped safely first)."));

        bool signInEnabled;
        try { signInEnabled = WindowsStartup.IsEnabled(); } catch { signInEnabled = false; }
        var signIn = new CheckBox { Content = "Start MystTiq in the tray when I sign in to Windows", IsChecked = signInEnabled, Margin = new Thickness(0, 12, 0, 0) };
        signIn.Click += (_, _) =>
        {
            try { WindowsStartup.Set(signIn.IsChecked == true); }
            catch (Exception ex) { signIn.IsChecked = !signIn.IsChecked; ShowError("Could not change Windows sign-in start", ex); }
        };
        stack.Children.Add(signIn);
        var autoStart = _backend?.Servers.Where(p => p.AutoStart).Select(p => p.Name).ToList() ?? [];
        stack.Children.Add(Muted(autoStart.Count == 0
            ? "No servers start automatically yet. Tick \"Start this server when MystTiq opens\" in a server's Settings → Server tab."
            : $"These servers start when MystTiq opens: {string.Join(", ", autoStart)}."));
        return card;
    }

    private void ShowStartupFailure(Exception ex)
    {
        PrototypeStatus.Text = "Native backend initialization failed — see MystTiq_startup.log";
        ServerStatusText.Text = "Startup Error";
        ServerDetailText.Text = ex.Message;
        PageTitle.Text = "Startup Error";
        PageSubtitle.Text = "The shell stayed open so the failure can be diagnosed.";
        PageContent.Content = MessagePage("MystTiq could not initialize its native backend services.", ex.Message + "\n\nSee MystTiq_startup.log beside the executable for full details.");
    }

    private void BuildToolbar()
    {
        string[] actions = ["Start", "Stop", "Restart", "Kill", "Backup", "Console", "File Manager", "Settings"];
        foreach (var action in actions)
        {
            var button = new Button { Style = (Style)FindResource("ToolbarButton"), Tag = action };
            button.Click += ToolbarAction_Click;
            _toolbarButtons[action] = button;
            var stack = new StackPanel();
            stack.Children.Add(CreateIcon(action.Replace(" ", string.Empty).ToLowerInvariant() switch { "filemanager" => "filemanager", "settings" => "settings_top", _ => action.ToLowerInvariant() }, 22));
            stack.Children.Add(new TextBlock { Text = action, FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center });
            button.Content = stack;
            ToolbarHost.Children.Add(button);
        }
    }

    private void BuildNavigation()
    {
        AddSection("SERVER", ["Players", "Worlds", "Add-ons"]);
        AddSection("TOOLS", ["Backups", "Health"]);
        AddSection("APP", ["Settings", "Help"]);
    }

    private void AddSection(string title, IEnumerable<string> pages)
    {
        var panel = new StackPanel();
        foreach (var page in pages)
        {
            var button = new Button { Style = (Style)FindResource("NavButton"), Tag = page, ToolTip = page };
            button.Click += Nav_Click;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = CreateIcon(_icons[page], 27, new Thickness(0, 0, 10, 0));
            var label = new TextBlock { Text = page, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(icon);
            row.Children.Add(label);
            button.Content = row;
            panel.Children.Add(button);
            _navItems.Add((button, icon, label));
        }
        var expander = new Expander
        {
            Header = title, IsExpanded = true, Content = panel,
            Foreground = (Brush)FindResource("AccentBrush"), FontSize = 9, Margin = new Thickness(2, 4, 0, 0)
        };
        NavHost.Children.Add(expander);
        _navSections.Add((expander, title));
    }

    /// <summary>
    /// Several related tools on one page. Only the selected tab is built (so opening Health doesn't
    /// run every analyzer), and each page remembers its last tab.
    /// </summary>
    private TabControl Tabs(string page, params (string Name, Func<UIElement> Build)[] tabs)
    {
        var control = new TabControl { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        foreach (var (name, _) in tabs) control.Items.Add(new TabItem { Header = name });
        control.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, control) || control.SelectedItem is not TabItem item) return;
            var name = (string)item.Header;
            _selectedTabs[page] = name;
            _activeTab = name; _activeTabItem = item;
            try { item.Content = tabs.First(t => t.Name == name).Build(); }
            catch (Exception ex) { App.WriteStartupLog($"Failed to build tab: {page}/{name}", ex); item.Content = MessagePage(name, ex.Message); }
        };
        var wanted = _selectedTabs.TryGetValue(page, out var saved) ? Array.FindIndex(tabs, t => t.Name == saved) : 0;
        control.SelectedIndex = Math.Max(0, wanted);
        return control;
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page }) Navigate(page);
    }

    private void Navigate(string page)
    {
        if (PageAliases.TryGetValue(page, out var alias)) { _selectedTabs[alias.Page] = alias.Tab; page = alias.Page; }
        _activeTab = null; _activeTabItem = null;
        _currentPage = page;
        PageTitle.Text = page;
        PageSubtitle.Text = SubtitleFor(page);
        PageIcon.Source = IconSource(_icons.TryGetValue(page, out var icon) ? icon : "server");
        UpdateNavigationSelection(page);

        try
        {
            PageContent.Content = page switch
            {
                "Dashboard" => BuildDashboard(),
                "Create Server" => BuildCreateServerPage(),
                "Console" => BuildConsolePage(),
                "Worlds" => Tabs("Worlds",
                    ("Worlds", BuildWorldsPage),
                    ("Pre-generate", BuildPregenPage)),
                "Players" => Tabs("Players",
                    ("Players", BuildPlayersPage),
                    ("Inventories", BuildInventoriesPage),
                    ("Whitelist", () => BuildPlayerListPage(PlayerListFiles.Whitelist)),
                    ("Operators", () => BuildPlayerListPage(PlayerListFiles.Ops))),
                "Add-ons" => Tabs("Add-ons",
                    ("Add-ons", BuildAddonsPage),
                    ("Bedrock Crossplay", BuildCrossplayPage),
                    ("Plugin Packs", BuildPluginPacksPage),
                    ("Datapacks", BuildDatapacksPage),
                    ("Resource Pack", BuildResourcePacksPage)),
                "Backups" => Tabs("Backups",
                    ("Backups", BuildBackupsPage),
                    ("Scheduled Tasks", BuildSchedulerPage)),
                "Health" => Tabs("Health",
                    ("Health", BuildHealthPage),
                    ("Performance", BuildPerformancePage),
                    ("Crashes & Logs", BuildLogAnalyzerPage),
                    ("Startup", BuildStartupAnalyzerPage),
                    ("Optimization", BuildOptimizationPage)),
                "Settings" => Tabs("Settings",
                    ("Server", BuildSettingsPage),
                    ("Presets", BuildTemplatesPage),
                    ("App", BuildAppSettingsPage)),
                "Help" => BuildHelpPage(),
                _ => MessagePage(page, "This page is not available.")
            };
            PrototypeStatus.Text = $"v{AppVersion} — {page}";
        }
        catch (Exception ex)
        {
            App.WriteStartupLog($"Failed to build page: {page}", ex);
            PageContent.Content = MessagePage(page, ex.Message);
            PrototypeStatus.Text = $"{page} could not be loaded";
        }

        RefreshShellStatus();
    }

    private UIElement BuildDashboard()
    {
        if (_backend is null) return MessagePage("Dashboard", "Backend is not initialized.");
        var root = new StackPanel();

        var summary = Card(); summary.Padding = new Thickness(16); summary.Margin = new Thickness(0, 0, 0, 8);
        var summaryGrid = new Grid();
        summaryGrid.ColumnDefinitions.Add(new ColumnDefinition());
        summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var summaryText = new StackPanel();
        summaryText.Children.Add(new TextBlock { Text = _backend.SelectedServer?.Name ?? "No server selected", FontSize = 24, FontWeight = FontWeights.SemiBold });
        if (_backend.SelectedServer is { } motdServer) summaryText.Children.Add(BuildMotdLine(motdServer));
        summaryText.Children.Add(new TextBlock { Text = SelectedServerSummary(), Foreground = (Brush)FindResource("MutedTextBrush"), Margin = new Thickness(0, 4, 0, 0) });
        summaryGrid.Children.Add(summaryText);
        var state = new TextBlock { Text = RunningStateText(), FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("AccentBrightBrush"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(state, 1); summaryGrid.Children.Add(state);
        summary.Child = summaryGrid; root.Children.Add(summary);

        var metrics = new UniformGrid { Columns = 6, Margin = new Thickness(0, 0, 0, 8) };
        var maxPlayers = ReadServerPropertyInt("max-players", 20);
        metrics.Children.Add(Metric("players", "PLAYERS ONLINE", $"{_backend.OnlinePlayers.Count} / {maxPlayers}", _backend.IsRunning ? "Live" : "Stopped", maxPlayers <= 0 ? 0 : _backend.OnlinePlayers.Count * 100d / maxPlayers));
        var (tpsText, tpsNote, tpsValue, msptText, msptNote, msptValue) = TpsTiles(_backend.SelectedServer);
        metrics.Children.Add(Metric("tps", "TPS", tpsText, tpsNote, tpsValue));
        metrics.Children.Add(Metric("mspt", "MSPT", msptText, msptNote, msptValue));
        metrics.Children.Add(Metric("cpu", "CPU USAGE", _backend.IsRunning ? $"{_lastCpuPercent:N1}%" : "—", "Managed Java process", Math.Clamp(_lastCpuPercent, 0, 100)));
        var memoryMb = GetMemoryMb();
        var allocatedMb = (_backend.SelectedServer?.MemoryGb ?? 0) * 1024d;
        metrics.Children.Add(Metric("memory", "MEMORY USAGE", _backend.IsRunning ? $"{memoryMb:N0} MB" : "—", allocatedMb > 0 ? $"Configured {allocatedMb / 1024:N0} GB" : "", allocatedMb > 0 ? Math.Min(100, memoryMb * 100 / allocatedMb) : 0));
        metrics.Children.Add(Metric("clock", "UPTIME", _backend.IsRunning ? FormatDuration(_backend.Uptime) : "—", _backend.IsRecoveredProcess ? "Recovered process" : "Managed by MystTiq", _backend.IsRunning ? 100 : 0));
        root.Children.Add(metrics);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(BuildDashboardConsoleCard());

        var side = new StackPanel();
        var infoCard = Card(); infoCard.Padding = new Thickness(12); infoCard.Margin = new Thickness(0, 0, 0, 8);
        var info = new StackPanel(); info.Children.Add(TitleRow("serverinfo", "Server Information"));
        if (_backend.SelectedServer is { } p)
        {
            info.Children.Add(InfoLine("Type", p.Type));
            info.Children.Add(InfoLine("Version", string.IsNullOrWhiteSpace(p.Version) ? "Unknown" : p.Version));
            info.Children.Add(InfoLine("Port", p.Port.ToString()));
            info.Children.Add(InfoLine("Memory", $"{p.MemoryGb} GB"));
            info.Children.Add(InfoLine("Worlds", Safe(() => _backend.Worlds.Scan(p).Count, 0).ToString()));
            info.Children.Add(InfoLine("Add-ons", Safe(() => _backend.Plugins.ListAll(p).Count, 0).ToString()));
            info.Children.Add(InfoLine("Folder", p.Folder));
        }
        else info.Children.Add(Muted("Select or create a server profile."));
        infoCard.Child = info; side.Children.Add(infoCard);
        if (_backend.SelectedServer is { } backupServer) side.Children.Add(BuildBackupsCard(backupServer));
        Grid.SetColumn(side, 1); grid.Children.Add(side);
        root.Children.Add(grid);

        if (_backend.SelectedServer is { } connectTo) root.Children.Add(BuildConnectCard(connectTo));
        root.Children.Add(BuildAllServersCard());
        return root;
    }

    /// <summary>The server-list message, shown in its colours, with a button to change it.</summary>
    private UIElement BuildMotdLine(ServerProfile profile)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var motd = Safe(() => Motd.Read(profile.Folder), "A Minecraft Server");
        var text = new TextBlock { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Message of the day: what players see under the server name in their server list" };
        foreach (var segment in Motd.Format(motd))
        {
            var run = new Run(segment.Text);
            if (segment.Colour is { } colour) run.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour));
            if (segment.Bold) run.FontWeight = FontWeights.Bold;
            if (segment.Italic) run.FontStyle = FontStyles.Italic;
            if (segment.Underline || segment.Strikethrough)
                run.TextDecorations = segment.Underline && segment.Strikethrough ? new TextDecorationCollection(TextDecorations.Underline.Concat(TextDecorations.Strikethrough)) : segment.Underline ? TextDecorations.Underline : TextDecorations.Strikethrough;
            text.Inlines.Add(run);
        }
        if (text.Inlines.Count == 0) text.Inlines.Add(new Run("(no message)") { Foreground = (Brush)FindResource("MutedTextBrush") });
        row.Children.Add(text);
        var edit = ActionButton("Edit MOTD", (_, _) => EditMotd(profile));
        edit.Margin = new Thickness(10, 0, 0, 0);
        row.Children.Add(edit);
        return row;
    }

    private void EditMotd(ServerProfile profile)
    {
        try
        {
            var current = Motd.ToEditable(Motd.Read(profile.Folder));
            var entered = Prompt("Message of the Day",
                "What players see under the server name in their server list.\nColours and styles: &a green, &b aqua, &c red, &e yellow, &6 gold, &f white, &l bold, &o italic, &r reset.",
                current);
            if (entered is null || entered == current) return;
            var motd = Motd.FromEditable(entered.Trim());
            Motd.Write(profile.Folder, motd);
            var length = Motd.Plain(motd).Length;
            PrototypeStatus.Text = (_backend!.IsServerRunning(profile) ? "MOTD saved. It shows after the server restarts." : "MOTD saved.")
                + (length > Motd.MaxLength ? $" It's {length} characters, so the end may be cut off in the server list." : string.Empty);
            RebuildDashboard();
        }
        catch (Exception ex) { ShowError("Could not change the MOTD", ex); }
    }

    // Kept between dashboard redraws (once a second) so scrolling, selection and typing survive them.
    private TextBox? _dashConsole;
    private TextBox? _dashCommand;
    private ServerProfile? _dashConsoleFor;
    private int _dashConsoleAppended;

    private UIElement BuildDashboardConsoleCard()
    {
        var card = Card(); card.Padding = new Thickness(12); card.Margin = new Thickness(0, 0, 8, 0);
        var layout = new DockPanel();
        var title = TitleRow("log", "Console"); DockPanel.SetDock(title, Dock.Top); layout.Children.Add(title);

        if (_dashConsole is null || !ReferenceEquals(_dashConsoleFor, _backend!.SelectedServer) || _dashConsoleAppended > 1500)
        {
            _dashConsoleFor = _backend!.SelectedServer;
            _dashConsoleAppended = 0;
            _dashConsole = new TextBox
            {
                Text = string.Join(Environment.NewLine, _backend.ConsoleSnapshot().TakeLast(300)),
                IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"), FontSize = 11, Height = 360, Margin = new Thickness(0, 6, 0, 0)
            };
            var box = _dashConsole;
            // Only the first time: it's re-attached every redraw and mustn't jump back to the end.
            RoutedEventHandler? first = null;
            first = (_, _) => { box.Loaded -= first; box.ScrollToEnd(); };
            box.Loaded += first;
        }
        if (_dashCommand is null)
        {
            _dashCommand = new TextBox { MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Type a server command (no /), e.g. say Hello, time set day, whitelist add Name. Enter sends it." };
            var commandBox = _dashCommand;
            commandBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { SendConsoleCommand(commandBox); e.Handled = true; } };
        }

        var commandRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        commandRow.ColumnDefinitions.Add(new ColumnDefinition());
        commandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var canSend = _backend.CanSendCommands;
        _dashCommand.IsEnabled = canSend;
        commandRow.Children.Add(Detach(_dashCommand));
        var send = ActionButton("Send", (_, _) => SendConsoleCommand(_dashCommand!), "GreenActionButton");
        send.IsEnabled = canSend;
        Grid.SetColumn(send, 1); commandRow.Children.Add(send);
        DockPanel.SetDock(commandRow, Dock.Bottom); layout.Children.Add(commandRow);
        if (!canSend)
        {
            var hint = Muted(_backend.IsRunning ? "This server was started outside MystTiq, so commands can't be sent to it." : "Start the server to send commands.");
            hint.Margin = new Thickness(0, 4, 0, 0);
            DockPanel.SetDock(hint, Dock.Bottom); layout.Children.Add(hint);
        }
        layout.Children.Add(Detach(_dashConsole));
        card.Child = layout;
        return card;
    }

    /// <summary>Takes a kept control out of the previous redraw so it can be placed in the new one.</summary>
    private static T Detach<T>(T element) where T : FrameworkElement
    {
        switch (element.Parent)
        {
            case Panel panel: panel.Children.Remove(element); break;
            case Decorator decorator: decorator.Child = null; break;
            case ContentControl content: content.Content = null; break;
        }
        return element;
    }

    /// <summary>Redraws the dashboard, keeping the cursor in the command box if you were typing.</summary>
    private void RebuildDashboard()
    {
        if (_currentPage != "Dashboard") return;
        var typing = _dashCommand?.IsKeyboardFocusWithin == true;
        var caret = _dashCommand?.CaretIndex ?? 0;
        PageContent.Content = BuildDashboard();
        if (typing && _dashCommand is { IsEnabled: true } box)
        {
            PageContent.UpdateLayout();
            box.Focus();
            box.CaretIndex = Math.Min(caret, box.Text.Length);
        }
    }

    /// <summary>Automatic backups for the selected server: an on/off switch, when they last ran, and Back Up Now.</summary>
    private UIElement BuildBackupsCard(ServerProfile profile)
    {
        var card = Card(); card.Padding = new Thickness(12);
        var stack = new StackPanel(); card.Child = stack;
        stack.Children.Add(TitleRow("backup", "Backups"));

        var toggle = new CheckBox
        {
            Content = profile.AutomaticBackupsEnabled ? $"Automatic backups ON (every {FormatMinutes(profile.BackupIntervalMinutes)})" : "Automatic backups OFF",
            IsChecked = profile.AutomaticBackupsEnabled, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 6),
            ToolTip = "Backs up the whole server folder on a timer, even while it's running (saving is paused for a moment). Interval and how many to keep: Backups page."
        };
        toggle.Foreground = profile.AutomaticBackupsEnabled ? (Brush)FindResource("AccentBrightBrush") : (Brush)FindResource("MutedTextBrush");
        toggle.Click += (_, _) =>
        {
            profile.AutomaticBackupsEnabled = toggle.IsChecked == true;
            _backend!.SaveProfiles();
            PrototypeStatus.Text = profile.AutomaticBackupsEnabled ? $"Automatic backups turned on for {profile.Name}." : $"Automatic backups turned off for {profile.Name}.";
            RebuildDashboard();
        };
        stack.Children.Add(toggle);

        var backups = Safe(() => _backend!.Backups.List(profile), (IReadOnlyList<BackupRecord>)[]);
        var latest = backups.MaxBy(b => b.CreatedAt);
        stack.Children.Add(InfoLine("Last backup", latest is null ? "Never" : $"{latest.CreatedText} ({latest.Type})"));
        if (profile.AutomaticBackupsEnabled)
        {
            var due = (profile.LastAutomaticBackupAt ?? DateTimeOffset.Now) + TimeSpan.FromMinutes(Math.Max(5, profile.BackupIntervalMinutes));
            stack.Children.Add(InfoLine("Next automatic", due <= DateTimeOffset.Now ? "Within a minute" : due.LocalDateTime.ToString("HH:mm")));
        }
        stack.Children.Add(InfoLine("Kept", $"{backups.Count} backup{(backups.Count == 1 ? "" : "s")}, {profile.BackupRetentionCount} automatic at most"));

        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var now = ActionButton(_dashBackupRunning ? "Backing up…" : "Back Up Now", async (_, _) =>
        {
            if (_dashBackupRunning) return;
            _dashBackupRunning = true; RebuildDashboard();
            try { var made = await _backend!.CreateBackupAsync(); PrototypeStatus.Text = $"Backup saved: {made.Name}"; }
            catch (Exception ex) { ShowError("Backup failed", ex); }
            finally { _dashBackupRunning = false; RebuildDashboard(); }
        }, "GreenActionButton");
        now.IsEnabled = !_dashBackupRunning;
        buttons.Children.Add(now);
        buttons.Children.Add(ActionButton("Backups…", (_, _) => Navigate("Auto Backups")));
        stack.Children.Add(buttons);
        return card;
    }

    private bool _dashBackupRunning;

    private static string FormatMinutes(int minutes) =>
        minutes % 1440 == 0 ? $"{minutes / 1440} day{(minutes == 1440 ? "" : "s")}"
        : minutes % 60 == 0 ? $"{minutes / 60} hour{(minutes == 60 ? "" : "s")}"
        : $"{minutes} min";

    /// <summary>
    /// The addresses players type into Minecraft to join the selected server: this PC,
    /// the home network, and the internet (public IP looked up only when asked).
    /// </summary>
    private UIElement BuildConnectCard(ServerProfile profile)
    {
        if (DateTimeOffset.Now - _lanAddressesAt > TimeSpan.FromSeconds(30))
        {
            _lanAddresses = NetworkAddressService.GetLanAddresses();
            _overlayAddresses = NetworkAddressService.GetOverlayAddresses();
            _lanAddressesAt = DateTimeOffset.Now;
        }
        var port = profile.Port;
        var lan = _lanAddresses.FirstOrDefault();

        // Compact: smaller text and tighter rows than the other cards.
        var card = Card(); card.Padding = new Thickness(10, 6, 10, 6); card.Margin = new Thickness(0, 8, 0, 0);
        TextElement.SetFontSize(card, 10.5);
        var stack = new StackPanel(); card.Child = stack;
        stack.Children.Add(TitleRow("network", $"How to Connect to {profile.Name}"));

        var rows = new Grid();
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(135) });
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rows.ColumnDefinitions.Add(new ColumnDefinition());
        void AddRow(string label, string? address, UIElement? action, string note)
        {
            var row = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 1) };
            Grid.SetRow(name, row); rows.Children.Add(name);
            var value = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (address is not null)
            {
                value.Children.Add(new TextBox { Text = address, IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 10.5, MinWidth = 150, Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(0, 1, 4, 1), VerticalContentAlignment = VerticalAlignment.Center });
                value.Children.Add(Compact(ActionButton("Copy", (_, _) => { try { Clipboard.SetText(address); PrototypeStatus.Text = $"Copied {address}"; } catch { } })));
            }
            if (action is Button button) Compact(button);
            if (action is not null) value.Children.Add(action);
            Grid.SetRow(value, row); Grid.SetColumn(value, 1); rows.Children.Add(value);
            var hint = Muted(note); hint.VerticalAlignment = VerticalAlignment.Center; hint.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetRow(hint, row); Grid.SetColumn(hint, 2); rows.Children.Add(hint);
        }

        AddRow("This PC", $"localhost:{port}", null, "Play on the same computer that runs the server.");
        AddRow("Same network (LAN)", lan is null ? null : $"{lan}:{port}", null,
            lan is null ? "No local network connection found." : "Friends on your Wi-Fi or home network.");

        if (_backend!.GetBedrockPort(profile) is int bedrockPort)
            AddRow("Bedrock players", lan is null ? $"localhost:{bedrockPort}" : $"{lan}:{bedrockPort}", null,
                $"Phones, consoles and Windows Bedrock: use this address and port. Over the internet, forward UDP port {bedrockPort} too.");

        foreach (var (network, address) in _overlayAddresses)
            AddRow(network, $"{address}:{port}", null, $"Friends who joined your {network} network. No port forwarding needed.");

        UIElement publicAction;
        if (_publicAddress is not null) publicAction = new TextBlock();
        else
        {
            var show = ActionButton(_publicAddressLoading ? "Looking up…" : "Show public address", async (_, _) =>
            {
                if (_backend is null || _publicAddressLoading) return;
                _publicAddressLoading = true; RefreshDashboard();
                try { _publicAddress = await _backend.Network.GetPublicAddressAsync(); }
                catch (Exception ex) { PrototypeStatus.Text = $"Couldn't look up the public address: {ex.Message}"; }
                finally { _publicAddressLoading = false; RefreshDashboard(); }
            });
            show.IsEnabled = !_publicAddressLoading;
            show.ToolTip = "Asks api.ipify.org for this network's public IP. Only happens when you click.";
            publicAction = show;
        }
        AddRow("Internet", _publicAddress is null ? null : $"{_publicAddress}:{port}", publicAction,
            lan is null ? $"Forward TCP port {port} on your router to this PC." : $"Needs TCP port {port} forwarded on your router to {lan}.");
        // Easiest option for people who can't (or don't want to) change router settings.
        var playit = ActionButton("Open playit.gg", (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("https://playit.gg/download") { UseShellExecute = true }); } catch { }
        });
        playit.ToolTip = "Opens playit.gg in your browser. MystTiq doesn't install or run anything for it.";
        AddRow("No port forwarding?", null, playit,
            $"Free tunnel service: install its app, add a \"Minecraft Java\" tunnel to local port {port}, and share the address it gives you.");
        stack.Children.Add(rows);

        var tip = Muted($"In Minecraft: Multiplayer → Add Server, then paste the address. Each server running at the same time needs its own port. If Windows Firewall asks about Java, allow it on private networks.");
        tip.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(tip);
        return card;
    }

    private void RefreshDashboard() => RebuildDashboard();

    /// <summary>Every server profile with its port and state, and a Start/Stop button for each.</summary>
    private UIElement BuildAllServersCard()
    {
        var card = Card(); card.Padding = new Thickness(12); card.Margin = new Thickness(0, 8, 0, 0);
        var stack = new StackPanel(); stack.Children.Add(TitleRow("server", "All Servers"));
        if (_backend is null || _backend.Servers.Count == 0)
        {
            stack.Children.Add(Muted("No servers yet. Use Create Server to add one."));
            card.Child = stack; return card;
        }

        var stripe = new SolidColorBrush(Color.FromArgb(0x26, 0x80, 0x80, 0x80));
        var index = 0;
        foreach (var profile in _backend.Servers)
        {
            var running = _backend.IsServerRunning(profile);
            var rowBorder = new Border { Background = index++ % 2 == 0 ? stripe : Brushes.Transparent, CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 5, 4, 0), Margin = new Thickness(0, 2, 0, 0) };
            var row = new Grid();
            rowBorder.Child = row;
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 5) };
            var name = new TextBlock { FontWeight = FontWeights.SemiBold };
            name.Inlines.Add(new System.Windows.Documents.Run("● ") { Foreground = new SolidColorBrush(running ? Color.FromRgb(0x4C, 0xC9, 0x4C) : profile.RuntimeState == "Failed" ? Color.FromRgb(0xE0, 0x55, 0x55) : Color.FromRgb(0x8A, 0x8A, 0x8A)) });
            name.Inlines.Add(new System.Windows.Documents.Run((ReferenceEquals(profile, _backend.SelectedServer) ? "▶ " : string.Empty) + profile.Name));
            text.Children.Add(name);
            text.Children.Add(Muted($"{profile.Type} {profile.Version}   •   Port {profile.Port}   •   {profile.MemoryGb} GB   •   {(running || _backend.IsRestartPending(profile) || profile.RuntimeState == "Failed" ? profile.RuntimeState : Directory.Exists(profile.Folder) ? "Stopped" : "Folder missing (drive disconnected?)")}"));
            row.Children.Add(text);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var target = profile;
            if (!ReferenceEquals(profile, _backend.SelectedServer))
                buttons.Children.Add(ActionButton("Select", (_, _) => ServerPicker.SelectedItem = target));
            if (_backend.IsRestartPending(profile))
                buttons.Children.Add(ActionButton("Cancel restart", async (_, _) => await RunServerAction("Cancel restart", target, b => b.StopGracefullyAsync(target, TimeSpan.FromSeconds(1)))));
            else buttons.Children.Add(running
                ? ActionButton("■ Stop", async (_, _) => await RunServerAction("Stop", target, async b =>
                    {
                        if (!await b.StopGracefullyAsync(target, TimeSpan.FromSeconds(20)))
                            MessageBox.Show($"{target.Name} did not stop within 20 seconds. Select it and use Kill only if you are certain it is stuck.", "Stop timeout", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }), "DangerButton")
                : ActionButton("▶ Start", async (_, _) => { if (await ConfirmJavaAsync(target)) await RunServerAction("Start", target, b => b.StartAsync(target)); }, "GreenActionButton"));
            Grid.SetColumn(buttons, 1); row.Children.Add(buttons);
            stack.Children.Add(rowBorder);
        }
        card.Child = stack; return card;
    }

    /// <summary>
    /// Checks the server's Java before starting. When it's missing or too old, MystTiq uses (or
    /// offers to download) the right Temurin runtime and points the server at it.
    /// </summary>
    private async Task<bool> ConfirmJavaAsync(ServerProfile profile)
    {
        var java = await ResolveJavaAsync(profile.JavaPath, profile.Version);
        if (java is null) return false;
        _backend?.SetJavaPath(profile, java);
        return true;
    }

    /// <summary>
    /// The java.exe to use for a Minecraft version: <paramref name="javaPath"/> when it works, else a
    /// Java MystTiq already downloaded, else (if the user agrees) a fresh Temurin download. Null means don't go ahead.
    /// </summary>
    private async Task<string?> ResolveJavaAsync(string? javaPath, string? minecraftVersion)
    {
        javaPath = string.IsNullOrWhiteSpace(javaPath) ? "java" : javaPath.Trim();
        var result = await JavaDetector.ValidateAsync(javaPath, minecraftVersion);
        if (result.IsValid) return javaPath;
        // Versions MystTiq cannot read (custom or imported servers) are only checked for a working Java.
        var versionKnown = System.Text.RegularExpressions.Regex.IsMatch(minecraftVersion ?? string.Empty, @"^\d+\.\d+");
        if (result.Installation is { MajorVersion: > 0 } && !versionKnown) return javaPath;
        if (_backend is null) return null;

        var needed = JavaRuntimeService.RuntimeFor(result.RequiredMajorVersion);
        if (_backend.JavaRuntimes.FindInstalled(needed) is { } downloaded) return downloaded;

        var download = MessageBox.Show(this,
            $"{result.Message}\n\nDownload Java {needed} now? MystTiq gets Eclipse Temurin from adoptium.net (about 50 MB, SHA-256 checked) and keeps it in its own folder for your servers. Nothing else on your PC changes.",
            "Java needed", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (download == MessageBoxResult.Yes)
        {
            try { return await RunWithProgressAsync($"Getting Java {needed}", progress => _backend!.JavaRuntimes.EnsureAsync(needed, progress)); }
            catch (Exception ex) { ShowError("Java download failed", ex); return null; }
        }
        if (result.Installation is null) return null;
        return MessageBox.Show(this, $"{result.Message}\n\nThe server will most likely fail to start. Continue anyway?", "Java version", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes
            ? javaPath : null;
    }

    /// <summary>Runs a long task behind a small progress window; the main window is disabled meanwhile.</summary>
    private async Task<T> RunWithProgressAsync<T>(string title, Func<IProgress<string>, Task<T>> work)
    {
        var text = new TextBlock { Text = title + "…", TextWrapping = TextWrapping.Wrap };
        var bar = new ProgressBar { IsIndeterminate = true, Height = 8, Margin = new Thickness(0, 12, 0, 0) };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(text); panel.Children.Add(bar);
        var window = new Window
        {
            Title = title, Owner = this, Width = 460, SizeToContent = SizeToContent.Height, Content = panel,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.ToolWindow,
            Background = (Brush)FindResource("AppBackground"), Foreground = (Brush)FindResource("TextBrush")
        };
        var finished = false;
        window.Closing += (_, e) => { if (!finished) e.Cancel = true; };
        IsEnabled = false;
        window.Show();
        try { return await work(new Progress<string>(message => text.Text = message)); }
        finally
        {
            finished = true;
            window.Close();
            IsEnabled = true;
        }
    }

    private async Task RunServerAction(string action, ServerProfile profile, Func<NativeBackendController, Task> work)
    {
        if (_backend is null) return;
        try { await work(_backend); }
        catch (Exception ex) { ShowError($"{action} {profile.Name} failed", ex); }
        RefreshShellStatus();
        RebuildDashboard();
    }

    private UIElement BuildCreateServerPage()
    {
        if (_backend is null) return new TextBlock { Text = "Backend is not initialized." };

        var rootPanel = new StackPanel();
        var import = Card(); import.Padding = new Thickness(16); import.Margin = new Thickness(0, 0, 0, 8);
        var importStack = new StackPanel(); importStack.Children.Add(TitleRow("create", "Add an Existing Minecraft Server"));
        importStack.Children.Add(new TextBlock { Text = "Select an existing server folder. MystTiq will detect its server JAR and add it to the server list without changing the server files.", TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("MutedTextBrush"), Margin = new Thickness(0, 0, 0, 10) });
        importStack.Children.Add(ActionButton("Browse Existing Server…", (_, _) => ImportExistingServer()));
        import.Child = importStack; rootPanel.Children.Add(import);

        var create = Card(); create.Padding = new Thickness(16);
        var outer = new StackPanel();
        outer.Children.Add(TitleRow("server", "Install a New Minecraft Server"));
        outer.Children.Add(new TextBlock
        {
            Text = "Choose a server implementation and Minecraft version. MystTiq will download the correct server JAR, create the folder and server.properties, and add the new server profile.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("MutedTextBrush"),
            Margin = new Thickness(0, 0, 0, 12)
        });

        var form = new Grid();
        for (var i = 0; i < 10; i++) form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        form.ColumnDefinitions.Add(new ColumnDefinition());

        var name = new TextBox { Text = "Minecraft Server", Margin = new Thickness(0, 3, 0, 3) };
        var installRoot = new TextBox { Text = @"C:\GameServers\Minecraft", Margin = new Thickness(0, 3, 0, 3) };
        var folder = new TextBox { IsReadOnly = true, Margin = new Thickness(0, 3, 0, 3) };
        var type = new ComboBox { ItemsSource = _backend.SupportedServerTypes, SelectedItem = "Paper", Margin = new Thickness(0, 3, 0, 3) };
        var version = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, Margin = new Thickness(0, 3, 0, 3), MinWidth = 180 };
        var memory = new TextBox { Text = "4", Margin = new Thickness(0, 3, 0, 3) };
        var port = new TextBox { Text = _backend.SuggestFreePort().ToString(), Margin = new Thickness(0, 3, 0, 3), ToolTip = "Each server needs its own port. The next free one is filled in for you." };
        var customJar = new TextBox { Margin = new Thickness(0, 3, 0, 3), IsEnabled = false };
        var java = new TextBox { Text = "java", Margin = new Thickness(0, 3, 0, 3) };
        var provider = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("MutedTextBrush"), Margin = new Thickness(0, 6, 0, 3) };

        AddFormRow(form, 0, "Server name", name);
        AddFormRow(form, 1, "Install root", installRoot);
        AddFormRow(form, 2, "Server folder", folder);
        AddFormRow(form, 3, "Server type", type);
        AddFormRow(form, 4, "Minecraft version", version);
        AddFormRow(form, 5, "Memory (GB)", memory);
        AddFormRow(form, 6, "Port", port);
        AddFormRow(form, 7, "Custom server JAR", customJar);
        AddFormRow(form, 8, "Java executable", java);
        AddFormRow(form, 9, "Download source", provider);
        outer.Children.Add(form);

        // The Minecraft EULA must be accepted by the user, not on their behalf.
        var eulaLink = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Minecraft End User License Agreement")) { NavigateUri = new Uri("https://aka.ms/MinecraftEULA") };
        eulaLink.RequestNavigate += (_, e) => { try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { } e.Handled = true; };
        var eulaText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        eulaText.Inlines.Add("I have read and accept the ");
        eulaText.Inlines.Add(eulaLink);
        var eula = new CheckBox { Content = eulaText, Margin = new Thickness(0, 10, 0, 0) };
        outer.Children.Add(eula);

        var status = new TextBlock
        {
            Text = "Choose a server type and version.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("MutedTextBrush"),
            Margin = new Thickness(0, 12, 0, 0)
        };
        outer.Children.Add(status);

        static string SafeFolderName(string value)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string((value ?? string.Empty).Trim().Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim().TrimEnd('.');
            return string.IsNullOrWhiteSpace(cleaned) ? "Minecraft Server" : cleaned;
        }

        void UpdateServerFolder()
        {
            try
            {
                var basePath = string.IsNullOrWhiteSpace(installRoot.Text) ? @"C:\GameServers\Minecraft" : installRoot.Text.Trim();
                folder.Text = Path.Combine(basePath, SafeFolderName(name.Text));
            }
            catch
            {
                folder.Text = string.Empty;
            }
        }

        void UpdateProviderText()
        {
            var selectedType = type.SelectedItem?.ToString() ?? "Paper";
            provider.Text = selectedType switch
            {
                "Vanilla" => "Mojang official server downloads • installed as server.jar",
                "Paper" => "PaperMC Downloads Service • latest stable build when available • installed as server.jar",
                "Purpur" => "PurpurMC Downloads API • latest build for the selected Minecraft version • installed as server.jar",
                "Folia" => "PaperMC Downloads Service (Folia) • installed as server.jar",
                "Fabric" => "Fabric Metadata API executable server launcher • installed as server.jar",
                "Forge" => "Official Forge installer (maven.minecraftforge.net, SHA-1 checked) • runs once with Java, takes a few minutes",
                "NeoForge" => "Official NeoForge installer (maven.neoforged.net, SHA-1 checked) • runs once with Java, takes a few minutes",
                "Mohist" => "Hybrid: Forge mods + Bukkit plugins • MohistMC downloads (SHA-256 checked) • first start downloads its libraries",
                "Youer" => "Hybrid: NeoForge mods + Bukkit plugins • MohistMC downloads (SHA-256 checked) • first start downloads its libraries",
                "Arclight" => "Hybrid: Forge/NeoForge mods + Bukkit plugins • Arclight downloads (SHA-1 checked) • first start downloads its libraries",
                "Custom JAR" => "Local JAR selected below • copied into the server folder as server.jar",
                _ => "Automatic server download"
            };
        }

        async Task LoadVersionsAsync()
        {
            var selectedType = type.SelectedItem?.ToString() ?? "Paper";
            UpdateProviderText();
            var custom = selectedType.Equals("Custom JAR", StringComparison.OrdinalIgnoreCase);
            customJar.IsEnabled = custom;
            version.IsEnabled = !custom;
            if (custom)
            {
                version.ItemsSource = null;
                version.Text = string.Empty;
                status.Text = "Choose the custom server JAR you want MystTiq to copy into the new server folder.";
                return;
            }

            try
            {
                version.IsEnabled = false;
                status.Text = $"Loading available {selectedType} Minecraft versions…";
                var versions = await _backend.GetAvailableVersionsAsync(selectedType);
                version.ItemsSource = versions;
                version.IsEnabled = true;
                if (versions.Count > 0)
                {
                    version.SelectedIndex = 0;
                    status.Text = $"{versions.Count} {selectedType} Minecraft version(s) available. The selected build will be downloaded automatically.";
                }
                else
                {
                    status.Text = $"No downloadable {selectedType} versions were returned by the provider.";
                }
            }
            catch (Exception ex)
            {
                version.IsEnabled = true;
                status.Text = $"Could not load {selectedType} versions: {ex.Message}. You may type a version manually and try the install.";
            }
        }

        name.TextChanged += (_, _) => UpdateServerFolder();
        installRoot.TextChanged += (_, _) => UpdateServerFolder();
        type.SelectionChanged += async (_, _) => await LoadVersionsAsync();
        UpdateServerFolder();
        UpdateProviderText();

        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(ActionButton("Browse Install Root…", (_, _) =>
        {
            var d = PickFolder(installRoot.Text);
            if (d is not null) installRoot.Text = d;
        }));
        var customBrowse = ActionButton("Browse Custom JAR…", (_, _) =>
        {
            var f = PickFile("Java archives (*.jar)|*.jar|All files (*.*)|*.*", installRoot.Text);
            if (f is not null) customJar.Text = f;
        });
        actions.Children.Add(customBrowse);
        actions.Children.Add(ActionButton("Browse Java…", (_, _) =>
        {
            var f = PickFile("Java executable (java.exe)|java.exe|Executable files (*.exe)|*.exe|All files (*.*)|*.*");
            if (f is not null) java.Text = f;
        }));

        Button? installButton = null;
        installButton = ActionButton("Install Server", async (_, _) =>
        {
            if (_backend is null || installButton is null) return;
            var selectedType = type.SelectedItem?.ToString() ?? "Paper";
            var selectedVersion = version.SelectedItem?.ToString() ?? version.Text?.Trim() ?? string.Empty;
            if (!int.TryParse(memory.Text, out var gb)) gb = 4;
            if (!int.TryParse(port.Text, out var serverPort) || serverPort is < 1 or > 65535)
            {
                status.Text = "Enter a port between 1 and 65535.";
                return;
            }
            if (eula.IsChecked != true)
            {
                status.Text = "Accept the Minecraft EULA to install a server.";
                return;
            }

            // Forge/NeoForge installers and the first start need a suitable Java; fix that up front.
            if (!selectedType.Equals("Custom JAR", StringComparison.OrdinalIgnoreCase))
            {
                var resolvedJava = await ResolveJavaAsync(java.Text, selectedVersion);
                if (resolvedJava is null) { status.Text = "Install cancelled: no suitable Java."; return; }
                java.Text = resolvedJava;
            }

            try
            {
                installButton.IsEnabled = false;
                status.Text = selectedType.Equals("Custom JAR", StringComparison.OrdinalIgnoreCase)
                    ? $"Installing custom server into {folder.Text}…"
                    : $"Downloading and installing {selectedType} for Minecraft {selectedVersion}…";

                var profile = await _backend.InstallServerAsync(
                    name.Text,
                    folder.Text,
                    selectedType,
                    selectedVersion,
                    gb,
                    java.Text,
                    serverPort,
                    eulaAccepted: true,
                    customJarPath: customJar.Text);

                ServerPicker.SelectedItem = profile;
                status.Text = $"Installed {profile.Type} {profile.Version} successfully in {profile.Folder}.";
                MessageBox.Show($"Server installed successfully.\n\n{profile.Name}\n{profile.Type} {profile.Version}\n{profile.Folder}", "MystTiq", MessageBoxButton.OK, MessageBoxImage.Information);
                Navigate("Dashboard");
            }
            catch (Exception ex)
            {
                status.Text = $"Install failed: {ex.Message}";
                App.WriteStartupLog("Server installation failed", ex);
                MessageBox.Show(ex.Message, "Server installation failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                installButton.IsEnabled = eula.IsChecked == true;
            }
        }, "GreenActionButton");
        // Modpack install reuses this form (name, folder, memory, Java, port, EULA); the pack decides version and loader.
        Button? modpackButton = null;
        modpackButton = ActionButton("Install Modrinth Modpack (.mrpack)…", async (_, _) =>
        {
            if (_backend is null || modpackButton is null) return;
            var pack = PickFile("Modrinth modpack (*.mrpack)|*.mrpack");
            if (pack is null) return;
            if (!int.TryParse(memory.Text, out var gb)) gb = 6;
            if (!int.TryParse(port.Text, out var serverPort) || serverPort is < 1 or > 65535) { status.Text = "Enter a port between 1 and 65535."; return; }
            if (eula.IsChecked != true) { status.Text = "Accept the Minecraft EULA to install a server."; return; }
            try
            {
                var packJava = await ResolveJavaAsync(java.Text, ModpackReader.Read(pack).MinecraftVersion);
                if (packJava is null) { status.Text = "Install cancelled: no suitable Java."; return; }
                java.Text = packJava;
            }
            catch (Exception ex) { status.Text = $"Modpack install failed: {ex.Message}"; return; }
            try
            {
                modpackButton.IsEnabled = false; installButton!.IsEnabled = false;
                var progress = new Progress<string>(message => status.Text = message);
                var (profile, plan) = await _backend.InstallModpackAsync(pack, name.Text, folder.Text, gb, java.Text, serverPort, eulaAccepted: true, progress);
                ServerPicker.SelectedItem = profile;
                status.Text = $"Installed {plan.Name} {plan.PackVersion} ({plan.Loader} {plan.MinecraftVersion}).";
                MessageBox.Show($"Modpack installed.\n\n{plan.Name} {plan.PackVersion}\n{plan.Loader} {plan.LoaderVersion} for Minecraft {plan.MinecraftVersion}\n{plan.ServerFiles.Count} server file(s); {plan.SkippedClientOnly} client-only file(s) skipped.\n\nPlayers need the same modpack installed in their game to join.", "MystTiq", MessageBoxButton.OK, MessageBoxImage.Information);
                Navigate("Dashboard");
            }
            catch (Exception ex)
            {
                status.Text = $"Modpack install failed: {ex.Message}";
                App.WriteStartupLog("Modpack installation failed", ex);
                MessageBox.Show(ex.Message, "Modpack installation failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { modpackButton.IsEnabled = eula.IsChecked == true; installButton!.IsEnabled = eula.IsChecked == true; }
        });
        modpackButton.ToolTip = "Uses the name, folder, memory, Java and port above. The modpack decides the Minecraft version and loader.";
        installButton.IsEnabled = false;
        modpackButton.IsEnabled = false;
        eula.Checked += (_, _) => { installButton.IsEnabled = true; modpackButton.IsEnabled = true; };
        eula.Unchecked += (_, _) => { installButton.IsEnabled = false; modpackButton.IsEnabled = false; };
        actions.Children.Add(installButton);
        actions.Children.Add(modpackButton);
        outer.Children.Add(actions);

        create.Child = outer;
        rootPanel.Children.Add(create);
        rootPanel.Loaded += async (_, _) => await LoadVersionsAsync();
        return rootPanel;
    }

    private UIElement BuildConsolePage()
    {
        var root = new Grid(); root.RowDefinitions.Add(new RowDefinition()); root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _consoleOutputBox = new TextBox
        {
            Text = _backend is null ? string.Empty : string.Join(Environment.NewLine, _backend.ConsoleSnapshot()),
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"), FontSize = 12, MinHeight = 500
        };
        root.Children.Add(_consoleOutputBox);
        var commandGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) }; commandGrid.ColumnDefinitions.Add(new ColumnDefinition()); commandGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var command = new TextBox { MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center };
        command.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { SendConsoleCommand(command); e.Handled = true; } };
        commandGrid.Children.Add(command);
        var send = ActionButton("Send", (_, _) => SendConsoleCommand(command), "GreenActionButton"); Grid.SetColumn(send, 1); commandGrid.Children.Add(send);
        Grid.SetRow(commandGrid, 1); root.Children.Add(commandGrid);
        Dispatcher.BeginInvoke(() => { _consoleOutputBox?.ScrollToEnd(); });
        return root;
    }

    private UIElement BuildWorldsPage()
    {
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        var stack = new StackPanel(); var data = _backend!.Worlds.Scan(profile);
        var grid = DataGridFor(data, 360); stack.Children.Add(grid);
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ActionButton("Refresh", (_, _) => Navigate("Worlds")));
        buttons.Children.Add(ActionButton("Open Folder", (_, _) => { if (grid.SelectedItem is WorldRecord w) OpenFolder(w.FolderPath); }));
        buttons.Children.Add(ActionButton("Rename", (_, _) => { if (grid.SelectedItem is WorldRecord w) { var n = Prompt("Rename World", "New world folder name:", w.Name); if (!string.IsNullOrWhiteSpace(n)) { _backend.Worlds.Rename(profile, w, n); Navigate("Worlds"); } } }));
        buttons.Children.Add(ActionButton("Backup World", async (_, _) => { if (grid.SelectedItem is WorldRecord w) { var path = Path.Combine(_backend.BackupRoot, profile.Name, $"{w.Name}_{DateTime.Now:yyyyMMdd_HHmmss}.zip"); Directory.CreateDirectory(Path.GetDirectoryName(path)!); await _backend.Worlds.CreateArchiveAsync(w, path); MessageBox.Show($"World backup created:\n{path}", "World Backup"); } }));
        buttons.Children.Add(ActionButton("Import ZIP", (_, _) => { var f = PickFile("ZIP archives (*.zip)|*.zip"); if (f is null) return; var n = Prompt("Import World", "World folder name:", Path.GetFileNameWithoutExtension(f)); if (!string.IsNullOrWhiteSpace(n)) { _backend.Worlds.ImportArchive(profile, f, n); Navigate("Worlds"); } }));
        buttons.Children.Add(ActionButton("Delete", (_, _) => { if (grid.SelectedItem is WorldRecord w && Confirm($"Delete world '{w.Name}' permanently?")) { _backend.Worlds.Delete(w); Navigate("Worlds"); } }, "DangerButton"));
        stack.Children.Add(buttons); return stack;
    }

    private UIElement BuildPlayersPage()
    {
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        var stack = new StackPanel();
        var card = Card(); card.Padding = new Thickness(12);
        var inner = new StackPanel(); card.Child = inner;
        inner.Children.Add(TitleRow("players", "Players"));
        var canSend = _backend!.CanSendCommands;
        inner.Children.Add(Muted(canSend
            ? "Everyone who has joined this server. Who's online updates live; last seen is when the server last saved the player."
            : _backend.IsRecoveredProcess
                ? "Everyone who has joined this server. This server was started outside MystTiq, so the buttons can't send commands to it."
                : "Everyone who has joined this server. Start it to kick, ban or make players admins; the whitelist and operators can also be changed while it's stopped on their own tabs."));

        _playersGrid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single, MinHeight = 300, MaxHeight = 560, Margin = new Thickness(0, 8, 0, 0), AlternationCount = 2 };
        _playersGrid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "HeaderBrush");
        var status = new DataGridTemplateColumn { Header = "Status", Width = new DataGridLength(110) };
        var statusCell = new FrameworkElementFactory(typeof(TextBlock));
        statusCell.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(KnownPlayer.Status)) { Converter = new StatusDotConverter() });
        statusCell.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(KnownPlayer.Status)) { Converter = new StatusBrushConverter() });
        statusCell.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        statusCell.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        status.CellTemplate = new DataTemplate { VisualTree = statusCell };
        _playersGrid.Columns.Add(new DataGridTextColumn { Header = "Player", Binding = new System.Windows.Data.Binding(nameof(KnownPlayer.Name)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _playersGrid.Columns.Add(status);
        _playersGrid.Columns.Add(new DataGridTextColumn { Header = "Last seen", Binding = new System.Windows.Data.Binding(nameof(KnownPlayer.LastSeenText)), Width = new DataGridLength(130) });
        _playersGrid.Columns.Add(new DataGridTextColumn { Header = "Roles", Binding = new System.Windows.Data.Binding(nameof(KnownPlayer.Roles)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _playersFor = profile;
        RefreshPlayersList();
        inner.Children.Add(_playersGrid);

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ActionButton("Refresh", (_, _) => { if (_backend.CanSendCommands) _backend.RequestPlayers(); RefreshPlayersList(); }));
        Button Command(string text, string command, string style = "SmallButton") { var b = ActionButton(text, (_, _) => PlayerCommand(command), style); b.IsEnabled = canSend; return b; }
        buttons.Children.Add(Command("Make Admin", "op"));
        buttons.Children.Add(Command("Remove Admin", "deop"));
        buttons.Children.Add(Command("Kick", "kick", "WarningButton"));
        buttons.Children.Add(Command("Ban", "ban", "DangerButton"));
        buttons.Children.Add(Command("Unban", "pardon"));
        buttons.Children.Add(ActionButton("Inventory…", (_, _) => Navigate("Inventories")));
        inner.Children.Add(buttons);
        stack.Children.Add(card);
        if (canSend) _backend.RequestPlayers();
        return stack;
    }

    private DataGrid? _playersGrid;
    private ServerProfile? _playersFor;

    /// <summary>Reloads the players list, keeping the selected player selected.</summary>
    private void RefreshPlayersList()
    {
        if (_playersGrid is null || _backend is null || _playersFor is null || !ReferenceEquals(_playersFor, _backend.SelectedServer)) return;
        var selected = (_playersGrid.SelectedItem as KnownPlayer)?.Name;
        var folder = _playersFor.Folder;
        var players = Safe(() => KnownPlayers.Read(folder, _backend.OnlinePlayers), (IReadOnlyList<KnownPlayer>)[]);
        _playersGrid.ItemsSource = players;
        if (selected is not null) _playersGrid.SelectedItem = players.FirstOrDefault(p => p.Name.Equals(selected, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class StatusDotConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => $"● {value}";
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
    }

    private sealed class StatusBrushConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => value switch
        {
            "Online" => new SolidColorBrush(Color.FromRgb(0x4C, 0xC9, 0x4C)),
            "Banned" => new SolidColorBrush(Color.FromRgb(0xE0, 0x55, 0x55)),
            _ => new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)),
        };
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
    }

    /// <summary>
    /// Players' inventories, armour and ender chests read from the world's playerdata files, with a
    /// search across everyone ("who has the netherite?"). Read-only.
    /// </summary>
    private UIElement BuildInventoriesPage()
    {
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        var root = new StackPanel();
        var card = Card(); card.Padding = new Thickness(12);
        var stack = new StackPanel(); card.Child = stack;
        stack.Children.Add(TitleRow("players", "Player Inventories"));
        stack.Children.Add(Muted("What each player is carrying, wearing and has in their ender chest, including modded items and what's inside shulker boxes. It's read from the last save: the server saves online players every few minutes and when they leave. Nothing is changed."));

        var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var player = new ComboBox { MinWidth = 200, Margin = new Thickness(0, 0, 6, 6) };
        var search = new TextBox { MinWidth = 240, Margin = new Thickness(0, 0, 6, 6), ToolTip = "Find an item by name, id or mod, e.g. diamond, create:wrench or create" };
        row.Children.Add(new TextBlock { Text = "Player:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) });
        row.Children.Add(player);
        row.Children.Add(new TextBlock { Text = "Find item:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 6) });
        row.Children.Add(search);
        stack.Children.Add(row);
        var status = Muted("Reading player data…");
        stack.Children.Add(status);

        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, MinHeight = 280, MaxHeight = 520, Margin = new Thickness(0, 8, 0, 0) };
        grid.Columns.Add(new DataGridTextColumn { Header = "Player", Binding = new System.Windows.Data.Binding(nameof(InventoryItem.Player)), Width = DataGridLength.Auto });
        grid.Columns.Add(new DataGridTextColumn { Header = "Where", Binding = new System.Windows.Data.Binding(nameof(InventoryItem.Where)), Width = DataGridLength.Auto });
        grid.Columns.Add(new DataGridTextColumn { Header = "Item", Binding = new System.Windows.Data.Binding(nameof(InventoryItem.Name)), Width = new DataGridLength(1.2, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Count", Binding = new System.Windows.Data.Binding(nameof(InventoryItem.Count)), Width = DataGridLength.Auto });
        grid.Columns.Add(new DataGridTextColumn { Header = "Mod", Binding = new System.Windows.Data.Binding(nameof(InventoryItem.Mod)), Width = DataGridLength.Auto });
        grid.Columns.Add(new DataGridTextColumn { Header = "Details", Binding = new System.Windows.Data.Binding(nameof(InventoryItem.Details)), Width = new DataGridLength(2, DataGridLengthUnitType.Star), ElementStyle = WrapStyle() });
        grid.Columns.Add(new DataGridTextColumn { Header = "Id", Binding = new System.Windows.Data.Binding(nameof(InventoryItem.Id)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        stack.Children.Add(grid);

        IReadOnlyList<PlayerSnapshot> players = [];
        void Apply()
        {
            var selected = player.SelectedItem as PlayerSnapshot;
            var text = search.Text.Trim();
            var items = (selected is null ? players.SelectMany(p => p.Items) : selected.Items)
                .Where(i => text.Length == 0 || i.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || i.Id.Contains(text, StringComparison.OrdinalIgnoreCase) || i.Details.Contains(text, StringComparison.OrdinalIgnoreCase))
                .ToList();
            grid.ItemsSource = items;
            if (players.Count == 0) return;
            status.Text = selected is not null
                ? $"{selected.Summary}  •  saved {selected.SavedAt:g}" + (text.Length > 0 ? $"  •  {items.Count} matching stack(s), {items.Sum(i => i.Count)} item(s)" : string.Empty)
                : text.Length > 0
                    ? $"{items.Sum(i => i.Count)} '{text}' item(s) in {items.Count} stack(s), held by {items.Select(i => i.Player).Distinct().Count()} of {players.Count} players."
                    : $"{players.Count} players, {items.Count} stacks. Pick a player, or type to find an item across everyone.";
        }
        player.SelectionChanged += (_, _) => Apply();
        search.TextChanged += (_, _) => Apply();

        async Task LoadAsync()
        {
            status.Text = "Reading player data…";
            try
            {
                players = await Task.Run(() => PlayerInventoryService.ReadAll(profile.Folder));
                var choices = new List<object> { "All players" };
                choices.AddRange(players);
                player.ItemsSource = choices;
                player.SelectedIndex = 0;
                if (players.Count == 0) status.Text = $"No player data yet in {PlayerInventoryService.PlayerDataFolder(profile.Folder)}. It appears after someone has joined.";
                Apply();
            }
            catch (Exception ex) { status.Text = $"Couldn't read player data: {ex.Message}"; }
        }

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ActionButton("Refresh", async (_, _) => await LoadAsync()));
        buttons.Children.Add(ActionButton("Save Now and Refresh", async (_, _) =>
        {
            if (!_backend!.IsServerRunning(profile) || !_backend.GetInstanceCanSendCommands(profile)) { status.Text = "The server isn't running, so the files are already up to date."; await LoadAsync(); return; }
            try { _backend.SendCommand(profile, "save-all"); } catch (Exception ex) { status.Text = ex.Message; return; }
            status.Text = "Asked the server to save…";
            await Task.Delay(3000);
            await LoadAsync();
        }, "GreenActionButton"));
        buttons.Children.Add(ActionButton("Open Folder", (_, _) => { var folder = PlayerInventoryService.PlayerDataFolder(profile.Folder); if (Directory.Exists(folder)) OpenFolder(folder); else status.Text = "There's no playerdata folder yet."; }));
        stack.Children.Add(buttons);
        root.Children.Add(card);
        _ = LoadAsync();
        return root;
    }

    /// <summary>
    /// Whitelist or operator list for the selected server: add by name, remove, and (for the
    /// whitelist) turn it on or off. Works whether the server is running or stopped.
    /// </summary>
    private UIElement BuildPlayerListPage(string fileName)
    {
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        var isOps = fileName == PlayerListFiles.Ops;
        var page = isOps ? "Operators" : "Whitelist";
        var card = Card(); card.Padding = new Thickness(16);
        var stack = new StackPanel(); card.Child = stack;
        stack.Children.Add(TitleRow(isOps ? "players" : "players_nav", isOps ? "Operators (admins)" : "Whitelist"));
        stack.Children.Add(Muted(isOps
            ? "Operators can use admin commands in game, such as /gamemode, /kick and /stop. Only add people you trust."
            : "With the whitelist on, only the players listed here can join. Recommended for private servers."));

        if (!isOps)
        {
            var enforced = new CheckBox { Content = "Only allow players on the whitelist", IsChecked = PlayerListFiles.IsWhitelistEnforced(profile.Folder), Margin = new Thickness(0, 10, 0, 4) };
            enforced.Click += (_, _) =>
            {
                try { _backend!.SetWhitelistEnforced(profile, enforced.IsChecked == true); }
                catch (Exception ex) { ShowError("Could not change the whitelist", ex); }
                Navigate(page);
            };
            stack.Children.Add(enforced);
        }

        var players = PlayerListFiles.Read(profile.Folder, fileName);
        var list = new ListBox { ItemsSource = players.Select(p => isOps ? $"{p.Name}  (level {p.Level})" : p.Name).ToList(), MinHeight = 200, Margin = new Thickness(0, 8, 0, 8) };
        stack.Children.Add(list);
        if (players.Count == 0) stack.Children.Add(Muted(isOps ? "No operators yet." : "Nobody is on the whitelist yet."));

        var row = new WrapPanel();
        var nameBox = new TextBox { Width = 200, Margin = new Thickness(0, 0, 6, 6), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Minecraft Java username" };
        row.Children.Add(nameBox);
        async Task AddAsync()
        {
            try
            {
                await _backend!.AddToPlayerListAsync(profile, fileName, nameBox.Text);
                if (_backend.IsServerRunning(profile)) await Task.Delay(800); // the server writes the file itself
            }
            catch (Exception ex) { ShowError($"Could not add to the {page.ToLowerInvariant()}", ex); }
            Navigate(page);
        }
        row.Children.Add(ActionButton(isOps ? "Make Operator" : "Add to Whitelist", async (_, _) => await AddAsync(), "GreenActionButton"));
        nameBox.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) await AddAsync(); };
        row.Children.Add(ActionButton("Remove Selected", async (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var player = players[list.SelectedIndex];
            try
            {
                _backend!.RemoveFromPlayerList(profile, fileName, player.Name);
                if (_backend.IsServerRunning(profile)) await Task.Delay(800);
            }
            catch (Exception ex) { ShowError("Could not remove the player", ex); }
            Navigate(page);
        }, "DangerButton"));
        stack.Children.Add(row);
        stack.Children.Add(Muted(_backend!.IsServerRunning(profile)
            ? "The server is running, so changes are sent as Minecraft commands and apply straight away."
            : PlayerListFiles.IsOnlineMode(profile.Folder)
                ? "The server is stopped. Names are checked with Mojang when you add them, and changes apply at the next start."
                : "The server is stopped and in offline mode. Changes apply at the next start."));
        return card;
    }

    /// <summary>
    /// One page for server add-ons: plugins on Paper/Purpur/Folia, mods on Fabric.
    /// Shows what's installed and a Modrinth search filtered to what this server can run.
    /// </summary>
    private UIElement BuildAddonsPage()
    {
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        var kinds = AddonKinds.KindsFor(profile);
        if (kinds.Count == 0)
            return MessagePage("Add-ons", $"{profile.Type} servers can't load plugins or mods.\n\nTo use add-ons, create a Paper, Purpur, or Folia server (plugins) or a Fabric, Forge or NeoForge server (mods). If this server already is one of those, set its type in Settings.");

        // Hybrid servers (Mohist, Arclight…) load mods and plugins: let the user switch between them.
        var kind = kinds.Contains(_addonView) ? _addonView : kinds[0];
        var noun = AddonKinds.Noun(kind);
        var nouns = noun + "s";
        var root = new StackPanel();
        if (kinds.Count > 1)
        {
            var switchCard = Card(); switchCard.Padding = new Thickness(12); switchCard.Margin = new Thickness(0, 0, 0, 8);
            var switchRow = new WrapPanel(); switchCard.Child = switchRow;
            switchRow.Children.Add(new TextBlock { Text = $"{profile.Type} runs Forge mods and Bukkit plugins together. Showing: ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6), TextWrapping = TextWrapping.Wrap });
            foreach (var option in kinds)
            {
                var label = option == AddonKind.Mod ? "Mods (mods folder)" : "Plugins (plugins folder)";
                switchRow.Children.Add(ActionButton(label, (_, _) => { _addonView = option; Navigate("Add-ons"); }, option == kind ? "GreenActionButton" : "SmallButton"));
            }
            root.Children.Add(switchCard);
        }

        // Installed add-ons
        var installedCard = Card(); installedCard.Padding = new Thickness(12); installedCard.Margin = new Thickness(0, 0, 0, 8);
        var installed = new StackPanel(); installedCard.Child = installed;
        installed.Children.Add(TitleRow("plugins_nav", $"Installed {nouns} ({AddonKinds.FolderName(kind)} folder)"));
        var grid = new DataGrid { ItemsSource = _backend!.Plugins.List(profile, kind), AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, MinHeight = 160, CanUserAddRows = false };
        grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new System.Windows.Data.Binding(nameof(PluginRecord.Name)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Version", Binding = new System.Windows.Data.Binding(nameof(PluginRecord.Version)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new System.Windows.Data.Binding(nameof(PluginRecord.StatusText)), Width = DataGridLength.Auto });
        grid.Columns.Add(new DataGridTextColumn { Header = "Health", Binding = new System.Windows.Data.Binding(nameof(PluginRecord.HealthText)), Width = DataGridLength.Auto });
        grid.Columns.Add(new DataGridTextColumn { Header = "Needs", Binding = new System.Windows.Data.Binding(nameof(PluginRecord.Dependencies)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        installed.Children.Add(grid);
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ActionButton("Install from File…", (_, _) => { var file = PickFile($"{char.ToUpper(noun[0]) + noun[1..]} JAR (*.jar)|*.jar"); if (file is null) return; try { _backend.Plugins.Install(profile, file, Confirm($"Overwrite an existing {noun} with the same filename if necessary?"), kind); } catch (Exception ex) { ShowError($"Could not install {noun}", ex); } Navigate("Add-ons"); }));
        buttons.Children.Add(ActionButton("Enable / Disable", (_, _) => { if (grid.SelectedItem is PluginRecord p) { _backend.Plugins.SetEnabled(p, !p.IsEnabled); Navigate("Add-ons"); } }));
        buttons.Children.Add(ActionButton("Delete", (_, _) => { if (grid.SelectedItem is PluginRecord p && Confirm($"Delete {noun} '{p.Name}'?")) { _backend.Plugins.Delete(p); Navigate("Add-ons"); } }, "DangerButton"));
        buttons.Children.Add(ActionButton("Open Folder", (_, _) => { Directory.CreateDirectory(_backend.Plugins.GetPluginFolder(profile, kind)); OpenFolder(_backend.Plugins.GetPluginFolder(profile, kind)); }));
        installed.Children.Add(buttons);
        installed.Children.Add(Muted($"Changes take effect the next time the server starts."));
        root.Children.Add(installedCard);
        if (kind == AddonKind.Mod) root.Children.Add(BuildModCheckCard(profile));

        // Modrinth search
        var browseCard = Card(); browseCard.Padding = new Thickness(12);
        var browse = new StackPanel(); browseCard.Child = browse;
        browse.Children.Add(TitleRow("search", $"Find {nouns} on Modrinth"));
        browse.Children.Add(Muted($"Only server-side {nouns} for {profile.Type} {profile.Version} are shown. Every download is checked against Modrinth's SHA-512 hash."));
        if (profile.Type.Equals("Fabric", StringComparison.OrdinalIgnoreCase))
        {
            var fabricApiInstalled = _backend.Plugins.List(profile).Any(p => p.FileName.StartsWith("fabric-api", StringComparison.OrdinalIgnoreCase));
            if (!fabricApiInstalled)
            {
                var hint = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                hint.Children.Add(new TextBlock { Text = "Most Fabric mods need Fabric API. ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) });
                hint.Children.Add(ActionButton("Install Fabric API", async (_, _) => await InstallAddonAsync(() => _backend.InstallAddonByIdAsync("fabric-api"), "Fabric API"), "GreenActionButton"));
                browse.Children.Add(hint);
            }
        }
        var searchRow = new DockPanel { Margin = new Thickness(0, 8, 0, 8) };
        var searchButton = ActionButton("Search", (_, _) => { }, "GreenActionButton");
        DockPanel.SetDock(searchButton, Dock.Right); searchRow.Children.Add(searchButton);
        var query = new TextBox { Margin = new Thickness(0, 0, 6, 6), ToolTip = $"Search by name, e.g. {(kind == AddonKind.Mod ? "lithium" : "luckperms")}" };
        searchRow.Children.Add(query);
        browse.Children.Add(searchRow);
        var results = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, MinHeight = 200, CanUserAddRows = false };
        results.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new System.Windows.Data.Binding(nameof(PluginCatalogItem.Name)), Width = new DataGridLength(1.2, DataGridLengthUnitType.Star) });
        results.Columns.Add(new DataGridTextColumn { Header = "Author", Binding = new System.Windows.Data.Binding(nameof(PluginCatalogItem.Author)), Width = DataGridLength.Auto });
        results.Columns.Add(new DataGridTextColumn { Header = "Downloads", Binding = new System.Windows.Data.Binding(nameof(PluginCatalogItem.DownloadsText)), Width = DataGridLength.Auto });
        results.Columns.Add(new DataGridTextColumn { Header = "Description", Binding = new System.Windows.Data.Binding(nameof(PluginCatalogItem.Description)), Width = new DataGridLength(2.5, DataGridLengthUnitType.Star) });
        browse.Children.Add(results);
        var status = Muted("Type a name and press Search. Leave it empty to see the most popular.");
        status.Margin = new Thickness(0, 6, 0, 0);
        browse.Children.Add(status);

        async Task RunSearchAsync()
        {
            try
            {
                searchButton.IsEnabled = false; status.Text = "Searching Modrinth…";
                var found = await _backend.SearchAddonsAsync(query.Text.Trim(), addonKind: kind);
                results.ItemsSource = found;
                status.Text = found.Count == 0 ? $"No compatible {nouns} found." : $"{found.Count} result(s). Select one and press Install.";
            }
            catch (Exception ex) { status.Text = $"Search failed: {ex.Message}"; }
            finally { searchButton.IsEnabled = true; }
        }
        searchButton.Click += async (_, _) => await RunSearchAsync();
        query.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) await RunSearchAsync(); };

        var install = ActionButton($"Install Selected {char.ToUpper(noun[0]) + noun[1..]}", async (_, _) =>
        {
            if (results.SelectedItem is not PluginCatalogItem item) { status.Text = $"Select a {noun} in the results first."; return; }
            await InstallAddonAsync(() => _backend.InstallAddonAsync(item, addonKind: kind), item.Name);
        }, "GreenActionButton");
        install.Margin = new Thickness(0, 8, 6, 0);
        browse.Children.Add(install);
        root.Children.Add(browseCard);
        return root;
    }

    /// <summary>
    /// Mod check: reads every mod JAR the way the loader will and lists what will stop the server
    /// starting (missing or duplicate mods, wrong Minecraft version or loader, client-only mods).
    /// </summary>
    private UIElement BuildModCheckCard(ServerProfile profile)
    {
        var card = Card(); card.Padding = new Thickness(12); card.Margin = new Thickness(0, 0, 0, 8);
        var stack = new StackPanel(); card.Child = stack;
        stack.Children.Add(TitleRow("health", "Check Mods"));
        stack.Children.Add(Muted("Finds missing required mods, the same mod installed twice, mods for another Minecraft version or loader, and client-only mods, before you start the server. Large packs take a few seconds."));
        var status = Muted(string.Empty); status.Margin = new Thickness(0, 6, 0, 0);
        var issues = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, CanUserAddRows = false, MaxHeight = 320, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        issues.Columns.Add(new DataGridTextColumn { Header = "", Binding = new System.Windows.Data.Binding(nameof(ModIssue.SeverityText)), Width = DataGridLength.Auto });
        issues.Columns.Add(new DataGridTextColumn { Header = "Mod", Binding = new System.Windows.Data.Binding(nameof(ModIssue.Mod)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        issues.Columns.Add(new DataGridTextColumn { Header = "Problem", Binding = new System.Windows.Data.Binding(nameof(ModIssue.Problem)), Width = new DataGridLength(2, DataGridLengthUnitType.Star), ElementStyle = WrapStyle() });
        issues.Columns.Add(new DataGridTextColumn { Header = "What to do", Binding = new System.Windows.Data.Binding(nameof(ModIssue.Fix)), Width = new DataGridLength(1.5, DataGridLengthUnitType.Star), ElementStyle = WrapStyle() });
        Button? run = null;
        run = ActionButton("Check Mods", async (_, _) =>
        {
            run!.IsEnabled = false; status.Text = "Reading mods…";
            try
            {
                var folder = _backend!.Plugins.GetPluginFolder(profile, AddonKind.Mod);
                var (mods, found) = await Task.Run(() =>
                {
                    var list = ModInspector.ReadFolder(folder);
                    return (list, ModInspector.Check(list, profile.Type, profile.Version));
                });
                issues.ItemsSource = found;
                issues.Visibility = found.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                var errors = found.Count(i => i.Severity == ModIssueSeverity.Error);
                var enabledCount = mods.Count(m => m.Enabled);
                status.Text = found.Count == 0
                    ? $"Checked {enabledCount} enabled mods: no problems found."
                    : $"Checked {enabledCount} enabled mods: {errors} problem(s) that will stop the server starting, {found.Count - errors} warning(s).";
            }
            catch (Exception ex) { status.Text = $"Couldn't check the mods: {ex.Message}"; }
            finally { run!.IsEnabled = true; }
        }, "GreenActionButton");
        run.Margin = new Thickness(0, 8, 6, 0);
        stack.Children.Add(run);
        stack.Children.Add(status);
        stack.Children.Add(issues);
        return card;
    }

    private static Style WrapStyle()
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        return style;
    }

    /// <summary>
    /// Bedrock crossplay: installs Geyser + Floodgate so Bedrock players (phones, consoles,
    /// Windows) can join this Java server, and lets you pick the Bedrock UDP port.
    /// </summary>
    private UIElement BuildCrossplayPage()
    {
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        if (AddonKinds.For(profile) == AddonKind.None || profile.Type.Equals("Folia", StringComparison.OrdinalIgnoreCase) || profile.Type.Equals("Forge", StringComparison.OrdinalIgnoreCase))
            return MessagePage("Bedrock Crossplay", $"Crossplay needs a Paper, Purpur, Fabric or NeoForge server. {profile.Name} runs {profile.Type}.");

        var card = Card(); card.Padding = new Thickness(16);
        var stack = new StackPanel(); card.Child = stack;
        stack.Children.Add(TitleRow("players", "Let Bedrock players join"));
        stack.Children.Add(Muted("Installs Geyser and Floodgate from Modrinth. Bedrock players on phones, consoles and Windows can then join this Java server without owning Java Edition. Java players are unaffected."));

        var installed = _backend!.IsCrossplayInstalled(profile);
        var port = _backend.GetBedrockPort(profile);
        var state = !installed ? "Not installed."
            : port is null ? "Installed. Start the server once so Geyser creates its settings; MystTiq then picks a free Bedrock port."
            : $"Installed. Bedrock players connect on UDP port {port}.";
        stack.Children.Add(new TextBlock { Text = state, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 6), TextWrapping = TextWrapping.Wrap });

        var buttons = new WrapPanel();
        if (!installed)
        {
            buttons.Children.Add(ActionButton("Install Crossplay", async (_, _) =>
            {
                try
                {
                    PrototypeStatus.Text = "Installing Geyser and Floodgate…";
                    var names = await _backend.InstallCrossplayAsync();
                    MessageBox.Show(this, $"Installed {string.Join(", ", names)}.\n\nRestart the server to turn crossplay on.", "Bedrock Crossplay", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex) { ShowError("Could not install crossplay", ex); }
                Navigate("Bedrock Crossplay");
            }, "GreenActionButton"));
        }
        else if (port is int current)
        {
            var portBox = new TextBox { Text = current.ToString(), Width = 80, Margin = new Thickness(0, 0, 6, 6), VerticalContentAlignment = VerticalAlignment.Center };
            buttons.Children.Add(new TextBlock { Text = "Bedrock UDP port", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) });
            buttons.Children.Add(portBox);
            buttons.Children.Add(ActionButton("Save Port", (_, _) =>
            {
                try
                {
                    if (!int.TryParse(portBox.Text, out var chosen)) throw new InvalidOperationException("Enter a port number.");
                    _backend.ConfigureCrossplay(profile, chosen);
                    MessageBox.Show(this, $"Bedrock port set to {chosen}. Restart the server for it to take effect.", "Bedrock Crossplay");
                }
                catch (Exception ex) { ShowError("Could not save the Bedrock port", ex); }
                Navigate("Bedrock Crossplay");
            }));
        }
        stack.Children.Add(buttons);
        stack.Children.Add(Muted("Each crossplay server needs its own Bedrock port. MystTiq moves it automatically if two running servers would clash. To play over the internet, forward this UDP port on your router as well as the Java TCP port."));
        return card;
    }

    private async Task InstallAddonAsync(Func<Task<PluginRecord>> install, string name)
    {
        try
        {
            PrototypeStatus.Text = $"Installing {name}…";
            var record = await install();
            var needs = record.Dependencies is { Length: > 0 } d && d != "—" ? $"\n\nIt needs: {d}. Install those too if they aren't already." : string.Empty;
            MessageBox.Show(this, $"Installed {record.Name} {record.Version}.{needs}\n\nRestart the server to load it.", "Add-on installed", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ShowError($"Could not install {name}", ex); }
        Navigate("Add-ons");
    }

    private UIElement BuildDatapacksPage()
    {
        if (!TryGetPrimaryWorld(out var worldFolder, out var unavailable)) return unavailable;
        var stack = new StackPanel(); var packs = _backend!.Datapacks.Scan(worldFolder); var grid = DataGridFor(packs, 360); stack.Children.Add(grid);
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ActionButton("Install Datapack…", (_, _) => { var f = PickFile("Datapack ZIP (*.zip)|*.zip"); if (f is null) return; _backend.Datapacks.Install(f, worldFolder); Navigate("Datapacks"); }, "GreenActionButton"));
        buttons.Children.Add(ActionButton("Enable / Disable", (_, _) => { if (grid.SelectedItem is DatapackRecord d) { _backend.Datapacks.SetEnabled(d, !d.Enabled); Navigate("Datapacks"); } }));
        buttons.Children.Add(ActionButton("Delete", (_, _) => { if (grid.SelectedItem is DatapackRecord d && Confirm($"Delete datapack '{d.Name}'?")) { _backend.Datapacks.Remove(d); Navigate("Datapacks"); } }, "DangerButton"));
        buttons.Children.Add(ActionButton("Open Datapacks Folder", (_, _) => OpenFolder(Path.Combine(worldFolder, "datapacks"))));
        stack.Children.Add(buttons); return stack;
    }

    private UIElement BuildResourcePacksPage()
    {
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        var card = Card(); card.Padding = new Thickness(16); var stack = new StackPanel(); stack.Children.Add(TitleRow("resourcepacks", "Server Resource Pack"));
        var url = new TextBox { Text = ReadServerProperty("resource-pack"), Margin = new Thickness(0, 4, 0, 8), ToolTip = "Direct HTTP/HTTPS URL to the resource-pack ZIP" };
        var sha = new TextBox { Text = ReadServerProperty("resource-pack-sha1"), Margin = new Thickness(0, 4, 0, 8), ToolTip = "SHA-1 hash" };
        var required = new CheckBox { Content = "Require resource pack", IsChecked = string.Equals(ReadServerProperty("require-resource-pack"), "true", StringComparison.OrdinalIgnoreCase), Margin = new Thickness(0, 4, 0, 10) };
        stack.Children.Add(new TextBlock { Text = "Download URL" }); stack.Children.Add(url); stack.Children.Add(new TextBlock { Text = "SHA-1" }); stack.Children.Add(sha); stack.Children.Add(required);
        var buttons = new WrapPanel();
        buttons.Children.Add(ActionButton("Validate Local ZIP…", (_, _) => { var f = PickFile("Resource-pack ZIP (*.zip)|*.zip"); if (f is null) return; var result = _backend!.ResourcePacks.Validate(f); sha.Text = result.Sha1; MessageBox.Show($"Valid resource pack.\nSHA-1: {result.Sha1}\nSize: {FormatBytes(result.SizeBytes)}", "Resource Pack"); }));
        buttons.Children.Add(ActionButton("Apply", (_, _) => { var errors = _backend!.ResourcePacks.ValidateDownloadSettings(url.Text, sha.Text); if (errors.Count > 0) { MessageBox.Show(string.Join(Environment.NewLine, errors), "Resource Pack", MessageBoxButton.OK, MessageBoxImage.Warning); return; } _backend.ResourcePacks.ApplyToProperties(Path.Combine(profile.Folder, "server.properties"), url.Text.Trim(), sha.Text.Trim(), required.IsChecked == true); MessageBox.Show("Resource-pack settings saved.", "Resource Pack"); }, "GreenActionButton"));
        buttons.Children.Add(ActionButton("Clear", (_, _) => { _backend!.ResourcePacks.ClearFromProperties(Path.Combine(profile.Folder, "server.properties")); Navigate("Resource Packs"); }, "WarningButton"));
        stack.Children.Add(buttons); card.Child = stack; return card;
    }

    private UIElement BuildTemplatesPage()
    {
        if (_backend is null) return MessagePage("Templates", "Backend is not initialized.");
        var templates = _backend.Templates.GetBuiltInTemplates(); var root = new StackPanel(); var grid = DataGridFor(templates, 300); root.Children.Add(grid);
        var preview = new TextBox { IsReadOnly = true, AcceptsReturn = true, MinHeight = 150, Margin = new Thickness(0, 8, 0, 0), FontFamily = new FontFamily("Consolas") }; root.Children.Add(preview);
        grid.SelectionChanged += (_, _) => { if (grid.SelectedItem is ServerTemplate t) preview.Text = _backend.Templates.Preview(t); };
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ActionButton("Apply to Selected Server", (_, _) => { if (grid.SelectedItem is not ServerTemplate t) return; var profile = _backend.RequireSelected(); var errors = _backend.Templates.Validate(t); if (errors.Count > 0) { MessageBox.Show(string.Join(Environment.NewLine, errors)); return; } if (Confirm($"Apply template '{t.Name}' to {profile.Name}? This updates matching server.properties values.")) { _backend.Templates.Apply(t, profile.Folder); MessageBox.Show("Template applied."); } }, "GreenActionButton"));
        root.Children.Add(buttons); return root;
    }

    private UIElement BuildPluginPacksPage()
    {
        if (_backend is null) return MessagePage("Plugin Packs", "Backend is not initialized.");
        var packs = _backend.PluginPacks.GetBuiltInPacks(); var root = new StackPanel(); var grid = DataGridFor(packs, 280); root.Children.Add(grid);
        var preview = new TextBox { IsReadOnly = true, AcceptsReturn = true, MinHeight = 150, Margin = new Thickness(0, 8, 0, 0), FontFamily = new FontFamily("Consolas") }; root.Children.Add(preview);
        grid.SelectionChanged += (_, _) => { if (grid.SelectedItem is PluginPack p) preview.Text = _backend.PluginPacks.Preview(p); };
        var note = Card(); note.Padding = new Thickness(12); note.Margin = new Thickness(0, 8, 0, 0); note.Child = new TextBlock { Text = "Plugin Packs are curated Modrinth project groups. MystTiq resolves a compatible release for the selected Minecraft version and installs each JAR into the server's plugins folder.", TextWrapping = TextWrapping.Wrap }; root.Children.Add(note);
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(ActionButton("Install Selected Pack", async (_, _) => { if (grid.SelectedItem is not PluginPack pack) { MessageBox.Show("Select a plugin pack first."); return; } try { var result = await _backend.InstallPluginPackAsync(pack); var message = $"Installed {result.Installed.Count} plugin(s):\n" + string.Join("\n", result.Installed); if (result.Skipped.Count > 0) message += $"\n\nSkipped {result.Skipped.Count}:\n" + string.Join("\n", result.Skipped); MessageBox.Show(message, "Plugin Pack"); Navigate("Add-ons"); } catch (Exception ex) { ShowError("Plugin pack installation failed", ex); } }, "GreenActionButton"));
        actions.Children.Add(ActionButton("Open Add-ons", (_, _) => Navigate("Add-ons")));
        root.Children.Add(actions);
        return root;
    }

    /// <summary>TPS and MSPT tiles for a server: the latest reading, or why there isn't one.</summary>
    private (string TpsText, string TpsNote, double TpsValue, string MsptText, string MsptNote, double MsptValue) TpsTiles(ServerProfile? profile)
    {
        if (_backend is null || profile is null || !_backend.IsServerRunning(profile)) return ("—", "Stopped", 0, "—", "Stopped", 0);
        var instance = _backend.InstanceFor(profile);
        if (instance.LastTps is { } reading && instance.LastTpsAt is { } at && DateTimeOffset.Now - at < ServerInstance.TpsInterval * 2)
        {
            var tps = reading.Tps ?? 0;
            var age = DateTimeOffset.Now - at;
            var note = tps >= 19.5 ? "Running smoothly" : tps >= 15 ? "Some lag" : "Heavy lag";
            return ($"{tps:0.0}", $"{note} · {(age.TotalSeconds < 60 ? $"{age.TotalSeconds:0}s ago" : $"{age.TotalMinutes:0}m ago")}", tps * 5,
                reading.Mspt is { } mspt ? $"{mspt:0.0} ms" : "—", reading.Mspt is { } m ? (m <= 50 ? "Under 50 ms keeps up" : "Over 50 ms: falling behind") : "Not reported by this server", reading.Mspt is { } v ? Math.Min(100, v * 2) : 0);
        }
        var why = TpsParser.CommandFor(profile.Type, profile.Version) is null || instance.TpsUnsupported ? "Not available for this server type"
            : !_appSettings.MeasureTps ? "Turned off in Settings → App"
            : !instance.IsReady ? "Waiting for start-up" : "Measuring…";
        return ("—", why, 0, "—", why, 0);
    }

    /// <summary>
    /// Live stats: TPS, MSPT, CPU, memory and players for the selected server with 30-minute
    /// charts, and a table of every running server.
    /// </summary>
    private UIElement BuildPerformancePage()
    {
        if (_backend is null) return MessagePage("Performance", "Backend is not initialized.");
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        var root = new StackPanel();
        var running = _backend.IsServerRunning(profile);
        var instance = _backend.InstanceFor(profile);
        var history = instance.Stats.Snapshot();
        var last = history.Count > 0 ? history[^1] : null;

        var metrics = new UniformGrid { Columns = 6 };
        var (tpsText, tpsNote, tpsValue, msptText, msptNote, msptValue) = TpsTiles(profile);
        metrics.Children.Add(Metric("tps", "TPS", tpsText, tpsNote, tpsValue));
        metrics.Children.Add(Metric("mspt", "MSPT", msptText, msptNote, msptValue));
        var cpu = running && last is not null ? last.CpuPercent : 0;
        metrics.Children.Add(Metric("cpu", "CPU", running && last is not null ? $"{cpu:N1}%" : "—", $"Of all {Environment.ProcessorCount} CPU threads", cpu));
        var memory = running && last is not null ? last.MemoryMb : 0;
        var allocatedMb = profile.MemoryGb * 1024d;
        metrics.Children.Add(Metric("memory", "MEMORY", running && last is not null ? $"{memory / 1024:N1} GB" : "—", allocatedMb > 0 ? $"Max heap {profile.MemoryGb} GB (Java uses a bit more)" : "", allocatedMb > 0 ? Math.Min(100, memory * 100 / allocatedMb) : 0));
        var maxPlayers = ReadServerPropertyInt("max-players", 20);
        var players = _backend.OnlinePlayers.Count;
        metrics.Children.Add(Metric("players", "PLAYERS", running ? $"{players} / {maxPlayers}" : "—", running ? "Online now" : "Stopped", maxPlayers > 0 ? players * 100d / maxPlayers : 0));
        metrics.Children.Add(Metric("clock", "UPTIME", running ? FormatDuration(_backend.Uptime) : "—", _backend.IsRecoveredProcess ? "Recovered process" : running ? "Managed by MystTiq" : "", running ? 100 : 0));
        root.Children.Add(metrics);

        // Charts
        var charts = new UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
        charts.Children.Add(StatChart("TPS (20 is perfect)", history.Select(s => s.Tps).ToList(), 20, v => $"{v:0.0}"));
        charts.Children.Add(StatChart("MSPT (under 50 ms keeps up)", history.Select(s => s.Mspt).ToList(), Math.Max(60, history.Max(s => s.Mspt) ?? 0), v => $"{v:0} ms"));
        charts.Children.Add(StatChart("CPU", history.Select(s => (double?)s.CpuPercent).ToList(), 100, v => $"{v:0}%"));
        charts.Children.Add(StatChart("Memory", history.Select(s => (double?)(s.MemoryMb / 1024)).ToList(), Math.Max(1, Math.Max(profile.MemoryGb * 1.25, history.Count > 0 ? history.Max(s => s.MemoryMb) / 1024 : 0)), v => $"{v:0.0} GB"));
        charts.Children.Add(StatChart("Players", history.Select(s => (double?)s.Players).ToList(), Math.Max(4, history.Count > 0 ? history.Max(s => s.Players) + 1 : 4), v => $"{v:0}"));
        root.Children.Add(charts);
        if (history.Count < 2)
            root.Children.Add(Muted(running ? "Charts fill in over the next few minutes (a reading every 15 seconds, the last 30 minutes kept)." : "Start the server to see live stats."));

        // Every running server
        var all = _backend.Servers.Where(_backend.IsServerRunning).ToList();
        if (all.Count > 1)
        {
            var card = Card(); card.Padding = new Thickness(12); card.Margin = new Thickness(0, 8, 0, 0);
            var stack = new StackPanel(); card.Child = stack;
            stack.Children.Add(TitleRow("server", "All Running Servers"));
            var table = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            string[] headers = ["Server", "TPS", "MSPT", "CPU", "Memory", "Players", "Uptime"];
            for (var c = 0; c < headers.Length; c++) table.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 0 ? new GridLength(2, GridUnitType.Star) : new GridLength(1, GridUnitType.Star) });
            void Cell(string text, int row, int column, bool bold = false)
            {
                var cell = new TextBlock { Text = text, Margin = new Thickness(0, 2, 8, 2), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetRow(cell, row); Grid.SetColumn(cell, column); table.Children.Add(cell);
            }
            table.RowDefinitions.Add(new RowDefinition());
            for (var c = 0; c < headers.Length; c++) Cell(headers[c], 0, c, bold: true);
            for (var i = 0; i < all.Count; i++)
            {
                var server = all[i];
                var serverInstance = _backend.InstanceFor(server);
                var sample = serverInstance.Stats.Snapshot() is { Count: > 0 } samples ? samples[^1] : null;
                var tps = serverInstance.LastTps;
                table.RowDefinitions.Add(new RowDefinition());
                Cell(server.Name, i + 1, 0);
                Cell(tps?.Tps is { } t ? $"{t:0.0}" : "—", i + 1, 1);
                Cell(tps?.Mspt is { } m ? $"{m:0.0} ms" : "—", i + 1, 2);
                Cell(sample is not null ? $"{sample.CpuPercent:0}%" : "—", i + 1, 3);
                Cell(sample is not null ? $"{sample.MemoryMb / 1024:0.0} GB" : "—", i + 1, 4);
                Cell($"{serverInstance.OnlinePlayers.Count}", i + 1, 5);
                Cell(FormatDuration(serverInstance.Uptime), i + 1, 6);
            }
            stack.Children.Add(table);
            root.Children.Add(card);
        }

        var info = Card(); info.Padding = new Thickness(14); info.Margin = new Thickness(0, 8, 0, 0);
        info.Child = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = TpsParser.CommandFor(profile.Type, profile.Version) is { } command
            ? $"TPS comes from the server's own \"{command}\" command, sent once a minute while MystTiq's window is open (its reply is kept out of the console). Turn it off in Settings → App. For a full breakdown of what's causing lag, install the Spark mod or plugin."
            : $"{profile.Type} {profile.Version} has no built-in TPS command, so only CPU, memory and players are shown. The Spark mod or plugin can measure TPS." };
        root.Children.Add(info);
        return root;
    }

    /// <summary>A small line chart of the last 30 minutes. Gaps (no reading) break the line.</summary>
    private Border StatChart(string title, IReadOnlyList<double?> values, double max, Func<double, string> format)
    {
        var card = Card(); card.Padding = new Thickness(10); card.Margin = new Thickness(0, 0, 8, 8);
        var stack = new StackPanel(); card.Child = stack;
        var latest = values.LastOrDefault(v => v is not null);
        var header = new DockPanel();
        var now = new TextBlock { Text = latest is { } l ? format(l) : "—", FontWeight = FontWeights.SemiBold };
        DockPanel.SetDock(now, Dock.Right); header.Children.Add(now);
        header.Children.Add(new TextBlock { Text = title, Foreground = (Brush)FindResource("MutedTextBrush") });
        stack.Children.Add(header);

        const double width = 600, height = 70;
        var canvas = new Canvas { Width = width, Height = height, Background = Brushes.Transparent };
        canvas.Children.Add(new System.Windows.Shapes.Line { X1 = 0, X2 = width, Y1 = height, Y2 = height, Stroke = (Brush)FindResource("MutedTextBrush"), StrokeThickness = 0.5, Opacity = 0.5 });
        var brush = (Brush)FindResource("AccentBrightBrush");
        var step = width / Math.Max(1, StatsHistory.Capacity - 1);
        var offset = StatsHistory.Capacity - values.Count; // newest on the right
        System.Windows.Shapes.Polyline? line = null;
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] is not { } value) { line = null; continue; }
            if (line is null) { line = new System.Windows.Shapes.Polyline { Stroke = brush, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round }; canvas.Children.Add(line); }
            line.Points.Add(new Point((offset + i) * step, height - Math.Clamp(value / Math.Max(max, 0.0001), 0, 1) * (height - 2) - 1));
        }
        stack.Children.Add(new Viewbox { Stretch = Stretch.Fill, Height = height, Child = canvas, Margin = new Thickness(0, 6, 0, 0) });
        stack.Children.Add(new TextBlock { Text = "last 30 minutes", FontSize = 10, Foreground = (Brush)FindResource("MutedTextBrush"), HorizontalAlignment = HorizontalAlignment.Right });
        return card;
    }

    private UIElement BuildHealthPage()
    {
        if (!TrySelected(out _, out var unavailable)) return unavailable;
        var root = new StackPanel(); var status = new TextBlock { Text = "Run the analyzer to score installation, Java, EULA, memory, backups, and plugin platform.", Margin = new Thickness(0, 0, 0, 8) }; root.Children.Add(status);
        var grid = new DataGrid { AutoGenerateColumns = true, IsReadOnly = true, MinHeight = 350 }; root.Children.Add(grid);
        root.Children.Add(ActionButton("Analyze Server", async (_, _) => { try { status.Text = "Analyzing…"; var report = await _backend!.AnalyzeHealthAsync(); grid.ItemsSource = report.Checks; status.Text = $"Health score: {report.Score}/100 — {report.Grade}"; } catch (Exception ex) { ShowError("Health analysis failed", ex); } }, "GreenActionButton"));
        return root;
    }

    /// <summary>
    /// Crash reports and the latest log, explained: the likely cause, the mod or plugin involved,
    /// and what to do. Reads files only.
    /// </summary>
    private UIElement BuildLogAnalyzerPage()
    {
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        var root = new StackPanel();

        var findings = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, MinHeight = 160, MaxHeight = 460, Margin = new Thickness(0, 6, 0, 0) };
        findings.Columns.Add(new DataGridTextColumn { Header = "", Binding = new System.Windows.Data.Binding(nameof(CrashFinding.SeverityText)), Width = DataGridLength.Auto });
        findings.Columns.Add(new DataGridTextColumn { Header = "What happened", Binding = new System.Windows.Data.Binding(nameof(CrashFinding.Title)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = WrapStyle() });
        findings.Columns.Add(new DataGridTextColumn { Header = "Why", Binding = new System.Windows.Data.Binding(nameof(CrashFinding.Explanation)), Width = new DataGridLength(2, DataGridLengthUnitType.Star), ElementStyle = WrapStyle() });
        findings.Columns.Add(new DataGridTextColumn { Header = "What to do", Binding = new System.Windows.Data.Binding(nameof(CrashFinding.Fix)), Width = new DataGridLength(1.6, DataGridLengthUnitType.Star), ElementStyle = WrapStyle() });
        findings.Columns.Add(new DataGridTextColumn { Header = "From the file", Binding = new System.Windows.Data.Binding(nameof(CrashFinding.Evidence)), Width = new DataGridLength(1.4, DataGridLengthUnitType.Star), ElementStyle = WrapStyle() });
        var resultTitle = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        var suspects = Muted(string.Empty);
        string? shownPath = null;
        IReadOnlyList<CrashFinding> shown = [];

        async Task ExplainAsync(string path, string label)
        {
            resultTitle.Text = $"Reading {label}…"; suspects.Text = string.Empty;
            try
            {
                var (list, names) = await Task.Run(() =>
                {
                    var text = CrashAnalyzer.ReadAllShared(path);
                    return (CrashAnalyzer.Analyze(text, profile.MemoryGb), CrashAnalyzer.Suspects(text));
                });
                shown = list; shownPath = path;
                findings.ItemsSource = list;
                resultTitle.Text = list.Count == 0 ? $"{label}: nothing wrong found." : $"{label}: {list.Count(f => f.Severity <= FindingSeverity.Error)} problem(s), {list.Count(f => f.Severity > FindingSeverity.Error)} note(s).";
                suspects.Text = names.Count > 0 ? $"Mods named in the stack trace: {string.Join(", ", names.Take(6))}" : string.Empty;
            }
            catch (Exception ex) { resultTitle.Text = $"Couldn't read {label}: {ex.Message}"; }
        }

        // Crash reports
        var crashCard = Card(); crashCard.Padding = new Thickness(12); crashCard.Margin = new Thickness(0, 0, 0, 8);
        var crash = new StackPanel(); crashCard.Child = crash;
        crash.Children.Add(TitleRow("health", "Crash Reports"));
        crash.Children.Add(Muted("Minecraft writes a crash report when the server crashes. Pick one to see what went wrong and which mod or plugin was involved."));
        var reports = CrashAnalyzer.ListCrashReports(profile.Folder);
        var reportGrid = new DataGrid { ItemsSource = reports, AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single, MaxHeight = 200, Margin = new Thickness(0, 6, 0, 0), Visibility = reports.Count == 0 ? Visibility.Collapsed : Visibility.Visible };
        reportGrid.Columns.Add(new DataGridTextColumn { Header = "When", Binding = new System.Windows.Data.Binding(nameof(CrashReportFile.TimeText)), Width = DataGridLength.Auto });
        reportGrid.Columns.Add(new DataGridTextColumn { Header = "Description", Binding = new System.Windows.Data.Binding(nameof(CrashReportFile.Description)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        reportGrid.Columns.Add(new DataGridTextColumn { Header = "File", Binding = new System.Windows.Data.Binding(nameof(CrashReportFile.FileName)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        reportGrid.SelectionChanged += async (_, _) => { if (reportGrid.SelectedItem is CrashReportFile r) await ExplainAsync(r.Path, $"Crash report from {r.TimeText}"); };
        crash.Children.Add(reportGrid);
        if (reports.Count == 0) crash.Children.Add(Muted("No crash reports. Good news."));
        root.Children.Add(crashCard);

        // Logs
        var logCard = Card(); logCard.Padding = new Thickness(12); logCard.Margin = new Thickness(0, 0, 0, 8);
        var log = new StackPanel(); logCard.Child = log;
        log.Children.Add(TitleRow("loganalyzer", "Server Log"));
        log.Children.Add(Muted("Many start-up failures (missing mods, wrong Java, port in use) don't write a crash report. They're in the log."));
        var logButtons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var latest = Path.Combine(profile.Folder, "logs", "latest.log");
        logButtons.Children.Add(ActionButton("Explain latest.log", async (_, _) => { if (File.Exists(latest)) await ExplainAsync(latest, "latest.log"); else resultTitle.Text = "There's no logs/latest.log yet. Start the server once."; }, "GreenActionButton"));
        // Forge and NeoForge also keep a more detailed debug.log.
        var debug = Path.Combine(profile.Folder, "logs", "debug.log");
        if (File.Exists(debug)) logButtons.Children.Add(ActionButton("Explain debug.log", async (_, _) => await ExplainAsync(debug, "debug.log")));
        logButtons.Children.Add(ActionButton("Open Logs Folder", (_, _) => OpenFolder(Path.Combine(profile.Folder, "logs"))));
        log.Children.Add(logButtons);
        root.Children.Add(logCard);

        // Results
        var resultCard = Card(); resultCard.Padding = new Thickness(12);
        var result = new StackPanel(); resultCard.Child = result;
        result.Children.Add(TitleRow("search", "Explanation"));
        resultTitle.Text = reports.Count > 0 ? "Pick a crash report above, or explain the log." : "Explain the log to look for problems.";
        result.Children.Add(resultTitle);
        result.Children.Add(suspects);
        result.Children.Add(findings);
        var resultButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        resultButtons.Children.Add(ActionButton("Open File", (_, _) => { if (shownPath is not null) try { Process.Start(new ProcessStartInfo(shownPath) { UseShellExecute = true }); } catch (Exception ex) { ShowError("Could not open the file", ex); } }));
        resultButtons.Children.Add(ActionButton("Copy Summary", (_, _) =>
        {
            if (shown.Count == 0) return;
            var summary = $"{profile.Name} ({profile.Type} {profile.Version})\n" + string.Join("\n", shown.Select(f => $"- {f.SeverityText}: {f.Title}. {f.Explanation} Fix: {f.Fix}"));
            try { Clipboard.SetText(summary); resultTitle.Text += " Summary copied."; } catch (Exception ex) { ShowError("Could not copy", ex); }
        }));
        result.Children.Add(resultButtons);
        root.Children.Add(resultCard);

        if (reports.Count > 0 && DateTime.Now - reports[0].Time < TimeSpan.FromDays(1)) reportGrid.SelectedIndex = 0;
        return root;
    }

    private UIElement BuildStartupAnalyzerPage()
    {
        if (_backend is null) return MessagePage("Startup Analyzer", "Backend is not initialized.");
        var view = new StartupAnalyzerView(); view.Bind(_backend.SelectedServer); return view;
    }

    private UIElement BuildOptimizationPage()
    {
        if (_backend is null) return MessagePage("Optimization", "Backend is not initialized.");
        var view = new OptimizationView(); view.Bind(_backend.SelectedServer); return view;
    }

    private UIElement BuildSchedulerPage()
    {
        if (_backend is null) return MessagePage("Scheduler", "Backend is not initialized.");
        var root = new StackPanel(); var tasks = new ObservableCollection<ScheduledTaskRecord>(_backend.ScheduledTasks.Load()); var grid = DataGridFor(tasks, 360); root.Children.Add(grid);
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ActionButton("Add Task", (_, _) => { var server = _backend.SelectedServer; if (server is null) { MessageBox.Show("Select a server first."); return; } var task = new ScheduledTaskRecord { ServerFolder = server.Folder, ServerName = server.Name, Name = "Scheduled broadcast", Action = "Broadcast", Payload = "Server message", IntervalMinutes = 60 }; tasks.Add(task); _backend.ScheduledTasks.Save(tasks); }));
        buttons.Children.Add(ActionButton("Enable / Disable", (_, _) => { if (grid.SelectedItem is ScheduledTaskRecord t) { t.Enabled = !t.Enabled; _backend.ScheduledTasks.Save(tasks); grid.Items.Refresh(); } }));
        buttons.Children.Add(ActionButton("Delete", (_, _) => { if (grid.SelectedItem is ScheduledTaskRecord t && Confirm($"Delete scheduled task '{t.Name}'?")) { tasks.Remove(t); _backend.ScheduledTasks.Save(tasks); } }, "DangerButton"));
        buttons.Children.Add(ActionButton("Run Now", (_, _) => { if (grid.SelectedItem is not ScheduledTaskRecord t) return; RunScheduledTaskNow(t); _backend.ScheduledTasks.Save(tasks); grid.Items.Refresh(); }));
        root.Children.Add(buttons); return root;
    }

    private UIElement BuildBackupsPage()
    {
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        var root = new StackPanel(); var backups = new ObservableCollection<BackupRecord>(_backend!.Backups.List(profile)); var grid = DataGridFor(backups, 360); root.Children.Add(grid);
        var settings = Card(); settings.Padding = new Thickness(12); settings.Margin = new Thickness(0, 8, 0, 0);
        var settingsRow = new WrapPanel(); var auto = new CheckBox { Content = "Automatic backups", IsChecked = profile.AutomaticBackupsEnabled, Margin = new Thickness(0, 6, 15, 0) }; var interval = new TextBox { Text = profile.BackupIntervalMinutes.ToString(), Width = 70, Margin = new Thickness(0, 0, 8, 0) }; var retention = new TextBox { Text = profile.BackupRetentionCount.ToString(), Width = 70, Margin = new Thickness(0, 0, 8, 0) }; settingsRow.Children.Add(auto); settingsRow.Children.Add(new TextBlock { Text = "Interval (min)", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) }); settingsRow.Children.Add(interval); settingsRow.Children.Add(new TextBlock { Text = "Keep", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) }); settingsRow.Children.Add(retention); settingsRow.Children.Add(ActionButton("Save", (_, _) => { profile.AutomaticBackupsEnabled = auto.IsChecked == true; if (int.TryParse(interval.Text, out var i)) profile.BackupIntervalMinutes = Math.Max(5, i); if (int.TryParse(retention.Text, out var r)) profile.BackupRetentionCount = Math.Max(1, r); _backend.SaveProfiles(); })); settings.Child = settingsRow; root.Children.Add(settings);
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ActionButton("Backup Now", async (_, _) => { try { await _backend.CreateBackupAsync(); Navigate("Auto Backups"); } catch (Exception ex) { ShowError("Backup failed", ex); } }, "GreenActionButton"));
        buttons.Children.Add(ActionButton("Restore", async (_, _) => { if (grid.SelectedItem is not BackupRecord b) return; if (_backend.IsServerRunning(profile)) { MessageBox.Show("Stop the selected server before restoring a backup."); return; } if (!Confirm($"Restore '{b.Name}'? The server's current files will be replaced. A safety backup of them is taken first.")) return; try { var safety = await _backend.RestoreBackupAsync(profile, b); MessageBox.Show($"Backup restored.\n\nThe files it replaced were saved as {safety.Name}, in case you need them back."); } catch (Exception ex) { ShowError("Restore failed", ex); } Navigate("Backups"); }));
        buttons.Children.Add(ActionButton("Delete", (_, _) => { if (grid.SelectedItem is BackupRecord b && Confirm($"Delete backup '{b.Name}'?")) { _backend.Backups.Delete(b); backups.Remove(b); } }, "DangerButton"));
        buttons.Children.Add(ActionButton("Open Backup Folder", (_, _) => OpenFolder(_backend.Backups.GetServerBackupFolder(profile))));
        root.Children.Add(buttons); return root;
    }

    private UIElement BuildSettingsPage()
    {
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        var root = new StackPanel();
        var card = Card(); card.Padding = new Thickness(16); var stack = new StackPanel(); stack.Children.Add(TitleRow("settings_nav", "Server Profile"));
        var name = new TextBox { Text = profile.Name, Margin = new Thickness(0, 3, 0, 8) }; var memory = new TextBox { Text = profile.MemoryGb.ToString(), Margin = new Thickness(0, 3, 0, 8) }; var java = new TextBox { Text = profile.JavaPath, Margin = new Thickness(0, 3, 0, 8) }; var jar = new TextBox { Text = profile.Jar, Margin = new Thickness(0, 3, 0, 8) };
        // Type and version drive add-on compatibility and the Java check; imported servers only have a guess.
        var serverType = new ComboBox { IsEditable = true, ItemsSource = VersionManager.SupportedServerTypes.Union(AddonKinds.HybridTypes).ToList(), Text = profile.Type, Margin = new Thickness(0, 3, 0, 8) };
        var mcVersion = new TextBox { Text = profile.Version.Equals("Detected", StringComparison.OrdinalIgnoreCase) ? string.Empty : profile.Version, Margin = new Thickness(0, 3, 0, 8), ToolTip = "The Minecraft version this server runs, e.g. 1.21.4" };
        stack.Children.Add(new TextBlock { Text = "Name" }); stack.Children.Add(name);
        stack.Children.Add(new TextBlock { Text = "Server type" }); stack.Children.Add(serverType);
        stack.Children.Add(new TextBlock { Text = "Minecraft version" }); stack.Children.Add(mcVersion);
        // Crash auto-restart (applies when the server exits with an error that nobody asked for).
        var crashRestart = new CheckBox { Content = "Restart automatically if the server crashes", IsChecked = profile.CrashRecoveryEnabled, Margin = new Thickness(0, 4, 0, 4) };
        var crashLimit = new TextBox { Text = profile.CrashRestartLimit.ToString(), Width = 50, Margin = new Thickness(6, 0, 6, 0) };
        var crashWindow = new TextBox { Text = profile.CrashRestartWindowMinutes.ToString(), Width = 50, Margin = new Thickness(6, 0, 6, 0) };
        var crashDelay = new TextBox { Text = profile.CrashRestartDelaySeconds.ToString(), Width = 50, Margin = new Thickness(6, 0, 6, 0) };
        var crashRow = new WrapPanel { Margin = new Thickness(20, 0, 0, 8) };
        crashRow.Children.Add(new TextBlock { Text = "Up to", VerticalAlignment = VerticalAlignment.Center }); crashRow.Children.Add(crashLimit);
        crashRow.Children.Add(new TextBlock { Text = "restarts within", VerticalAlignment = VerticalAlignment.Center }); crashRow.Children.Add(crashWindow);
        crashRow.Children.Add(new TextBlock { Text = "minutes, waiting", VerticalAlignment = VerticalAlignment.Center }); crashRow.Children.Add(crashDelay);
        crashRow.Children.Add(new TextBlock { Text = "seconds first", VerticalAlignment = VerticalAlignment.Center });
        var autoStartBox = new CheckBox { Content = "Start this server when MystTiq opens", IsChecked = profile.AutoStart, Margin = new Thickness(0, 4, 0, 8), ToolTip = "With \"Start MystTiq when I sign in to Windows\" (Settings → App), the server is back up after a reboot." };
        stack.Children.Add(autoStartBox);
        stack.Children.Add(crashRestart); stack.Children.Add(crashRow); stack.Children.Add(new TextBlock { Text = "Memory (GB)" }); stack.Children.Add(memory); stack.Children.Add(new TextBlock { Text = "Java executable" }); stack.Children.Add(java); stack.Children.Add(new TextBlock { Text = "Server JAR" }); stack.Children.Add(jar);
        var buttons = new WrapPanel(); buttons.Children.Add(ActionButton("Browse Java…", (_, _) => { var f = PickFile("Java executable (java.exe)|java.exe|Executables (*.exe)|*.exe|All files (*.*)|*.*"); if (f is not null) java.Text = f; }));
        var neededJava = JavaRuntimeService.RuntimeFor(JavaDetector.GetRequiredMajorVersion(mcVersion.Text));
        buttons.Children.Add(ActionButton($"Download Java {neededJava}", async (_, _) =>
        {
            try
            {
                var path = await RunWithProgressAsync($"Getting Java {neededJava}", progress => _backend!.JavaRuntimes.EnsureAsync(neededJava, progress));
                _backend!.SetJavaPath(profile, path);
                Navigate("Settings");
            }
            catch (Exception ex) { ShowError("Java download failed", ex); }
        })); buttons.Children.Add(ActionButton("Save Profile", (_, _) => { if (!int.TryParse(memory.Text, out var gb)) gb = profile.MemoryGb; try
            {
                _backend!.UpdateSelectedProfile(name.Text, gb, java.Text, jar.Text, serverType.Text, mcVersion.Text);
                _backend.SetCrashRecovery(profile, crashRestart.IsChecked == true,
                    int.TryParse(crashLimit.Text, out var limit) ? limit : profile.CrashRestartLimit,
                    int.TryParse(crashWindow.Text, out var window) ? window : profile.CrashRestartWindowMinutes,
                    int.TryParse(crashDelay.Text, out var delay) ? delay : profile.CrashRestartDelaySeconds);
                _backend.SetAutoStart(profile, autoStartBox.IsChecked == true);
            } catch (Exception ex) { ShowError("Could not save the profile", ex); } Navigate("Settings"); }, "GreenActionButton")); buttons.Children.Add(ActionButton("Open Server Folder", (_, _) => OpenFolder(profile.Folder)));
        buttons.Children.Add(ActionButton("Remove from List…", (_, _) =>
        {
            if (!Confirm($"Remove '{profile.Name}' from MystTiq?\n\nOnly the list entry is removed. The server folder, worlds and backups stay on disk, and you can add it back with Create Server → Add Existing Server.")) return;
            try { _backend!.RemoveServer(profile); Navigate("Dashboard"); }
            catch (Exception ex) { ShowError("Could not remove the server", ex); }
        }, "DangerButton")); stack.Children.Add(buttons); card.Child = stack; root.Children.Add(card);
        root.Children.Add(BuildSoftwareUpdateCard(profile));
        var config = new ConfigurationView(); config.ResetForSelection(profile); config.ConfigurationSaved += (_, _) => _backend!.SaveProfiles(); root.Children.Add(config);
        return root;
    }

    /// <summary>
    /// Worlds → Pre-generate: installs Chunky and generates the map ahead of time, so exploring
    /// players don't cause lag; shows live progress from the console.
    /// </summary>
    private UIElement BuildPregenPage()
    {
        if (!TrySelected(out var profile, out var unavailable)) return unavailable;
        if (AddonKinds.For(profile) == AddonKind.None)
            return MessagePage("Pre-generate", $"Pre-generation uses the Chunky plugin/mod, which needs a Paper, Purpur, Folia, Fabric, Forge or NeoForge server. {profile.Name} runs {profile.Type}.");
        var card = Card(); card.Padding = new Thickness(16);
        var stack = new StackPanel(); card.Child = stack;
        stack.Children.Add(TitleRow("chunk", "Pre-generate the World"));
        stack.Children.Add(Muted("Generating the map before players explore it removes most of the lag that new terrain causes. It runs in the background on the running server and can take hours for big areas. Players can stay online, but the server is busier while it runs. Only the overworld is generated."));

        if (!_backend!.IsChunkyInstalled(profile))
        {
            stack.Children.Add(Muted("This uses Chunky, a free plugin/mod from Modrinth."));
            var install = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            install.Children.Add(ActionButton("Install Chunky", async (_, _) =>
            {
                try { await _backend.InstallChunkyAsync(); MessageBox.Show(this, $"Chunky is installed. {(_backend.IsServerRunning(profile) ? "Restart" : "Start")} {profile.Name} to load it, then come back here.", "Chunky", MessageBoxButton.OK, MessageBoxImage.Information); Navigate("Pre-generate"); }
                catch (Exception ex) { ShowError("Could not install Chunky", ex); }
            }, "GreenActionButton"));
            stack.Children.Add(install);
            return card;
        }

        var radius = new ComboBox { IsEditable = true, ItemsSource = new[] { "1000", "2500", "5000", "10000" }, Text = "2500", Width = 110, Margin = new Thickness(6, 0, 6, 0) };
        var border = new CheckBox { Content = "Add a world border at the edge, so players stay in the generated area", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
        var estimate = Muted(string.Empty);
        void UpdateEstimate()
        {
            estimate.Text = int.TryParse(radius.Text, out var r) && r is >= ChunkyProgress.MinRadius and <= ChunkyProgress.MaxRadius
                ? $"A {r * 2:N0} × {r * 2:N0} block square around 0,0: about {ChunkyProgress.EstimateChunks(r):N0} chunks and roughly {ChunkyProgress.EstimateGigabytes(r):0.#} GB of disk space."
                : $"Enter a radius between {ChunkyProgress.MinRadius:N0} and {ChunkyProgress.MaxRadius:N0} blocks.";
        }
        radius.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => UpdateEstimate()));
        radius.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(new Action(UpdateEstimate));
        UpdateEstimate();
        var radiusRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        radiusRow.Children.Add(new TextBlock { Text = "Radius", VerticalAlignment = VerticalAlignment.Center });
        radiusRow.Children.Add(radius);
        radiusRow.Children.Add(new TextBlock { Text = "blocks from the centre", VerticalAlignment = VerticalAlignment.Center });
        stack.Children.Add(radiusRow);
        stack.Children.Add(border);
        stack.Children.Add(estimate);

        var progressText = new TextBlock { Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap };
        var progressBar = new ProgressBar { Height = 10, Maximum = 100, Margin = new Thickness(0, 6, 0, 0) };
        stack.Children.Add(progressText);
        stack.Children.Add(progressBar);

        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Control(string action) { try { _backend.ControlPregeneration(profile, action); } catch (Exception ex) { ShowError("Pre-generation", ex); } }
        actions.Children.Add(ActionButton("Start", (_, _) =>
        {
            if (!int.TryParse(radius.Text, out var r)) { MessageBox.Show(this, "Enter the radius as a number of blocks.", "Pre-generate", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            try
            {
                if (!Confirm($"Pre-generate about {ChunkyProgress.EstimateChunks(r):N0} chunks on {profile.Name}?\n\nThis can take a long time and roughly {ChunkyProgress.EstimateGigabytes(r):0.#} GB of disk space. You can pause it any time; Chunky carries on after a restart with Continue.")) return;
                _backend.StartPregeneration(profile, r, border.IsChecked == true);
            }
            catch (Exception ex) { ShowError("Pre-generation", ex); }
        }, "GreenActionButton"));
        actions.Children.Add(ActionButton("Pause", (_, _) => Control("pause")));
        actions.Children.Add(ActionButton("Continue", (_, _) => Control("continue")));
        actions.Children.Add(ActionButton("Cancel", (_, _) => { if (Confirm("Cancel pre-generation? Chunks already generated are kept.")) Control("cancel"); }, "DangerButton"));
        stack.Children.Add(actions);

        void Refresh()
        {
            var running = _backend.IsServerRunning(profile);
            var status = _backend.GetPregenStatus(profile);
            if (!running) { progressText.Text = $"{profile.Name} is stopped. Start it to pre-generate (or Continue a paused run)."; progressBar.Value = status?.Percent ?? 0; return; }
            if (status is null) { progressText.Text = "Not running. Choose a radius and press Start."; progressBar.Value = 0; return; }
            progressBar.Value = status.Percent;
            progressText.Text = status.Finished
                ? $"Finished: {status.Chunks:N0} chunks generated."
                : status.Chunks == 0 ? "Starting…" : $"{status.Percent:0.0}% — {status.Chunks:N0} chunks{(string.IsNullOrEmpty(status.Eta) ? string.Empty : $", about {status.Eta} left")}. Last update {status.Updated:HH:mm:ss}.";
        }
        Refresh();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Refresh();
        card.Loaded += (_, _) => timer.Start();
        card.Unloaded += (_, _) => timer.Stop();
        return card;
    }

    /// <summary>Settings card: update the server to the newest build, or to a newer Minecraft version.</summary>
    private UIElement BuildSoftwareUpdateCard(ServerProfile profile)
    {
        var card = Card(); card.Padding = new Thickness(16); card.Margin = new Thickness(0, 12, 0, 0);
        var stack = new StackPanel(); card.Child = stack;
        stack.Children.Add(TitleRow("update", "Update Server Software"));
        if (!VersionManager.SupportedServerTypes.Contains(profile.Type) || profile.Type == "Custom JAR")
        {
            stack.Children.Add(Muted($"MystTiq can update Vanilla, Paper, Purpur, Folia, Fabric, Forge, NeoForge, Mohist, Youer and Arclight servers. This one is set to {profile.Type}; if that's wrong, fix the server type above."));
            return card;
        }
        stack.Children.Add(Muted($"Currently {profile.Type} {profile.Version}. Pick the same version to get its newest build, or a newer Minecraft version. A full backup is made first, and going back to an older version isn't offered because worlds can't be downgraded."));
        var versions = new ComboBox { MinWidth = 160, Margin = new Thickness(0, 8, 8, 0), IsEnabled = false };
        var status = Muted("Loading versions…");
        var row = new WrapPanel();
        row.Children.Add(versions);
        Button? update = null;
        update = ActionButton("Update…", async (_, _) =>
        {
            if (_backend is null || versions.SelectedItem is not string target) return;
            if (_backend.IsServerRunning(profile)) { MessageBox.Show(this, $"Stop {profile.Name} first.", "Update", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            try
            {
                var message = $"Update {profile.Name} to the newest {profile.Type} build for Minecraft {target}?\n\nA full backup is made first.";
                if (!string.Equals(target, profile.Version, StringComparison.OrdinalIgnoreCase))
                {
                    var problems = await RunWithProgressAsync("Checking add-ons", _ => _backend!.FindAddonsWithoutVersionAsync(profile, target));
                    if (problems.Count > 0)
                        message += $"\n\nThese add-ons may not work on {target}:\n• " + string.Join("\n• ", problems) + "\n\nThey'll stay installed; a server can fail to start until they're updated or removed.";
                    message += "\n\nPlayers will need Minecraft " + target + " to join.";
                }
                if (MessageBox.Show(this, message, "Update server software", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                if (profile.Type is "Forge" or "NeoForge" && await ResolveJavaAsync(profile.JavaPath, target) is { } java) _backend.SetJavaPath(profile, java);
                var backup = await RunWithProgressAsync($"Updating {profile.Name}", progress => _backend!.UpdateServerSoftwareAsync(profile, target, progress));
                MessageBox.Show(this, $"{profile.Name} now runs {profile.Type} {profile.Version}.\n\nThe backup made first is {backup.Name}; restore it from Backups if anything goes wrong.", "Update finished", MessageBoxButton.OK, MessageBoxImage.Information);
                Navigate("Settings");
            }
            catch (Exception ex) { ShowError("Update failed", ex); }
        }, "GreenActionButton");
        update.IsEnabled = false;
        update.VerticalAlignment = VerticalAlignment.Bottom;
        row.Children.Add(update);
        stack.Children.Add(row);
        stack.Children.Add(status);
        card.Loaded += async (_, _) =>
        {
            if (versions.Items.Count > 0 || _backend is null) return;
            try
            {
                var available = (await _backend.GetAvailableVersionsAsync(profile.Type))
                    .Where(v => !ServerInstaller.IsDowngrade(profile.Version, v)).ToList();
                versions.ItemsSource = available;
                versions.SelectedItem = available.FirstOrDefault(v => v.Equals(profile.Version, StringComparison.OrdinalIgnoreCase)) ?? available.FirstOrDefault();
                versions.IsEnabled = update.IsEnabled = available.Count > 0;
                status.Text = available.Count > 0 ? string.Empty : "No versions found.";
            }
            catch (Exception ex) { status.Text = $"Couldn't load versions: {ex.Message}"; }
        };
        return card;
    }

    private UIElement BuildHelpPage()
    {
        var root = new StackPanel();
        root.Children.Add(TextCard("about", $"MystTiq Minecraft Server Manager v{AppVersion}", ["A simple Windows app for creating and running several Minecraft servers side by side.", "Source, releases, and release notes: github.com/Wad3M/MystTiq-MineCraft-Server-Manager"]));
        root.Children.Add(TextCard("help", "Getting Started", ["1. Create or import a server profile.", "2. Select the server in the header.", "3. Verify Java and the configured server JAR in Settings.", "4. Start the server and use Console for live output.", "5. Configure automatic backups before major changes."]));
        root.Children.Add(TextCard("health", "Troubleshooting", ["Startup problems: open Health, then the Logs and Startup tabs.", "Java errors: verify the Java executable and Minecraft version requirements.", "Recovered process: MystTiq can monitor/kill it but cannot reconnect stdin/stdout.", "TPS/MSPT: use Spark or Paper timings; MystTiq intentionally does not fabricate these metrics."]));
        return root;
    }

    private async void ToolbarAction_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || sender is not Button button) return;
        var action = button.Tag?.ToString() ?? string.Empty;
        try
        {
            switch (action)
            {
                case "Start": if (_backend.SelectedServer is { } toStart && await ConfirmJavaAsync(toStart)) await _backend.StartAsync(); break;
                case "Stop":
                    if (!await _backend.StopGracefullyAsync(TimeSpan.FromSeconds(20)))
                        MessageBox.Show("The server did not stop within 20 seconds. Use Kill only if you are certain the server is stuck.", "Stop timeout", MessageBoxButton.OK, MessageBoxImage.Warning);
                    break;
                case "Restart": await _backend.RestartAsync(TimeSpan.FromSeconds(20)); break;
                case "Kill":
                    if (Confirm("Force kill the Minecraft server?\n\nUnsaved world data may be lost.")) await _backend.ForceKillAsync();
                    break;
                case "Backup": await _backend.CreateBackupAsync(); break;
                case "Console": Navigate("Console"); break;
                case "File Manager": if (_backend.SelectedServer is { } p) OpenFolder(p.Folder); break;
                case "Settings": Navigate("Settings"); break;
            }
        }
        catch (TimeoutException ex) { MessageBox.Show(ex.Message, action, MessageBoxButton.OK, MessageBoxImage.Warning); }
        catch (Exception ex) { ShowError($"{action} failed", ex); }
        RefreshShellStatus();
        RebuildDashboard();
    }

    private void ServerPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingServerPicker || _backend is null) return;
        try
        {
            _backend.SelectServer(ServerPicker.SelectedItem as ServerProfile);
            // CPU is sampled per process; start a fresh sample for the newly selected server.
            _lastCpuSampleAt = null; _lastCpuTime = TimeSpan.Zero; _lastCpuPercent = 0;
            Navigate(_currentPage);
        }
        catch (Exception ex) { ShowError("Could not select server", ex); }
    }

    private void Backend_StateChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        RefreshShellStatus();
        RebuildDashboard();
    });

    private void Backend_ConsoleLineReceived(object? sender, string line) => Dispatcher.BeginInvoke(() =>
    {
        if (_consoleOutputBox is not null)
        {
            _consoleOutputBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
            _consoleOutputBox.ScrollToEnd();
        }
        if (_dashConsole is not null && ReferenceEquals(_dashConsoleFor, _backend?.SelectedServer))
        {
            // Follow new output only when already at the bottom, so reading back isn't interrupted.
            var atEnd = _dashConsole.VerticalOffset + _dashConsole.ViewportHeight >= _dashConsole.ExtentHeight - 2;
            _dashConsole.AppendText($"{Environment.NewLine}[{DateTime.Now:HH:mm:ss}] {line}");
            _dashConsoleAppended++;
            if (atEnd) _dashConsole.ScrollToEnd();
        }
    });

    private void Backend_PlayersChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        RefreshPlayersList();
        RebuildDashboard();
    });

    private async void StatusTimer_Tick(object? sender, EventArgs e)
    {
        UpdateCpuSample();
        // TPS is only asked for while the window is open, so a server in the tray isn't sent commands.
        try { _backend?.PollStats(_appSettings.MeasureTps && IsVisible); } catch (Exception ex) { App.WriteStartupLog("Stats sampling failed", ex); }
        RefreshShellStatus();
        // Rebuilding the page replaces its buttons; skip a tick while a click is in progress
        // so the press and release land on the same button.
        var clicking = System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed;
        if (!clicking && _currentPage == "Dashboard") RebuildDashboard();
        else if (!clicking && _activeTab == "Performance" && _activeTabItem is not null) _activeTabItem.Content = BuildPerformancePage();

        if (!_maintenanceBusy && _backend is not null && DateTimeOffset.Now - _lastMaintenanceCheck >= TimeSpan.FromMinutes(1))
        {
            _maintenanceBusy = true;
            _lastMaintenanceCheck = DateTimeOffset.Now;
            try { await _backend.RunDueMaintenanceAsync(); }
            catch (Exception ex) { App.WriteStartupLog("Background maintenance failed", ex); }
            finally { _maintenanceBusy = false; }
        }
    }

    private void UpdateCpuSample()
    {
        if (_backend is null || !_backend.TryGetPerformanceSnapshot(out var cpu, out _))
        {
            _lastCpuSampleAt = null; _lastCpuTime = TimeSpan.Zero; _lastCpuPercent = 0; return;
        }
        var now = DateTimeOffset.Now;
        if (_lastCpuSampleAt is { } previous)
        {
            var wallMs = (now - previous).TotalMilliseconds;
            var cpuMs = (cpu - _lastCpuTime).TotalMilliseconds;
            if (wallMs > 0) _lastCpuPercent = Math.Clamp(cpuMs / (wallMs * Environment.ProcessorCount) * 100d, 0, 100);
        }
        _lastCpuSampleAt = now; _lastCpuTime = cpu;
    }

    private void RefreshShellStatus()
    {
        if (_backend is null) return;
        var runningCount = _backend.RunningServers.Count;
        ServerStatusText.Text = _backend.IsRunning ? (_backend.IsRecoveredProcess ? "Recovered" : "Running") : "Stopped";
        ServerDetailText.Text = _backend.SelectedServer is null ? "No server selected" : $"Selected: {_backend.SelectedServer.Name}";
        ActiveServerFooterText.Text = _backend.SelectedServer is null ? "Selected Server: None" : $"Selected Server: {_backend.SelectedServer.Name}";
        ServerVersionFooterText.Text = runningCount > 0
            ? $"{SelectedServerSummary()}   •   {runningCount} of {_backend.Servers.Count} servers running"
            : SelectedServerSummary();

        if (_toolbarButtons.TryGetValue("Start", out var start)) start.IsEnabled = _backend.SelectedServer is not null && !_backend.IsRunning;
        if (_toolbarButtons.TryGetValue("Stop", out var stop)) stop.IsEnabled = _backend.IsRunning && _backend.CanSendCommands;
        if (_toolbarButtons.TryGetValue("Restart", out var restart)) restart.IsEnabled = _backend.IsRunning && _backend.CanSendCommands;
        if (_toolbarButtons.TryGetValue("Kill", out var kill)) kill.IsEnabled = _backend.IsRunning;
        if (_toolbarButtons.TryGetValue("Backup", out var backup)) backup.IsEnabled = _backend.SelectedServer is not null;
        if (_toolbarButtons.TryGetValue("File Manager", out var folder)) folder.IsEnabled = _backend.SelectedServer is not null;

        _updatingServerPicker = true;
        if (!ReferenceEquals(ServerPicker.SelectedItem, _backend.SelectedServer)) ServerPicker.SelectedItem = _backend.SelectedServer;
        _updatingServerPicker = false;
    }

    private string SelectedServerSummary()
    {
        if (_backend?.SelectedServer is not { } p) return "Server details unavailable";
        return $"{p.Type} {p.Version}   •   Port {p.Port}   •   {p.MemoryGb} GB";
    }

    private string RunningStateText()
    {
        if (_backend is null || !_backend.IsRunning) return "STOPPED";
        return _backend.IsRecoveredProcess ? "RECOVERED / LIMITED CONTROL" : "RUNNING";
    }

    private bool TrySelected(out ServerProfile profile, out UIElement unavailable)
    {
        if (_backend?.SelectedServer is { } selected) { profile = selected; unavailable = null!; return true; }
        profile = null!; unavailable = MessagePage(PageTitle.Text, "Select or create a server first."); return false;
    }

    private bool TryGetPrimaryWorld(out string worldFolder, out UIElement unavailable)
    {
        if (!TrySelected(out var profile, out unavailable)) { worldFolder = string.Empty; return false; }
        var worlds = _backend!.Worlds.Scan(profile);
        var primary = worlds.FirstOrDefault(w => w.IsPrimary) ?? worlds.FirstOrDefault();
        if (primary is null) { worldFolder = string.Empty; unavailable = MessagePage("Datapacks", "No Minecraft world containing level.dat was found for the selected server."); return false; }
        worldFolder = primary.FolderPath; return true;
    }

    private void AddExistingServer_Click(object sender, RoutedEventArgs e) => ImportExistingServer();

    private void ImportExistingServer()
    {
        if (_backend is null) return;
        var folder = PickFolder(@"C:\GameServers"); if (folder is null) return;
        try { var profile = _backend.AddExistingServer(folder); ServerPicker.SelectedItem = profile; Navigate("Dashboard"); }
        catch (Exception ex) { ShowError("Could not import server", ex); }
    }

    private void SendConsoleCommand(TextBox command)
    {
        if (_backend is null || string.IsNullOrWhiteSpace(command.Text)) return;
        try { _backend.SendCommand(command.Text); command.Clear(); }
        catch (Exception ex) { ShowError("Command failed", ex); }
    }

    private void PlayerCommand(string command)
    {
        if (_backend is null || (_playersGrid?.SelectedItem as KnownPlayer)?.Name is not { } player) { MessageBox.Show("Select a player first."); return; }
        try
        {
            if (command is "kick" or "ban" && !Confirm($"{command.ToUpperInvariant()} {player}?")) return;
            _backend.SendCommand($"{command} {player}");
            _backend.RequestPlayers();
        }
        catch (Exception ex) { ShowError("Player action failed", ex); }
    }

    private void RunScheduledTaskNow(ScheduledTaskRecord task)
    {
        if (_backend is null) return;
        try
        {
            switch (task.Action.ToLowerInvariant())
            {
                case "broadcast": _backend.SendCommand("say " + task.Payload); break;
                case "command": _backend.SendCommand(task.Payload); break;
                case "backup": _ = _backend.CreateBackupAsync(); break;
                case "stop": _ = _backend.StopGracefullyAsync(TimeSpan.FromSeconds(20)); break;
                case "start": _ = _backend.StartAsync(); break;
                case "restart": _ = _backend.RestartAsync(TimeSpan.FromSeconds(20)); break;
                default: throw new InvalidOperationException($"Unsupported task action: {task.Action}");
            }
            task.LastRunAt = DateTimeOffset.Now; task.LastResult = "Run requested";
        }
        catch (Exception ex) { task.LastRunAt = DateTimeOffset.Now; task.LastResult = ex.Message; }
    }

    private string ReadServerProperty(string key)
    {
        if (_backend?.SelectedServer is not { } p) return string.Empty;
        var path = Path.Combine(p.Folder, "server.properties");
        if (!File.Exists(path)) return string.Empty;
        try { return File.ReadLines(path).Select(x => x.Split('=', 2)).FirstOrDefault(x => x.Length == 2 && x[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))?.ElementAtOrDefault(1)?.Trim() ?? string.Empty; }
        catch { return string.Empty; }
    }

    private int ReadServerPropertyInt(string key, int fallback) => int.TryParse(ReadServerProperty(key), out var value) ? value : fallback;

    private double GetMemoryMb()
    {
        if (_backend is null || !_backend.TryGetPerformanceSnapshot(out _, out var bytes)) return 0;
        return bytes / 1024d / 1024d;
    }

    private static T Safe<T>(Func<T> action, T fallback) { try { return action(); } catch { return fallback; } }

    private static string FormatDuration(TimeSpan value) => value.TotalDays >= 1 ? $"{(int)value.TotalDays}d {value.Hours}h {value.Minutes}m" : value.TotalHours >= 1 ? $"{value.Hours}h {value.Minutes}m {value.Seconds}s" : $"{value.Minutes}m {value.Seconds}s";
    private static string FormatBytes(long bytes) { string[] u = ["B", "KB", "MB", "GB", "TB"]; double v = bytes; var i = 0; while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; } return $"{v:0.##} {u[i]}"; }

    private static string SubtitleFor(string page) => page switch
    {
        "Dashboard" => "All your servers at a glance",
        "Create Server" => "Install a new server or add an existing one",
        "Console" => "Live output and commands for the selected server",
        "Players" => "Who's online, inventories, the whitelist, and operators",
        "Worlds" => "Import, rename, archive, and delete worlds",
        "Add-ons" => "Plugins or mods, Bedrock crossplay, plugin packs, datapacks, and the resource pack",
        "Backups" => "Manual and automatic backups, and scheduled tasks",
        "Health" => "Health checks, performance, logs, startup, and optimization",
        "Settings" => "Server profile, server.properties, and presets",
        "Help" => "Getting started and troubleshooting",
        _ => page
    };

    private Border Metric(string icon, string title, string value, string subtitle, double progress)
    {
        var card = Card(); card.Margin = new Thickness(0, 0, 6, 0); card.Padding = new Thickness(10);
        var stack = new StackPanel(); stack.Children.Add(new TextBlock { Text = title, FontSize = 9, FontWeight = FontWeights.SemiBold });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 3) }; row.Children.Add(CreateIcon(icon, 30, new Thickness(0, 0, 8, 0))); row.Children.Add(new TextBlock { Text = value, FontSize = 18, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }); stack.Children.Add(row);
        if (!string.IsNullOrWhiteSpace(subtitle)) stack.Children.Add(new TextBlock { Text = subtitle, FontSize = 9, Foreground = (Brush)FindResource("AccentBrightBrush") });
        stack.Children.Add(new ProgressBar { Value = Math.Clamp(progress, 0, 100), Height = 7, Margin = new Thickness(0, 5, 0, 0) }); card.Child = stack; return card;
    }

    private Border TextCard(string icon, string title, IEnumerable<string> lines)
    {
        var card = Card(); card.Margin = new Thickness(0, 0, 7, 8); card.Padding = new Thickness(10); var stack = new StackPanel(); stack.Children.Add(TitleRow(icon, title)); foreach (var line in lines) stack.Children.Add(new TextBlock { Text = line, FontSize = 10, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap }); card.Child = stack; return card;
    }

    private UIElement TitleRow(string icon, string title)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) }; row.Children.Add(CreateIcon(icon, 18, new Thickness(0, 0, 6, 0))); row.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }); return row;
    }

    private TextBlock InfoLine(string label, string value) => new() { Text = $"{label}:  {value}", FontSize = 10, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = value };
    private TextBlock Muted(string text) { var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }; t.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush"); return t; }
    private Border Card() => new() { Style = (Style)FindResource("Card") };

    /// <summary>A smaller button for the compact connect card.</summary>
    private static Button Compact(Button button) { button.FontSize = 10.5; button.Padding = new Thickness(6, 1, 6, 1); button.MinHeight = 0; button.Margin = new Thickness(0, 1, 4, 1); return button; }

    private FrameworkElement CreateIcon(string name, double size, Thickness? margin = null)
    {
        var icon = new Image { Source = IconSource(name), Width = size + 4, Height = size + 4, Margin = margin ?? new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true, UseLayoutRounding = true };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        return icon;
    }

    /// <summary>Loads (once) the icon image for a UI icon name. Unknown names fall back to the server icon.</summary>
    private static BitmapImage IconSource(string name)
    {
        var file = IconFiles.TryGetValue(name, out var mapped) ? mapped : "server";
        if (IconCache.TryGetValue(file, out var cached)) return cached;
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri($"pack://application:,,,/Assets/Icons/{file}.png", UriKind.Absolute);
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        IconCache[file] = image;
        return image;
    }

    private Button ActionButton(string text, RoutedEventHandler handler, string style = "SmallButton")
    {
        Style buttonStyle;
        try { buttonStyle = (Style)FindResource(style); } catch { buttonStyle = (Style)FindResource("SmallButton"); }
        var button = new Button { Content = text, Style = buttonStyle, Margin = new Thickness(0, 0, 6, 6) }; button.Click += handler; return button;
    }

    private DataGrid DataGridFor(object items, double minHeight)
    {
        return new DataGrid { ItemsSource = items as System.Collections.IEnumerable, AutoGenerateColumns = true, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, MinHeight = minHeight, CanUserAddRows = false };
    }

    private UIElement MessagePage(string title, string message)
    {
        var card = Card(); card.Padding = new Thickness(24); var stack = new StackPanel(); stack.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) }); stack.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14 }); card.Child = stack; return card;
    }

    private static void AddFormRow(Grid grid, int row, string label, FrameworkElement control)
    {
        var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 10, 3) }; Grid.SetRow(l, row); grid.Children.Add(l); Grid.SetRow(control, row); Grid.SetColumn(control, 1); grid.Children.Add(control);
    }

    private string? PickFolder(string? initial = null)
    {
        var dialog = new OpenFolderDialog { Title = "Select Folder", Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) dialog.InitialDirectory = initial;
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private string? PickFile(string filter, string? initialFolder = null)
    {
        var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true, Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initialFolder) && Directory.Exists(initialFolder)) dialog.InitialDirectory = initialFolder;
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void OpenFolder(string folder)
    {
        try { Directory.CreateDirectory(folder); Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true }); }
        catch (Exception ex) { ShowError("Could not open folder", ex); }
    }

    private bool Confirm(string message) => MessageBox.Show(this, message, "MystTiq", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private string? Prompt(string title, string label, string initial)
    {
        var window = new Window { Title = title, Owner = this, Width = 460, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, Background = (Brush)FindResource("AppBackground"), Foreground = (Brush)FindResource("TextBrush") };
        var root = new StackPanel { Margin = new Thickness(16) }; root.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) }); var box = new TextBox { Text = initial }; root.Children.Add(box); var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) }; var ok = new Button { Content = "OK", Width = 80, Margin = new Thickness(0, 0, 6, 0), IsDefault = true }; var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true }; string? result = null; ok.Click += (_, _) => { result = box.Text; window.DialogResult = true; }; buttons.Children.Add(ok); buttons.Children.Add(cancel); root.Children.Add(buttons); window.Content = root; window.ShowDialog(); return result;
    }

    private void ShowError(string title, Exception ex)
    {
        App.WriteStartupLog(title, ex);
        MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void UpdateNavigationSelection(string page) => UpdateNavigationSelectionRecursive(this, page);
    private static void UpdateNavigationSelectionRecursive(DependencyObject root, string page)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button && button.Tag is string tag)
            {
                if (string.Equals(tag, page, StringComparison.OrdinalIgnoreCase)) button.SetResourceReference(Control.BackgroundProperty, "ButtonHoverBrush");
                else button.ClearValue(Control.BackgroundProperty);
            }
            UpdateNavigationSelectionRecursive(child, page);
        }
    }

    /// <summary>
    /// Collapses the sidebar to an icon rail: every page keeps its icon (centred, with the
    /// page name as a tooltip) and only the labels and section titles are hidden.
    /// </summary>
    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        var collapsed = _sidebarCollapsed;
        var labelVisibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        var alignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;

        // 36px icon + button padding/margins + 24px toggle strip.
        SidebarColumn.Width = new GridLength(collapsed ? 96 : 225);

        foreach (var (text, icon) in new[] { (DashboardNavText, DashboardNavIcon), (CreateNavText, CreateNavIcon), (ConsoleNavText, ConsoleNavIcon) })
        {
            text.Visibility = labelVisibility;
            icon.Margin = collapsed ? new Thickness(0) : new Thickness(0, 0, 8, 0);
            if (icon.Parent is FrameworkElement row && row.Parent is Button button)
            {
                button.HorizontalContentAlignment = alignment;
                button.ToolTip = text.Text;
            }
        }

        foreach (var (button, icon, label) in _navItems)
        {
            label.Visibility = labelVisibility;
            icon.Margin = collapsed ? new Thickness(0) : new Thickness(0, 0, 10, 0);
            button.HorizontalContentAlignment = alignment;
        }

        // Section titles don't fit in the rail; keep the sections open so every icon stays reachable.
        foreach (var (section, title) in _navSections)
        {
            section.Header = collapsed ? null : title;
            if (collapsed) section.IsExpanded = true;
        }

        SidebarToggleArrow.Data = Geometry.Parse(collapsed ? "M0,0 L10,9 L0,18 Z" : "M10,0 L0,9 L10,18 Z");
        SidebarToggleButton.ToolTip = collapsed ? "Expand sidebar" : "Collapse sidebar";
    }

    private void ThemePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || ThemePicker.SelectedItem is not ComboBoxItem item) return;
        ApplyTheme(item.Tag?.ToString() ?? "Minecraft", true);
    }

    private void ApplyTheme(string theme, bool save)
    {
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var themeFiles = new[] { "Minecraft.xaml", "ModernDark.xaml", "Light.xaml" };
        var old = dictionaries.FirstOrDefault(d => d.Source is not null && themeFiles.Any(file => d.Source.OriginalString.EndsWith($"Themes/{file}", StringComparison.OrdinalIgnoreCase)));
        if (old is not null) dictionaries.Remove(old);
        dictionaries.Insert(0, new ResourceDictionary { Source = new Uri($"Themes/{theme}.xaml", UriKind.Relative) });
        PrototypeStatus.Text = $"Theme changed to {theme}";
        if (save) { try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, ThemeFileName), theme); } catch { } }
    }

    private void RestoreTheme()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, ThemeFileName); if (!File.Exists(path)) return;
            var saved = File.ReadAllText(path).Trim();
            foreach (ComboBoxItem item in ThemePicker.Items) if (string.Equals(item.Tag?.ToString(), saved, StringComparison.OrdinalIgnoreCase)) { ThemePicker.SelectedItem = item; ApplyTheme(saved, false); break; }
        }
        catch { }
    }
}
