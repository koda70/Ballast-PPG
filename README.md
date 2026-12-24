<p align="center">
  <img src="cover_2_5.png" alt="Ballast 2.5" width="300" />
</p>

# Ballast 2.5

Automatic performance and FPS optimization mod for **People Playground 1.27 and 1.28**.

Boosts FPS and reduces lag and stutters with no setup, no visual downgrades, and no slow-motion tricks. While your framerate is fine, Ballast stays idle in the background. Once a heavy scene starts dropping frames, it steps in automatically and restores vanilla behavior when things calm down.

## Downloads

- **[GitHub Releases](https://github.com/koda70/Ballast-PPG/releases/latest)** (direct download, no account needed)
- **[Nexus Mods](https://www.nexusmods.com/peopleplayground/mods/302)**
- **[PlayGround.ru](https://www.playground.ru/people_playground/file/people_playground_ballast_mod_dlya_avtomaticheskoj_optimizatsii-1894219)** (Russian page)
- **[Top-Mods.ru](https://top-mods.ru/mods/people-playground/gameplay/41334-ballast-2-5-mod-dlja-optimizacii-fps-1-27-1-28.html)** (Russian page)

## What it optimizes

- **Living characters**: skips redundant per-frame skin shader writes (temperature-aware for heat, freezing, and thermal vision) and throttles idle circulation and contact checks on healthy humans. Any injury, fire, charge, blade hit, or syringe instantly brings back full simulation. Standing balance stays the same.
- **Dead bodies**: resting corpses freeze both physics and background scripts (including stopped bleeding and idle updates), waking up immediately on bullets, explosions, blades, fire, collisions, or mouse hover. Bodies tied to vehicles or contraptions are ignored.
- **Contraptions and wires**: reduces CPU overhead on sleeping contraption parts and stationary Fixed/Distance wires without affecting stability, hovering, or wire deletion. Physics iterations never drop below a safe `16/14` floor (default `16/16` is never touched).
- **Blood, physics, and audio**: skips empty blood splat controller ticks (saving up to ~18 ms/frame in heavy scenes), enables Unity's multithreaded Physics2D under load with smooth transitions, reacts quickly to severe sub-2 FPS drops on large destructible builds, and caps sliding sound spam in body piles so FMOD keeps playing gunshot and explosion audio.

## Benchmarks

Tested in PPG 1.28 on Ryzen 7 7435HS + RTX 4060 at 100% real-time speed:

- **80 living humans, packed row** (16 iterations, default physics): `7.6 -> 12.5 FPS` (`1.6x`)
- **86 living humans** (63 iterations): `9 -> 24 FPS` (`2.7x`)
- **Heavy dead body pile** (63 iterations): `6 -> 51 FPS` (`8.5x`)
- **24 living humans + FX, 75 Hz VSync** (63 iterations): `74.5 FPS` avg, `75.0 FPS` 5% low (minimal frame drops)
- **60 dead bodies on-screen** (63 iterations, 75 Hz VSync): `73-75 FPS` locked

## Install

PPG 1.28 removed the built-in C# mod compiler, so download **ONE** archive from [Releases](https://github.com/koda70/Ballast-PPG/releases/latest) for your setup (do not install both editions at the same time; game root = the folder containing `People Playground.exe`):

1. **PPG 1.28 + BepInEx 5** (recommended, requires [BepInEx 5 x64](https://github.com/BepInEx/BepInEx/releases) installed first):
   Download `Ballast_2.5_BepInEx5.zip`, extract the `BepInEx` folder into your game root folder, and overwrite if updating (`Ballast.BepInEx.dll` goes into `BepInEx/plugins`). It loads automatically and will not appear in the Mods menu. Load any map and press `F8` to verify.
2. **PPG 1.27 or PPG 1.28 with [RE_PPG](https://github.com/AlibardaWasTaken/RE_PPG/releases)**:
   Download `Ballast_2.5_ModsFolder.zip`, extract the `Mods` folder into your game root folder (`Mods/Ballast`), overwrite if updating, and enable Ballast in the Mods menu. If RE_PPG shows a security warning, click `Trust` / `Trust and run` to enable it (it only flags reading game settings via `UserPreferenceManager.Current`, `Application.runInBackground`, and `TriggerEditorBehaviour.IsBeingEdited`).

## Controls

Clean screen by default.

- `F8`: toggle zero-GC stats overlay (steady FPS readout with no memory overhead while open)
- `F9`: toggle Ballast on/off live in the same scene to compare against vanilla

## Source code & safety

All C# source files are in [`Source/`](Source/) and bundled in every release archive. No networking, no file I/O, no obfuscation. Doesn't touch saves and can be removed anytime. Works with regular item/contraption mods (avoid pairing it with other mods that change Physics2D iterations).

Author: **koda70**
