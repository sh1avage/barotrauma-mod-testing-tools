# Mod Testing Tools — developer panel for Barotrauma

**English** | [Русский](README.ru.md)

A mod for people who make and test mods. Press **F2** (or the **DEV** button at the right edge of the screen) to open a
panel with buttons for the main debug commands: free camera, lighting, full submarine repair, kill all monsters, god
mode, spawning items and creatures, reloading a mod from disk and more. No need to remember console commands and type
them into F3: every button runs the game's real command, and its tooltip shows which one.

- Game: **Barotrauma 1.15.33.2** (Steam).
- Windows, Linux and macOS: the same DLLs for every system (see "Linux and macOS" below).
- Mod type: a native game plugin (since 1.15 the game loads code mods itself). **No LuaCs needed**, no Harmony.
- Two parts: client (the panel) and server (the mod's commands in multiplayer). The mod doesn't have to match between
  players and servers: you can join any server with it, and a server with it accepts players without it.
- The panel is in English or Russian, following the game's language.

## Installation

**From the Steam Workshop:** subscribe to
[Mod Testing Tools](https://steamcommunity.com/sharedfiles/filedetails/?id=3847697533).

**From source** (the game must be closed; no .NET SDK needed, only PowerShell 7):

```powershell
pwsh -File tools/build.ps1 -Deploy
```

The script builds both DLLs and installs the mod into `<game>\LocalMods\ModTestingTools`. The game folder defaults to
the standard Steam folder; set `BAROTRAUMA_DIR` to use another one. Without `-Deploy` it only checks that the code
compiles; `-OutDirectory <folder>` writes the DLLs to a folder without installing anything.

Then:

1. Start the game → **Mods** → tick **Mod Testing Tools** → apply.
2. The game warns that the mod contains code (a DLL). Only the player can approve it. After every rebuild with changed
   code the game asks again.
3. Start a round: sandbox ("Quick Start"), campaign, multiplayer or a submarine test from the editor.
4. Press **F2** (or the **DEV** button on the right).

## Verifying that the Workshop DLLs are built from this source

The build is reproducible: the same source gives byte-identical DLLs on any computer. So anyone can build the mod
and compare the SHA-256 with their files from the Workshop.

You need Barotrauma **1.15.33.2** for Windows (Steam) and **PowerShell 7.7.0**: the C# compiler comes with PowerShell,
and another version of it may produce different bytes. The project folder, line endings and extra DLLs in the game
folder (for example, ones left over from LuaCs) don't affect the result.

```powershell
git clone https://github.com/sh1avage/barotrauma-mod-testing-tools.git ModTestingTools-src
cd ModTestingTools-src
pwsh -File tools/build.ps1 -OutDirectory out
Get-FileHash out\Client\ModTestingToolsClient.dll, out\Server\ModTestingToolsServer.dll
Get-FileHash "<Steam>\steamapps\workshop\content\602960\3847697533\bin\Client\ModTestingToolsClient.dll", "<Steam>\steamapps\workshop\content\602960\3847697533\bin\Server\ModTestingToolsServer.dll"
```

SHA-256 of version 1.5.1:

| File | SHA-256 |
|---|---|
| `bin/Client/ModTestingToolsClient.dll` | `a57c39ee83121f69da6f43ae4047c17e733d6190479d69de8f4f7c9f169bca38` |
| `bin/Server/ModTestingToolsServer.dll` | `a2b3e6965bec7b3f6a3c29b703bb02f20c8a026b880fcdf39cc81a224ac9c151` |

The mod doesn't access the network itself: commands go to the server over the game's normal connection, as from the
F3 console. It doesn't start programs and doesn't write files; its settings are saved by the game. The only exception
is the self-test log, written only by the server part and only when `tools/selftest.py` runs it. The DLLs can be
opened in ILSpy or dnSpy and compared with the source.

## Controls

| What | How |
|---|---|
| Open / close the panel | **F2**, the **DEV** button, the console command `devpanel` |
| Move the panel | drag its title |
| Close | **Esc** or **X** |
| "-> cursor" actions (teleport, spawn, explosion) | after the button, click a place in the world; **Shift+click** to repeat; **right-click / Esc** to cancel |
| Any command | the line at the bottom of the panel, **Enter**; several commands with `&&` |
| Your own button | type a command into the line and press **+** → the button appears on the Main tab; right-click it to delete |

The bottom of the panel shows the latest console messages, so you see a command's result without opening F3.
Every toggle button shows **ON/OFF**.

### Settings

**Settings → Mods → Mod Testing Tools**:
- panel hotkey (`F2`, `F7`, `Ctrl+D`, `Shift+F1`…; empty for none; on macOS `Ctrl` means `Cmd`, `Cmd+D` also works,
  and F keys may need `Fn`);
- whether to show the DEV button;
- whether Esc closes the panel;
- the creature for the quick "Creature" and "Dummy" buttons (easier to change with the "Choose" button on the panel);
- your own buttons as a list: `Name=command; Name2=command1 && command2`.

## Tabs

**Main** — free camera, lighting, LOS, debug draw, full repair, kill all monsters, heal me, god mode (for yourself and
the sub), revive me, teleport to the cursor, pause, your own buttons.

**Sub** — full repair; separately: walls (`fixhulls`), items (`fixitems`), oxygen (`oxygen`), drain water, extinguish
fires, clean walls, reactor at full power (`power`); invulnerable sub; movement lock (all / X / Y); **submarine
speed** (see below); **spawn a submarine** — empty, without crew, any one from the game and mods (submarines, outpost
modules, wrecks, beacons) with a "Choose" button, at the cursor, single player only (the game's own rule); teleport the
sub to the cursor, to the start or end of the level, dock at the outpost; draw water and fire; for campaigns: all
upgrades and +10,000 marks.

**Characters** — heal, god mode, revive, teleport, max skills, all talents, experience, kill yourself, **my speed**;
**spawn a creature** (at the cursor, near you, in the sub) with a **"Choose"** button; crew: heal, god mode, AI on/off,
remove corpses; **training dummies** (see below); monsters: kill all, AI on/off, "monsters ignore me", "monsters ignore
sub", kill everyone (with a confirmation).

**Spawn** — three modes: **Items**, **Creatures**, **Dummies**. Each shows the **full** list (vanilla and mods), search
by name and identifier, a **filter by mod** (handy to see everything the mod under test adds), a "Shown: N" counter and
an amount. Items: to the inventory, to the cursor, to the sub's cargo. Creatures (and humans by job): to the cursor,
inside the sub, outside, near you, "join my crew". Dummies: to the cursor, inside the sub, outside, in front of you.
The list is built the first time the tab opens (with mods that is a couple of thousand rows, a short pause once);
after that, search and filter are instant.

### Spawn a creature

- "Creature -> cursor" (Main and Characters tabs), "Creature near", "Creature in the sub".
- Next to them, the **"Choose: Crawler"** button opens a window with **every creature and job of the game and of your
  mods**: search, filter by mod, click to select, "Choose" or a second click to confirm. The choice is remembered.
- More options (amount, "join my crew"): Spawn tab → Creatures.

### Training dummies

A dummy is a creature (or a human) **without AI that stays in place**: it doesn't move or attack, so it's convenient
for testing weapons, damage, afflictions and item effects. A killed dummy doesn't despawn on its own; you can heal it
("Heal dummies") or remove it ("Remove dummies"). In multiplayer this needs the mod on the server.

- Quick: "Dummy -> cursor" on the Main and Characters tabs, "Dummy in front of me". Next to them, the **"Choose: …"**
  button opens the same picker as for creatures; the choice is remembered (`Crawler` by default).
- Any creature or job, with an amount: Spawn tab → **Dummies**.
- "Pin dummies" (on by default): every dummy — human or creature, in water or in a dry room — stays in place: shots,
  explosions and pushes don't knock it back (its limbs still sway and it keeps animating). The pin point is taken a
  second after the dummy appears, once the body has settled. Off: still no AI, but the dummy can be knocked back.
  A killed dummy is released and falls as usual; a healed one is pinned again.
- "Heal dummies" (heals and revives), "Remove dummies".
- Console commands: `dummy [creature/job] [cursor/near/inside/outside]`, `healdummies`, `removedummies`,
  `pindummies [true/false]`.

### Character and submarine speed

These change **only** movement, not the game speed (monsters, water and timers run as usual). In multiplayer they
need the mod on the server; every player has their own speed.
The slider is logarithmic (1x in the middle is easy to hit) and applies when released; **x1** resets; preset buttons
are under the sliders.

- **My speed** (Main and Characters): **0.1x to 20x** — walking, running, swimming and climbing ladders up and down,
  for your character (the one you control). On ladders, normal and fast (running) climbing stay as in the game, just
  that many times faster; at the top of a ladder and at the floor the boost doesn't push further. A closed hatch stops
  you the same way as without the boost. At very high speeds you can slip through a thin wall. Console: `myspeed 5`,
  `myspeed` to reset.
- **Submarine speed** (Sub): **horizontal** and **vertical** separately, **0.25x to 20x** — both acceleration and top
  speed. Presets change both directions at once. At high speeds hitting rocks is very hard: turn on "Sub god mode".
  The depth autopilot may oscillate when the vertical speed is changed a lot. Console: `subspeed 5` (both),
  `subspeed 5 2` (horizontal, vertical), `subspeed` to reset.
- The **"Pumps too (vertical speed)"** checkbox: all the sub's pumps (ballast and others) pump water in and out that
  many times faster, matching the vertical speed. Off by default. Console: `subspeedpumps true/false`.
- The values last until the end of the game session (they carry over into the next round). Single player and the
  server are separate: when you join a server, the panel shows the server's values.

**Debug** — debug draw, dev mode, wiring debug, AI targets, AI and LOS debug; in "HUD and camera": free camera,
lighting, hide HUD (for screenshots; F2 brings it back), upper HUD, item highlights, names, camera following the sub;
FPS and statistics; event manager, skip event cooldown, **trigger any event** ("Choose" button: every event of the game
and mods — scripted events, monster waves, artifacts, malfunctions, traitors — with search and a filter by mod);
**reload my sprites**, explosion at the cursor, open the F3 console; **reload any enabled mod from disk** (a button per
mod).

## Good to know

- **Cheats.** The game treats most commands as cheats. The first time you press one, the panel asks whether to enable
  cheats: that disables Steam achievements until the end of the session, and a campaign remembers that cheats were
  used. In the editor's submarine test no cheats are needed. The panel title shows the state ("cheats: on/off").
- **Multiplayer.** All buttons send commands to the server (like the F3 console), and the server runs them for you.
  - The game's own commands (fix walls, kill monsters, god mode, spawn…) work on any server where you have permission
    for them.
  - The mod's commands (dummies, speed, pumps, water, fire, full repair) work only if **the mod is enabled on the server
    too**. If you host from the game, the server uses your mods, so everything works right away. The panel title shows
    "server: mod ok / no mod / no rights"; without the mod, the mod's buttons are disabled.
  - Permissions: the host can do everything. The host gives other players the commands they need with
    `givecommandperm` (or "all commands" in the player's permissions window). Cheats are enabled with `enablecheats`
    (the panel asks by itself).
  - The game doesn't hand out code mods when players connect: to play with others on a dedicated server, the mod must
    be installed on the server (and, optionally, by players who want the panel). The Workshop is the easy way to share
    it.
  - The server computes your character's speed and your client repeats it to predict movement; corrections from the
    server can cause small jerks. Reloading mods from disk is not allowed by the game in multiplayer.
  - Toggles whose state lives on the server (god mode, invulnerable sub, crew and monster AI, "monsters ignore me /
    sub", movement locks, event manager) show the server's state: the panel asks for it after every command. On a server
    without the mod it can't be known, so those toggles show "?" instead of ON/OFF.
- **Reloading a mod** rereads its XML and textures, but objects already in the level may keep the old data — restart
  the round if something looks odd. Mods with DLLs aren't listed there.
- **"Hide HUD"** hides the panel too; F2 brings the HUD back and opens the panel.
- The panel works only in a round (not in menus and not inside the editors themselves).

## Linux and macOS

The mod is installed and enabled the same way as on Windows (Workshop or `LocalMods`). `PluginInfo.xml` says
`platforms="Any"`: both DLLs refer only to game assemblies that are the same on every system (Barotrauma,
BarotraumaCore, DedicatedServer, XNATypes, Farseer, System.*). The only system-specific thing the mod needs is
MonoGame's key enum (each system has its own MonoGame assembly); the mod finds it by reflection. The build
(`tools/build.ps1`) checks the references and refuses to build a DLL tied to one system.

Tested on Windows (server self-test, client build). The mod hasn't been run on Linux or macOS yet: everything it uses
from the game was checked against the 1.15.33.2 source, and none of it is declared inside `#if WINDOWS/LINUX/OSX`
blocks. If something doesn't work on Linux or macOS, please send `crashreport.log` or the F3 console messages.

## Layout

```
ModTestingTools/                     the mod package (as installed into LocalMods)
  filelist.xml                       package description
  PluginInfo.xml                     which DLLs to load (client and server, every system)
  bin/Client, bin/Server             built DLLs (build.ps1 puts them there when installing; not in the source)
  CSharp/Shared/                     shared by client and server
    ModCommands.cs                   the mod's commands (dummy, myspeed, subspeed, fullrepair, mttstate…)
    CommandContext.cs                who ran a command, where to answer
    Dummies.cs                       training dummies
    SpeedControls.cs                 character and submarine speed, pumps
    WorldActions.cs                  water, fire, full repair
    Loc.cs                           English and Russian texts (by the game's language)
    PluginAccess.cs                  access to the game's non-public members (the official way)
  CSharp/Client/                     the panel
    ModTestingToolsPlugin.cs         client entry point: game hooks, the devpanel command
    DevPanel.cs, DevPanel.Spawn.cs   window, tabs, buttons, the Spawn tab, the creature picker
    DevCommands.cs                   running commands, the cheats prompt, revive
    ServerBridge.cs                  whether the server has the mod, the server's values
    PanelSettings.cs                 settings (hotkey, DEV button, your buttons, creatures)
    ConsoleFeed.cs                   copy of console messages for the panel's log
  CSharp/Server/
    ServerPlugin.cs                  server entry point: the mod's commands, per-frame update
    SelfTest.cs                      self-test (only when tools/selftest.py asks for it)
tools/build.ps1                      builds both DLLs without the .NET SDK, checks references, installs
tools/selftest.py                    self-test on a private dedicated server
backups/, logs/                      settings backups and self-test logs (made by selftest.py; not in git)
```

Every button calls `DebugConsole.ExecuteCommand` — the same commands as in F3: the game's commands and the mod's
(`dummy`, `healdummies`, `removedummies`, `pindummies`, `myspeed`, `subspeed`, `subspeedpumps`, `drainwater`,
`extinguishfires`, `fullrepair`, `mttstate`). In single player they run on your side; in multiplayer the game sends
them to the server, and the mod's server part runs them for the player who sent them.

Server self-test (the game must be closed; for a couple of minutes the mod list in `config_player.xml` is replaced with
only this mod, then every settings file is put back byte for byte):

```powershell
python -I tools/selftest.py
```

## License

[MIT](LICENSE). Barotrauma is by FakeFish / Undertow Games; the mod contains no game files.
