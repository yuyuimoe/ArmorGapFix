// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

// The Mono half of Platform: the members Core expects from each SPT version.
using EFT.Ballistics;
using UnityEngine;
using Vector3 = System.Numerics.Vector3;

namespace ArmorGapFix
{
    internal static partial class Platform
    {
        /// <summary>A ray towards <paramref name="delta"/>; the Ray constructor normalises it.</summary>
        public static Ray MakeRay(Vector3 origin, Vector3 delta) => new Ray(Unity(origin), Unity(delta));

        public static int Mask(in LayerMask mask) => mask.value;
        public static Vector3 Point(in RaycastHit hit) => Num(hit.point);
        public static float Distance(in RaycastHit hit) => hit.distance;
        public static ulong ColliderId(in RaycastHit hit) => (uint)hit.colliderInstanceID;

        /// <summary>Same component lookup as Shot.TryGetBallisticCollider: the collider, else its parent.</summary>
        public static BaseBallistic BallisticOf(in RaycastHit hit)
        {
            Transform transform = hit.collider.transform;
            if (!transform.TryGetComponent(out BaseBallistic ballistic) && transform.parent != null)
            {
                transform.parent.TryGetComponent(out ballistic);
            }

            return ballistic;
        }

        public static T As<T>(object value) where T : class => value as T;
        public static bool IsArmor(in RaycastHit hit) => BallisticOf(hit) is ArmorPlateCollider;
        public static bool IsMesh(in RaycastHit hit) => hit.collider is MeshCollider;
        public static string TypeName(BaseBallistic ballistic) => ballistic?.GetType().Name;
    }
}
