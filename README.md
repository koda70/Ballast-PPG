<p align="center">
  <img src="cover_2_6.png" alt="Ballast 2.6" width="300" />
</p>

# Ballast 2.6

Automatic performance and FPS optimization mod for **People Playground 1.27 and 1.28** (`BepInEx 5`, `RE_PPG`, and `deSwitcher`).

Boosts FPS and reduces lag and stutters with no setup, no visual downgrades, and no slow-motion tricks. While your framerate is fine, Ballast stays quiet in the background. Once a heavy scene starts dropping frames, it steps in automatically and restores vanilla behavior when things calm down.

## Downloads

- **[GitHub Releases](https://github.com/koda70/Ballast-PPG/releases/latest)** (direct download, no account needed)
- **[Nexus Mods](https://www.nexusmods.com/peopleplayground/mods/302)**
- **[PlayGround.ru](https://www.playground.ru/people_playground/file/people_playground_ballast_mod_dlya_avtomaticheskoj_optimizatsii-1894219)** (Russian page)
- **[Top-Mods.ru](https://top-mods.ru/mods/people-playground/gameplay/41334-ballast-2-5-mod-dlja-optimizacii-fps-1-27-1-28.html)** (Russian page)

## What it optimizes

- **Living characters**: pauses dormant dismemberment blood emitters on intact limbs (waking on the exact frame a limb disconnects), skips redundant skin shader/wound/fragility/liquid checks, and throttles idle circulation and contact checks on healthy humans. Standing balance, injuries, fire, blades, charge, and syringes stay fully intact.
- **Dead bodies**: resting corpses freeze both physics and background scripts (`PhysicalBehaviour`, `LimbBehaviour`, `SkinMaterialHandler`, `Circulation`, `GForce`, `Grip`, idle bleeders/splats), automatically waking before saves (`OnBeforeSerialise`) or on bullets, explosions, blades, fire, collisions, or mouse hover. Bodies tied to vehicles or contraptions are ignored.
- **Combat blood, decals, and audio**: optimizes `FancyBloodSplatController` and local-space decal proximity checks during heavy shootouts, fixes distant gunfire waking frozen corpses, and caps overlapping sliding/impact audio spam so FMOD keeps playing gunshots and explosions cleanly.
- **Contraptions, wires, and buildings**: optimizes stationary hover checks, unlit fire propagation maps, sleeping Fixed/Distance/Spring wires, pin updates, and ambient temperature transfers without lowering stability. Physics iterations never drop below a safe `16/14` floor (default `16/16` is never touched).

## Benchmarks

Tested in PPG 1.28 (`buildid 27681857`, `1920×1080 Exclusive Fullscreen`, `VSync = OFF`, Ryzen 7 7435HS + RTX 4060, 100% real-time speed):

**On-screen Before / After (screenshots in `Screenshots/`):**
- **60 living humans** (63 iterations): `30 -> 73 FPS` (`2.4×`, `33.0 -> 13.8 ms`)
- **70 dead corpses** (63 iterations, `966/980` frozen): `7 -> 111 FPS` (`15.9×`, `149.3 -> 9.0 ms`)

**Additional scene tests (`Ballast 2.6` vs `Ballast 2.5`):**
- **Action combat** (Fancy Effects + Decals ON, 63 iterations): `+32–45%` FPS over 2.5 with higher solver iterations
- **Large Shopping Mall** (1,087 bodies, 701 wires, 63 iterations): `+21%` FPS over 2.5
- **Soviet Panel House** (1,030 bodies, `AmbientTemperatureTransfer = ON`, 63 iterations): `+20–30%` FPS over 2.5
- **ModsFolder (`deSwitcher 3.5.5`)**: passes as **`Clean`** (0 scanner findings); tested live alongside `BepInEx 5.4.23.6` and `RE_PPG v0.2.68`

## Install

PPG 1.28 removed the built-in C# mod compiler, so download **ONE** archive from [Releases](https://github.com/koda70/Ballast-PPG/releases/latest) for your setup (do not install both editions at the same time; game root = the folder containing `People Playground.exe`):

1. **PPG 1.28 + BepInEx 5 or RE_PPG** (recommended, full Harmony optimizations; requires [BepInEx 5 x64](https://github.com/BepInEx/BepInEx/releases) or [RE_PPG](https://github.com/AlibardaWasTaken/RE_PPG/releases)):
   Download `Ballast_2.6_BepInEx5.zip`, extract the `BepInEx` folder into your game root folder, and overwrite if updating (`Ballast.BepInEx.dll` goes into `BepInEx/plugins`). It loads automatically and will not appear in the Mods menu. Load any map and press `F8` to verify.
2. **PPG 1.27, or PPG 1.28 with `deSwitcher` / `RE_PPG` (Mods folder)**:
   Download `Ballast_2.6_ModsFolder.zip`, extract the `Mods` folder into your game root folder (`Mods/Ballast`), overwrite if updating, and enable Ballast in the Mods menu.
   - **`deSwitcher` (`3.5.5`):** passes as **`Clean`** out of the box with no warnings.
   - **`RE_PPG` (`v0.2.68`):** if prompted by the sandbox, click `Trust` / `Trust and run` (it only flags reading game settings via `UserPreferenceManager.Current`, `Application.runInBackground`, and `TriggerEditorBehaviour.IsBeingEdited`).

## Controls

Clean screen by default.

- `F8`: toggle zero-GC stats overlay (updates live even while paused for 1-to-1 A/B comparison)
- `F9`: toggle Ballast on/off live in the same scene to compare against vanilla

## Source code & safety

All C# source files are in [`Source/`](Source/) and bundled in every release archive. No networking, no file I/O, no obfuscation. Automatically unfreezes corpses before saving (`OnBeforeSerialise`), doesn't touch saves, and can be removed anytime. Works with regular item/contraption mods (avoid pairing it with other mods that change Physics2D iterations).

Author: **koda70**
