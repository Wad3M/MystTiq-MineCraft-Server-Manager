# MystTiq Minecraft Server Manager v0.17.0

## Check Mods
Big Forge, NeoForge, Fabric and hybrid packs often fail to start because of one bad mod. The Add-ons page now has a **Check Mods** card that finds the usual causes before you press Start.

It reads every JAR in the `mods` folder the way the mod loader does, including the libraries mods bundle inside themselves, and lists:

- **Missing required mods:** for example "Needs the mod 'geckolib', which isn't installed".
  - If the needed mod is there but disabled, it says which file to enable.
  - Dependencies that only matter on the game client are ignored.
- **The same mod twice:** two JARs with the same mod id (usually an old and a new version), which the loader refuses.
- **Wrong Minecraft version:** a mod made for, say, 1.19.2 on a 1.20.1 server. It understands both Forge-style (`[1.20.1,1.21)`) and Fabric-style (`>=1.20 <1.21`, `~1.20.1`, `1.20.x`) ranges.
- **Wrong loader:** a Fabric mod on a Forge server, or the other way round.
- **Incompatible pairs:** mods that declare they don't work with another installed mod.
- **Client-only mods:**
  - Mods marked client-only are flagged as errors.
  - Well-known graphics, sound and menu mods (Oculus, Embeddium, Sodium and similar) are flagged as warnings.

Each problem comes with what to do about it. The check only reads files; it never changes your mods.
