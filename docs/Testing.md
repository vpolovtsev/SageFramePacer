# Single-player validation

## Camera range in 0.2.0-beta.2

Tested in separate Windows Steam copies at 1280 × 720 with Steam P2P disabled. Skirmishes covered all four games. These checks focus on player-controlled views. Network play and every campaign camera have not been validated.

| Build | Check | Result |
| --- | --- | --- |
| Red Alert 3 1.13 and Uprising 1.1 | Start at the original limit, raise it during a skirmish and scroll out | Both showed a wider view. These playtests preceded the final terrain adjustment. |
| Tiberium Wars 1.10 | On Barstow Badlands, zoom to 1.5×, then click just south of the two bridges on the minimap | The dark band that cut across the distant ground disappeared. Switching back to 1× and 144 FPS took effect without a restart. |
| Kane's Wrath 1.3 | Repeat the bridge check at 1.5× and 60 FPS | Both bridges, the central ridge and distant ground remained visible. |

Both C&C3 skirmishes accepted mouse-wheel input on a display to the left of the primary monitor. To repeat the clipping check, keep the camera inside the map. Look for a continuous strip of terrain above the distant Tiberium fields. The normal dark border outside the map can still appear when panning near an edge.

The optional `build\Tests.exe --steam` suite checks the camera profiles on local executable copies, including altered camera, session, far-plane and mouse-wheel references. It also tests that a zoom-only edit preserves other settings.

## Earlier frame pacing measurements

**0.1.0-beta.1 · 15 December 2026**

These are observations on one Windows 11 PC running other applications. They show how gameplay timing behaved as presentation rates changed. They are not minimum hardware requirements or performance guarantees.

The tests used separate copies of the four unmodified Steam releases, launched windowed at 1280 × 720 with audio disabled. Red Alert 3 and Uprising played skirmish replays. Tiberium Wars and Kane's Wrath ran live skirmishes on Barstow Badlands. Each game stayed open as its cap changed. The runtime DLL's modification time stayed the same.

### Measurement method

