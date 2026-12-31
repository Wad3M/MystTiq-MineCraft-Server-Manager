# MystTiq Minecraft Server Manager

A simple Windows app for creating and running Minecraft servers.

Pick a server type and version, give it a name, and the app downloads it, sets it up, and gives you a start button and a console. The main goal is to **run several different servers side by side**, for example a Paper survival server, a Fabric modded server, and a Vanilla test world, each on its own port, from one window.

> **Status:** v0.22.1, an early release. Multi-server support is new, so please report anything odd.

## Features

- **One-click server setup.** Downloads Vanilla, Paper, Purpur, Folia, Fabric, Forge, NeoForge, or the Mohist, Youer and Arclight hybrids (mods and plugins together) (checked against the provider's published checksum), or uses your own JAR. It picks a free port and writes a starting `server.properties` for you.
- **Runs in the background.** Close the window and MystTiq stays in the system tray with your servers running. Optionally start it when you sign in to Windows and have chosen servers start on their own, with a notification if one crashes.
- **Pre-generate the world.** Generate the map ahead of time with Chunky (installed for you), with live progress and an optional world border, so exploring players don't cause lag.
- **One-click updates.** Update a server to the newest build or a newer Minecraft version from Settings. A backup is made first, and installed add-ons are checked for the new version.
- **Java handled for you.** MystTiq checks each server has the Java its Minecraft version needs and, if not, downloads the right one (Eclipse Temurin, SHA-256 checked) into its own folder.
- **Run several servers at once.** Each server has its own folder, version, memory limit, Java path, console, and player list. The dashboard shows them all with Start/Stop buttons.
- **Port conflict check.** A server won't start if its port is already taken.
- **How to connect.** The dashboard shows the address to join from this PC, your home network, the internet, and private networks like Tailscale, ZeroTier, Hamachi or Radmin VPN, with Copy buttons and playit.gg guidance if you can't port forward.
- **Start, stop, restart, and a live console.** Send commands straight from the dashboard. Graceful stop, with a warning before any force kill.
- **Server list message.** See the MOTD in its colours under the server name and change it (with `&` colour codes).
- **Backups.** Manual or scheduled, with a retention limit and automatic safety backups before updates. Turn automatic backups on or off from the dashboard.
- **Add-ons: plugins and mods.** Paper, Purpur, and Folia servers get plugins; Fabric, Forge, and NeoForge servers get mods. Hybrid servers (Mohist, Arclight, Youer, Ketting, Magma) get both, with a Mods / Plugins switch. **Check Mods** finds missing, duplicate, wrong-version and client-only mods before you start. Search Modrinth in the app (only compatible, server-side results), install with one click (SHA-512 verified), or add a JAR from a file.
- **Bedrock crossplay.** One click installs Geyser and Floodgate so phone, console and Windows Bedrock players can join, each server with its own Bedrock port.
- **Modpacks.** Create a server from a Modrinth `.mrpack` file: the right Minecraft and loader versions (Fabric, Forge, or NeoForge), every server-side mod (hash checked), and the pack's config.
- **Datapacks.** Install, enable, disable, or remove them.
- **Worlds and players.** Import, rename, and archive worlds. See everyone who has ever joined, who is online and when the others were last seen. Kick, ban or unban players, and manage the whitelist and operators (running or stopped).
- **Player inventories.** See every player's inventory, armour and ender chest (modded items and shulker box contents included), and find who has an item.
- **Crash auto-restart.** A crashed server restarts itself, with a limit so a broken server can't loop forever.
- **Live stats.** TPS and MSPT from the server itself (Paper, Forge, NeoForge, Vanilla, Fabric and hybrids), CPU, memory and players, with 30-minute charts and a side-by-side view of every running server.
- **Crashes explained.** Crash reports and logs are read for you: the likely cause, the mod or plugin involved, and what to do. After a crash the console says what happened.
- **Diagnostics.** Health, log, startup, and performance checks. They only read files and never change a server unless you tell them to.
- **Minecraft-style icons.** The UI uses the MystCraft icon pack.

## Download

Get the latest `.exe` from the [Releases page](https://github.com/Wad3M/MystTiq-MineCraft-Server-Manager/releases). It is a single self-contained file, so you don't need to install .NET to run it.

Windows may show "Windows protected your PC" because the file isn't code-signed. Click **More info → Run anyway**.

Minecraft servers need Java. If your PC doesn't have the right version, MystTiq offers to download it (Eclipse Temurin from [Adoptium](https://adoptium.net)) and sets the server to use it.

## Build from source

You need Windows 10 or 11 (x64) and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

1. Get the code, either with **Code → Download ZIP** on GitHub or with:
   ```bat
   git clone https://github.com/Wad3M/MystTiq-MineCraft-Server-Manager.git
   ```
2. Open the project folder in File Explorer and double-click **`Build-And-Run.bat`**. It restores packages, builds, and launches the app. The first run takes a minute while dependencies download.

To build the single `.exe` yourself, run `Publish-Windows.bat`. The output is in `src\ASimpleMinecraftServer\bin\Release\net10.0-windows\win-x64\publish\`.

If the build fails, run `dotnet --version` in a command prompt. It should print a version starting with `10.`.

## Running more than one server

1. Create or add each server.
2. Each server needs its own port. Create Server fills in the next free one (25565, 25566, …). For servers you add from an existing folder, set `server-port` in its settings. The app refuses to start a server whose port is already in use.
3. Start them from the **All Servers** card on the Dashboard, or select one in the server picker and press **Start**.

The server picker at the top chooses which server the toolbar and every page control. Running servers show a `●` next to their name.

Keep an eye on memory. Each server reserves the RAM set in its profile, so three 4 GB servers need at least 12 GB free.

When you close the app it offers to stop every running server safely first.

## Where things are stored

| What | Where |
|---|---|
| Server list and app settings | `%APPDATA%\ASimpleMinecraftServer\servers.json` |
| Running server processes (for recovery) | `%APPDATA%\ASimpleMinecraftServer\runtime-sessions.json` |
| Server files | The install folder you pick, one subfolder per server |
| Backups | `C:\GameServers\_Backups`, or `%APPDATA%\ASimpleMinecraftServer\Backups` if that folder can't be created |
| Startup errors | `MystTiq_startup.log` next to the executable |

`ASimpleMinecraftServer` is the project's original internal name. It is kept for these folders so existing server lists carry over.

## Project layout

```
src/ASimpleMinecraftServer/
  PrototypeWindow.xaml(.cs)   Main window (the UI shell)
  Core/                       Backend: per-server instances, launcher, profiles, backups, plugins
  Installers/                 One installer per server type
  Services/                   Downloads, version lookup, Java detection, health checks
  Models/                     Data types (ServerProfile, BackupRecord, and so on)
  Themes/                     WPF themes and styles
  Assets/Icons/               MystCraft icon pack (64×64 PNG), mapped in PrototypeWindow.xaml.cs
  UI/Pages/                   Views for server.properties, logs, startup, and optimization
docs/
  releases/                   Release notes
  icons/                      Icon pack manifest and design spec
  validation/                 Build and merge validation records from earlier versions
  RELEASING.md                How to publish a new release
  RELEASE_CHECKLIST.md        Manual test checklist before a release
```

## Versioning

The project restarted its version numbers at **0.2.0** when it moved to this repository. Earlier builds were numbered 1.x and 2.x (up to 2.2.0) under the names "A Simple Minecraft Server" and "MystMC". Their notes are kept in [`docs/releases/`](docs/releases/).

The version lives in one place: `<Version>` in `src/ASimpleMinecraftServer/ASimpleMinecraftServer.csproj`. The window title and About page read it from there.

## Roadmap

Nothing is scheduled right now. Ideas and requests are welcome in [Issues](https://github.com/Wad3M/MystTiq-MineCraft-Server-Manager/issues).

## Code signing and privacy

Windows releases are being set up for free code signing through [SignPath Foundation](https://signpath.org/). Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/). See the [code signing policy](docs/CODE_SIGNING.md) for who signs what, and for the privacy policy. In short, the app has no telemetry and only goes online when you ask it to.

## License

[MIT](LICENSE). Minecraft is a trademark of Mojang AB. This project is not affiliated with or endorsed by Mojang or Microsoft.

## Release notes

The latest is [v0.22.1](docs/releases/RELEASE_NOTES_v0.22.1.md). See [`docs/releases/`](docs/releases/) for all versions.
