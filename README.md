# XONE UNCROWNED KINGS v2

Monochrome WPF (.NET 8) Windows optimization suite.

Pages: Dashboard (live CPU/RAM/GPU/network, quick actions, log) · PC Tweaks (10) · Network (5) ·
System Tools (9) · FiveM (3) · Boost (close background apps, manage startup apps) · Settings.

## Build
GitHub Actions (.github/workflows/build.yml) builds `XONE UNCROWNED KINGS.exe` (self-contained, win-x64, single file).
Or on Windows with the .NET 8 SDK: run `build.bat`.

## Safety
- Requires Administrator rights.
- Original values are saved to `%AppData%\XoneUncrownedKings\state.json` before any registry change.
- Every card has Revert; Settings > Restore defaults reverts everything.
- One-time actions (cleaning, network reset) cannot be reverted.
- Not included on purpose: disabling UAC, Defender, Spectre/Meltdown mitigations.

## Custom artwork
Replace `Assets/hero.png` (about 1500x400, black & white works best) and rebuild.
