// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

// DEV ONLY. A/B matrix on a clone: ammo x (arm exit, arm entry, plain plate) x fix off/on, same rays and seeds.
using System.Collections.Generic;
using System.Linq;
using ArmorGapFix;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json.Linq;

namespace ArmorGapHarness
{
    public sealed partial class Harness
    {
        /// <param name="ammoTemplates">Comma separated ammo template ids.</param>
        /// <param name="natural">Keep the game's random trajectory deviation after penetration.</param>
        public static string Matrix(int cloneIndex, string ammoTemplates, int perKind, bool natural, bool diagnostics)
        {
            if (MainPlayer == null || !Plugin.Patched || cloneIndex >= CloneList.Count)
            {
                return "not ready";
            }

            StopMirroring();
            Clone clone = CloneList[cloneIndex];
            Restore(clone);
            var rig = Rig(clone.Player);
            float[] deviation = rig.Select(c => c.part.TrajectoryDeviationChance).ToArray();
            bool enabledBefore = Plugin.EnabledEntry.Value, diagnosticsBefore = Plugin.DiagnosticsEntry.Value;
            var cells = new JArray();
            var report = new JObject
            {
                ["clone"] = clone.Name,
                ["natural"] = natural,
                ["diagnostics"] = diagnostics,
                ["armor"] = new JArray(clone.Armor.Select(a =>
                    $"{a.Key} {a.Value.Item.TemplateId} class {a.Value.ArmorClass} {a.Value.Repairable.Durability:F2}")),
                ["cells"] = cells
            };
            var summary = new List<string>();
            _matrixRunning = true;
            try
            {
                if (!natural)
                {
                    rig.ForEach(c => c.part.TrajectoryDeviationChance = 0f);
                }

                Plugin.DiagnosticsEntry.Value = diagnostics;
                Diagnostics.Reset();
                foreach (string kind in new[] { "exit", "entry", "plain" })
                {
                    int sampled = 0;
                    List<Shooting> rays = kind == "plain" ? FindPlain(rig, perKind) : FindBand(rig, kind, perKind, out sampled);
                    foreach (string template in ammoTemplates.Split(','))
                    {
                        var rows = new JArray();
                        var sides = new[] { new JObject(), new JObject() };
                        var totals = new[] { new Totals(), new Totals() };
                        int penetrationPower = 0, identical = 0;
                        string ammoName = "";
                        for (int i = 0; i < rays.Count; i++)
                        {
                            var row = new JObject { ["ray"] = rays[i].Description };
                            for (int side = 0; side < 2; side++)
                            {
                                Diagnostics.Write($"=== harness {clone.Name} {kind} #{i} ammo {template}: {rays[i].Description}");
                                Ammo ammo = Shoot(rays[i], side == 1, 100 + i, template);
                                penetrationPower = ammo.PenetrationPower;
                                ammoName = (template + " ShortName").Localized();
                                row[side == 1 ? "on" : "off"] = Measure(clone, rays[i], totals[side]);
                                Restore(clone);
                            }

                            if (JToken.DeepEquals(row["off"], row["on"])) identical++;
                            rows.Add(row);
                        }

                        cells.Add(new JObject
                        {
                            ["case"] = kind,
                            ["ammo"] = ammoName,
                            ["template"] = template,
                            ["penetrationPower"] = penetrationPower,
                            ["rays"] = rays.Count,
                            ["sampled"] = sampled,
                            ["identicalOffOn"] = identical,
                            ["off"] = totals[0].ToJson(rays.Count),
                            ["on"] = totals[1].ToJson(rays.Count),
                            ["runs"] = rows
                        });
                        summary.Add($"{kind} {ammoName}({penetrationPower}) rays={rays.Count} off: {totals[0]} | on: {totals[1]}");
                    }
                }
            }
            finally
            {
                Plugin.EnabledEntry.Value = enabledBefore;
                Plugin.DiagnosticsEntry.Value = diagnosticsBefore;
                for (int i = 0; i < rig.Count; i++)
                {
                    rig[i].part.TrajectoryDeviationChance = deviation[i];
                }

                // Bullets that carry on can reach the other clones.
                CloneList.Where(c => c.Player.HealthController.IsAlive).ToList().ForEach(Restore);
                _matrixRunning = false;
            }

            report["stats"] = Stats.Summary();
            report["cloneAlive"] = clone.Player.HealthController.IsAlive;
            Save($"matrix-{clone.Name}-{(natural ? "natural" : "straight")}", report);
            return string.Join("\n", summary) + "\n" + Stats.Summary();
        }

