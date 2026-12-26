# River Bots 2 v0.5b (beta) - source

By MrRobotoDomoArigato - [YouTube](https://www.youtube.com/@MrRobotoDomoArigato)  
GitHub: https://github.com/MrRobotoDomoArigat0/

This is the source code for River Bots 2 version 0.5b. It is not the install-ready mod. To play, use the release zip, or build from this source as described in [BUILDING.md](BUILDING.md).

River Bots 2 adds computer-controlled teammates ("bots") to River City Girls 2 on PC for offline local play. It fills empty player slots (P2, P3, and P4) so you can play through the game with bots at your side.

This is a beta for public testing. Some things may still be rough, so bug reports are welcome.

This is an unofficial fan project. It is not affiliated with, endorsed by, or associated with WayForward or Arc System Works. River City Girls 2 is a trademark of its respective owners.

This package contains the mod's own source, the default settings file, and the redistributable Harmony, MonoMod, and Mono.Cecil libraries used to build it. It does not contain game code, game assemblies, or game assets. BepInEx itself is not included.

The plain-text release notes are also included as [README.txt](README.txt).

------------------------------------------------------------------------

## Requirements

- River City Girls 2 on PC (Windows), game version 1.0.2
- Windows 10 or 11, 64-bit
- Offline / local play only. While a bot is on, online play is blocked.

To build from source you also need the .NET SDK 8, a mingw-w64 cross compiler for the loader, and the game's managed assemblies from your own copy of the game. See [BUILDING.md](BUILDING.md).

## What is in this source

- `src/RiverBots` - the mod
- `src/RiverBots.Bootstrap` - loads the mod inside the game
- `src/loader` - the `winhttp.dll` loader
- `vendor` - HarmonyX 2.9.0, MonoMod, and Mono.Cecil from BepInEx 5.4.23.6, with license notes
- `RiverBots.ini` - the default settings file from the 0.5b release, with every bot off
- `tools` - optional scripts for the detailed training logs used in earlier testing. The 0.5b release does not write those logs.

## Install

There is no installer. You copy the built files into the game folder by hand. If you downloaded the release zip instead, use the files from that zip.

1. Close River City Girls 2 if it is running.
2. Open your River City Girls 2 game folder. This is the folder that contains `RCG2.exe`.
   In Steam: right-click River City Girls 2 -> Manage -> Browse local files.
3. Copy `winhttp.dll` into that game folder, next to `RCG2.exe`.
4. Copy the `RiverBots` folder into that same game folder.
   If you already have a `RiverBots\RiverBots.ini`, keep yours. The mod adds any new settings to it the next time the game starts.
5. Start the game as usual. If the mod loaded, `RiverBots\RiverBots.log` appears, and you can open the menu with F7.

The game folder should then contain:

```
RCG2.exe
winhttp.dll                  the River Bots 2 loader
RiverBots\
   RiverBots.dll             the mod
   RiverBots.Bootstrap.dll
   RiverBots.ini             settings (created on first launch if it is missing)
   0Harmony.dll, MonoMod.RuntimeDetour.dll, MonoMod.Utils.dll
   Mono.Cecil.dll, Mono.Cecil.Mdb.dll, Mono.Cecil.Pdb.dll, Mono.Cecil.Rocks.dll
```

`winhttp.dll` here is the mod loader, not a Windows system file. It passes the game's normal winhttp calls on to Windows and then loads River Bots 2. Some antivirus tools flag this kind of loader. That can be a false positive. If a scanner complains, check the file before you add an exception.

## Uninstall

Close the game, then delete `winhttp.dll` from the game folder and delete the `RiverBots` folder. Those are the only files the mod adds. Do not delete `RCG2.exe`, `RCG2_Data`, `UnityPlayer.dll`, or `MonoBleedingEdge`.

If something else in the game folder is also named `winhttp.dll` and you replaced it, put that file back instead of only deleting it.

## The F7 menu

Press F7 in the game to open or close River Bots 2. The menu is a panel in the top left corner.

Use the arrow keys or W/A/S/D, or a controller, to move and change a row. Enter, Space, or the controller A button selects. You can also click a row.

The release menu has only these rows:

- P2 bot, P2 Character, P2 Color
- P3 bot, P3 Character, P3 Color
- P4 bot, P4 Character, P4 Color
- Bot skill: Easy or Normal

Every bot starts OFF. Turn on the bots you want. Character Auto picks a free character. Color is the in-game palette number.

F7 closes the menu. There is no Close row in this release.

## What the bots can do

- Fight alongside you: approach, combo, grab, use weapons and items, and use specials.
- Follow you through the level, stay in formation, avoid pits and gaps, and use doors.
- Revive a downed teammate.
- Shop and dojo turns, including storing a healing item when BotStoreItems is on.
- Call for help, and handle a number of stage hazards and bosses.

Skill Easy and Normal are both available. Normal is the default.

## Settings file (RiverBots.ini)

The settings file is `RiverBots\RiverBots.ini`, inside the game folder. Close the game, edit it in Notepad, then start the game again. Lines starting with ; or # are comments.

A new file is created with every bot OFF if none exists. Changing a bot, character, color, or skill in the F7 menu saves that choice to this file.

### [General]

**IniVersion**  
The settings version. This release writes 0.5b.

**Skill**  
Easy or Normal. Default Normal. Same choice as the Bot skill row in the F7 menu.

**AutoContinue**  
true or false. Default false. When true, and a bot is on, the lead bot confirms Continue on the Game Over prompt. This release has no Auto-continue row in the F7 menu, so change it here.

**DebugAI**  
Ignored in this release. Extra AI decision lines are not written.

**MenuKey**  
Key that opens and closes the menu. Default F7.

**BotLogging**  
Ignored in this release. The detailed bot logs (`logs\bots-*.jsonl` and `logs\summary-*.json`) are not written.

**RecordMoves**  
Ignored in this release. The player move recording (`logs\player-*.csv`) is not written.

**Formation**  
Diamond (default) keeps the bots in a tight diamond behind P1: P2 straight behind, P3 behind and up, P4 behind and down. Loose is the older wide spread.

**FormationSpacingX**  
How far P2 stands behind P1, in character widths. Default 2.2. Allowed 0.8 to 4.

**FormationSpacingZ**  
How far P3 and P4 stand above or below P1's lane, in character widths. Default 1.3. Allowed 0.4 to 3.

**FormationBackDrop**  
How far the far-back spot sits below P1's lane, as a fraction of FormationSpacingZ. Default 0.45. 0 is straight behind P1. Allowed 0 to 1.5.

**LogKeepSessions, LogMaxFileMB, SnapshotHz**  
These only applied to the detailed training logs. Those logs are off in this release, so these settings have no effect.

**TestingSaveStates, SaveStateHotkey, LoadStateHotkey**  
Testing save states are off in this release, even if an older settings file turns them on.

**BotStoreItems**  
true or false. Default true. When true, a bot can buy a healing item in a food shop and store it for later, instead of only eating one when hurt.

**ItemsToStore**  
Most healing items a bot will store per character. Default 1. Allowed 1 to 10. A bot never stores into a full bag of 10.

**StoreMinHealth**  
Minimum health percent for a bot to store a healing item instead of eating it in the shop. Default 70. Allowed 10 to 100.

**UseStoredBelowHealth**  
A bot uses a stored item at or below this health percent. Default 40. Allowed 5 to 95.

**BotItemMaxPrice**  
Highest price, in dollars, for a healing item a bot will store. Default 50.

**BotItemMoneyReserve**  
Dollars a bot keeps unspent. Default 0.

**BotBuyUnboughtGear**  
true or false. Default false. When true, after your shop turn the richest bot can buy gear or accessories that were left unbought.

**Aggression**  
Low, Normal, or High. Default Normal. Low makes a bot back off sooner when its health is low. High makes it back off later. Normal keeps the standard fighting.

### [Bot2], [Bot3], [Bot4]

**Bot2Enabled, Bot3Enabled, Bot4Enabled**  
true or false. Default false. Turns that bot on.

**Bot2Character, Bot3Character, Bot4Character**  
Auto, or one of: Misako, Kyoko, Kunio, Riki, Provie, Marian, Jimmy, Billy. Default Auto.

**Bot2Color, Bot3Color, Bot4Color**  
Palette number, starting at 1. Default 1.

## Log file

River Bots 2 writes a small troubleshooting log while the mod is loaded.

File: `RiverBots\RiverBots.log`

It records startup and version, the settings in use, errors and warnings, bots turning on or off, a bot finishing its join, stage changes, the menu opening or closing, skill changes, and blocked online or analytics calls. It does not record every step a bot takes.

Size limit: when `RiverBots.log` passes 512 KB, it is renamed to `RiverBots.log.old` (replacing any older one) and a new `RiverBots.log` starts. At most those two files are kept, so the log stays under about 1 MB.

This release does not write `RiverBots.managed.log`, and it does not write the detailed files under `RiverBots\logs`. The loader still writes `RiverBots\RiverBots.native.log`, but only its startup lines. If that file is over 512 KB when the game starts, it is renamed to `RiverBots.native.log.old` and a new one starts.

When you report a bug, please attach:

1. `RiverBots\RiverBots.log`
2. A screenshot, if you have one
3. A short description of what happened, and roughly when

Copy the log before you keep playing, so the session with the problem is not rotated away.

## Known limits

- This is a beta.
- Offline / local play only.
- The F7 menu in this release does not include Auto-continue or the testing rows. Auto-continue can still be set in RiverBots.ini.
- A game update can stop the mod from loading until River Bots 2 is updated.

## Credits

- River Bots 2 by MrRobotoDomoArigato
  YouTube: https://www.youtube.com/@MrRobotoDomoArigato
  GitHub: https://github.com/MrRobotoDomoArigat0/
- HarmonyX 2.9.0 (`0Harmony.dll`), from the BepInEx 5.4.23.6 distribution. MIT License, Copyright (c) 2020 BepInEx.
- MonoMod.RuntimeDetour and MonoMod.Utils 22.1.29.1, from the same BepInEx distribution. MIT License.
- Mono.Cecil 0.10.4 (`Mono.Cecil.dll`, `Mono.Cecil.Mdb.dll`, `Mono.Cecil.Pdb.dll`, `Mono.Cecil.Rocks.dll`). MIT License.

BepInEx itself is not included. Only the Harmony, MonoMod, and Mono.Cecil libraries from that release are included. License texts are in [THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt).

## License

River Bots 2 is licensed under the MIT License. See [LICENSE](LICENSE). Third-party licenses are in [THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt).
