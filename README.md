# ArmorGapFix

**English** | [Português (Brasil)](README.pt-BR.md)

A client BepInEx/Harmony plugin for SPT that fixes bullets going through armor without ever touching the plate.

## The bug

Shown by **Jbobyh** in this video: [youtube.com/watch?v=1S7XiCr7bXE](https://www.youtube.com/watch?v=1S7XiCr7bXE). Credit to him for the discovery.

When a bullet penetrates or fragments, the game creates a "child" shot whose origin is **2 mm ahead** of the impact point. Nothing inside that stretch is tested. If the front face of a plate is there, the plate is ignored: the child is born already inside it, only meets the back face, and exit faces get no armor check. The problem is this offset on penetration/fragmentation, not ricochet.

Two cases with an arm:

- **Exit:** the front face of the plate is less than 2 mm past the point where the bullet leaves the arm (the arm does not even need to touch the plate).
- **Entry:** the arm overlaps the plate, and the plate face is less than 2 mm past the point where the bullet enters the arm.

```mermaid
flowchart LR
    A[bullet leaves the arm] --> B{plate closer than 2 mm?}
    B -- no --> C[plate is hit normally]
    B -- "yes (original game)" --> D[child is born inside the plate: armor ignored]
    B -- "yes (with the plugin)" --> C
```

## The fix

- **Per-collider skip:** the 2 mm now applies only to the colliders that the ancestor shots hit there; everything else is tested.
- **0.25 mm back-off:** the child's first segment is queried from 0.25 mm before the contact point, so coincident faces are not lost.
- **Ties go to the armor:** surfaces less than 0.1 mm apart count as the same depth, and the plate wins.
- **Time-of-flight limit:** a hit behind the child's origin cannot produce a remaining time larger than the step (nor a negative flight time).

The selection logic is in `plugin/Core/HitSelector.cs`; the patches are in `plugin/Plugin.cs`.

## Compatibility

Pick the release that matches your SPT; the two DLLs are not interchangeable.

| SPT | ArmorGapFix | Tested on |
|---|---|---|
| 5.0.x (IL2CPP, BepInEx 6) | 2.0.0 | 5.0.1 only |
| 4.1.x (Mono, BepInEx 5) | 1.0.0 | 4.1.6 only |

It does not work on 4.0 and is not for official EFT.

## Installation

1. Close the game.
2. Download `ArmorGapFix-<version>.zip` from the [releases page](https://github.com/yuyuimoe/ArmorGapFix/releases).
3. Extract it into your SPT folder (the one that contains `BepInEx/`). The plugin ends up at `BepInEx/plugins/ArmorGapFix.dll`.

To uninstall, delete `BepInEx/plugins/ArmorGapFix.dll` and `BepInEx/plugins/ArmorGapFix-licenses/`.

The plugin has no dependencies beyond SPT and makes no network connections.

## Configuration

In `BepInEx/config/moe.yuyui.armorgapfix.cfg`; both can be changed during a raid:

| Option | Default | Effect |
|---|---|---|
| `General/Enabled` | `true` | Turns the fix on. |
| `General/Diagnostics` | `false` | Logs every hit to `BepInEx/ArmorGapFix.log` and compares it with the unpatched game. Costs performance. |

## Testing status and limits

Every measurement is an A/B test (plugin off/on) with M855 fired through the game's `BallisticsCalculator` at the player character's own rig, with class 6 plates. The rays were **deliberately chosen inside the skipped range**, so the numbers show that the gap exists and is covered. They **do not** say how often the bug happens in real raids.

### SPT 5.0.1 (ArmorGapFix 2.0.0)

The bug is still in the game: the child shot still starts 2 mm past the impact point. Factory, no bots. Trajectory deviation after penetration disabled, hits on the targeted plate face:

| Case (40 rays each) | Off | On |
|---|---|---|
| Arm exit | 0/40 | 40/40 |
| Arm entry | 0/40 | 40/40 |
| Direct plate hit (control) | 40/40 | 40/40 |

With the game's normal deviation the bullet leaves the aimed line. A plate of the targeted type then registered in 16–17 (exit) and 1 (entry) of 40 rays off, and 40/40 on in both.

Cost, from a microbenchmark of one segment query (100,000 repetitions, about 11 µs each): no measurable time difference between off and on; with the fix on, each query leaves about 570–600 bytes on the IL2CPP garbage collected heap (interop boxes the return value of each call into the game), against none with it off. The effect on frame times was not measured.

The author also tried 2.0.0 in game and reports that it worked; this was informal and nothing was recorded.

### SPT 4.1.6 (ArmorGapFix 1.0.0)

Same A/B with Zhuk-6a plates, deviation disabled: targeted face 0/40 off and 40/40 on for arm exit and arm entry, 40/40 both ways for the control. A wider matrix on clones (classes 3, 5 and 6; HP, M855 and M995) was run on that version (see [the Forge page](https://sp-mod.com/mod/3766/armor-gap-fix)). The author also reports that it worked in informal co-op play with a friend; nothing was recorded.

### Not covered

Bot targets, firing with the trigger, ricochet, fragments and map geometry, frame times, multiplayer. On 5.0 also: other armor classes and ammunition, and FIKA.

## FIKA

> Everything here comes from **static analysis only**: Fika 3.0.0 with Fika Headless 2.0.0 for SPT 5.0, and Fika.Core 2.4.6 for SPT 4.1 (headless not analyzed there). Apart from the informal co-op report above, which was on SPT 4.1, nothing was verified in game. **2.0.0 has not been tested with FIKA.**

- No patch conflicts were found. Fika Headless 2.0.0 patches a different `Shot.CheckCollision` overload, which calls the patched one.
- The plugin must be on the machine that **computes the shot**: the shooter's (player → player and player → bot) and the host's/headless client's (bot → player and bot → bot). Install it on **all of them**, headless included.
- A partial install should cause no errors and no duplicated damage; shots computed without the plugin simply keep the bug.
- If `client.mods.required` or `client.mods.optional` in `fika.jsonc` are not empty, add `moe.yuyui.armorgapfix`, otherwise clients are rejected. Everyone needs the **identical DLL**; after updating it, restart the server.
- Interaction with NarcoNet has not been checked.
- The impact point can be up to about 2.25 mm behind the child shot's origin; Fika does not validate this.

## Building and testing

The same tree builds for both games. `SptDir` (or `TARKOV_SPT_DIR`) is an SPT install, used only to read the reference DLLs, and its kind picks the build:

| `SptDir` | Needs | Output |
|---|---|---|
| SPT 5.0, started at least once so that `BepInEx/interop` exists | .NET SDK 10 or newer | `plugin/bin/Release/net10.0/ArmorGapFix.dll` |
| SPT 4.1.x | .NET SDK 8 or newer | `plugin/bin/Release/netstandard2.1/ArmorGapFix.dll` |

```sh
export TARKOV_SPT_DIR="/path/to/SPT"   # game folder, the one containing BepInEx/
dotnet build plugin/ArmorGapFix.csproj -c Release
dotnet run --project plugin/tests -c Release
```

`-p:SptDir=...` can be passed to `dotnet build` instead of `TARKOV_SPT_DIR`. The tests need no SPT install.

The tests simulate collision boxes outside the game and run each case twice: the original logic **must fail** on some, and `HitSelector` must fail on **0**.

## Development only

- `plugin/harness50/` (SPT 5.0) and `plugin/harness/` (SPT 4.1): **never distribute them or install them to play.** They fire bullets at your own player, block damage and overwrite armor durability. Use them only on a throwaway copy of SPT. Build: `dotnet build plugin/harness50/Harness50.csproj -c Release` or `dotnet build plugin/harness/Harness.csproj -c Release`.
  The 4.1 one can also spawn passive clones of the player to shoot with your own weapons, in a raid: `F6` spawn, `F7` despawn, `F8` reset, `F9` player immortal, `F10` clones immortal (both on by default), `F11` fix on/off, `F5` overlay. The health and gear durability of the last clone hit are copied onto your character, so the `Tab` screen shows that clone; despawn before leaving the raid.
- `tools/ingame/`: scripts that drive the harness through SPT AI Bridge ([SPTSlopBridge](https://github.com/CJ-SPT/SPTSlopBridge)) on Linux/Proton. `launch.sh` (4.1) and `launch50.sh` (5.0) start the server, the bridge and the client of the test install. Variables: `SPT_TEST_DIR` (test install); the launch scripts and `bridge.sh` also need `WINEPREFIX` and `PROTONPATH`. `launch50.sh` expects an IL2CPP build of the bridge in the test install, which the upstream repository linked above does not provide. `spt-ai-bridge-local.patch` holds local adjustments applied to the 4.1 bridge code for that environment.

## AI disclosure

The plugin's code and documentation were written largely with AI assistance.

## License

Copyright (C) 2026 Yui ([yuyuimoe](https://github.com/yuyuimoe)).

ArmorGapFix is free software under the **GNU Lesser General Public License v3.0 only** (`LGPL-3.0-only`): see [COPYING.LESSER](COPYING.LESSER) and [COPYING](COPYING). It comes with no warranty.

`tools/ingame/spt-ai-bridge-local.patch` modifies SPTSlopBridge, which is MIT-licensed (Copyright (c) 2026 cj): its context and removed lines stay under [that MIT license](https://github.com/CJ-SPT/SPTSlopBridge/blob/main/LICENSE).