        private sealed class Totals
        {
            private int _registered, _face, _blocked, _penetrated, _faceTwice, _armStopped, _missedPastArm;
            private float _durability, _torso, _arm;

            public void Add(bool registered, bool face, bool blocked, int faceApplications, bool armHit, bool armStopped,
                float durability, float torso, float arm)
            {
                if (registered) _registered++;
                if (face) _face++;
                if (registered && blocked) _blocked++;
                if (registered && !blocked) _penetrated++;
                if (faceApplications > 1) _faceTwice++;
                if (armStopped) _armStopped++;
                if (armHit && !armStopped && !registered) _missedPastArm++;
                _durability += durability;
                _torso += torso;
                _arm += arm;
            }

            public JObject ToJson(int rays) => new JObject
            {
                ["plateRegistered"] = _registered,
                ["aimedFaceRegistered"] = _face,
                ["blocked"] = _blocked,
                ["penetrated"] = _penetrated,
                ["aimedFaceTwiceOrMore"] = _faceTwice,
                ["stoppedInArm"] = _armStopped,
                ["armPassedButPlateMissed"] = _missedPastArm,
                ["meanDurabilityLost"] = rays == 0 ? 0f : _durability / rays,
                ["meanTorsoDamage"] = rays == 0 ? 0f : _torso / rays,
                ["meanArmDamage"] = rays == 0 ? 0f : _arm / rays
            };

            public override string ToString() =>
                $"plate={_registered} face={_face} (block={_blocked} pen={_penetrated}) stopArm={_armStopped} missed={_missedPastArm} twice={_faceTwice}";
        }

        private static JObject Measure(Clone clone, Shooting at, Totals totals)
        {
            PartState[] health = Capture(clone.Player);
            var damage = new float[Parts.Length];
            for (int i = 0; i < Parts.Length; i++)
            {
                damage[i] = clone.SpawnHealth[i].Current - health[i].Current;
            }

            float durability = clone.Armor.Values.Select((a, i) => clone.SpawnDurability[i] - a.Repairable.Durability).Sum();
            float torso = damage[1] + damage[2], arm = damage[3] + damage[4];
            // A plate is several boxes sharing one type: any front face of that type is the plate seeing the bullet.
            string plate = at.Plate.ArmorPlateColliderType.ToString();
            List<JObject> front = Applied.Where(a => a.Value<string>("plate") == plate && a.Value<bool>("forward")
                && a.Value<bool>("applied")).ToList();
            bool armHit = Hits.Count > 0 && Hits[0].Value<bool>("arm");
            // No child shot after the arm: the bullet ended there and nothing behind it was tested.
            bool armStopped = armHit && !Hits.Any(h => h.Value<int>("generation") > 0);
            bool blocked = front.Count > 0 && front[0].Value<bool>("blocked");
            int face = FaceApplications(at).Count();
            totals.Add(front.Count > 0, face > 0, blocked, face, armHit, armStopped, durability, torso, arm);
            return new JObject
            {
                ["chain"] = new JArray(Hits.Select(h => h["text"])),
                ["plates"] = new JArray(Applied.Select(a => a["text"])),
                ["plateRegistered"] = front.Count,
                ["aimedFaceRegistered"] = face,
                ["blocked"] = blocked,
                ["armStopped"] = armStopped,
                ["durabilityLost"] = durability,
                ["torsoDamage"] = torso,
                ["armDamage"] = arm
            };
        }
    }
}