[PresentMon](https://github.com/GameTechDev/PresentMon) 2.6.1 measured presentation calls to Direct3D. Each sample lasted about 15 seconds for Red Alert 3, 14 for Uprising and 12 for either C&C3 title. FPS is the number of presentation intervals divided by the time between the first and last calls. Median and P99 are the 50th and 99th percentiles of those frame intervals in milliseconds. Higher FPS can improve motion and responsiveness, but the actual display refresh rate determines how many frames reach the viewer.

The last three columns use complete one-second samples collected separately by the runtime near each capture. **Wall** is elapsed real time. **Client** is how far the game's visual clock advanced. **Ticks/s** is the rate at which the scheduler started logic batches for new ticks. A one-tick difference can affect the last decimal in a short sample. The two measurement windows have slightly different boundaries. The active scene and background CPU load changed during testing. Compare each measured rate with its requested cap.

A stock Red Alert 3 replay averaged 30.21 FPS across 35.88 seconds with a median frame time of 33.05 ms. A second 74.87-second sample averaged 30.15 FPS. The engine targets a tick roughly every 66 ms. An exact cap of 30 allows 15 ticks/s because two draws are required per tick.

### Red Alert 3 1.13

Recorded 186.352 seconds of client time over 186.348 seconds of sampled wall time.

| Cap | FPS | Median ms | P99 ms | Wall s | Client s | Ticks/s |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 30 | 30.00 | 33.34 | 36.74 | 17.200 | 17.180 | 14.942 |
| 59 | 58.99 | 16.96 | 20.08 | 17.017 | 17.003 | 15.161 |
| 60 | 60.00 | 16.67 | 20.02 | 17.017 | 17.006 | 15.162 |
| 73 | 73.01 | 13.69 | 17.06 | 17.000 | 16.994 | 15.118 |
| 120 | 120.00 | 8.33 | 9.46 | 17.025 | 17.050 | 15.213 |
| 144 | 143.98 | 6.96 | 10.24 | 17.000 | 17.009 | 15.118 |
| 165 | 164.34 | 6.05 | 9.18 | 17.015 | 17.018 | 15.163 |
| 237 | 236.76 | 4.21 | 7.07 | 17.006 | 17.004 | 15.112 |
| 360 | 358.60 | 2.74 | 6.07 | 17.008 | 17.009 | 15.111 |
| 1000 | 358.04 | 2.09 | 23.23 | 16.041 | 16.056 | 15.149 |
| Unlimited | 610.96 | 1.36 | 5.95 | 17.019 | 17.023 | 15.160 |

### Red Alert 3 Uprising 1.1

Recorded 94.057 seconds of client time over 94.055 seconds of sampled wall time.

| Cap | FPS | Median ms | P99 ms | Wall s | Client s | Ticks/s |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 31 | 31.00 | 32.27 | 35.77 | 16.000 | 15.975 | 15.188 |
| 59 | 59.00 | 16.96 | 18.22 | 15.017 | 15.032 | 15.183 |
| 119 | 119.00 | 8.40 | 9.42 | 15.017 | 15.026 | 15.183 |
| 144 | 144.00 | 6.95 | 10.42 | 17.013 | 17.014 | 15.165 |
| 165 | 165.00 | 6.07 | 7.14 | 15.001 | 14.996 | 15.132 |
| Unlimited | 947.92 | 0.87 | 2.98 | 16.007 | 16.014 | 15.118 |

### Tiberium Wars 1.10

Recorded 94.095 seconds of client time over 94.091 seconds of sampled wall time.

| Cap | FPS | Median ms | P99 ms | Wall s | Client s | Ticks/s |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 60 | 60.00 | 16.66 | 20.18 | 13.000 | 12.990 | 15.154 |
| 73 | 73.00 | 13.69 | 15.20 | 14.000 | 14.003 | 15.143 |
| 120 | 120.00 | 8.34 | 9.07 | 14.010 | 14.007 | 15.132 |
| 144 | 143.66 | 6.95 | 10.21 | 13.016 | 13.016 | 15.135 |
| 165 | 164.27 | 6.06 | 9.66 | 14.014 | 14.016 | 15.200 |
| 240 | 239.68 | 4.16 | 7.43 | 13.019 | 13.021 | 15.132 |
| Unlimited | 217.88 | 4.20 | 12.98 | 13.032 | 13.042 | 15.116 |

### Kane's Wrath 1.3

Recorded 98.197 seconds of client time over 98.199 seconds of sampled wall time.

| Cap | FPS | Median ms | P99 ms | Wall s | Client s | Ticks/s |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 60 | 60.00 | 16.65 | 19.68 | 14.000 | 13.990 | 15.143 |
| 73 | 73.00 | 13.71 | 16.68 | 14.027 | 14.031 | 15.113 |
| 120 | 120.00 | 8.34 | 11.40 | 15.014 | 15.014 | 15.119 |
| 144 | 143.44 | 6.95 | 10.01 | 14.015 | 14.017 | 15.127 |
| 165 | 161.20 | 6.10 | 9.96 | 14.051 | 14.049 | 15.159 |
| 240 | 173.05 | 5.08 | 10.63 | 13.037 | 13.036 | 15.188 |
| Unlimited | 177.10 | 5.04 | 10.94 | 14.055 | 14.060 | 15.155 |

## What the measurements leave open

- The replays reached their results screens. Separate skirmish checks included construction, resource use and movement. Visible model motion and presentation counts alone cannot prove every intermediate frame is unique or every effect is correct.
- Unlimited removes the patch's wait. In Kane's Wrath the 240 FPS run saturated below its requested cap. Its client clock still advanced at approximately one second per real second.
- Long frames occurred in both stock and patched captures. A development run of Red Alert 3 at 165 FPS recorded a 344 ms gap. The repeat at that cap peaked at 28 ms. A stock comparison over a longer window recorded a 161 ms gap. In the Uprising Unlimited trace, PresentMon also showed a 420 ms gap without a corresponding jump in the runtime samples. The cause of these isolated intervals is unknown.
- A development run of Uprising started with a black replay window. A stock comparison and subsequent patched runs at 60 and 144 FPS reached the map. The cause was not isolated.
- No multiplayer sync, campaign coverage, full-screen VSync, audio timing, gamepad behavior or mod combinations have been certified. The automated keyboard input did not reliably open the Tiberium Wars pause menu. The pause and clock-reset math is covered in the tests. An in-game pause/resume cycle remains unverified.

## Reading the CSV

Enable **Record frame rate and game timing to CSV** and save. The runtime creates `SageFramePacer.csv` beside the game's executable on the first sample. Copy the CSV before the next recorded launch or a restore. The game writes locally and the manager does not upload diagnostics.

| Column | Meaning |
| --- | --- |
| `elapsed_ms` | End of the sample in milliseconds since the runtime started |
| `interval_ms` | Measured wall-clock duration of this sample |
| `cap` | Cap active for the whole sample |
| `frames`, `fps` | Render callbacks and their average rate |
| `ticks` | New-tick events at the scheduler, including in menus |
| `client_ms` | Advancement of the game client clock during the sample |

Use an interval inside an active match. Loads, pauses, menu transitions and frame-rate changes can interrupt or reset counters. The runtime discards a partial sample on a settings change. The example below selects complete samples between 40 and 120 seconds and groups them by cap.

```powershell
.\tests\Measure-Timing.ps1 -Path 'D:\Captures\SageFramePacer.csv' -StartMs 40000 -EndMs 120000
```

## Repeating the checks

1. Start a single-player skirmish or use a known replay. Note a timed construction event, the resource cost and a later game event.
2. On a clean installation, measure stock presentation for the same scene. Close the game and apply a cap with CSV enabled. Run the same scenario again.
3. Test at least one nonstandard cap, a high cap and Unlimited. Save changes while the game runs. Check visual movement, resource changes, build times, camera movement, pause and resume, and the match result.
4. Compare the CSV with an external frame counter. Watch for drift between client and wall time in gameplay. Also inspect slow individual frames.
5. Close the game and use **Restore original**. Verify that the original game file's hash matches and the manager reports **Stock**.

The manager was also checked separately on a test installation of Uprising. It disabled Apply for 29, accepted a typed value of 137, switched to Unlimited and restored the game. The CLI independently verified those saved states. The manager refused to remove an active installation. An immediate restore after closing Kane's Wrath originally left temporary backups when a DLL was still mapped. A retry and a transient-lock test were added. A repeat restore completed with no backups left over.

The source test suite exercises all whole-number targets from 30 to 1000, deadline drift, load recovery, sub-millisecond visual steps, pause math, installation conflicts, file locks and rollback. The optional Steam test installs only into temporary copies. See the [build instructions](../README.md#building-from-source).
