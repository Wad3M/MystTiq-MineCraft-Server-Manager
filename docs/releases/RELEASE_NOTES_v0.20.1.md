# MystTiq Minecraft Server Manager v0.20.1

## Fixes
- **Bedrock crossplay on hybrid servers:**
  - On Mohist, Arclight and other hybrids, Geyser and Floodgate are now installed as plugins (their Spigot builds, in `plugins`), which is what these servers run.
  - The "installed" check now looks in both the mods and plugins folders.
- **TPS readings:** consoles that colour their output with ANSI codes no longer stop TPS from being read.
- **Clean-up:** the old keyword-only log viewer, replaced by Health → Crashes & Logs in v0.19.0, has been removed.
