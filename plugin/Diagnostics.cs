// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

using System;
using System.Globalization;
using System.IO;
using BepInEx;
using EFT.Ballistics;
using UnityEngine;

namespace ArmorGapFix
{
    /// <summary>
    /// Counters since the last <see cref="Diagnostics.Reset"/>. Everything but Errors only advances while
    /// Diagnostics is on. Readable through any runtime inspector.
    /// </summary>
    public static class Stats
    {
        public static int Segments;
        public static int Hits;

        /// <summary>Entry hits on an armor plate collider, as applied to the shot.</summary>
        public static int ArmorEntryHits;

        /// <summary>Segments where the fix and the unpatched game disagree, whether or not the fix is enabled.</summary>
        public static int Diverged;

        /// <summary>Entry hits the unpatched game would have missed, applied because the fix is enabled.</summary>
        public static int SkipsPrevented;
        public static int ArmorSkipsPrevented;

        /// <summary>The same entry hits, lost because the fix is disabled.</summary>
        public static int SkipsAllowed;

        public static int Errors;

        public static string Summary() =>
            $"segments={Segments} hits={Hits} armorEntry={ArmorEntryHits} diverged={Diverged} " +
            $"skipsPrevented={SkipsPrevented} armorSkipsPrevented={ArmorSkipsPrevented} " +
            $"skipsAllowed={SkipsAllowed} errors={Errors}";
    }

    public static class Diagnostics
    {
        private const int MaxLoggedErrors = 20;
        private static StreamWriter _file;

        public static string FilePath => Path.Combine(BepInEx.Paths.BepInExRootPath, "ArmorGapFix.log");

        public static void Reset()
        {
            Stats.Segments = Stats.Hits = Stats.ArmorEntryHits = Stats.Diverged = 0;
            Stats.SkipsPrevented = Stats.ArmorSkipsPrevented = Stats.SkipsAllowed = Stats.Errors = 0;
        }

        /// <summary>Appends a line to the diagnostics file, if diagnostics are on.</summary>
        public static void Write(string line)
        {
            _file?.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff ", CultureInfo.InvariantCulture) + line);
        }

        internal static void Open()
        {
            if (_file != null)
            {
                return;
            }

            try
            {
                _file = new StreamWriter(FilePath, true) { AutoFlush = true };
                Write($"--- diagnostics on, {Plugin.Name} {Plugin.Version}");
                Plugin.Log.LogInfo($"Writing hit diagnostics to {FilePath}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Cannot open {FilePath}: {e}");
            }
        }

        internal static void Close()
        {
            if (_file == null)
            {
                return;
            }

            Write("--- diagnostics off: " + Stats.Summary());
            _file.Dispose();
            _file = null;
        }

        internal static void Error(Exception e)
        {
            // A broken query would otherwise write one trace per bullet segment.
            if (++Stats.Errors <= MaxLoggedErrors)
            {
                Plugin.Log.LogError($"Segment query failed, using the game's own ({Stats.Errors}/{MaxLoggedErrors} logged): {e}");
                Write("ERROR " + e);
            }
        }

        /// <summary>Runs the game's query and the fix, logs the hit and applies the fix if enabled.</summary>
        internal static bool Query(Shot shot, Vector3 from, Vector3 to, LayerMask forwardMask, LayerMask backwardMask,
            Func<RaycastHit, bool> isIgnored, ref bool result)
        {
            Stats.Segments++;
            bool vanillaFound = PhysicsExtensions.LinecastInBothSides(from, to, out RaycastHit vanilla,
                out bool vanillaForward, forwardMask, backwardMask, Shot._hits, isIgnored);
            bool fixedFound = BulletLinecastPatch.Select(shot, from, to, forwardMask, backwardMask, isIgnored,
                out RaycastHit hit, out bool forward);

            bool active = Plugin.Active;
            if (vanillaFound || fixedFound)
            {
                Vector3 direction = (to - from).normalized;
                bool diverged = vanillaFound != fixedFound
                    || (vanillaFound && (vanilla.collider != hit.collider || vanillaForward != forward));
                bool skipped = diverged && fixedFound && forward
                    && (!vanillaFound || Vector3.Dot(hit.point - vanilla.point, direction) <= HitSelectorTolerance);

                bool appliedFound = active ? fixedFound : vanillaFound;
                RaycastHit applied = active ? hit : vanilla;
                bool appliedForward = active ? forward : vanillaForward;
                bool armorEntry = appliedFound && appliedForward && IsArmor(applied);

                if (appliedFound) Stats.Hits++;
                if (armorEntry) Stats.ArmorEntryHits++;
                if (diverged) Stats.Diverged++;
                if (skipped)
                {
                    if (!active) Stats.SkipsAllowed++;
                    else
                    {
                        Stats.SkipsPrevented++;
                        if (armorEntry) Stats.ArmorSkipsPrevented++;
                    }
                }

                string shotId = Describe(shot);
                Write($"HIT {shotId} fix={(active ? "on" : "off")} from={Format(from)} to={Format(to)} " +
                      $"applied=[{Format(appliedFound, applied, appliedForward, from)}]" +
                      (diverged ? $" other=[{Format(active ? vanillaFound : fixedFound, active ? vanilla : hit, active ? vanillaForward : forward, from)}]" : ""));

                if (skipped)
                {
                    string message = $"{(active ? "SKIP PREVENTED" : "SKIP ALLOWED (fix disabled)")} {shotId}: fix " +
                                     $"[{Format(true, hit, true, from)}], game [{Format(vanillaFound, vanilla, vanillaForward, from)}]";
                    Write(message);
                    Plugin.Log.LogInfo(message);
                }
            }

            if (!active)
            {
                return true;
            }

            shot._hit = hit;
            shot.IsForwardHit = forward;
            result = fixedFound;
            return false;
        }

        private const float HitSelectorTolerance = Core.HitSelector.TieTolerance;

        private static bool IsArmor(in RaycastHit hit) => UnityScene.BallisticOf(hit.collider) is ArmorPlateCollider;

        private static string Describe(Shot shot)
        {
            int generation = 0;
            for (Shot parent = shot.Parent; parent != null; parent = parent.Parent)
            {
                generation++;
            }

            return $"shot={shot.FireIndex} seed={shot.RandomSeed} frag={shot.FragmentIndex} gen={generation} " +
                   $"parentSeed={shot.Parent?.RandomSeed.ToString() ?? "-"} segment={shot.PositionHistory.Count - 1}";
        }

        private static string Format(Vector3 v) =>
            string.Format(CultureInfo.InvariantCulture, "({0:F5},{1:F5},{2:F5})", v.x, v.y, v.z);

        private static string Format(bool found, in RaycastHit hit, bool forward, Vector3 from)
        {
            if (!found)
            {
                return "miss";
            }

            BaseBallistic ballistic = UnityScene.BallisticOf(hit.collider);
            string part = ballistic is BodyPartCollider body
                ? $" part={body.BodyPartType}/{body.BodyPartColliderType}"
                : "";
            if (ballistic is ArmorPlateCollider plate)
            {
                part += $" plate={plate.ArmorPlateColliderType}";
            }

            return $"{(forward ? "ENTRY" : "EXIT")} {hit.collider.name} {ballistic?.GetType().Name ?? "none"}{part} " +
                   $"point={Format(hit.point)} dist={((hit.point - from).magnitude * 1000f).ToString("F2", CultureInfo.InvariantCulture)}mm";
        }
    }
}
