# Shipbreaker Co-op

A co-op multiplayer mod for **Hardspace: Shipbreaker** (Steam). One player hosts their bay, friends join through Steam, and everyone takes apart the same ship together.

> **This is a fork** of [ScoutMaester/ShipbreakerCoop](https://github.com/ScoutMaester/ShipbreakerCoop) that works on lower bandwidth and better stability. Its builds are under this repository's Releases. So far it is the original 0.5.4 plus fixes for friends (rubber-banding pieces, late-showing melts, the salvage goals bar), extra measurements in the log, and its own astronaut figure for other players (see [CHANGELOG.md](CHANGELOG.md)).

**Status:** experimental. Current version: **0.5.8**. Everyone in a session needs the same mod version and game version.

**Download:** see this fork's [Releases](../../releases).

## Features

- **Shared cutting:** splitsaw, stinger, demo charges, and pieces shattered by explosions.
- **Shared physics:** the host runs the simulation. Whatever you grapple, tether or push is controlled by you while you hold it.
- **Shared salvage:** furnace, processor and barge results, plus anything destroyed. Explosions are shared too.
- **Shared buttons:**
  - Covered: door switches, airlock and depressurize panels, power breaker boxes, space truck part extraction, and pickups (oxygen and fuel cans, medkits, coolant cans, fuses).
  - Refills, shocks and achievements stay with the player who used them.
- **Shared career:** when the host plays a Career shift, friends use the host's upgrades and money and play by Career rules, all billed to the host. Friends' own saves are never touched.
- **Visible teammates:** each teammate appears as an astronaut in their own colour that moves as they fly and pulls its legs up to fit where they stand, with their grapple rope, tethers, stinger beam and splitsaw shots drawn using the game's own effects.
- **Automatic save backups:** taken every time the game starts and before every co-op session.
- **Friends-only Steam lobbies:** invites go through the Steam overlay or "Join Game". Up to 4 players by default, configurable up to 8.
- **In the game's own menus:** "Join friend" on the main menu lists the friends who are hosting and takes you into the host's ship; "Co-op" in the pause menu starts a session and shows the lobby. A line in the top-left corner says that the mod is loaded and what it is doing.

## Install

1. In Steam: right-click Hardspace: Shipbreaker > Manage > Browse local files.
2. Extract the release zip into that folder, so that `winhttp.dll` sits in the same folder as `Shipbreaker.exe`.
3. Start the game. The first launch takes a little longer while BepInEx sets up.

Already using BepInEx 5 (x64)? Use the "PluginOnly" zip instead.

**Uninstall:** delete `winhttp.dll` and `doorstop_config.ini` (or the whole `BepInEx` folder). Your saves are not affected.

### How to play

- **Host:** load into a bay (Free Play or your own Career shift), press **Esc**, choose "Co-op", then "Host co-op session" and "Invite friends".
- **Friends:** choose "Join friend" on the main menu and pick the host, or accept the Steam invite. The game loads a bay and the host's ship is put in it.
- The **F7** window has the same buttons and all the settings.

The full player guide is in [`README_ShipbreakerCoop.txt`](../../releases), which comes with every release zip.

## What this mod does on your PC

This section is for players and for mod-site reviewers.

### Network

The mod talks to the other members of the player's own **friends-only Steam lobby**, through Steamworks peer-to-peer networking, and, once per game start, to **GitHub** to keep itself up to date (see [Updates](#updates)).

- **Steam calls it uses:**
  - `SteamNetworking.SendP2PPacket` / `ReadP2PPacket` / `AcceptP2PSessionWithUser`
  - `SteamMatchmaking` lobby calls
  - `SteamFriends` (invite overlay, rich presence)
- **The updater's requests:** `https://api.github.com/repos/<this repository>/releases/...` and the release's zip. They carry nothing but the mod's version (in the User-Agent); GitHub also sees the player's IP address. All of it is in `src/Update/HttpsGet.cs`, and it is off when "Update the mod automatically" is switched off.
- **Not used:** no other sockets, web requests or servers, and no telemetry.
- **Where it lives:** `src/Net/SteamNet.cs` holds all Steam calls. Message routing is in `src/CoopManager.cs`. Message formats are in `src/Net/Protocol.cs` and `src/World/*.cs`.
- **Incoming data is untrusted:** it's bounds-checked and size-limited, and connections are only accepted from members of the current lobby.

### Files

The mod writes only these files:

- its settings: `BepInEx/config/com.shipbreakercoop.mod.cfg`
- the BepInEx log
- a temporary copy of the host's ship while joining: `BepInEx/cache/ShipbreakerCoop_ship_*.bin`, deleted after loading
- save backups, in `ShipbreakerCoop Save Backups` next to the game's saves (`src/Saves/SaveBackupCore.cs`)
- when it updates itself: its own file, `BepInEx/plugins/ShipbreakerCoop/ShipbreakerCoop.dll`, and in `BepInEx/cache` the new file while it is being checked (`ShipbreakerCoop.dll.new`), the file it replaced (`ShipbreakerCoop.dll.previous`), a note of what it installed (`ShipbreakerCoop.dll.installed`) and a mark that a start is under way (`ShipbreakerCoop.started`)

It only ever **reads** the game's save files. It deletes only its own old backups and its own cache files. The one program it starts is Explorer, and only when you click "Open backups folder".

### Game files

The mod doesn't change any game files. It hooks game methods in memory with HarmonyX (all hooks are in `src/Patches.cs`, `src/World/CareerSync.cs` and `src/World/RemoteActions.cs`). Removing the mod returns the game to normal.

## Building from source

**Requirements:**
- Hardspace: Shipbreaker installed
- BepInEx 5.4.23.5 (x64) in the game folder
- [PowerShell 7](https://aka.ms/powershell), which includes the C# compiler, so no Visual Studio is needed

```powershell
pwsh ./build.ps1
# or, for a different Steam library, and copy the result into the game's plugins folder:
pwsh ./build.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Hardspace Shipbreaker" -Install
```

`build.ps1` compiles every `.cs` file under `src/` against the game's assemblies and BepInEx. The output goes to `bin/ShipbreakerCoop.dll` and the script prints its SHA-256. Builds are deterministic, so the same source and references always give the same file.

**Player model:** both build scripts embed the astronaut from `assets/Avatar.bin`, which `tools/avatar/make_avatar.py` generates in Blender (see [assets/README.md](assets/README.md)). `build.ps1` also builds without that file; other players then appear as simple built-in figures.

**Player zip, without PowerShell 7:** `tools/release.ps1` builds the same DLL with the .NET SDK's C# compiler (Windows PowerShell 5.1 is enough) and packs the player zip into `dist/`.

```powershell
powershell -ExecutionPolicy Bypass -File tools\release.ps1
```

**Tests:** the parts of the mod that don't need the game (the traffic counters, the reply timer, the sync rules in `src/World/SyncRails.cs`, the mod-version reminder in `src/Net/PeerVersion.cs`, the self-updater in `src/Update/`, the astronaut model file and the figure's joints, fit and movement in `src/Players/Figure*.cs`) are tested without it:

```powershell
dotnet run -c Release --project tests/CoreTests
```

### Updates

From 0.5.8 the mod updates itself. Once per game start, on a background thread, it asks GitHub for this repository's latest release. If that is a newer version, it downloads the zip, checks it, replaces its own DLL and tells the player to restart; the new version runs from the next start. It is on by default and can be switched off in the F7 window (`[Updates] AutoUpdate` in the config file).

- **What is trusted:** GitHub over TLS, and whoever can publish releases in this repository. The zip must come from this repository's release page and have the size and SHA-256 that GitHub's API lists for it (the source and checksum checks the one-click installer makes), and it must contain exactly one mod DLL of a plausible size at the mod's path.
- **What is replaced:** only `BepInEx/plugins/ShipbreakerCoop/ShipbreakerCoop.dll`, in one step, with the replaced file kept in `BepInEx/cache`. The mod loader and the text files are left to the installer, so the player guide and `changelog.txt` in the game folder keep describing the version that was installed with it.
- **Going back:** a build is moved back to the latest release only if the updater itself installed it and its release has since been flagged as a prerelease or deleted. Builds copied in by hand are never touched. No version older than 0.5.8 is ever installed, because from there no later fix would arrive.
- **After a bad start:** if the previous start crashed or was killed in its first minute, the check runs before the rest of the mod loads, so a fixed release can replace a build that no longer starts properly. That holds the game's start up for at most about eight seconds.
- **What it cannot do:** repair a build that fails to load at all. That needs the installer.

Rules for whoever publishes releases here:

- The release tag is `v` plus the version in `src/Plugin.cs`, and the version is digits and dots only.
- To withdraw a release, flag it as a prerelease. Copies the updater installed go back to the latest release at their next start; copies installed any other way stay until a release with a higher version is out, so always follow up with a fixed one.
- Deleting a release, or turning it back into a draft even for a moment, counts as withdrawing it.
- Never replace a release's zip under the same tag, and never rename the repository: installed copies look for it under this name.
- A release that changes `ProtocolVersion` cannot connect to the one before it: tell everyone to restart the game once after it is out, before the session.
- The logic is in `src/Update/` and is covered by `tests/CoreTests` against a fake GitHub.

### Source layout

| Path | What it does |
|---|---|
| `src/Plugin.cs` | BepInEx entry point and settings |
| `src/CoopManager.cs` | Session, peers, message routing |
| `src/Net/` | Steam networking and the message protocol |
| `src/Update/` | Keeping the mod up to date from this repository's releases |
| `src/Patches.cs` | Game hooks |
| `src/World/ShipSync.cs` | Sending the host's ship to joining players |
| `src/World/EventSync.cs` | Cuts, joint breaks, destruction, explosions |
| `src/World/PoseSync.cs` | Physics streaming and ownership |
| `src/World/GroupRepair.cs` | Fixing pieces that ended up joined differently |
| `src/World/InteractSync.cs`, `RemoteActions.cs` | Shared buttons and panels |
| `src/World/CareerSync.cs` | Shared career (upgrades, money, rules) |
| `src/Players/` | Other players' astronauts and tool effects |
| `src/Saves/` | Automatic save backups |
| `src/Session/` | What the menus show and may do: lobby view, friends who are hosting, joining from the menus (engine-free) |
| `src/Game/` | The one door to the game's scene loader (into a Free Play bay and back to the menus) |
| `src/UI/NativeMenus.cs`, `CoopDialog.cs`, `NativeUi.cs` | The entries in the game's menus, the co-op panel and the corner line |
| `src/UI/CoopWindow.cs` | The F7 window |

## Credits and licenses

- **This mod:** [MIT License](LICENSE).
- **Astronaut model:** this fork's own, generated by [tools/avatar/make_avatar.py](tools/avatar/make_avatar.py) and covered by the MIT License above. The original mod's releases use a licensed model that is not part of this fork.
- **Bundled software:**
  - BepInEx, HarmonyX, Harmony, MonoMod and Mono.Cecil (MIT)
  - Unity Doorstop (LGPL-2.1)
  - Full texts are in [licenses/](licenses) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- **AI disclosure:** the mod's code was written with an AI model (Claude, by Anthropic).

Hardspace: Shipbreaker is a trademark of its owners. This is an unofficial fan mod, not affiliated with or endorsed by Blackbird Interactive or Focus Entertainment.
