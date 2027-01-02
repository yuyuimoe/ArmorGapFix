// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

// Core never asks which SPT version it is built for: what differs is in SPT-xx/Plugin/Platform.cs, and a member
// missing there is a compile error in that version.
using UnityEngine;
using UVector3 = UnityEngine.Vector3;
using Vector3 = System.Numerics.Vector3;

namespace ArmorGapFix
{
    internal static partial class Platform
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

        public static bool IsIgnored(RayFilter filter, in RaycastHit hit) => filter != null && filter.Invoke(hit);
    }
}
