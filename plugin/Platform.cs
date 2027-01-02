// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

// Everything that differs between the Mono game (SPT 4.1) and the IL2CPP one (SPT 5.0). On IL2CPP every Unity
// property, operator and constructor is a call into the game, so plain data is read from the struct fields instead.
using System.Collections.Generic;
using System.Numerics;
using ArmorGapFix.Core;
using EFT.Ballistics;
using UnityEngine;
using UVector3 = UnityEngine.Vector3;
using Vector3 = System.Numerics.Vector3;
#if IL2CPP
using Il2CppInterop.Runtime;
using RayFilter = Il2CppSystem.Func<UnityEngine.RaycastHit, bool>;
#else
using RayFilter = System.Func<UnityEngine.RaycastHit, bool>;
#endif

namespace ArmorGapFix
{
    internal static class Platform
    {
        public static Vector3 Num(in UVector3 v) => new Vector3(v.x, v.y, v.z);

        public static UVector3 Unity(Vector3 v)
        {
            UVector3 result = default;
            result.x = v.X;
            result.y = v.Y;
            result.z = v.Z;
            return result;
        }

        /// <summary>A ray towards <paramref name="delta"/>, normalised as the Ray constructor does.</summary>
        public static Ray MakeRay(Vector3 origin, Vector3 delta)
        {
#if IL2CPP
            Ray ray = default;
            ray.m_Origin = Unity(origin);
            ray.m_Direction = Unity(HitSelector.Normalize(delta));
            return ray;
#else
            return new Ray(Unity(origin), Unity(delta));
#endif
        }

#if IL2CPP
        public static int Mask(in LayerMask mask) => mask.m_Mask;
        public static Vector3 Point(in RaycastHit hit) => Num(hit.m_Point);
        public static float Distance(in RaycastHit hit) => hit.m_Distance;
        public static ulong ColliderId(in RaycastHit hit) => hit.m_Collider.m_rawData;
#else
        public static int Mask(in LayerMask mask) => mask.value;
        public static Vector3 Point(in RaycastHit hit) => Num(hit.point);
        public static float Distance(in RaycastHit hit) => hit.distance;
        public static ulong ColliderId(in RaycastHit hit) => (uint)hit.colliderInstanceID;
#endif

        public static bool IsIgnored(RayFilter filter, in RaycastHit hit) => filter != null && filter.Invoke(hit);

        /// <summary>Same component lookup as Shot.TryGetBallisticCollider: the collider, else its parent.</summary>
        public static BaseBallistic BallisticOf(in RaycastHit hit)
        {
#if IL2CPP
            Shot.TryGetBallisticCollider(hit, out BaseBallistic ballistic);
            return ballistic;
#else
            Transform transform = hit.collider.transform;
            if (!transform.TryGetComponent(out BaseBallistic ballistic) && transform.parent != null)
            {
                transform.parent.TryGetComponent(out ballistic);
            }

            return ballistic;
#endif
        }

#if IL2CPP
        /// <summary>
        /// The object as its runtime type, or null. Interop wrappers have the declared type of whatever returned them,
        /// so C# casts do not work on them.
        /// </summary>
        public static T As<T>(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase value)
            where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase => value?.TryCast<T>();

        private static bool Is<T>(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase value) =>
            value != null && IL2CPP.il2cpp_class_is_assignable_from(Il2CppClassPointerStore<T>.NativeClassPtr,
                IL2CPP.il2cpp_object_get_class(value.Pointer));

        public static bool IsArmor(in RaycastHit hit) => Is<ArmorPlateCollider>(BallisticOf(hit));

        // RaycastHit.collider costs microseconds through interop and is needed for every exit surface, so the answer
        // is kept per collider. Entity ids are not reused.
        private static readonly Dictionary<ulong, bool> Meshes = new Dictionary<ulong, bool>();

        public static bool IsMesh(in RaycastHit hit)
        {
            ulong id = ColliderId(hit);
            if (!Meshes.TryGetValue(id, out bool mesh))
            {
                Meshes[id] = mesh = Is<MeshCollider>(hit.collider);
            }

            return mesh;
        }

        public static string TypeName(BaseBallistic ballistic) => ballistic?.GetIl2CppType().Name;
#else
        public static T As<T>(object value) where T : class => value as T;
        public static bool IsArmor(in RaycastHit hit) => BallisticOf(hit) is ArmorPlateCollider;
        public static bool IsMesh(in RaycastHit hit) => hit.collider is MeshCollider;
        public static string TypeName(BaseBallistic ballistic) => ballistic?.GetType().Name;
#endif
    }
}
