# MystTiq Minecraft Server Manager v0.21.0

## Create hybrid servers: Mohist, Youer and Arclight
**Create Server** can now set up hybrid servers, which run Forge or NeoForge mods and Bukkit plugins together. They're also updated from **Settings → Update Server Software** like any other type.

| Type | Runs | Download |
|---|---|---|
| **Mohist** | Forge mods + plugins (1.7.10 up to 1.21.4, including 1.20.1) | MohistMC's API, checked against its published SHA-256 |
| **Youer** | NeoForge mods + plugins (1.21.1 and the newer 26.x versions) | MohistMC's API, checked against its published SHA-256 |
| **Arclight** | Forge mods + plugins up to 1.20.1, NeoForge mods + plugins from 1.20.2 | Arclight's file server, checked against its SHA-1. The newest stable build is used, or the newest test build when there's no stable one yet |

- **First start takes longer:** the server downloads its Forge/NeoForge libraries itself, about a minute.
- **The EULA:** Mohist asks for the EULA on the keyboard if `eula.txt` isn't accepted, and stops when nobody answers. MystTiq writes the accepted `eula.txt` when it creates the server (only after you tick the EULA box), so it starts straight away.
- **Live stats:**
  - Mohist uses `forge tps` and Youer `neoforge tps`, so MSPT is shown as well as TPS.
  - Mohist's "TPS from last 5s, 1m, 5m" reply is now understood (it was missed before).
- **Recognised after renaming:** a hybrid saved as `server.jar` is still recognised by Add Existing Server, from its `mohist-config`, `youer-config` or `arclight.conf`.
- **Fix:** version lists now sort the new year-numbered Minecraft versions (26.x) above 1.21.x, for every server type.
