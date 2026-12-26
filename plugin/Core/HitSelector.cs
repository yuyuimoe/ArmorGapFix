// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

using UnityEngine;

namespace ArmorGapFix.Core
{
    /// <summary>The engine queries and shot state the hit selection needs.</summary>
    public interface ICastScene<THit>
    {
        /// <summary>Physics.RaycastNonAlloc from <paramref name="from"/> to <paramref name="to"/> with the layer mask of that pass.</summary>
        int CastAll(Vector3 from, Vector3 to, bool forwardPass, THit[] buffer);

        /// <summary>Collider.Raycast against the collider of <paramref name="of"/> only.</summary>
        bool CastOne(in THit of, Vector3 from, Vector3 to, out THit hit);

        Vector3 Point(in THit hit);
        float Distance(in THit hit);
        object ColliderOf(in THit hit);
        bool IsIgnored(in THit hit);
        bool IsArmor(in THit hit);
        bool IsMesh(in THit hit);

        /// <summary>
        /// Surfaces already consumed by this shot's ancestors, nearest ancestor (0) first.
        /// Returns false past the last one, and always once the shot has left its start position.
        /// </summary>
        bool TryGetSpentSurface(int generation, out Vector3 point, out object collider);
    }

    /// <summary>
    /// Replacement for PhysicsExtensions.LinecastInBothSides as used by bullets. The vanilla game starts a child
    /// shot 2 mm past the contact point, blind to every collider in that gap. Here the child's first segment is
    /// queried from the contact point, and the 2 mm skip applies only to the colliders its ancestors hit there.
    /// </summary>
    public static class HitSelector
    {
        /// <summary>The vanilla child-origin offset, now applied per collider.</summary>
        public const float SkipDistance = 0.002f;

        /// <summary>Starts the query this far before the contact point, so coincident surfaces are still entered.</summary>
        public const float BackOff = 0.00025f;

        /// <summary>Surfaces closer together than this along the ray are one depth; armor wins.</summary>
        public const float TieTolerance = 0.0001f;

        private const float MinSegmentSqr = 1e-8f;
        private const float MeshStep = 0.001f;
        private const int MaxMeshSteps = 8;

        /// <summary>
        /// True until the shot has moved far enough for a segment from there to have been queried from the contact
        /// point. Complements the length test in <see cref="LinecastInBothSides{TScene,THit}"/>.
        /// </summary>
        public static bool IsAtStart(Vector3 segmentStart, Vector3 shotStart) =>
            (segmentStart - shotStart).sqrMagnitude <= MinSegmentSqr;

        /// <summary>
        /// The game derives the unflown part of the step as deltaTime * |end - hit| / |end - start|. A hit in the
        /// 2 mm behind a child's start makes that exceed deltaTime (and the flight time negative), so cap it.
        /// </summary>
        public static void ClampTimeOfFlight(float deltaTime, ref float timeLeft, ref float timeSinceShot)
        {
            if (timeLeft > deltaTime)
            {
                timeSinceShot += timeLeft - deltaTime;
                timeLeft = deltaTime;
            }
        }

        public static bool LinecastInBothSides<TScene, THit>(ref TScene scene, Vector3 start, Vector3 end,
            bool forwardPass, bool backwardPass, THit[] buffer, out THit best, out bool isForwardHit)
            where TScene : struct, ICastScene<THit>
        {
            // A zero length segment must stay a miss: the game divides by its length on a hit.
            if ((end - start).sqrMagnitude > MinSegmentSqr && scene.TryGetSpentSurface(0, out Vector3 contact, out _))
            {
                start = contact - (end - contact).normalized * BackOff;
            }

            THit forward = default;
            bool hasForward = forwardPass && Forward(ref scene, start, end, buffer, out forward);
            THit backward = default;
            bool hasBackward = backwardPass && Backward(ref scene, start, end, buffer, out backward);

            isForwardHit = true;
            if (hasForward && hasBackward)
            {
                float toForward = scene.Distance(forward);
                float toBackward = (scene.Point(backward) - start).magnitude;
                if (Mathf.Abs(toForward - toBackward) > TieTolerance)
                {
                    isForwardHit = toForward < toBackward;
                }
                else
                {
                    bool forwardArmor = scene.IsArmor(forward);
                    isForwardHit = forwardArmor != scene.IsArmor(backward) ? forwardArmor : toForward < toBackward;
                }
            }
            else if (hasBackward)
            {
                isForwardHit = false;
            }

            best = isForwardHit ? forward : backward;
            return hasForward || hasBackward;
        }

