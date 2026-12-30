# Day8 Launcher: a 7 Days to Die mod launcher

A free [7 Days to Die mod launcher](https://day8.steelhullstudio.nl/launcher/) for Windows and Linux, by Steel Hull Studio. Join a modded server with one click: the launcher gets the server's mods automatically and starts the game. Or play your own world with mods. It belongs to **Day8**, the platform for modded 7 Days to Die servers.

## Install with one line

**Windows:** right-click the Start button, choose **Terminal** (Windows PowerShell and Command Prompt work too), paste this line and press Enter:

```powershell
powershell -c "irm https://day8.steelhullstudio.nl/win/ | iex"
```

**Linux and Steam Deck:** paste this line in a terminal:

```bash
curl -fsSL https://day8.steelhullstudio.nl/downloads/launcher/install.sh | bash
```

That is all: the launcher starts, stands in your Start menu or app menu and on your desktop, and keeps itself up to date. No administrator rights or root needed. The line runs our install script ([Windows](packaging/windows/install.ps1), [Linux](packaging/linux/install.sh)). It downloads the launcher from our own site, checks it against the published SHA-256 and puts it in your own user folder: `%LOCALAPPDATA%\Day8\Launcher` or `~/.local/share/day8/launcher`.

### Windows warns about the .exe?

The launcher has no signature yet, so browsers and Windows SmartScreen do not know who made it and warn about every new version ("Windows protected your PC"). It does not mean that something was found in the file. **The one-line install above does not get that warning.**

Rather use the file, from the [releases](../../releases) or from [Nexus Mods](https://www.nexusmods.com/7daystodie/mods/956)? Compare its SHA-256 with `SHA256SUMS` in the release, start it, and choose **More info**, then **Run anyway**. For a zip: right-click it, **Properties**, tick **Unblock**, and unzip it after that. Smart App Control (Windows 11) blocks every program without a signature and has no list of exceptions; the install script tells you if it is on.

## What it does
- shows the Day8 server list;
- downloads a server's mods automatically;
- starts 7 Days to Die (without EAC) and connects;
- singleplayer: your own world on a Day8 server on your PC;
- turns XML mods into Day8 resources (Lua, or Legacy XML);
- after a crash, says which mod or resource caused it, and before a start, which of your resources clash.

It runs on Windows and on Linux (through Proton).

![7 Days to Die mod launcher: the World generator of the Day8 Launcher with the map of a world it just made](docs/screenshot-world-generator.png)

## Updates
- The launcher always runs the newest version of your update channel (stable, or development in Settings).
  At every start a small window checks for a new launcher and installs it before the launcher opens. There is no skip.
- The download is checked against the SHA-256 in `latest.json` before anything changes.
- The running launcher never replaces its own file. The new version installs itself after the old one has closed,
  keeps the old one as `<launcher>.previous`, and starts. If the new version does not start, the previous version is
  put back and started again, and that build is not tried again. The next release installs as normal.
- Offline: try again, or start the current version (joining servers needs the internet anyway).
- A graphics driver that crashes the window: start with `DAY8_SOFTWARE_RENDER=1` for software rendering.
- Coming from 0.4.1 or older: that old launcher updates itself in the background and then fails to restart
  ("Could not load file or assembly 'System.IO.Pipes'"). The new version is already installed by then: close the
  launcher and open it again. This happens once; from 0.4.2 on the update window installs updates safely.

## Build
- `scripts/build.sh` builds self-contained single files for Windows and Linux into `dist/`. Players need no .NET to run them.
- The `.github/workflows/build.yml` workflow builds every push.
- A `vX.Y.Z` tag publishes a release.

## Try it from source
```
dotnet run --project src/Day8.Launcher.Cli -- info
dotnet run --project src/Day8.Launcher.Cli -- list
dotnet run --project src/Day8.Launcher.Cli -- join <server id>
```
`join` starts the game and connects. Steam must be running. Add `--dry-run` to only print the command.
```
dotnet run --project src/Day8.Launcher.Cli -- solo --name "My World"      # singleplayer
dotnet run --project src/Day8.Launcher.Cli -- mods                        # your mods, and what each is to Day8
dotnet run --project src/Day8.Launcher.Cli -- convert <mod|folder|zip> --lua [--check] [--game-version 3.5]
dotnet run --project src/Day8.Launcher.Cli -- diagnose [log] [--conflicts]  # the last game's problems and your resources' conflicts
```

Servers with their own HTML screens (HUD, menus, character creator) need **Day8 NUI**, the HTML engine. The launcher shows its size and downloads it the first time. That is about 210 MB, about 490 MB on disk, kept once for all servers. A stopped download continues next time. You can also join without it; the server's screens then do not show. `day8-launcher nui` shows the installed version, `--no-nui` on `join` skips it, and the licences are under Settings → About.

## A server's files
Before a join the launcher downloads only what you need the moment the world shows, into one cache for all servers,
each file checked by its SHA-256, and only what is new. A stopped download continues where it stopped. A server's
models (vehicles, props, clothing) stream: the game fetches each one in the background when something near you needs
it, into the same cache, and shows a simple stand-in until then. When the server updates a model while you play, the
game fetches the new version and swaps it in place; you stay on the server. The cache stays under 20 GB
(`CacheLimitGB` in the settings file, 0 = no limit): before a start, the files used least recently go first, never the
files of the server you join. Settings → Storage shows how much is kept and can empty it.

A server's world comes with its files too, when the game does not ship it (an RWG world or a custom map; Day8Core
0.7.209+): compressed, cached, and linked into the game as the mod `Day8World`. The game finds it there and does not
download it itself, which it would do at the loading screen at 512 KiB/s at most (about 5 minutes for an 8k world). A
world every player has from the game (Navezgane, the pregenerated worlds) is checked instead: the launcher compares
your copy with the server's before the start ("Navezgane: the same as the server's"), and only when a file differs
does the server's copy come, the same way. Your own game files are never changed.

A server with a password (the padlock in the list) asks for it before anything is downloaded or started. The launcher
checks it with the server (a one-time nonce and a proof; the password itself is not sent), remembers it on this PC if
you want, and the game connects with it at once. `day8-launcher password <id>` checks one from the command line
(`DAY8_PASSWORD`, or typed without being shown).

## Singleplayer
Singleplayer is a Day8 server on your own PC: the launcher starts the game as a dedicated server (`7DaysToDie.exe -dedicated`, from the Day8 profile, without a window), waits until the world is ready, and the game joins it like any Day8 server. Resources, HTML screens, content downloads and live resource restarts work exactly as on a server.
- Everything lives in the Day8 data folder: `singleplayer/` (the server's saves in `userdata/`, its `resources/`, `day8.cfg`, `serverconfig.xml`, logs) and `profile/` (the game's settings and profiles for Day8 singleplayer). Your normal saves and settings are not touched.
- Only the game on your PC can join, you are admin of your world (`day8 restart <resource>` in the F1 console), and the server saves and stops by itself shortly after you quit.
- Resources: put Day8 resources in `singleplayer/resources/`, or convert your mods (below). The Singleplayer page switches them on or off.
- More in day8-core `docs/SINGLEPLAYER_AND_LEGACY_MODS.md`.

## No DLL mods
Day8 never runs DLL mods. Before every start the launcher looks at every mod that would come along (a server's mods, your own when "Day8 mods only" is off, and the game's user data `Mods` folder). When any contains code it asks: continue without these mods, or stop. The only code in a Day8 game is Day8Core (a checked download) and the game's own 0_TFP_Harmony.

## Your mods as Day8 resources
The Singleplayer page lists the mods in your game's `Mods` folders (and any folder or archive you add: `.zip`, and `.7z`, `.rar` or `.tar` when the PC has a program for them, such as 7-Zip, unrar, or Windows' own `tar`; nothing is downloaded for it). An XML mod can be converted, the original stays untouched:
- **Lua (recommended):** a full port to Day8's Lua content API; the content scripts make exactly the same game data. POIs (`Prefabs/`), XUi patches and `<conditional>` blocks are converted too. If the mod uses something Lua cannot do yet (`<csv>` patches, `Worlds/`), nothing is written and the report says what.
- **Legacy XML:** the mod's own XML and files, unchanged, in a `legacy 'xml'` resource. Works with every XML mod.
- **Game versions:** a converted mod is for the game it was converted on and every newer one (`game_version '3.5+'`). Its version checks run at every server start, so a game update needs no new conversion.
- **Code mods:** Day8 never runs them. A few small fixes (for POI packs) Day8Core does itself; for those the Lua conversion leaves the DLL out and switches the matching Day8 game option on.

