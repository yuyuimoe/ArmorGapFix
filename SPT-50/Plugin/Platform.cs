// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

// The IL2CPP half of Platform: the members Core expects from each SPT version. Every Unity property, operator and
// constructor is a call into the game here, so plain data is read from the struct fields instead.
using System.Collections.Generic;
using ArmorGapFix.Core;
using EFT.Ballistics;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using Vector3 = System.Numerics.Vector3;

namespace ArmorGapFix
{
    internal static partial class Platform
    {
        /// <summary>A ray towards <paramref name="delta"/>, normalised as the Ray constructor does.</summary>
        public static Ray MakeRay(Vector3 origin, Vector3 delta)
        {
            Ray ray = default;
            ray.m_Origin = Unity(origin);
            ray.m_Direction = Unity(HitSelector.Normalize(delta));
            return ray;
        }

        public static int Mask(in LayerMask mask) => mask.m_Mask;
        public static Vector3 Point(in RaycastHit hit) => Num(hit.m_Point);
        public static float Distance(in RaycastHit hit) => hit.m_Distance;
        public static ulong ColliderId(in RaycastHit hit) => hit.m_Collider.m_rawData;

        /// <summary>Same component lookup as Shot.TryGetBallisticCollider: the collider, else its parent.</summary>
        public static BaseBallistic BallisticOf(in RaycastHit hit)
        {
            Shot.TryGetBallisticCollider(hit, out BaseBallistic ballistic);
            return ballistic;
        }

        /// <summary>
        /// The object as its runtime type, or null. Interop wrappers have the declared type of whatever returned them,
        /// so C# casts do not work on them.
        /// </summary>
        public static T As<T>(Il2CppObjectBase value) where T : Il2CppObjectBase => value?.TryCast<T>();

        private static bool Is<T>(Il2CppObjectBase value) =>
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
    }
}
