// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

using System;
using System.Diagnostics;
using System.Reflection;
using ArmorGapFix.Core;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT.Ballistics;
using HarmonyLib;
using UnityEngine;
using UVector3 = UnityEngine.Vector3;
using Vector3 = System.Numerics.Vector3;

namespace ArmorGapFix
{
    /// <summary>The BepInEx entry point is the other half, in SPT-xx/Plugin/Plugin.cs.</summary>
    [BepInPlugin(Guid, Name, Version)]
    public sealed partial class Plugin
    {
        public const string Guid = "moe.yuyui.armorgapfix";
        public const string Name = "yuyuimoe-ArmorGapFix";

        public static ConfigEntry<bool> EnabledEntry { get; private set; }
        public static ConfigEntry<bool> DiagnosticsEntry { get; private set; }

        /// <summary>True once both patches are in place.</summary>
        public static bool Patched { get; private set; }

        internal static ManualLogSource LogSource { get; private set; }

        // Plain copies of the config values: the patches read them on every bullet segment.
        internal static bool Active;
        internal static bool Verbose;

        private readonly BulletLinecastPatch _linecast = new BulletLinecastPatch();
        private readonly BulletHitTimePatch _hitTime = new BulletHitTimePatch();

        private void Start(ConfigFile config, ManualLogSource log, string buildDetails)
        {
            LogSource = log;
            EnabledEntry = config.Bind("General", "Enabled", true,
                "Apply the armor gap fix. Takes effect on the next bullet segment, so it can be toggled in raid.");
            DiagnosticsEntry = config.Bind("General", "Diagnostics", false,
                "Log every bullet hit to BepInEx/ArmorGapFix.log and compare it with the unpatched game. Costs performance.");
            EnabledEntry.SettingChanged += (_, __) => ApplySettings();
            DiagnosticsEntry.SettingChanged += (_, __) => ApplySettings();

            string game = FileVersionInfo.GetVersionInfo(BepInEx.Paths.ExecutablePath).FileVersion;
            LogSource.LogInfo($"{Name} {Version} starting: game {game}, Unity {Application.unityVersion}{buildDetails}");

            try
            {
                _linecast.Enable();
                _hitTime.Enable();
                Patched = true;
            }
            catch (Exception e)
            {
                // One patch without the other is not a working fix.
                Unpatch();
                LogSource.LogError($"Patching failed, the game runs unmodified: {e}");
            }

            ApplySettings();
        }

        private void Unpatch()
        {
            if (_linecast.IsActive) _linecast.Disable();
            if (_hitTime.IsActive) _hitTime.Disable();
        }

        private static void ApplySettings()
        {
            Active = EnabledEntry.Value;
            Verbose = DiagnosticsEntry.Value;
            LogSource.LogInfo($"Enabled={Active} Diagnostics={Verbose} Patched={Patched}");
            if (Verbose)
            {
                Diagnostics.Open();
            }
            else
            {
                Diagnostics.Close();
            }
        }
    }