Converted mods go to `singleplayer/resources/[legacy]/`; copy one into a server's `resources/` folder and `ensure` it to use it there.

## Crash and conflict check
Mods and resources that do not get along are hard to find. The launcher reads the files on your PC and says it in plain words, per mod or resource, with the lines that show it and fixes you can pick. Nothing is sent anywhere; **Copy report** copies it when you want to share it.
- **After a game** (singleplayer, or a server you joined through the launcher): once the game has ended, the launcher reads its log (`Player.log`; on Linux inside the game's Proton prefix) and, in singleplayer, the local server's log. It recognises a crash (and where: the graphics driver, Day8 NUI, the game's scripts), running out of memory, XML changes of a mod that did not apply or broke, a config file the game could not load and the item, block or entity class that was missing, files of a mod that is not loaded, a mod with code, and errors of Day8 resources (with the Lua file and line). A crash opens the report at once; otherwise it waits on the Singleplayer page. A game that ended while the launcher was closed is checked at its next start.
- **Before a start:** the Singleplayer page replays what every resource that is on changes in the game's own config files, in load order: two changing the same value differently, one removing what another adds or changes, two adding the same item or block, a change that finds nothing (and who would add it: a resource that loads later or is off, a mod not converted yet), an item, block, entity class or recipe ingredient that nothing adds (the game would stop loading), files of a mod that is not on, and XML the game refuses. What would break the game is asked about before the start.
- **Fixes:** turn a resource off or on, load it after another (shown under Resources, with Undo; stored in `singleplayer/load-order.txt`), convert a mod, convert a Legacy XML resource to Lua again, open the file at the line.

## How it starts the game
- **Day8 profile:** a shadow game folder in the Day8 data folder. It links to the real install and has its own `Mods` folder, holding 0_TFP_Harmony, Day8Core and the server's mods. Your own mods and the real install are never touched. On Linux these are symbolic links; on Windows they are directory junctions, which need no administrator rights.
- **Windows:** runs `7DaysToDie.exe`, which skips EAC; `SteamAppId` ties it to Steam.
- **Linux:** `proton run 7DaysToDie.exe`, with the Proton version Steam uses for app 251570 (from `config.vdf`), plus `STEAM_COMPAT_DATA_PATH` / `STEAM_COMPAT_CLIENT_INSTALL_PATH`.
- **Detached:** on Linux the start is a transient systemd user unit (`day8-7dtd-<time>`), or setsid if systemd is missing. The game keeps running when the launcher closes. Output goes to `~/.local/share/day8/logs/game-start.log`.
- **Arguments:** `-day8join=<ip>:<port>` makes Day8Core connect as soon as the game is ready, which skips the main menu and the spawn dialog. Also `-skipintro`, `-SkipNewsScreen=true` and `-AllowJoinConfigModded=true`, and `-day8loadscreen=<folder>` when the server has a loading screen theme.
- **Off-screen screenshot** (for docs): `Day8Launcher --screenshot out.png [--settings]`.

**Ownership:** the launcher only accepts a Steam install (a Steam app manifest must exist). The real check happens on the Day8 server: it runs the game's own Steam ticket check, with Family Sharing denied by default. See day8-core `docs/ARCHITECTURE.md` §7.6.

## License
Copyright (C) 2026 Steel Hull Studio.

The Day8 Launcher is free software under the GNU General Public License, version 3 or later; see [LICENSE](LICENSE).
You may use, study, change and share it. If you distribute a changed version, you must publish its source code under the same license.
Third-party components keep their own licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
7 Days to Die is a trademark of The Fun Pimps; Day8 is not affiliated with The Fun Pimps or Valve.
