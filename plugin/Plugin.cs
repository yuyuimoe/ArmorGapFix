// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

using System;
using System.Diagnostics;
using ArmorGapFix.Core;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT.Ballistics;
using HarmonyLib;
using UnityEngine;

namespace ArmorGapFix
{
    [BepInPlugin(Guid, Name, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "moe.yuyui.armorgapfix";
        public const string Name = "yuyuimoe-ArmorGapFix";
        public const string Version = "1.0.0";

        public static ConfigEntry<bool> EnabledEntry { get; private set; }
        public static ConfigEntry<bool> DiagnosticsEntry { get; private set; }

        /// <summary>True once both Harmony patches are in place.</summary>
        public static bool Patched { get; private set; }

        internal static ManualLogSource Log { get; private set; }

        // Plain copies of the config values: the patches read them on every bullet segment.
        internal static bool Active;
        internal static bool Verbose;

        private Harmony _harmony;

        private void Awake()
        {
            Log = Logger;
            EnabledEntry = Config.Bind("General", "Enabled", true,
                "Apply the armor gap fix. Takes effect on the next bullet segment, so it can be toggled in raid.");
            DiagnosticsEntry = Config.Bind("General", "Diagnostics", false,
                "Log every bullet hit to BepInEx/ArmorGapFix.log and compare it with the unpatched game. Costs performance.");
            EnabledEntry.SettingChanged += (_, __) => ApplySettings();
            DiagnosticsEntry.SettingChanged += (_, __) => ApplySettings();

            Log.LogInfo($"{Name} {Version} starting: game {FileVersionInfo.GetVersionInfo(BepInEx.Paths.ExecutablePath).FileVersion}, Unity {Application.unityVersion}, " +
                        $"Assembly-CSharp {typeof(Shot).Module.ModuleVersionId}");

            _harmony = new Harmony(Guid);
            try
            {
                Patch(typeof(BulletLinecastPatch));
                Patch(typeof(BulletHitTimePatch));
                Patched = true;
            }
            catch (Exception e)
            {
                // One patch without the other is not a working fix.
                _harmony.UnpatchSelf();
                Log.LogError($"Patching failed, the game runs unmodified: {e}");
            }

            ApplySettings();
        }

        private void Patch(Type type)
        {
            foreach (var method in _harmony.CreateClassProcessor(type).Patch())
            {
                Log.LogInfo($"{type.Name} applied ({method.Name})");
            }
        }

        private static void ApplySettings()
        {
            Active = EnabledEntry.Value;
            Verbose = DiagnosticsEntry.Value;
            Log.LogInfo($"Enabled={Active} Diagnostics={Verbose} Patched={Patched}");
            if (Verbose)
            {
                Diagnostics.Open();
            }
            else
            {
                Diagnostics.Close();
            }
        }

        private void OnDestroy() => Diagnostics.Close();
    }

    /// <summary>Shot.HandleCollision turns the hit point into the time handed to child shots.</summary>
    [HarmonyPatch(typeof(Shot), nameof(Shot.HandleCollision))]
    internal static class BulletHitTimePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Shot __instance, float deltaTime)
        {
            if (Plugin.Active)
            {
                HitSelector.ClampTimeOfFlight(deltaTime, ref __instance.TimeLeftSinceFrameStart, ref __instance.TimeSinceShot);
            }
        }
    }

    /// <summary>The five argument Shot.CheckCollision is the single segment query of every bullet, fragment and ricochet.</summary>
    [HarmonyPatch(typeof(Shot), nameof(Shot.CheckCollision), typeof(Vector3), typeof(Vector3), typeof(LayerMask),
        typeof(LayerMask), typeof(Func<RaycastHit, bool>))]
    internal static class BulletLinecastPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Shot __instance, Vector3 prevPosition, Vector3 nextPosition,
            LayerMask forwardLayerMask, LayerMask backwardLayerMask, Func<RaycastHit, bool> isHitIgnoredTest,
            ref bool __result)
        {
            if (!Plugin.Active && !Plugin.Verbose)
            {
                return true;
            }

            try
            {
                if (Plugin.Verbose)
                {
                    return Diagnostics.Query(__instance, prevPosition, nextPosition, forwardLayerMask,
                        backwardLayerMask, isHitIgnoredTest, ref __result);
                }

                __result = Select(__instance, prevPosition, nextPosition, forwardLayerMask, backwardLayerMask,
                    isHitIgnoredTest, out __instance._hit, out __instance.IsForwardHit);
                return false;
            }
            catch (Exception e)
            {
                // The unpatched method overwrites every output, so this segment is simply vanilla.
                Diagnostics.Error(e);
                return true;
            }
        }

        internal static bool Select(Shot shot, Vector3 from, Vector3 to, LayerMask forwardMask, LayerMask backwardMask,
            Func<RaycastHit, bool> isIgnored, out RaycastHit hit, out bool isForwardHit)
        {
            var scene = new UnityScene(shot, from, forwardMask, backwardMask, isIgnored);
            return HitSelector.LinecastInBothSides(ref scene, from, to, forwardMask != 0, backwardMask != 0,
                Shot._hits, out hit, out isForwardHit);
        }
    }

    internal struct UnityScene : ICastScene<RaycastHit>
    {
        private readonly int _forwardMask;
        private readonly int _backwardMask;
        private readonly Func<RaycastHit, bool> _isIgnored;
        private readonly Shot _parent;

        public UnityScene(Shot shot, Vector3 segmentStart, int forwardMask, int backwardMask,
            Func<RaycastHit, bool> isIgnored)
        {
            _forwardMask = forwardMask;
            _backwardMask = backwardMask;
            _isIgnored = isIgnored;
            // Only the segment leaving the child's start position can overlap the surfaces that spawned it.
            _parent = HitSelector.IsAtStart(segmentStart, shot.StartPosition) ? shot.Parent : null;
        }

        public int CastAll(Vector3 from, Vector3 to, bool forwardPass, RaycastHit[] buffer)
        {
            Vector3 delta = to - from;
            return Physics.RaycastNonAlloc(new Ray(from, delta), buffer, delta.magnitude,
                forwardPass ? _forwardMask : _backwardMask);
        }

        public bool CastOne(in RaycastHit of, Vector3 from, Vector3 to, out RaycastHit hit)
        {
            Vector3 delta = to - from;
            return of.collider.Raycast(new Ray(from, delta), out hit, delta.magnitude);
        }

        public Vector3 Point(in RaycastHit hit) => hit.point;
        public float Distance(in RaycastHit hit) => hit.distance;
        public object ColliderOf(in RaycastHit hit) => hit.collider;
        public bool IsIgnored(in RaycastHit hit) => _isIgnored != null && _isIgnored(hit);
        public bool IsMesh(in RaycastHit hit) => hit.collider is MeshCollider;

        public bool IsArmor(in RaycastHit hit) => BallisticOf(hit.collider) is ArmorPlateCollider;

        /// <summary>Same component lookup as Shot.TryGetBallisticCollider: the collider, else its parent.</summary>
        internal static BaseBallistic BallisticOf(Collider collider)
        {
            Transform transform = collider.transform;
            if (!transform.TryGetComponent(out BaseBallistic ballistic) && transform.parent != null)
            {
                transform.parent.TryGetComponent(out ballistic);
            }

            return ballistic;
        }

        public bool TryGetSpentSurface(int generation, out Vector3 point, out object collider)
        {
            Shot ancestor = _parent;
            while (ancestor != null && generation-- > 0)
            {
                ancestor = ancestor.Parent;
            }

            if (ancestor == null)
            {
                point = default;
                collider = null;
                return false;
            }

            point = ancestor.HitPoint;
            collider = ancestor.HitCollider;
            return true;
        }
    }
}