        /// <summary>Nearest entry surface.</summary>
        private static bool Forward<TScene, THit>(ref TScene scene, Vector3 start, Vector3 end, THit[] buffer, out THit best)
            where TScene : struct, ICastScene<THit>
        {
            int count = scene.CastAll(start, end, true, buffer);
            best = default;
            float bestDistance = float.MaxValue;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                THit hit = buffer[i];
                if (scene.IsIgnored(hit))
                {
                    continue;
                }

                float distance = scene.Distance(hit);
                if (IsSpent(ref scene, hit, out Vector3 contact))
                {
                    // PhysX reports one hit per collider per ray, so ask this collider again past the gap.
                    Vector3 past = contact + (end - start).normalized * SkipDistance;
                    if (Vector3.Dot(end - past, end - start) <= 0f || !scene.CastOne(hit, past, end, out hit))
                    {
                        continue;
                    }

                    distance = (scene.Point(hit) - start).magnitude;
                }

                if (!found || distance < bestDistance - TieTolerance
                    || (distance <= bestDistance + TieTolerance && PreferOnTie(ref scene, hit, best, distance < bestDistance)))
                {
                    best = hit;
                    bestDistance = distance;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>Exit surface nearest to the segment start, found by casting from the end (vanilla LinecastPrecise).</summary>
        private static bool Backward<TScene, THit>(ref TScene scene, Vector3 start, Vector3 end, THit[] buffer, out THit best)
            where TScene : struct, ICastScene<THit>
        {
            best = default;
            bool found = false;
            Vector3 origin = end;
            Vector3 step = (start - end).normalized * MeshStep;
            for (int iteration = 0; iteration < MaxMeshSteps; iteration++)
            {
                int count = scene.CastAll(origin, start, false, buffer);
                THit farthest = default;
                float farthestDistance = float.MinValue;
                bool any = false;
                for (int i = 0; i < count; i++)
                {
                    THit hit = buffer[i];
                    if (scene.IsIgnored(hit) || IsSpent(ref scene, hit, out _))
                    {
                        continue;
                    }

                    float distance = scene.Distance(hit);
                    if (!any || distance > farthestDistance + TieTolerance
                        || (distance >= farthestDistance - TieTolerance && PreferOnTie(ref scene, hit, farthest, distance > farthestDistance)))
                    {
                        farthest = hit;
                        farthestDistance = distance;
                        any = true;
                    }
                }

                if (!any)
                {
                    break;
                }

                found = true;
                best = farthest;
                if (!scene.IsMesh(farthest))
                {
                    break;
                }

                origin = scene.Point(farthest) + step;
            }

            return found;
        }

        private static bool PreferOnTie<TScene, THit>(ref TScene scene, in THit candidate, in THit current, bool strictlyBetter)
            where TScene : struct, ICastScene<THit>
        {
            bool candidateArmor = scene.IsArmor(candidate);
            return candidateArmor != scene.IsArmor(current) ? candidateArmor : strictlyBetter;
        }

        private static bool IsSpent<TScene, THit>(ref TScene scene, in THit hit, out Vector3 contact)
            where TScene : struct, ICastScene<THit>
        {
            object collider = null;
            Vector3 point = default;
            for (int generation = 0; scene.TryGetSpentSurface(generation, out contact, out object spent); generation++)
            {
                if (collider == null)
                {
                    collider = scene.ColliderOf(hit);
                    point = scene.Point(hit);
                }

                if (ReferenceEquals(spent, collider) && (point - contact).sqrMagnitude <= SkipDistance * SkipDistance)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