    /// <summary>Shot.HandleCollision turns the hit point into the time handed to child shots.</summary>
    internal sealed class BulletHitTimePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Shot), nameof(Shot.HandleCollision));

        [PatchPostfix]
        private static void Postfix(Shot __instance, float deltaTime)
        {
            if (!Plugin.Active)
            {
                return;
            }

            // Fields on Mono, properties on IL2CPP.
            float timeLeft = __instance.TimeLeftSinceFrameStart;
            if (timeLeft > deltaTime)
            {
                float timeSinceShot = __instance.TimeSinceShot;
                HitSelector.ClampTimeOfFlight(deltaTime, ref timeLeft, ref timeSinceShot);
                __instance.TimeLeftSinceFrameStart = timeLeft;
                __instance.TimeSinceShot = timeSinceShot;
            }
        }
    }

    /// <summary>The five argument Shot.CheckCollision is the single segment query of every bullet, fragment and ricochet.</summary>
    internal sealed class BulletLinecastPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Shot), nameof(Shot.CheckCollision),
            new[] { typeof(UVector3), typeof(UVector3), typeof(LayerMask), typeof(LayerMask), typeof(RayFilter) });

        [PatchPrefix]
        private static bool Prefix(Shot __instance, UVector3 prevPosition, UVector3 nextPosition,
            LayerMask forwardLayerMask, LayerMask backwardLayerMask, RayFilter isHitIgnoredTest,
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
                    isHitIgnoredTest, out RaycastHit hit, out bool isForwardHit);
                __instance._hit = hit;
                __instance.IsForwardHit = isForwardHit;
                return false;
            }
            catch (Exception e)
            {
                // The unpatched method overwrites every output, so this segment is simply vanilla.
                Diagnostics.Error(e);
                return true;
            }
        }

        internal static bool Select(Shot shot, UVector3 from, UVector3 to, LayerMask forwardMask, LayerMask backwardMask,
            RayFilter isIgnored, out RaycastHit hit, out bool isForwardHit)
        {
            Vector3 start = Platform.Num(from);
            int forward = Platform.Mask(forwardMask), backward = Platform.Mask(backwardMask);
            var scene = new UnityScene(shot, start, forward, backward, isIgnored);
            return HitSelector.LinecastInBothSides(ref scene, start, Platform.Num(to), forward != 0, backward != 0,
                out hit, out isForwardHit);
        }
    }

    internal struct UnityScene : ICastScene<RaycastHit>
    {
        private readonly int _forwardMask;
        private readonly int _backwardMask;
        private readonly RayFilter _isIgnored;
        private readonly Shot _parent;
        private readonly HitBuffer _buffer;

        public UnityScene(Shot shot, Vector3 segmentStart, int forwardMask, int backwardMask, RayFilter isIgnored)
        {
            _forwardMask = forwardMask;
            _backwardMask = backwardMask;
            _isIgnored = isIgnored;
            _buffer = Shot._hits;
            // Only the segment leaving the child's start position can overlap the surfaces that spawned it.
            _parent = HitSelector.IsAtStart(segmentStart, Platform.Num(shot.StartPosition)) ? shot.Parent : null;
        }

        public int CastAll(Vector3 from, Vector3 to, bool forwardPass)
        {
            Vector3 delta = to - from;
            return Physics.RaycastNonAlloc(Platform.MakeRay(from, delta), _buffer, delta.Length(),
                forwardPass ? _forwardMask : _backwardMask);
        }

        public RaycastHit Hit(int index) => _buffer[index];

        public bool CastOne(in RaycastHit of, Vector3 from, Vector3 to, out RaycastHit hit)
        {
            Vector3 delta = to - from;
            return of.collider.Raycast(Platform.MakeRay(from, delta), out hit, delta.Length());
        }

        public Vector3 Point(in RaycastHit hit) => Platform.Point(hit);
        public float Distance(in RaycastHit hit) => Platform.Distance(hit);
        public ulong ColliderOf(in RaycastHit hit) => Platform.ColliderId(hit);
        public bool IsIgnored(in RaycastHit hit) => Platform.IsIgnored(_isIgnored, hit);
        public bool IsMesh(in RaycastHit hit) => Platform.IsMesh(hit);
        public bool IsArmor(in RaycastHit hit) => Platform.IsArmor(hit);

        public bool TryGetSpentSurface(int generation, out Vector3 point, out ulong collider)
        {
            Shot ancestor = _parent;
            while (ancestor != null && generation-- > 0)
            {
                ancestor = ancestor.Parent;
            }

            if (ancestor == null)
            {
                point = default;
                collider = 0;
                return false;
            }

            // The game's HitPoint and HitCollider read this hit.
            RaycastHit hit = ancestor._hit;
            point = Platform.Point(hit);
            collider = Platform.ColliderId(hit);
            return true;
        }
    }
}
