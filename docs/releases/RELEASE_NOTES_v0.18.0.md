# MystTiq Minecraft Server Manager v0.18.0

## Player inventories
**Players → Inventories** shows what every player has, read straight from the world's save files.

- **Everything they carry:**
  - Hotbar, inventory, armour, off-hand and ender chest.
  - Each item's name, count and the mod it comes from.
  - Custom names and enchantments (including enchanted books).
- **Inside shulker boxes:** items stored in a shulker box (or any container carried as an item) are listed too, marked with where the box is.
- **Find an item across everyone:**
  - Type a name, an id (`minecraft:netherite_ingot`, `create:wrench`) or a mod name (`create`) to see who has it and how many.
  - Pick a player to see only theirs.
- **Player details:** health, XP level, dimension and position, and when the file was last saved.
- **Up to date on demand:** the server saves online players every few minutes and when they leave. **Save Now and Refresh** asks a running server to save first.

Supported formats:
- Vanilla, Paper, Fabric, Forge, NeoForge and hybrid servers.
- Both the 1.20.4-and-older item format and the 1.20.5+/1.21.5+ formats.

Notes:
- Player names come from the server's `usercache.json`.
- It only reads the files and never changes them, so it's safe while the server runs.
- Items some mods keep elsewhere (for example backpack contents stored in the world) aren't shown.
