# MystTiq Minecraft Server Manager v0.20.0

## Live server stats
**Health → Performance** now shows how each server is really doing, live, with the last 30 minutes as charts.

- **TPS and MSPT:**
  - Read from the server's own command:
    - `tps` on Paper, Purpur, Folia, Spigot and hybrids (Mohist, Arclight…).
    - `forge tps` on Forge and `neoforge tps` on NeoForge.
    - `tick query` on Vanilla and Fabric 1.20.3 and newer.
  - TPS 20 is perfect. MSPT under 50 ms means the server keeps up.
- **The dashboard's TPS and MSPT tiles** now show real numbers instead of "—".
- **Tiles:** TPS, MSPT, CPU, memory (against the server's memory limit), players online and uptime.
- **Charts:** TPS, MSPT, CPU, memory and players over the last 30 minutes, one reading every 15 seconds. Readings are kept for every running server, not just the selected one.
- **All running servers at a glance:** with more than one server running, a table compares their TPS, MSPT, CPU, memory, players and uptime.
- **Quiet:**
  - MystTiq asks for TPS once a minute, and only while its window is open, so servers in the tray aren't sent commands.
  - Its replies are kept out of the console.
  - A server that doesn't know the command is detected once and left alone.
  - Turn it off in **Settings → App** with **Measure TPS of running servers**.

For a full breakdown of what causes lag, the Spark mod or plugin is still the best tool.
