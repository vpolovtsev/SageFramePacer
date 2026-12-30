# How the timing works

The design follows a principle shared with the Zero Hour source work. The renderer can draw many times between two simulation updates. A display rate changes how often the player sees the world. It should never multiply construction progress or the rate at which units receive orders.

The four retail builds use their own binary layout. The game-specific adapters and phase scheduling are derived from [TheeHorse's SAGE Unlocked](https://github.com/TheeHorse/SAGE-Unlocked/tree/8355312eaccec008d85a9195e4d4c05525508518). This project keeps the two groups of logic phases and changes how presentation and visual time advance.

## Three clocks

| Quantity | Source | What uses it |
| --- | --- | --- |
| Presentation deadlines | Windows high-resolution counter through `Stopwatch` | A single wait before each new draw, skipped in Unlimited |
| Logic cadence | Original game scheduler with time-based dispatch of phases 1–3 and 4–6 | Unit orders, production, game state and simulation interpolation |
| Visual time | Elapsed time per draw and the game's pausable client clock | Camera, models, construction visuals, fades and particles |

The original games target 15 logic ticks per second and draw twice per tick. Their whole-millisecond timing uses two 33 ms intervals, about **15.15 ticks/s**. The phase scheduler preserves this 66 ms target. At an exact 30 FPS cap the two batches can do at most 15 complete ticks/s. A long stall can also reduce the observed rate. The patch discards excessive catch-up work after a stall.

### Drawing at an arbitrary rate

`FrameSchedule` splits the counter frequency into the quotient and remainder for the selected integer FPS. Carrying the remainder distributes fractional counter ticks across successive deadlines. For instance 144 FPS targets 6.944… ms per draw. A coarse sleep and a short spin finish the wait. If a frame misses by a whole period the next deadline uses the actual start time, so the game does not race through queued deadlines after a load.

The original whole-millisecond limiter receives no additional wait. Unlimited takes the timestamp and skips scheduling entirely. A fixed 240 value supplies a nonzero reference for startup computations and particle lifetime padding. It never sets a deadline. VSync, GPU load, Steam overlays and driver settings can still affect presentation.

### Keeping effects in time

`VisualClock` carries partial milliseconds across draw calls, including sub-millisecond frames. It clamps unusually long visual steps and discards load or suspension gaps above 250 ms. The model and camera adapters take fractional seconds. Scrolling and rotation scale with elapsed time. Held zoom and camera shake apply an exponential step so repeating a small step has the same effect as a longer one.

The game still decides whether to advance client time. `ArtClock` derives whole 30 Hz asset frames from that clock. Effects that update discretely can stay at their original cadence, even when the camera and interpolated units draw more often. Both Red Alert titles also use the upstream Direct3D 9 particle shader correction. The C&C3 titles use their engine-specific effect corrections.

A few older effects measure durations in rendered frames. `DrawRate` estimates actual draws over short windows for those conversions. A sudden rate change can temporarily affect the appearance of an existing effect. The estimate has no role in simulation dispatch or frame pacing.

## Installation and live changes

The manager checks the selected executable's name and SHA-256 before installing. The adapter loads inside the matching game at startup. The runtime checks the executable again, maps its expected layout, and validates the affected timing sites together before applying the game-specific plan in memory. It leaves the on-disk game file alone. Other mods that adjust the same timing are unsupported.

The INI includes the game ID, cap, CSV flag and hashes of the two installed DLLs. The manager saves a new INI atomically when the same binaries are already installed. A background thread checks for changes twice a second. The next render callback replaces its presentation schedule and statistics interval while keeping the simulation, visual phase and game clock running. An invalid edit leaves the prior valid setting active.

The installation manager checks for conflicting files, stages replacements, and removes the adapter first during a restore. It can remove its own unchanged files even after the game executable has been updated.

## Source map

| File | Responsibility |
| --- | --- |
| `src/Games.cs` and `src/Steam.cs` | Supported builds, settings format and Steam discovery |
| `src/MainWindow.cs`, `src/Manager.cs`, `src/Installation.cs` | Windows UI, CLI, install, repair and restore |
| `src/Timing.cs` | Deadline math, visual clocks and rate estimation |
| `src/FrameRuntime.cs` | Per-frame updates, live settings and optional CSV |
| `src/SteamP2P.cs` | Virtual LAN over Valve SDR and Steam Friends P2P matchmaking |
| `src/Unlocker.cs` and `dll/proxy.c` | Verified game adapters and original engine integration |
| `tests/Tests.cs` | Clock, configuration, rollback and Steam-copy tests |
