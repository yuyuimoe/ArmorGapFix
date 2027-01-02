// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

// DEV ONLY - NEVER SHIP OR INSTALL FOR PLAY. This plugin fires live bullets at the player and disables damage.
// In-game test driver, invoked through SPT AI Bridge (runtime "type" + "invoke").
// Targets: the raid's own player rig (Run) or passive clones of the player (Clones.cs, Matrix.cs).
// Bullets: the game's BallisticsCalculator.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ArmorGapFix;
using BepInEx;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ArmorGapHarness
{
    [BepInPlugin("moe.yuyui.armorgapharness", "ArmorGapHarness", "1.0.0")]
    [BepInDependency(Plugin.Guid)]
    public sealed partial class Harness : BaseUnityPlugin
    {
        private const string M855 = "54527a984bdc2d4e668b4567";
        private const float Mm = 0.001f;

        private static readonly List<JObject> Hits = new List<JObject>();
        private static readonly List<JObject> Applied = new List<JObject>();
        private static string _overlay = "";
        private static BepInEx.Logging.ManualLogSource _log;

        private void Awake()
        {
            _log = Logger;
            BindToggles();
            new Harmony("moe.yuyui.armorgapharness").PatchAll(typeof(Harness).Assembly);
            Logger.LogWarning("Test harness loaded. It is not part of the mod: remove it after testing.");
        }

        private void OnGUI()
        {
            if (_overlay.Length > 0)
            {
                GUI.Box(new Rect(10, 10, 900, 190), _overlay);
            }

            DrawCloneOverlay();
        }

        public static string StartRaid(string map)
        {
            if (!TarkovApplication.Exist(out TarkovApplication app))
            {
                return "no application";
            }

            app.InternalStartGame(map, true, false).ContinueWith(task => _log.LogError(task.Exception),
                System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
            return "starting " + map;
        }

        public static string Overlay(string text) => _overlay = text;

        private static Player MainPlayer => Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;

        private static List<(BodyPartCollider part, Collider collider)> Rig(Player player)
        {
            var rig = new List<(BodyPartCollider, Collider)>();
            foreach (BodyPartCollider part in player.GetComponentsInChildren<BodyPartCollider>(true))
            {
                Collider collider = part.GetComponent<Collider>();
                if (collider != null && collider.enabled && collider.gameObject.activeInHierarchy
                    && (BallisticsCalculatorConstants.HitMask.value & (1 << collider.gameObject.layer)) != 0)
                {
                    rig.Add((part, collider));
                }
            }

            return rig;
        }

        private static string Label(BodyPartCollider part) => part is ArmorPlateCollider plate
            ? "plate:" + plate.ArmorPlateColliderType
            : part.BodyPartColliderType.ToString();

        public static string State()
        {
            Player player = MainPlayer;
            if (player == null)
            {
                return "no player";
            }

            var armors = new List<ArmorComponent>();
            player.Inventory.GetPutOnArmorsNonAlloc(armors);
            return new JObject
            {
                ["position"] = player.Position.ToString("F3"),
                ["alive"] = player.HealthController.IsAlive,
                ["colliders"] = new JArray(Rig(player).Select(c => Label(c.part) + "|" + c.collider.GetType().Name)),
                ["armor"] = new JArray(armors.Select(a => $"{a.Item.TemplateId}|class {a.ArmorClass}|{a.Repairable.Durability:F2}"))
            }.ToString(Formatting.None);
        }

        /// <summary>PhysX premise: a ray starting inside a collider does not report it.</summary>
        public static string PhysicsPremise()
        {
            var rows = new JArray();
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
                    var ray = new Ray(inside, dir);
                    if (collider.Raycast(ray, out _, 2f)
                        || Physics.RaycastAll(ray, 2f, 1 << collider.gameObject.layer).Any(h => h.collider == collider))
                    {
                        insideHits++;
                    }

                    if (collider.Raycast(new Ray(inside - dir * 1f, dir), out _, 2f))
                    {
                        outsideHits++;
                    }
                }

                // Also 0.5 mm past a real entry surface, the situation a child shot is in.
                if (collider.Raycast(new Ray(inside - Vector3.forward, Vector3.forward), out RaycastHit entry, 2f)
                    && collider.Raycast(new Ray(entry.point + Vector3.forward * (0.5f * Mm), Vector3.forward), out _, 1f))
                {
                    insideHits++;
                }

                tested++;
                hitFromInside += insideHits;
                missedFromOutside += 6 - outsideHits;
                rows.Add($"{Label(part)} {collider.GetType().Name} insideHits={insideHits}/7 outsideHits={outsideHits}/6");
            }

            return Save("premise", new JObject
            {
                ["collidersTested"] = tested,
                ["hitsReportedFromInside"] = hitFromInside,
                ["missesFromOutside"] = missedFromOutside,
                ["rows"] = rows
            });
        }

        private struct Shooting
        {
            public Vector3 Origin, Direction;
            public ArmorPlateCollider Plate;

            /// <summary>Distance along the ray to the plate face that sits in the band.</summary>
            public float Face;
            public string Description;
        }

        private static bool Cast(Collider collider, Vector3 origin, Vector3 dir, out float distance)
        {
            bool found = collider.Raycast(new Ray(origin, dir), out RaycastHit hit, 1.2f);
            distance = found ? hit.distance : 0f;
            return found;
        }

        /// <summary>
        /// Random rays through arm and plate. exit: the plate starts less than 2 mm behind the arm's exit.
        /// entry: the plate starts less than 2 mm behind the arm's entry.
        /// </summary>
        private static List<Shooting> FindBand(List<(BodyPartCollider part, Collider collider)> rig, string kind, int wanted,
            out int sampled)
        {
            var arms = rig.Where(c => !(c.part is ArmorPlateCollider)
                && (c.part.BodyPartType == EBodyPart.LeftArm || c.part.BodyPartType == EBodyPart.RightArm)).ToList();
            var plates = rig.Where(c => c.part is ArmorPlateCollider).ToList();
            var pairs = (from arm in arms
                         from plate in plates
                         let reach = plate.collider.bounds
                         where Expanded(reach, 0.02f).Intersects(arm.collider.bounds)
                         select (arm, plate)).ToList();
            var found = new List<Shooting>();
            var random = new System.Random(kind == "exit" ? 1 : 2);
            float Next() => (float)random.NextDouble();
            var buffer = new RaycastHit[32];
            for (sampled = 0; sampled < 3_000_000 && found.Count < wanted && pairs.Count > 0; sampled++)
            {
                var (arm, plate) = pairs[sampled % pairs.Count];
                Bounds a = arm.collider.bounds, p = Expanded(plate.collider.bounds, 0.02f);
                Vector3 min = Vector3.Max(a.min, p.min), max = Vector3.Min(a.max, p.max);
                var target = new Vector3(Mathf.Lerp(min.x, max.x, Next()), Mathf.Lerp(min.y, max.y, Next()),
                    Mathf.Lerp(min.z, max.z, Next()));
                float yaw = Next() * 2f * Mathf.PI, height = Next() * 1.6f - 0.8f;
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
                    || (kind == "exit" ? false : armExit - plateEntry < 3f * Mm))
                {
                    continue;
                }

                // The arm must be the first thing the bullet meets, from a point outside everything.
                int count = Physics.RaycastNonAlloc(new Ray(origin, dir), buffer, 1f, BallisticsCalculatorConstants.HitMask);
                if (count == 0 || buffer.Take(count).OrderBy(h => h.distance).First().collider != arm.collider
                    || Physics.CheckSphere(origin, 0.01f, BallisticsCalculatorConstants.HitMask)
                    || buffer.Take(count).Any(h => h.distance < plateEntry - 0.1f * Mm && h.collider != arm.collider))
                {
                    continue;
                }

                found.Add(new Shooting
                {
                    Origin = origin,
                    Direction = dir,
                    Plate = (ArmorPlateCollider)plate.part,
                    Face = plateEntry,
                    Description = $"{kind} {Label(arm.part)}->{Label(plate.part)} gap={gap / Mm:F3}mm armChord={(armExit - armEntry) / Mm:F1}mm"
                });
            }

            return found;
        }

        private static Bounds Expanded(Bounds bounds, float by)
        {
            bounds.Expand(by);
            return bounds;
        }

        /// <summary>Rays that meet a plate first, with no other surface within 5 mm: nothing for the fix to do.</summary>
        private static List<Shooting> FindPlain(List<(BodyPartCollider part, Collider collider)> rig, int wanted)
        {
            var found = new List<Shooting>();
            var random = new System.Random(3);
            float Next() => (float)random.NextDouble();
            var plates = rig.Where(c => c.part is ArmorPlateCollider).ToList();
            for (int i = 0; i < 100_000 && found.Count < wanted && plates.Count > 0; i++)
            {
                var plate = plates[i % plates.Count];
                Bounds b = plate.collider.bounds;
                var target = new Vector3(Mathf.Lerp(b.min.x, b.max.x, Next()), Mathf.Lerp(b.min.y, b.max.y, Next()),
                    Mathf.Lerp(b.min.z, b.max.z, Next()));
                var dir = new Vector3(Next() - 0.5f, (Next() - 0.5f) * 0.4f, Next() - 0.5f).normalized;
                Vector3 origin = target - dir * 0.5f;
                RaycastHit[] all = Physics.RaycastAll(origin, dir, 1f, BallisticsCalculatorConstants.HitMask)
                    .OrderBy(h => h.distance).ToArray();
                if (all.Length == 0 || all[0].collider != plate.collider
                    || (all.Length > 1 && all[1].distance - all[0].distance < 5f * Mm)
                    || Physics.CheckSphere(origin, 0.01f, BallisticsCalculatorConstants.HitMask))
                {
                    continue;
                }

                found.Add(new Shooting
                {
                    Origin = origin, Direction = dir, Plate = (ArmorPlateCollider)plate.part, Face = all[0].distance,
                    Description = "plain " + Label(plate.part)
                });
            }

            return found;
        }

        /// <summary>Fires one bullet through the game's calculator and runs it to the end, all within this frame.</summary>
        private static Ammo Shoot(Shooting at, bool fix, int seed, string ammoTemplate)
        {
            Plugin.EnabledEntry.Value = fix;
            Hits.Clear();
            Applied.Clear();
            var calculator = (BallisticsCalculator)Singleton<GameWorld>.Instance.SharedBallisticsCalculator;
            var ammo = (Ammo)Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate().ToString(), ammoTemplate, null);
            Shot shot = Shot.Create(ammo, 0, seed, at.Origin, at.Direction, ammo.InitialSpeed, ammo.InitialSpeed,
                ammo.BulletMassGram, ammo.BulletDiameterMilimeters, ammo.Damage, ammo.PenetrationPower,
                ammo.PenetrationChanceObstacle, 0f, 0f, 1f, 0, 0, BallisticsCalculator.DefaultHitBody, calculator.Randoms,
                ammo.BallisticCoeficient, null, MainPlayer.HandsController.Item, seed, null);
            calculator.Shoot(shot);
            for (int tick = 0; tick < 3; tick++)
            {
                calculator.ManualUpdate(0.005f);
            }

            // Ends the flight so the next run starts with an empty calculator.
            calculator.ClearShots();
            return ammo;
        }

        /// <summary>Applications of the targeted plate face, the hit the gap swallows.</summary>
        private static IEnumerable<JObject> FaceApplications(Shooting at) => Applied.Where(a =>
            a.Value<int>("collider") == at.Plate.GetInstanceID() && a.Value<bool>("forward") && a.Value<bool>("applied")
            && Mathf.Abs(Vector3.Dot(new Vector3((float)a["x"], (float)a["y"], (float)a["z"]) - at.Origin, at.Direction) - at.Face) < 0.5f * Mm);

        /// <summary>One M855 at the player, then the armor is put back.</summary>
        private static JObject Fire(Shooting at, bool fix, int seed, List<ArmorComponent> armors, float[] durability)
        {
            int skipsBefore = Stats.ArmorSkipsPrevented, lostBefore = Stats.SkipsAllowed;
            Shoot(at, fix, seed, M855);

            var lost = new JArray();
            for (int i = 0; i < armors.Count; i++)
            {
                float delta = durability[i] - armors[i].Repairable.Durability;
                if (delta != 0f)
                {
                    lost.Add($"{armors[i].Item.TemplateId}:{delta:F4}");
                }

                armors[i].Repairable.Durability = durability[i];
            }

            return new JObject
            {
                ["fix"] = fix,
                ["chain"] = new JArray(Hits.Select(h => h["text"])),
                ["plateApplies"] = Applied.Count(a => a.Value<string>("plate") == at.Plate.ArmorPlateColliderType.ToString()
                    && a.Value<bool>("forward") && a.Value<bool>("applied")),
                ["faceApplies"] = FaceApplications(at).Count(),
                ["allPlateApplies"] = new JArray(Applied.Select(a => a["text"])),
                ["durabilityLost"] = lost,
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
            var armors = new List<ArmorComponent>();
            player.Inventory.GetPutOnArmorsNonAlloc(armors);
            float[] durability = armors.Select(a => a.Repairable.Durability).ToArray();
            var rig = Rig(player);
            bool enabledBefore = Plugin.EnabledEntry.Value, diagnosticsBefore = Plugin.DiagnosticsEntry.Value;
            var report = new JObject { ["diagnostics"] = diagnostics, ["straight"] = straight };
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
                    var rows = new JArray();
                    int offRegistered = 0, onOnce = 0, onMore = 0, identical = 0, offFace = 0, onFace = 0;
                    for (int i = 0; i < rays.Count; i++)
                    {
                        Diagnostics.Write($"=== harness ray {kind} #{i}: {rays[i].Description}");
                        JObject off = Fire(rays[i], false, 100 + i, armors, durability);
                        JObject on = Fire(rays[i], true, 100 + i, armors, durability);
                        if (off.Value<int>("plateApplies") > 0) offRegistered++;
                        if (on.Value<int>("plateApplies") == 1) onOnce++;
                        if (on.Value<int>("plateApplies") > 1) onMore++;
                        if (off.Value<int>("faceApplies") > 0) offFace++;
                        if (on.Value<int>("faceApplies") == 1) onFace++;
                        if (JToken.DeepEquals(off["chain"], on["chain"]) && JToken.DeepEquals(off["durabilityLost"], on["durabilityLost"])) identical++;
                        rows.Add(new JObject
                        {
                            ["ray"] = rays[i].Description,
                            ["origin"] = rays[i].Origin.ToString("F5"),
                            ["direction"] = rays[i].Direction.ToString("F5"),
                            ["off"] = off,
                            ["on"] = on
                        });
                    }

                    report[kind] = new JObject
                    {
                        ["rays"] = rays.Count, ["sampled"] = sampled, ["plateRegisteredFixOff"] = offRegistered,
                        ["plateRegisteredOnceFixOn"] = onOnce, ["plateRegisteredTwiceOrMoreFixOn"] = onMore,
                        ["identicalOffOn"] = identical, ["faceRegisteredFixOff"] = offFace, ["faceRegisteredOnceFixOn"] = onFace,
                        ["runs"] = rows
                    };
                    summary.Add($"{kind}: rays={rays.Count} plateHit off={offRegistered} on(once)={onOnce} on(>1)={onMore} atFace off={offFace} on={onFace} identical={identical}");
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
            _overlay = $"ArmorGap harness (diagnostics={diagnostics} straight={straight})\n" + string.Join("\n", summary);
            return string.Join(" | ", summary);
        }

        /// <summary>The ballistic settings of every body and plate collider of the player, and the armor covering each.</summary>
        public static string DumpPenetration()
        {
            Player player = MainPlayer;
            var armors = new List<ArmorComponent>();
            player.Inventory.GetPutOnArmorsNonAlloc(armors);
            var rows = new JArray();
            foreach (BodyPartCollider part in player.GetComponentsInChildren<BodyPartCollider>(true))
            {
                var plate = part as ArmorPlateCollider;
                rows.Add(new JObject
                {
                    ["name"] = Label(part),
                    ["gameObject"] = part.name,
                    ["bodyPart"] = part.BodyPartType.ToString(),
                    ["colliderType"] = part.BodyPartColliderType.ToString(),
                    ["shape"] = part.GetComponent<Collider>()?.GetType().Name,
                    ["active"] = part.gameObject.activeInHierarchy && part.GetComponent<Collider>()?.enabled == true,
                    ["material"] = part.TypeOfMaterial.ToString(),
                    ["penetrationLevel"] = part.PenetrationLevel,
                    ["penetrationChance"] = part.PenetrationChance,
                    ["penetrationDamageMod"] = part.penetrationDamageMod,
                    ["ricochetChance"] = part.RicochetChance,
                    ["fragmentationChance"] = part.FragmentationChance,
                    ["trajectoryDeviationChance"] = part.TrajectoryDeviationChance,
                    ["trajectoryDeviation"] = part.TrajectoryDeviation,
                    ["armor"] = new JArray(armors.Where(x => x.ShotMatches(part.BodyPartColliderType,
                            plate == null ? (EArmorPlateCollider)0 : plate.ArmorPlateColliderType))
                        .Select(x => $"{x.Item.TemplateId} class {x.ArmorClass} durability {x.Repairable.Durability:F1}/{x.Repairable.TemplateDurability}"))
                });
            }

            var report = new JObject
            {
                ["damageDegradationCoefficient"] = Singleton<GlobalConfiguration>.Instance.Ballistic.GlobalDamageDegradationCoefficient,
                ["colliders"] = rows
            };
            Save("penetration", report);
            return $"{rows.Count} colliders";
        }

        private static string Save(string name, JObject report)
        {
            string path = Path.Combine(BepInEx.Paths.BepInExRootPath, $"harness-{name}.json");
            File.WriteAllText(path, report.ToString(Formatting.Indented));
            string text = report.ToString(Formatting.None);
            return text.Length > 3500 ? text.Substring(0, 3500) : text;
        }

        [HarmonyPatch(typeof(Shot), nameof(Shot.HandleCollision))]
        private static class RecordHit
        {
            [HarmonyPostfix]
            private static void Postfix(Shot __instance)
            {
                int generation = 0;
                for (Shot parent = __instance.Parent; parent != null; parent = parent.Parent)
                {
                    generation++;
                }

                Collider collider = __instance.HitCollider;
                string label = __instance.HittedBallisticCollider is BodyPartCollider part ? Label(part) : collider.name;
                bool arm = __instance.HittedBallisticCollider is BodyPartCollider limb && !(limb is ArmorPlateCollider)
                    && (limb.BodyPartType == EBodyPart.LeftArm || limb.BodyPartType == EBodyPart.RightArm);
                Hits.Add(new JObject
                {
                    ["text"] = $"g{generation} {label}{(__instance.IsForwardHit ? "+" : "-")} {__instance.HitPoint.ToString("F5")}",
                    ["generation"] = generation,
                    ["arm"] = arm
                });
            }
        }

        [HarmonyPatch(typeof(ArmorPlateCollider), nameof(ArmorPlateCollider.ApplyHit))]
        private static class RecordPlate
        {
            [HarmonyPostfix]
            private static void Postfix(ArmorPlateCollider __instance, DamageInfo damageInfo, PlayerHitInfo __result)
            {
                Applied.Add(new JObject
                {
                    ["plate"] = __instance.ArmorPlateColliderType.ToString(),
                    ["collider"] = __instance.GetInstanceID(),
                    ["x"] = damageInfo.HitPoint.x, ["y"] = damageInfo.HitPoint.y, ["z"] = damageInfo.HitPoint.z,
                    ["forward"] = damageInfo.IsForwardHit,
                    ["applied"] = __result != null,
                    ["blocked"] = damageInfo.BlockedBy.HasValue || damageInfo.DeflectedBy.HasValue,
                    ["text"] = $"{__instance.ArmorPlateColliderType}{(damageInfo.IsForwardHit ? "+" : "-")}{(__result != null ? " applied" : "")}"
                });
            }
        }
    }
}
