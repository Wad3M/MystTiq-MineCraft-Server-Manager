# MystTiq Minecraft Server Manager v0.19.0

## Crashes and logs explained
**Health → Crashes & Logs** replaces the old Logs tab. It reads crash reports and the server log, and says in plain words what went wrong, which mod or plugin was involved, and what to do.

- **Crash reports:**
  - Every report in `crash-reports` is listed with its date and description.
  - Pick one to see the explanation. The newest is opened for you if it's from the last day.
- **Server log:** **Explain latest.log**, and **Explain debug.log** on Forge and NeoForge, catch the start-up failures that never write a crash report.
- **Names the culprit:** mods are picked out from the crash report's "Suspected Mods" section, from Forge and NeoForge stack frames (`TRANSFORMER/modid@version/…`), and from failed mixins ("from mod …").
- **Problems it recognises:**
  - Missing or wrong-version required mods, on Forge, NeoForge and Fabric.
  - Mods that failed to load.
  - Client-only mods on the server ("invalid dist DEDICATED_SERVER").
  - The same mod installed twice, and files in `mods` that aren't mods.
  - Mods that couldn't patch the game (mixin failures).
  - A crashing block or entity, with its type and coordinates.
  - Out of memory, with the server's current limit.
  - The watchdog shutting down a frozen server.
  - The wrong Java (it works out which version is needed).
  - Port already in use, EULA not accepted, and a missing server JAR.
  - Plugins that didn't load or are missing a dependency.
  - Repeated "Can't keep up" lag warnings.
- **After a crash:**
  - The console now shows a **Likely cause** line straight away, from the new crash report or the console's last lines.
  - The Windows crash notification points at this tab.
- **Copy Summary:** copies the findings as text, ready to paste when asking for help. **Open File** opens the report or log itself.

It only reads files and never changes anything.
