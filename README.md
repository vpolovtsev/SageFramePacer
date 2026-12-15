# SageFramePacer

An independent render cap for the Windows Steam releases of Red Alert 3, Uprising, Tiberium Wars and Kane's Wrath. Work in progress. Use a separate copy of your game for testing.

The timing code separates presentation from the original two batches of simulation work. The goal is to make arbitrary caps from 30 to 1000 FPS and Unlimited work without speeding up a skirmish. The games and their assets are required separately.

## Development

Build with `build-from-source.bat` on Windows with .NET Framework 4.8 and a 32-bit MinGW-w64 GCC compiler. Set `SAGE_GCC` to the full path of the compiler or place i686 GCC on PATH.

## Credits and license

This project builds on [SAGE Unlocked by TheeHorse](https://github.com/TheeHorse/SAGE-Unlocked/tree/8355312eaccec008d85a9195e4d4c05525508518), including its in-game timing adapters, simulation scheduler, particle shader fixes and game-specific rendering corrections. The upstream Git history is preserved.

Licensed under [GPL version 3 or later](LICENSE). This is an independent fan project, unaffiliated with Electronic Arts. No game files are included.
