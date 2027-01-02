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
using UVector3 = UnityEngine.Vector3;
using Vector3 = System.Numerics.Vector3;
#if IL2CPP
using BepInEx.Unity.IL2CPP;
using RayFilter = Il2CppSystem.Func<UnityEngine.RaycastHit, bool>;
using HitBuffer = Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<UnityEngine.RaycastHit>;
#else
using RayFilter = System.Func<UnityEngine.RaycastHit, bool>;
using HitBuffer = UnityEngine.RaycastHit[];
#endif

namespace ArmorGapFix
{
    [BepInPlugin(Guid, Name, Version)]
#if IL2CPP
    public sealed class Plugin : BasePlugin
#else
    public sealed class Plugin : BaseUnityPlugin
#endif
    {
        public const string Guid = "moe.yuyui.armorgapfix";
        public const string Name = "yuyuimoe-ArmorGapFix";
        public const string Version = "2.0.0";

        public static ConfigEntry<bool> EnabledEntry { get; private set; }
        public static ConfigEntry<bool> DiagnosticsEntry { get; private set; }

        /// <summary>True once both Harmony patches are in place.</summary>
        public static bool Patched { get; private set; }

        internal static ManualLogSource LogSource { get; private set; }

        // Plain copies of the config values: the patches read them on every bullet segment.
        internal static bool Active;
        internal static bool Verbose;

        private Harmony _harmony;

#if IL2CPP
        public override void Load()
        {
            LogSource = Log;
#else
        private void Awake()
        {
            LogSource = Logger;
#endif
            EnabledEntry = Config.Bind("General", "Enabled", true,
                "Apply the armor gap fix. Takes effect on the next bullet segment, so it can be toggled in raid.");
            DiagnosticsEntry = Config.Bind("General", "Diagnostics", false,
                "Log every bullet hit to BepInEx/ArmorGapFix.log and compare it with the unpatched game. Costs performance.");
            EnabledEntry.SettingChanged += (_, __) => ApplySettings();
            DiagnosticsEntry.SettingChanged += (_, __) => ApplySettings();

            string build = $"game {FileVersionInfo.GetVersionInfo(BepInEx.Paths.ExecutablePath).FileVersion}, Unity {Application.unityVersion}";
#if !IL2CPP
            // The IL2CPP Assembly-CSharp is generated on the user's machine, so its id says nothing there.
            build += $", Assembly-CSharp {typeof(Shot).Module.ModuleVersionId}";
#endif
            LogSource.LogInfo($"{Name} {Version} starting: {build}");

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
                LogSource.LogError($"Patching failed, the game runs unmodified: {e}");
            }

            ApplySettings();
        }

        private void Patch(Type type)
        {
            foreach (var method in _harmony.CreateClassProcessor(type).Patch())
            {
                LogSource.LogInfo($"{type.Name} applied ({method.Name})");
            }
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

#if IL2CPP
        public override bool Unload()
        {
            Diagnostics.Close();
            _harmony.UnpatchSelf();
            return true;
        }
#else
        private void OnDestroy() => Diagnostics.Close();
#endif
    }

    /// <summary>Shot.HandleCollision turns the hit point into the time handed to child shots.</summary>
    [HarmonyPatch(typeof(Shot), nameof(Shot.HandleCollision))]
    internal static class BulletHitTimePatch
    {
        [HarmonyPostfix]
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
    [HarmonyPatch(typeof(Shot), nameof(Shot.CheckCollision), typeof(UVector3), typeof(UVector3), typeof(LayerMask),
        typeof(LayerMask), typeof(RayFilter))]
    internal static class BulletLinecastPatch
    {
        [HarmonyPrefix]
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
