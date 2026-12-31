# MystTiq Minecraft Server Manager v0.22.0

## Dashboard
- **Console with commands.** The dashboard console is bigger and scrolls back further, with a box to send commands (press Enter). New lines appear as they arrive, and it doesn't jump to the bottom while you're reading back.
- **MOTD.** The server-list message shows under the server name, in its Minecraft colours. **Edit MOTD** changes it. Use `&` codes for colours and styles (`&a` green, `&6` gold, `&l` bold, `&r` reset); they're saved the way Minecraft expects. It shows after the server restarts.
- **Backups card.** An on/off switch for automatic backups, when the last backup was made, when the next is due, how many are kept, and **Back Up Now**.
- **Smaller How to Connect card.** It takes about a third less room: smaller text and tighter rows.
- **All Servers.** Rows alternate in colour, each has a coloured status dot, and Start (green) and Stop (red) buttons are easier to tell apart.
- **Add Existing Server** is in the top bar on every page, next to the server picker.

## Players
The **Players** tab now lists everyone who has ever joined the server, not only who's online:
- **Status:** Online, Offline or Banned, with a coloured dot.
- **Last seen:** when the server last saved the player.
- **Roles:** Operator, Whitelisted or Banned.

It's read from the server's own files: `usercache.json`, the world's `playerdata`, and the ops, whitelist and ban lists. Whoever is online updates live. New buttons: **Remove Admin**, **Unban**, and **Inventory…**.

## Icon
The app icon now uses the classic icon format for its small sizes. The tray icon could fall back to the generic Windows app icon before, and the title bar and taskbar now use the app icon too.
