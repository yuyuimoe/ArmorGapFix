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

SPT **4.1.x**, tested **only on 4.1.6**. It does not work on 4.0 and is not for official EFT.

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

**Co-op:** the author reports that the plugin worked in co-op testing with a friend. This was informal play testing: no measurements were recorded, and it does not verify any particular scenario (headless, bots or specific FIKA setups).

**Measured:** an A/B test (plugin off/on) on SPT 4.1.6, with M855 fired through the game's `BallisticsCalculator` at the player character's own rig, using class 6 plates (Zhuk-6a). The rays were **deliberately chosen inside the skipped range**. With no trajectory deviation after penetration, the targeted plate face was hit:

| Case (40 rays each) | Off | On |
|---|---|---|
| Arm exit | 0/40 | 40/40 |
| Arm entry | 0/40 | 40/40 |
| Direct plate hit (control) | 40/40 | 40/40 |

These numbers show that the gap exists and is covered. They **do not** say how often the bug happens in real raids.

The measurement does not cover: bot targets, firing with the trigger, ricochet, fragments and map geometry, per-frame cost or multiplayer.

## FIKA

> The details below come from **static analysis only** of Fika.Core 2.4.6. Apart from the informal co-op report above, they have not been verified in game.

- No patch conflicts were found.
- The plugin must be on the machine that **computes the shot**: the shooter's (player → player and player → bot) and the host's/headless client's (bot → player and bot → bot). Install it on **all of them**, headless included.
- A partial install causes no errors and no duplicated damage; shots from those without the plugin simply keep the bug.
- If `client.mods.required` or `client.mods.optional` in `fika.jsonc` are not empty, add `moe.yuyui.armorgapfix`, otherwise clients are rejected. Everyone needs the **identical DLL**.
- Interaction with NarcoNet has not been checked.
- The impact point can be up to about 2.25 mm behind the child shot's origin; Fika does not validate this.

## Building and testing

Requires the .NET SDK (8 or newer) and an SPT 4.1.x install, used only to read the reference DLLs.

```sh
export TARKOV_SPT_DIR="/path/to/SPT"   # game folder, the one containing BepInEx/
dotnet build plugin/ArmorGapFix.csproj -c Release
dotnet run --project plugin/tests -c Release
```

`-p:SptDir=...` can be passed to `dotnet build` instead of `TARKOV_SPT_DIR`. The DLL is written to `plugin/bin/Release/netstandard2.1/ArmorGapFix.dll`.

The tests simulate collision boxes outside the game and run each case twice: the original logic **must fail** on some, and `HitSelector` must fail on **0**.

## Development only

- `plugin/harness/`: **never distribute it or install it to play.** It fires bullets at your own player, blocks death and overwrites your health and armor durability. Use it only on a throwaway copy of SPT. Build: `dotnet build plugin/harness/Harness.csproj -c Release`.
  It can also spawn passive clones of the player to shoot with your own weapons, in a raid: `F6` spawn, `F7` despawn, `F8` reset, `F9` player immortal, `F10` clones immortal (both on by default), `F11` fix on/off, `F5` overlay. The health and gear durability of the last clone hit are copied onto your character, so the `Tab` screen shows that clone; despawn before leaving the raid.
- `tools/ingame/`: scripts that drive the harness through SPT AI Bridge ([SPTSlopBridge](https://github.com/CJ-SPT/SPTSlopBridge)) on Linux/Proton. `launch.sh` starts the bridge, server and client of the test install. Variables: `SPT_TEST_DIR` (test install); `launch.sh` and `bridge.sh` also need `WINEPREFIX` and `PROTONPATH`. `spt-ai-bridge-local.patch` holds local adjustments applied to the SPTSlopBridge code for that environment.

## AI disclosure

The plugin's code and documentation were written largely with AI assistance.

## License

Copyright (C) 2026 Yui ([yuyuimoe](https://github.com/yuyuimoe)).

ArmorGapFix is free software under the **GNU Lesser General Public License v3.0 only** (`LGPL-3.0-only`): see [COPYING.LESSER](COPYING.LESSER) and [COPYING](COPYING). It comes with no warranty.

`tools/ingame/spt-ai-bridge-local.patch` modifies SPTSlopBridge, which is MIT-licensed (Copyright (c) 2026 cj): its context and removed lines stay under [that MIT license](https://github.com/CJ-SPT/SPTSlopBridge/blob/main/LICENSE).
