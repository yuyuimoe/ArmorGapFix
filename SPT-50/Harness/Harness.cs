// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

// DEV ONLY - NEVER SHIP OR INSTALL FOR PLAY. This plugin fires live bullets at the player and disables damage.
// In-game test driver for SPT 5.0 (IL2CPP), invoked through the SPT 5.0 port of SPT AI Bridge
// (runtime "type" + "invoke" on the public static methods of Harness).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArmorGapFix;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.GameRandoms;
using EFT.InventoryLogic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace ArmorGapHarness
{
    [BepInPlugin("moe.yuyui.armorgapharness", "ArmorGapHarness", "1.0.0")]
    [BepInDependency(ArmorGapFix.Plugin.Guid)]
    public sealed class HarnessPlugin : BasePlugin
    {
        public override void Load()
        {
            new Harmony("moe.yuyui.armorgapharness").PatchAll(typeof(HarnessPlugin).Assembly);
            Log.LogWarning("Test harness loaded. It is not part of the mod: remove it after testing.");
        }
    }

    public static class Harness
    {
        private const string M855 = "54527a984bdc2d4e668b4567";
        private const float Mm = 0.001f;

        /// <summary>Every Shot.HandleCollision of the bullet in flight.</summary>
        internal static readonly List<Hit> Hits = new List<Hit>();
        internal static bool Recording;

        internal sealed class Hit
        {
            public int Generation, Collider;
            public string Label;
            public bool Arm, Forward, Behind, Overshoot;
            public Vector3 Point;
        }

        private static Player MainPlayer =>
            Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;

        public static string StartRaid(string map)
        {
            if (!TarkovApplication.Exist(out TarkovApplication app))
            {
                return "no application";
            }

            app.InternalStartGame(map, true, false);
            return "starting " + map;
        }

        private static List<(BodyPartCollider part, Collider collider)> Rig(Player player)
        {
            int mask = BallisticsCalculatorConstants.HitMask.m_Mask;
            var rig = new List<(BodyPartCollider, Collider)>();
            foreach (BodyPartCollider found in player.GetComponentsInChildren<BodyPartCollider>(true))
            {
                // Interop wrappers carry the declared type, so the runtime type is looked up.
                BodyPartCollider part = (BodyPartCollider)found.TryCast<ArmorPlateCollider>() ?? found;
                Collider collider = part.GetComponent<Collider>();
                if (collider != null && collider.enabled && collider.gameObject.activeInHierarchy
                    && (mask & (1 << collider.gameObject.layer)) != 0)
                {
                    rig.Add((part, collider));
                }
            }

            return rig;
        }

        private static string Label(BodyPartCollider part) => part is ArmorPlateCollider plate
            ? "plate:" + plate.ArmorPlateColliderType
            : part.BodyPartColliderType.ToString();

        private static bool IsArm(BodyPartCollider part) => !(part is ArmorPlateCollider)
            && (part.BodyPartType == EBodyPart.LeftArm || part.BodyPartType == EBodyPart.RightArm);

        private static List<ArmorComponent> Armors(Player player)
        {
            var list = new Il2CppSystem.Collections.Generic.List<ArmorComponent>();
            player.Inventory.GetPutOnArmorsNonAlloc(list);
            var armors = new List<ArmorComponent>();
            for (int i = 0; i < list.Count; i++)
            {
                armors.Add(list[i]);
            }

            return armors;
        }

        public static string State()
        {
            Player player = MainPlayer;
            if (player == null)
            {
                return "no player";
            }

            return Save("state", new JsonObject
            {
                ["location"] = player.Location,
                ["alive"] = player.HealthController.IsAlive,
                ["unity"] = Application.unityVersion,
                ["colliders"] = Array(Rig(player).Select(c => Label(c.part) + "|" + c.collider.GetIl2CppType().Name)),
                ["armor"] = Array(Armors(player).Select(a =>
                    $"{a.Item.TemplateId.ToString()}|class {a.ArmorClass}|{a.Repairable.Durability:F2}"))
            });
        }

        private static JsonArray Array(IEnumerable<string> values) =>
            new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)).ToArray());

        private static bool Cast(Collider collider, Vector3 origin, Vector3 dir, out float distance)
        {
            bool found = collider.Raycast(new Ray(origin, dir), out RaycastHit hit, 1.2f);
            distance = found ? hit.m_Distance : 0f;
            return found;
        }

        private static readonly Il2CppStructArray<RaycastHit> Buffer = new Il2CppStructArray<RaycastHit>(64);

        private static List<RaycastHit> CastAll(Vector3 origin, Vector3 dir, float length, int mask)
        {
            int count = Physics.RaycastNonAlloc(new Ray(origin, dir), Buffer, length, mask);
            var hits = new List<RaycastHit>(count);
            for (int i = 0; i < count; i++)
            {
                hits.Add(Buffer[i]);
            }

            return hits.OrderBy(h => h.m_Distance).ToList();
        }

        /// <summary>PhysX premise: a ray starting inside a collider does not report it.</summary>
        public static string PhysicsPremise()
        {
            var rows = new List<string>();
            int tested = 0, hitFromInside = 0, missedFromOutside = 0;
            foreach ((BodyPartCollider part, Collider collider) in Rig(MainPlayer))
            {
                Vector3 inside = collider.bounds.center;
                if ((collider.ClosestPoint(inside) - inside).sqrMagnitude > 1e-12f)
                {
                    continue;
                }

                int insideHits = 0, outsideHits = 0;
                foreach (Vector3 dir in new[] { Vector3.forward, Vector3.back, Vector3.left, Vector3.right, Vector3.up, Vector3.down })
                {
                    if (collider.Raycast(new Ray(inside, dir), out RaycastHit _, 2f)
                        || CastAll(inside, dir, 2f, 1 << collider.gameObject.layer)
                            .Any(h => h.m_Collider.m_rawData == collider.GetEntityId().m_rawData))
                    {
                        insideHits++;
                    }

                    if (collider.Raycast(new Ray(inside - dir * 1f, dir), out RaycastHit _, 2f))
                    {
                        outsideHits++;
                    }
                }

                // Also 0.5 mm past a real entry surface, the situation a child shot is in.
                if (collider.Raycast(new Ray(inside - Vector3.forward, Vector3.forward), out RaycastHit entry, 2f)
                    && collider.Raycast(new Ray(entry.m_Point + Vector3.forward * (0.5f * Mm), Vector3.forward),
                        out RaycastHit _, 1f))
                {
                    insideHits++;
                }

                tested++;
                hitFromInside += insideHits;
                missedFromOutside += 6 - outsideHits;
                rows.Add($"{Label(part)} {collider.GetIl2CppType().Name} insideHits={insideHits}/7 outsideHits={outsideHits}/6");
            }

            return Save("premise", new JsonObject
            {
                ["collidersTested"] = tested,
                ["hitsReportedFromInside"] = hitFromInside,
                ["missesFromOutside"] = missedFromOutside,
                ["rows"] = Array(rows)
            });
        }

        private sealed class Shooting
        {
            public Vector3 Origin, Direction;
            public ArmorPlateCollider Plate;
            public int PlateCollider;

            /// <summary>Distance along the ray to the plate face that sits in the band.</summary>
            public float Face;
            public string Description;
        }

        private static bool Overlaps(Bounds a, Bounds b, float margin)
        {
            Vector3 min = Vector3.Max(a.min, b.min - Vector3.one * margin), max = Vector3.Min(a.max, b.max + Vector3.one * margin);
            return min.x <= max.x && min.y <= max.y && min.z <= max.z;
        }

        private static Vector3 Lerp(Vector3 min, Vector3 max, System.Random random) => new Vector3(
            Mathf.Lerp(min.x, max.x, (float)random.NextDouble()), Mathf.Lerp(min.y, max.y, (float)random.NextDouble()),
            Mathf.Lerp(min.z, max.z, (float)random.NextDouble()));

        /// <summary>
        /// Random rays through arm and plate. exit: the plate starts less than 2 mm behind the arm's exit.
        /// entry: the plate starts less than 2 mm behind the arm's entry.
        /// </summary>
        private static List<Shooting> FindBand(List<(BodyPartCollider part, Collider collider)> rig, string kind, int wanted,
            out int sampled)
        {
            var arms = rig.Where(c => IsArm(c.part)).ToList();
            var plates = rig.Where(c => c.part is ArmorPlateCollider).ToList();
            var pairs = (from arm in arms
                         from plate in plates
                         where Overlaps(arm.collider.bounds, plate.collider.bounds, 0.01f)
                         select (arm, plate)).ToList();
            var found = new List<Shooting>();
            var random = new System.Random(kind == "exit" ? 1 : 2);
            int mask = BallisticsCalculatorConstants.HitMask.m_Mask;
            for (sampled = 0; sampled < 3_000_000 && found.Count < wanted && pairs.Count > 0; sampled++)
            {
                var (arm, plate) = pairs[sampled % pairs.Count];
                Bounds a = arm.collider.bounds, p = plate.collider.bounds;
                Vector3 margin = Vector3.one * 0.01f;
                Vector3 target = Lerp(Vector3.Max(a.min, p.min - margin), Vector3.Min(a.max, p.max + margin), random);
                float yaw = (float)random.NextDouble() * 2f * Mathf.PI, height = (float)random.NextDouble() * 1.6f - 0.8f;
                float flat = Mathf.Sqrt(1f - height * height);
                var dir = new Vector3(flat * Mathf.Cos(yaw), height, flat * Mathf.Sin(yaw));
                Vector3 origin = target - dir * 0.5f;
                if (!Cast(arm.collider, origin, dir, out float armEntry) || !Cast(plate.collider, origin, dir, out float plateEntry)
                    || !Cast(arm.collider, origin + dir * 1.2f, -dir, out float back))
                {
                    continue;
                }

                float armExit = 1.2f - back;
                float gap = plateEntry - (kind == "exit" ? armExit : armEntry);
                if (gap < 0.2f * Mm || gap > 1.7f * Mm || armExit - armEntry < 5f * Mm
                    || (kind != "exit" && armExit - plateEntry < 3f * Mm))
                {
                    continue;
                }

                // The arm must be the first thing the bullet meets, from a point outside everything.
                List<RaycastHit> all = CastAll(origin, dir, 1f, mask);
                ulong armId = arm.collider.GetEntityId().m_rawData;
                if (all.Count == 0 || all[0].m_Collider.m_rawData != armId
                    || Physics.CheckSphere(origin, 0.01f, mask)
                    || all.Any(h => h.m_Distance < plateEntry - 0.1f * Mm && h.m_Collider.m_rawData != armId))
                {
                    continue;
                }

                found.Add(new Shooting
                {
                    Origin = origin,
                    Direction = dir,
                    Plate = (ArmorPlateCollider)plate.part,
                    PlateCollider = plate.collider.GetInstanceID(),
                    Face = plateEntry,
                    Description = $"{kind} {Label(arm.part)}->{Label(plate.part)} gap={gap / Mm:F3}mm armChord={(armExit - armEntry) / Mm:F1}mm"
                });
            }

            return found;
        }

        /// <summary>Rays that meet a plate first, with no other surface within 5 mm: nothing for the fix to do.</summary>
        private static List<Shooting> FindPlain(List<(BodyPartCollider part, Collider collider)> rig, int wanted)
        {
            var found = new List<Shooting>();
            var random = new System.Random(3);
            float Next() => (float)random.NextDouble();
            var plates = rig.Where(c => c.part is ArmorPlateCollider).ToList();
            int mask = BallisticsCalculatorConstants.HitMask.m_Mask;
            for (int i = 0; i < 100_000 && found.Count < wanted && plates.Count > 0; i++)
            {
                var plate = plates[i % plates.Count];
                Bounds b = plate.collider.bounds;
                Vector3 target = Lerp(b.min, b.max, random);
                var dir = new Vector3(Next() - 0.5f, (Next() - 0.5f) * 0.4f, Next() - 0.5f).normalized;
                Vector3 origin = target - dir * 0.5f;
                List<RaycastHit> all = CastAll(origin, dir, 1f, mask);
                if (all.Count == 0 || all[0].m_Collider.m_rawData != plate.collider.GetEntityId().m_rawData
                    || (all.Count > 1 && all[1].m_Distance - all[0].m_Distance < 5f * Mm)
                    || Physics.CheckSphere(origin, 0.01f, mask))
                {
                    continue;
                }

                found.Add(new Shooting
                {
                    Origin = origin, Direction = dir, Plate = (ArmorPlateCollider)plate.part,
                    PlateCollider = plate.collider.GetInstanceID(), Face = all[0].m_Distance,
                    Description = "plain " + Label(plate.part)
                });
            }

            return found;
        }

        private static Shot CreateShot(Vector3 origin, Vector3 direction, int seed)
        {
            var calculator = Singleton<GameWorld>.Instance.SharedBallisticsCalculator.Cast<BallisticsCalculator>();
            var ammo = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(true).ToString(), M855, null).Cast<Ammo>();
            return Shot.Create(ammo, 0, seed, origin, direction, ammo.InitialSpeed, ammo.InitialSpeed,
                ammo.BulletMassGram, ammo.BulletDiameterMilimeters, ammo.Damage, ammo.PenetrationPower,
                ammo.PenetrationChanceObstacle, 0f, 0f, 1f, 0, 0, BallisticsCalculator.DefaultHitBody,
                calculator.Randoms.Cast<IRandom>(), ammo.BallisticCoeficient, Vector3.zero, MainPlayer.PlayerId,
                MainPlayer.HandsController.Item, seed, null);
        }

        /// <summary>Fires one M855 through the game's calculator and runs it to the end, all within this frame.</summary>
        private static JsonObject Fire(Shooting at, bool fix, int seed, List<ArmorComponent> armors, float[] durability)
        {
            Plugin.EnabledEntry.Value = fix;
            int skipsBefore = Stats.ArmorSkipsPrevented, lostBefore = Stats.SkipsAllowed, segmentsBefore = Stats.Segments;
            var calculator = Singleton<GameWorld>.Instance.SharedBallisticsCalculator.Cast<BallisticsCalculator>();
            Hits.Clear();
            Recording = true;
            try
            {
                calculator.Shoot(CreateShot(at.Origin, at.Direction, seed));
                for (int tick = 0; tick < 3; tick++)
                {
                    calculator.ManualUpdate(0.005f);
                }
            }
            finally
            {
                Recording = false;
                // Ends the flight so the next run starts with an empty calculator.
                calculator.ClearShots();
            }

            var lost = new List<string>();
            float total = 0f;
            for (int i = 0; i < armors.Count; i++)
            {
                float delta = durability[i] - armors[i].Repairable.Durability;
                if (delta != 0f)
                {
                    lost.Add($"{armors[i].Item.TemplateId.ToString()}:{delta:F4}");
                    total += delta;
                }

                armors[i].Repairable.Durability = durability[i];
            }

            string plate = "plate:" + at.Plate.ArmorPlateColliderType;
            return new JsonObject
            {
                ["fix"] = fix,
                ["chain"] = Array(Hits.Select(h => $"g{h.Generation} {h.Label}{(h.Forward ? "+" : "-")} {Format(h.Point)}")),
                // A plate is several boxes sharing one type: any front face of that type is the plate seeing the bullet.
                ["plateRegistered"] = Hits.Count(h => h.Label == plate && h.Forward),
                // The hit the gap swallows: the front face the ray was aimed at.
                ["faceRegistered"] = Hits.Count(h => h.Collider == at.PlateCollider && h.Forward
                    && Mathf.Abs(Vector3.Dot(h.Point - at.Origin, at.Direction) - at.Face) < 0.5f * Mm),
                // No child shot after the arm: the bullet ended there and nothing behind it was tested.
                ["armStopped"] = Hits.Count > 0 && Hits[0].Arm && !Hits.Any(h => h.Generation > 0),
                ["durabilityLost"] = Array(lost),
                ["durabilityTotal"] = total,
                // Hits behind their segment's start (the 0.25 mm back-off), and those left with more time than the step.
                ["hitsBehindStart"] = Hits.Count(h => h.Behind),
                ["timeOvershoots"] = Hits.Count(h => h.Overshoot),
                ["pluginSegments"] = Stats.Segments - segmentsBefore,
                ["armorSkipsPrevented"] = Stats.ArmorSkipsPrevented - skipsBefore,
                ["skipsAllowed"] = Stats.SkipsAllowed - lostBefore
            };
        }

        /// <summary>A/B of every ray with the fix off then on. diagnostics also selects which patch path runs.</summary>
        public static string Run(int perKind, bool diagnostics, bool straight)
        {
            Player player = MainPlayer;
            if (player == null || !Plugin.Patched)
            {
                return "not ready";
            }

            float damageCoeff = player.ActiveHealthController.DamageCoeff;
            player.ActiveHealthController.SetDamageCoeff(0f);
            List<ArmorComponent> armors = Armors(player);
            float[] durability = armors.Select(a => a.Repairable.Durability).ToArray();
            var rig = Rig(player);
            bool enabledBefore = Plugin.EnabledEntry.Value, diagnosticsBefore = Plugin.DiagnosticsEntry.Value;
            var report = new JsonObject { ["diagnostics"] = diagnostics, ["straight"] = straight };
            var summary = new List<string>();
            // straight: no random trajectory change after penetration, so the ray fired is the ray flown.
            float[] deviation = rig.Select(c => c.part.TrajectoryDeviationChance).ToArray();
            try
            {
                if (straight)
                {
                    rig.ForEach(c => c.part.TrajectoryDeviationChance = 0f);
                }

                Plugin.DiagnosticsEntry.Value = diagnostics;
                Diagnostics.Reset();
                foreach (string kind in new[] { "exit", "entry", "plain" })
                {
                    int sampled = 0;
                    List<Shooting> rays = kind == "plain" ? FindPlain(rig, perKind) : FindBand(rig, kind, perKind, out sampled);
                    var rows = new JsonArray();
                    var plate = new int[2];
                    var face = new int[2];
                    var twice = new int[2];
                    var stopped = new int[2];
                    var behind = new int[2];
                    var overshoot = new int[2];
                    var lost = new float[2];
                    int identical = 0;
                    for (int i = 0; i < rays.Count; i++)
                    {
                        Diagnostics.Write($"=== harness ray {kind} #{i}: {rays[i].Description}");
                        var row = new JsonObject
                        {
                            ["ray"] = rays[i].Description,
                            ["origin"] = Format(rays[i].Origin),
                            ["direction"] = Format(rays[i].Direction)
                        };
                        var both = new JsonObject[2];
                        for (int side = 0; side < 2; side++)
                        {
                            JsonObject shot = both[side] = Fire(rays[i], side == 1, 100 + i, armors, durability);
                            if ((int)shot["plateRegistered"] > 0) plate[side]++;
                            if ((int)shot["faceRegistered"] > 0) face[side]++;
                            if ((int)shot["faceRegistered"] > 1) twice[side]++;
                            if ((bool)shot["armStopped"]) stopped[side]++;
                            behind[side] += (int)shot["hitsBehindStart"];
                            overshoot[side] += (int)shot["timeOvershoots"];
                            lost[side] += (float)shot["durabilityTotal"];
                            row[side == 1 ? "on" : "off"] = shot;
                        }

                        if (both[0]["chain"].ToJsonString() == both[1]["chain"].ToJsonString()) identical++;
                        rows.Add(row);
                    }

                    int n = Math.Max(rays.Count, 1);
                    report[kind] = new JsonObject
                    {
                        ["rays"] = rays.Count,
                        ["sampled"] = sampled,
                        ["identicalOffOn"] = identical,
                        ["off"] = Totals(0),
                        ["on"] = Totals(1),
                        ["runs"] = rows
                    };
                    summary.Add($"{kind}: rays={rays.Count} plate off={plate[0]} on={plate[1]} face off={face[0]} on={face[1]} " +
                                $"twice={twice[0]}/{twice[1]} armStopped={stopped[0]}/{stopped[1]} " +
                                $"durability={lost[0] / n:F3}/{lost[1] / n:F3} behindStart={behind[0]}/{behind[1]} " +
                                $"overshoot={overshoot[0]}/{overshoot[1]} identical={identical}");

                    JsonObject Totals(int side) => new JsonObject
                    {
                        ["plateRegistered"] = plate[side],
                        ["faceRegistered"] = face[side],
                        ["faceTwiceOrMore"] = twice[side],
                        ["stoppedInArm"] = stopped[side],
                        ["meanDurabilityLost"] = lost[side] / n,
                        ["hitsBehindStart"] = behind[side],
                        ["timeOvershoots"] = overshoot[side]
                    };
                }
            }
            finally
            {
                player.ActiveHealthController.SetDamageCoeff(damageCoeff);
                Plugin.EnabledEntry.Value = enabledBefore;
                Plugin.DiagnosticsEntry.Value = diagnosticsBefore;
                for (int i = 0; i < rig.Count; i++)
                {
                    rig[i].part.TrajectoryDeviationChance = deviation[i];
                }
            }

            report["stats"] = Stats.Summary();
            report["alive"] = player.HealthController.IsAlive;
            summary.Add(Stats.Summary());
            Save($"run-{(straight ? "straight" : "deviating")}-{(diagnostics ? "diagnostics" : "quiet")}", report);
            return string.Join("\n", summary);
        }

        /// <summary>Time and allocations of the patched segment query, off and on, for a first and a child shot.</summary>
        public static string Bench(int segments)
        {
            var rows = new List<string>();
            bool enabledBefore = Plugin.EnabledEntry.Value;
            Vector3 origin = MainPlayer.Position + new Vector3(0f, 1.2f, -1f);
            Vector3 end = origin + Vector3.forward * 2f;
            int mask = BallisticsCalculatorConstants.HitMask.m_Mask;
            var layer = new LayerMask { m_Mask = mask };
            Shot parent = CreateShot(origin, Vector3.forward, 1);
            parent.CheckCollision(origin, end, layer, layer, parent._isHitIgnoredTest);
            Shot child = CreateShot(parent.HitPoint + Vector3.forward * 0.002f, Vector3.forward, 2);
            child.Parent = parent;
            try
            {
                foreach ((string name, Shot shot) in new[] { ("first", parent), ("child", child) })
                {
                    Vector3 from = shot.StartPosition;
                    var filter = shot._isHitIgnoredTest;
                    foreach (bool fix in new[] { false, true, false, true })
                    {
                        Plugin.EnabledEntry.Value = fix;
                        for (int i = 0; i < 1000; i++)
                        {
                            shot.CheckCollision(from, end, layer, layer, filter);
                        }

                        long managed = GC.GetAllocatedBytesForCurrentThread();
                        Il2CppSystem.GC.Collect();
                        UnityEngine.Scripting.GarbageCollector.GCMode = UnityEngine.Scripting.GarbageCollector.Mode.Disabled;
                        long native = IL2CPP.il2cpp_gc_get_used_size();
                        var watch = Stopwatch.StartNew();
                        bool hit = false;
                        for (int i = 0; i < segments; i++)
                        {
                            hit = shot.CheckCollision(from, end, layer, layer, filter);
                        }

                        watch.Stop();
                        rows.Add(string.Format(CultureInfo.InvariantCulture,
                            "{0} fix={1} hit={2} ns/segment={3:F0} managedBytes/segment={4:F1} il2cppBytes/segment={5:F1}",
                            name, fix, hit, watch.Elapsed.TotalMilliseconds * 1e6 / segments,
                            (GC.GetAllocatedBytesForCurrentThread() - managed) / (double)segments,
                            (IL2CPP.il2cpp_gc_get_used_size() - native) / (double)segments));
                        UnityEngine.Scripting.GarbageCollector.GCMode = UnityEngine.Scripting.GarbageCollector.Mode.Enabled;
                    }
                }
            }
            finally
            {
                Plugin.EnabledEntry.Value = enabledBefore;
            }

            Save("bench", new JsonObject { ["segments"] = segments, ["rows"] = Array(rows) });
            return string.Join("\n", rows);
        }

        /// <summary>Time and il2cpp allocations of each game call the fix makes.</summary>
        public static string Probe()
        {
            var rows = new List<string>();
            Vector3 origin = MainPlayer.Position + new Vector3(0f, 1.2f, -1f);
            int mask = BallisticsCalculatorConstants.HitMask.m_Mask;
            Shot shot = CreateShot(origin, Vector3.forward, 1);
            var ray = new Ray(origin, Vector3.forward);
            int count = Physics.RaycastNonAlloc(ray, Buffer, 2f, mask);
            RaycastHit hit = Buffer[0];
            var filter = shot._isHitIgnoredTest;
            Collider collider = hit.collider;
            void Measure(string name, Action call)
            {
                call();
                // With the collector off the used size only grows, by what the calls allocate.
                Il2CppSystem.GC.Collect();
                UnityEngine.Scripting.GarbageCollector.GCMode = UnityEngine.Scripting.GarbageCollector.Mode.Disabled;
                long native = IL2CPP.il2cpp_gc_get_used_size();
                var watch = Stopwatch.StartNew();
                for (int i = 0; i < 200000; i++)
                {
                    call();
                }

                watch.Stop();
                rows.Add($"{name}: ns={watch.Elapsed.TotalMilliseconds * 5:F0} il2cppBytes={(IL2CPP.il2cpp_gc_get_used_size() - native) / 200000.0:F1}");
                UnityEngine.Scripting.GarbageCollector.GCMode = UnityEngine.Scripting.GarbageCollector.Mode.Enabled;
            }

            rows.Add($"hits on the probe ray: {count}");
            Measure("raycast", () => Physics.RaycastNonAlloc(ray, Buffer, 2f, mask));
            Measure("buffer[i]", () => { RaycastHit h = Buffer[0]; });
            Measure("filter", () => filter.Invoke(hit));
            Measure("filter, every hit", () =>
            {
                for (int i = 0; i < count; i++)
                {
                    filter.Invoke(Buffer[i]);
                }
            });
            Measure("colliderRaycast", () => collider.Raycast(ray, out RaycastHit h, 2f));
            Measure("hit.collider", () => { Collider c = hit.collider; });
            Measure("Shot._hits", () => { var h = Shot._hits; });
            Measure("shot._hit", () => { RaycastHit h = shot._hit; });
            Measure("shot.Parent", () => { Shot p = shot.Parent; });
            Measure("shot.StartPosition", () => { Vector3 v = shot.StartPosition; });
            Measure("TryGetBallisticCollider", () => Shot.TryGetBallisticCollider(hit, out BaseBallistic b));
            var layer = new LayerMask { m_Mask = mask };
            bool enabledBefore = Plugin.EnabledEntry.Value;
            foreach (bool fix in new[] { false, true })
            {
                Plugin.EnabledEntry.Value = fix;
                Measure($"CheckCollision fix={fix}",
                    () => shot.CheckCollision(origin, origin + Vector3.forward * 2f, layer, layer, filter));
            }

            Plugin.EnabledEntry.Value = true;
            var none = new LayerMask { m_Mask = 0 };
            Vector3 far = origin + Vector3.forward * 2f, sky = origin + Vector3.up * 500f;
            Measure("on, forward only", () => shot.CheckCollision(origin, far, layer, none, filter));
            Measure("on, backward only", () => shot.CheckCollision(origin, far, none, layer, filter));
            Measure("on, miss", () => shot.CheckCollision(sky, sky + Vector3.up, layer, layer, filter));
            Measure("on, forward, no filter", () => shot.CheckCollision(origin, far, layer, none, null));
            Measure("on, both, no filter", () => shot.CheckCollision(origin, far, layer, layer, null));
            Plugin.EnabledEntry.Value = enabledBefore;
            return string.Join("\n", rows);
        }

        private static string Format(Vector3 v) =>
            string.Format(CultureInfo.InvariantCulture, "({0:F5},{1:F5},{2:F5})", v.x, v.y, v.z);

        private static string Save(string name, JsonObject report)
        {
            File.WriteAllText(Path.Combine(BepInEx.Paths.BepInExRootPath, $"harness-{name}.json"),
                report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            string text = report.ToJsonString();
            return text.Length > 6000 ? text.Substring(0, 6000) : text;
        }

        [HarmonyPatch(typeof(Shot), nameof(Shot.HandleCollision))]
        private static class RecordHit
        {
            // After the plugin's own postfix, to see the times it leaves behind.
            [HarmonyPostfix]
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(Shot __instance, float deltaTime, Vector3 prevVector3)
            {
                if (!Recording)
                {
                    return;
                }

                int generation = 0;
                for (Shot parent = __instance.Parent; parent != null; parent = parent.Parent)
                {
                    generation++;
                }

                RaycastHit hit = __instance._hit;
                BallisticCollider ballistic = __instance.HittedBallisticCollider;
                ArmorPlateCollider plate = ballistic == null ? null : ballistic.TryCast<ArmorPlateCollider>();
                BodyPartCollider part = plate ?? (ballistic == null ? null : ballistic.TryCast<BodyPartCollider>());
                Vector3 forward = __instance.CurrentPosition - prevVector3;
                Hits.Add(new Hit
                {
                    Generation = generation,
                    Collider = hit.collider.GetInstanceID(),
                    Label = part != null ? Label(part) : hit.collider.name,
                    Arm = part != null && IsArm(part),
                    Forward = __instance.IsForwardHit,
                    Point = hit.m_Point,
                    Behind = Vector3.Dot(hit.m_Point - prevVector3, forward) < 0f,
                    Overshoot = __instance.TimeLeftSinceFrameStart > deltaTime * 1.000001f
                });
            }
        }
    }
}
