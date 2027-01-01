# Sage Frame Pacer

Set the render cap independently for **Red Alert 3**, **Uprising**, **Tiberium Wars** and **Kane's Wrath**. Choose a preset, type any whole number from **30 to 1000 FPS**, or select **Unlimited**. You can change the cap while playing. The simulation keeps its own timing.

**Zoom out farther in single-player.** Choose **1×** (original), **1.25×** or **1.5×** per game. The normal starting view stays the same. Scroll down during play to use the extra range.

[Download the Windows beta](https://github.com/vpolovtsev/SageFramePacer/releases/download/v0.2.0-beta.2/SageFramePacer-0.2.0-beta.2-windows.zip) · [Release notes and SHA-256](https://github.com/vpolovtsev/SageFramePacer/releases/tag/v0.2.0-beta.2) · [Playtest results](docs/Testing.md) · [Timing design](docs/Timing.md)

## Getting started

1. Close the game. Extract the ZIP and open **SageFramePacer.exe**. The manager is portable and can live outside Steam. This community beta is unsigned. Its matching source is included in the ZIP.
2. Select the game in the sidebar. Check the detected Steam folder or click **Browse** and choose the game's top-level folder.
3. Set **Frame rate cap** and **Maximum zoom out**. Click **Apply settings** for a new install or **Save changes** to upgrade an existing patch. Repeat for each game. Start the game from Steam as usual. You can close the manager.
4. To change the cap or zoom during play, reopen the same version of the manager, select the game and click **Save changes**. Allow about half a second, then use the mouse wheel or zoom keys. When lowering the limit, the next zoom input brings the camera within range.

To uninstall, close the game, select it in the manager and click **Restore original**. Repeat for each patched game. Choosing **30** keeps the patch installed with an exact 30 FPS cap.

**Beta release.** Tested with the listed Windows Steam builds, including 4K fullscreen boot fixes and opt-in 4 GB LAA. Steam Friends P2P matchmaking (Network/LAN over Valve SDR) is experimental on Red Alert 3, Tiberium Wars and Kane's Wrath (*Uprising* is single-player only) — live 2-account P2P playtesting is still in progress, and all peers in a match must match on Steam P2P and LAA vs stock. Campaigns, every effect, other mods, Linux/Proton and other game versions have not been fully tested. Back up valuable saves before trying a mod.

## Supported games

The manager requires Windows with .NET Framework 4.8 and write access to the selected game directory. It verifies each build by SHA-256. You only need the games you want to patch.

| Game | Steam build | Expected file under the selected folder | CLI ID |
| --- | --- | --- | --- |
| Red Alert 3 | 1.13 | `Data\ra3_1.13.game` | `ra3` |
| Red Alert 3 – Uprising | 1.1 | `Data\ra3ep1_1.1.game` | `uprising` |
| C&C3 – Tiberium Wars | 1.10 | `RetailExe\1.10\cnc3game.dat` | `tw` |
| C&C3 – Kane's Wrath | 1.3 | `RetailExe\1.3\cnc3ep1.dat` | `kw` |

The games share a frame scheduler. Each build needs its own compatibility profile. Retail disc, EA app and legacy versions are outside this beta.

## What to expect

- **Maximum zoom out** multiplies the map's camera limit. A fresh installation or an older settings file starts at 1×. The patch keeps the original limit in network sessions. Wider views can show the map boundary or reduce FPS on busy maps.
- **60 FPS** is a good starting point. Choose your screen's refresh rate or a cap your PC can sustain. If a 144 Hz screen runs at 144 FPS, one frame takes about 6.94 ms. Arbitrary values such as 73 and 119 also work.
- **Unlimited** removes the patch's wait. GPU load and power consumption can rise considerably. VSync, driver frame limits and the workload can still cap the result. Presentation FPS can exceed the number of frames your monitor shows.
- The simulation runs in its original groups of updates. Camera motion and interpolated models can draw more frequently. Individual sprites and other effects authored at 30 Hz can still step at 30 Hz. An abrupt FPS change may briefly affect a few older frame-counted effects.

## Files, updates and troubleshooting

The patch adds files next to the game executable. Zoom and FPS changes leave the executable intact. The optional 4 GB setting is described below. Red Alert 3 and Uprising load `d3d9.dll`. The C&C3 games load `dinput8.dll`. Every install also gets `SageFramePacer.Runtime.dll` and `SageFramePacer.ini`. At startup the runtime writes `SageFramePacer.log`. Optional diagnostics add `SageFramePacer.csv` in the same folder.

- **Unsupported executable** means the file differs from the tested build. Check the game and version. Restore any previous patch before trying another build.
- **Existing mod or changed DLL** means the manager found a conflicting file. It leaves that file alone. Use the original mod's removal instructions or test on a clean copy.
- **Repair needed** means the manager recognizes an incomplete installation. Close the game and click **Repair**. For an upgrade, close the game and save settings from the new manager.
- **Zoom unchanged** — check that the game was closed for the initial upgrade, then scroll down in single-player. The startup log lists `zoom` and `farplane` for compatible cameras and `wheel` for the two C&C3 games. Choosing 1× restores the map limit.
- **Still at 30 FPS** — check `SageFramePacer.log` after starting the game. Confirm the correct game folder, VSync and any external limiter. To measure game time alongside FPS, enable the CSV checkbox and save. See [interpreting diagnostics](docs/Testing.md#reading-the-csv).
- **4K and fullscreen stability** — the drop-in proxy enables process DPI awareness on all four games so scaled 4K displays (125%–200% DPI) do not virtualize window or cursor metrics. On Tiberium Wars and Kane's Wrath, the runtime also fixes fullscreen D3D9 bugs in memory (`End_Scene` crashing on non-fatal `Present()` statuses, `Set_Device_Resolution` failing to resize the fullscreen window before `Reset()`, `Reset_Device` keeping a stale refresh rate and aborting after 50 failed retries, and `Find_Display_Mode` checking windowed mode in fullscreen). Check `SageFramePacer.log` for `d3dpresent d3dres d3dreset d3dmode`.
- **4 GB memory patch (opt-in LAA)** — the original game executables stay untouched on disk by default. For heavier 4K setups, you can opt in to Large Address Aware (4 GB virtual address space) with the checkbox in the manager or `--laa`. The manager updates the PE32 flag and checksum atomically, verifies both stock and LAA builds (including pre-existing NTCore 4GB patches), and restores the exact stock executable on **Restore original** / `--remove` if SageFramePacer applied the flag. Use `--no-laa` to revert to the stock executable while keeping the patch installed.
- **Steam Friends P2P matchmaking (opt-in)** — available for **Red Alert 3**, **Tiberium Wars** and **Kane's Wrath** (*Uprising* is single-player only). When enabled via the checkbox or `--steam-p2p`, the runtime tunnels the game's **Network / LAN** traffic over Valve's Steam Datagram Relay (`ISteamNetworkingMessages`) using Friends-Only Steam lobbies and virtual `10.240.x.y` addresses — no port forwarding or third-party servers required. Launch the game to auto-host a Friends-Only lobby, use **Steam Overlay / Friends → Join Game** (or press **Ctrl+Shift+I** in-game to open the invite dialog, **Ctrl+Shift+H** to re-host), and open **Network / LAN** in-game to see and join your friends. Your configured FPS cap stays active in multiplayer. All players in a match must have Steam P2P enabled and match on LAA vs stock to avoid version/CRC mismatches. Use `--no-steam-p2p` to disable it.
- **Trouble starting a game** — close the game, use **Restore original** and compare with the unmodified version. Copy any log or CSV you need before restoring. The manager removes its own diagnostic files during a restore.

## Command line

Run from the extracted folder. These examples use PowerShell. Piping to `Out-String` waits for the Windows GUI executable to finish and shows its output.

```powershell
.\SageFramePacer.exe --list | Out-String
.\SageFramePacer.exe --game ra3 --fps 144 --zoom 1.5 | Out-String
.\SageFramePacer.exe --game kw --zoom 1.25 | Out-String
.\SageFramePacer.exe --game tw --zoom 1 | Out-String
.\SageFramePacer.exe --game uprising --fps Unlimited --stats | Out-String
.\SageFramePacer.exe --game tw --fps 73 | Out-String
.\SageFramePacer.exe --game tw --fps 60 --laa | Out-String
.\SageFramePacer.exe --game tw --fps 60 --laa --steam-p2p | Out-String
.\SageFramePacer.exe --game tw --fps 60 --no-steam-p2p | Out-String
.\SageFramePacer.exe --game tw --fps 60 --no-laa | Out-String
.\SageFramePacer.exe --game kw --dir "D:\Games\Command and Conquer 3 - Kane's Wrath" --verify | Out-String
.\SageFramePacer.exe --game ra3 --remove | Out-String
```

`--dir` overrides Steam detection for that command. `--verify` reports the installation status and any enabled extras. Invalid input and conflicts return a nonzero exit code.

- `--zoom 1`, `--zoom 1.25` or `--zoom 1.5` changes only the maximum camera distance when used alone. It preserves the cap, diagnostics, LAA and Steam P2P settings. A new installation defaults to 60 FPS.
- `--fps` leaves the saved zoom limit in place. Include `--stats` with each FPS change to keep CSV logging enabled. `0` is an alias for Unlimited.
- `--laa` and `--no-laa` control the 4 GB flag. `--steam-p2p` and `--no-steam-p2p` control matchmaking on the three multiplayer games. Omitting those flags preserves the current choices.

## Building from source

Use Windows, .NET Framework 4.8 and a **32-bit i686 MinGW-w64 GCC** toolchain. The build uses the .NET Framework compiler included with Windows. Set `SAGE_GCC` to the compiler path or place i686 GCC on `PATH`.

```powershell
$env:SAGE_GCC = 'C:\Tools\w64devkit\bin\gcc.exe'
.\build-from-source.bat test
.\build\Tests.exe --steam
```

Run the commands from the repository root or the extracted ZIP's Source folder. The build produces `build\SageFramePacer.exe` with both game adapters and the runtime embedded. Its normal tests work without any games installed. The optional `--steam` test copies the detected executables into a temporary test directory to check install, hot changes, repair and restore. It never launches the games or writes to Steam.

## Credits and license

Derived from [SAGE Unlocked by TheeHorse](https://github.com/TheeHorse/SAGE-Unlocked/tree/8355312eaccec008d85a9195e4d4c05525508518). The upstream history, game adapters, phase scheduling, camera, interpolation and visual corrections form the basis of this project. Changes include arbitrary and uncapped presentation, elapsed-time visual updates, live per-game settings, build validation, a new Windows manager and tests. Earlier research credited by upstream includes [isma3iloiso's Red Alert 3 mod](https://github.com/isma3iloiso/red-alert-3-60fps-mod), [CNCStuff's C&C3 patch](https://github.com/CNCStuff/cnc3_fps_patch) and [apitrace](https://github.com/apitrace/apitrace).

[GPL-3.0-or-later](LICENSE). Independent fan project, unaffiliated with Electronic Arts. The game names and trademarks belong to their respective owners. No games or game assets are distributed.
