# MystTiq Minecraft Server Manager v0.16.0

## Hybrid servers: Mohist, Arclight and others
Hybrid servers run Forge mods and Bukkit plugins at the same time. MystTiq now recognises them and manages both kinds of add-on.

- **Add Existing Server recognises hybrids:**
  - Supported: Mohist, Arclight, Youer, Ketting and Magma.
  - The launcher JAR (for example `mohist-1.20.1-….jar` or `arclight-forge-1.20.1-….jar`) is used to start the server, with its type and Minecraft version filled in.
  - The hybrid launcher is preferred over the Forge libraries it downloads, so the server isn't mistaken for plain Forge.
- **Forge modpacks:** a CurseForge or Modrinth Forge server pack (a `run.bat` and a `libraries/…/win_args.txt`) is still detected as Forge, as before.
- **Mods and plugins on one Add-ons page:**
  - On a hybrid server the Add-ons page has a **Mods / Plugins** switch.
  - Each side lists, installs from file, searches Modrinth and installs into its own folder (`mods` or `plugins`), with the same compatibility and SHA-512 checks.
  - A plugin can't be put in the mods folder, or the other way round.
- **Server type list:** in **Settings → Server**, hybrid types can be picked if detection got it wrong.
- **Counts and checks:** the dashboard add-on count, the "add-ons without a version" check before an update, and Chunky detection now cover both folders.

Hybrid servers can't be created or updated from MystTiq yet. Download the hybrid yourself and use **Add Existing Server**.
