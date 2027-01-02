// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

// Simulates PhysX convex boxes and the game's "penetrate, spawn child 2 mm further" chain,
// then runs every case through the vanilla linecast (ported from PhysicsExtensions) and through HitSelector.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ArmorGapFix.Core;

sealed class Box
{
    public string Name;
    public ulong Id = ++_ids;
    static ulong _ids;
    public bool Armor;
    public Vector3 Min, Max;
    public override string ToString() => Name;
}

struct Hit
{
    public Box Box;
    public Vector3 Point;
    public float Distance;
}

sealed class Shot
{
    public Shot Parent;
    public Box HitBox;
    public Vector3 HitPoint;
}

struct Scene : ICastScene<Hit>
{
    public Box[] Boxes;
    public Shot Parent; // null unless this is the child's first segment
    public Hit[] Buffer;

    // PhysX: a ray starting inside a convex collider does not hit it; one hit per collider.
    static bool Cast(Box box, Vector3 from, Vector3 to, out Hit hit)
    {
        hit = default;
        Vector3 delta = to - from;
        float length = delta.Length();
        Vector3 dir = delta / length;
        float enter = float.MinValue, leave = float.MaxValue;
        for (int axis = 0; axis < 3; axis++)
        {
            if (dir[axis] == 0f)
            {
                if (from[axis] < box.Min[axis] || from[axis] > box.Max[axis]) return false;
                continue;
            }
            float a = (box.Min[axis] - from[axis]) / dir[axis], b = (box.Max[axis] - from[axis]) / dir[axis];
            enter = Math.Max(enter, Math.Min(a, b));
            leave = Math.Min(leave, Math.Max(a, b));
        }
        if (enter > leave || enter < 0f || enter > length) return false;
        hit = new Hit { Box = box, Point = from + dir * enter, Distance = enter };
        return true;
    }

    public int CastAll(Vector3 from, Vector3 to, bool forwardPass)
    {
        int count = 0;
        foreach (Box box in Boxes)
            if (Cast(box, from, to, out Hit hit)) Buffer[count++] = hit;
        return count;
    }

    public Hit Hit(int index) => Buffer[index];

    public bool CastOne(in Hit of, Vector3 from, Vector3 to, out Hit hit) => Cast(of.Box, from, to, out hit);
    public Vector3 Point(in Hit hit) => hit.Point;
    public float Distance(in Hit hit) => hit.Distance;
    public ulong ColliderOf(in Hit hit) => hit.Box.Id;
    public bool IsIgnored(in Hit hit) => false;
    public bool IsArmor(in Hit hit) => hit.Box.Armor;
    public bool IsMesh(in Hit hit) => false;

    public bool TryGetSpentSurface(int generation, out Vector3 point, out ulong collider)
    {
        Shot shot = Parent;
        while (shot != null && generation-- > 0) shot = shot.Parent;
        point = shot?.HitPoint ?? default;
        collider = shot?.HitBox.Id ?? 0;
        return shot != null;
    }
}

static class Vanilla
{
    static bool Linecast(Scene scene, Vector3 start, Vector3 end, bool reverse, out Hit best)
    {
        int count = scene.CastAll(start, end, !reverse);
        Hit[] buffer = scene.Buffer;
        float bound = reverse ? float.MinValue : float.MaxValue;
        best = default;
        bool result = false;
        for (int i = 0; i < count; i++)
            if (reverse ? buffer[i].Distance > bound : buffer[i].Distance < bound)
            {
                bound = buffer[i].Distance;
                best = buffer[i];
                result = true;
            }
        return result;
    }

    public static bool BothSides(Scene scene, Vector3 start, Vector3 end, out Hit best, out bool isForward)
    {
        bool f = Linecast(scene, start, end, false, out Hit forward);
        bool b = Linecast(scene, end, start, true, out Hit backward);
        isForward = f && b ? forward.Distance < (backward.Point - start).Length() : !b;
        best = isForward ? forward : backward;
        return f || b;
    }
}

enum Child { Penetrate, Ricochet, Fragment }

static class Program
{
    const float Mm = 0.001f;
    static readonly Hit[] Buffer = new Hit[32];
    static int _failures;

    /// <summary>Flies a shot through the boxes; every hit penetrates and spawns one child, as the game does.</summary>
    static List<(string name, bool forward)> Fly(bool fixedLogic, Box[] boxes, Vector3 origin, Vector3 dir,
        Child kind = Child.Penetrate, Vector3? childDir = null)
    {
        var log = new List<(string, bool)>();
        Shot parent = null;
        for (int generation = 0; generation < 12; generation++)
        {
            var scene = new Scene { Boxes = boxes, Parent = parent, Buffer = Buffer };
            Vector3 end = origin + dir * 1f;
            Hit hit;
            bool forward;
            bool found = fixedLogic
                ? HitSelector.LinecastInBothSides(ref scene, origin, end, true, true, out hit, out forward)
                : Vanilla.BothSides(scene, origin, end, out hit, out forward);
            if (!found) break;
            log.Add((hit.Box.Name, forward));
            parent = new Shot { Parent = parent, HitBox = hit.Box, HitPoint = hit.Point };
            if (generation == 0 && childDir.HasValue) dir = Vector3.Normalize(childDir.Value);
            // CreateBulletFragments / CreateRicochetedFragment / CreateDeviatedFragment child origins. Ricochet and fragment only shape the first child.
            origin = generation == 0 && kind == Child.Ricochet ? hit.Point : hit.Point + dir * 0.002f;
        }
        return log;
    }

    static Box Slab(string name, float x0, float x1, bool armor = false, float halfWidth = 0.2f) => new Box
    {
        Name = name, Armor = armor,
        Min = World + new Vector3(x0, -halfWidth, -halfWidth), Max = World + new Vector3(x1, halfWidth, halfWidth)
    };

    // Far from the map origin, so float spacing matches the game's worst case (~0.06 mm).
    static readonly Vector3 World = new Vector3(700f, 3f, -450f);

    static int Entries(List<(string name, bool forward)> log, string name) => log.Count(h => h.name == name && h.forward);

    static void Check(string label, bool ok, List<(string name, bool forward)> log)
    {
        if (!ok) _failures++;
        Console.WriteLine($"  {(ok ? "pass" : "FAIL")}  {label}: {string.Join(" > ", log.Select(h => h.name + (h.forward ? "+" : "-")))}");
    }

    static void Run(bool fixedLogic)
    {
        Console.WriteLine(fixedLogic ? "== HitSelector ==" : "== vanilla ==");
        Vector3[] directions = { Vector3.UnitX, Vector3.Normalize(new Vector3(1f, 0.5f, 0.3f)) };
        foreach (Vector3 dir in directions)
        foreach (float mm in new[] { 0f, 0.5f, 1.9f, 2.1f })
        foreach (bool exit in new[] { false, true })
        foreach (bool armorFirst in new[] { false, true })
        {
            // Arm spans 0..80 mm; the plate's front face is 'mm' past the arm's entry or exit face.
            float face = (exit ? 80f : 0f) * Mm + mm * Mm / 1f;
            var arm = Slab("arm", 0f, 80f * Mm);
            var plate = Slab("plate", face, face + 25f * Mm, true);
            var thorax = Slab("thorax", 130f * Mm, 300f * Mm);
            Box[] boxes = armorFirst ? new[] { plate, arm, thorax } : new[] { arm, plate, thorax };
            // Aim through the arm's entry face centre.
            var log = Fly(fixedLogic, boxes, World - dir * 0.3f, dir);
            int plateAt = log.FindIndex(h => h == ("plate", true));
            int thoraxAt = log.FindIndex(h => h == ("thorax", true));
            Check($"{(exit ? "exit " : "entry")} +{mm} mm dir={dir.X:0.00} order={(armorFirst ? 1 : 0)}",
                Entries(log, "plate") == 1 && Entries(log, "arm") == 1 && Entries(log, "thorax") == 1
                && plateAt < thoraxAt && log.Count(h => !h.forward && h.name == "plate") <= 1, log);
        }

        // Grazing: nearly parallel to the plate face, then a corner clip with a chord under 2 mm.
        var graze = Fly(fixedLogic, new[] { Slab("plate", 0f, 25f * Mm, true) },
            World + new Vector3(-0.0005f, 0f, 0f) - Vector3.Normalize(new Vector3(0.02f, 1f, 0f)) * 0.1f,
            Vector3.Normalize(new Vector3(0.02f, 1f, 0f)));
        Check("grazing 89 deg", Entries(graze, "plate") == 1 && graze.Count <= 2, graze);

        Vector3 diagonal = Vector3.Normalize(new Vector3(1f, 1f, 0f));
        var corner = Fly(fixedLogic, new[] { Slab("plate", 0f, 25f * Mm, true) },
            World + new Vector3(0f, 0.1995f, 0f) - diagonal * 0.1f, diagonal);
        Check("corner clip < 2 mm", corner.Count == 1 && Entries(corner, "plate") == 1, corner);

        // Child turns back out of the plate it just entered, or back into the arm it just left.
        var turnedOut = Fly(fixedLogic, new[] { Slab("plate", 0f, 25f * Mm, true) },
            World - Vector3.UnitX * 0.1f, Vector3.UnitX, childDir: new Vector3(-0.05f, 1f, 0f));
        Check("deviation out of just-entered plate", turnedOut.Count == 1, turnedOut);

        // Ricochet starts exactly on the surface; fragments start 2 mm along the parent's direction.
        var mirrored = new Vector3(-1f, 1f, 0f);
        var ricochet = Fly(fixedLogic, new[] { Slab("plate", 0f, 25f * Mm, true) },
            World - diagonal * 0.1f, diagonal, Child.Ricochet, mirrored);
        Check("ricochet off plate", ricochet.Count == 1, ricochet);

        foreach (Child kind in new[] { Child.Ricochet, Child.Fragment })
        {
            // Second plate 0.5 mm behind the arm surface that produced the child.
            var log = Fly(fixedLogic, new[] { Slab("arm", 0f, 80f * Mm), Slab("plate", 0.5f * Mm, 25f * Mm, true) },
                World - Vector3.UnitX * 0.1f, Vector3.UnitX, kind, new Vector3(1f, 0.05f, 0f));
            Check($"{kind} child inherits gap", Entries(log, "plate") == 1 && Entries(log, "arm") == 1, log);
        }

        // Coincident entry faces: armor resolves first, whatever order PhysX returns them in.
        foreach (bool armorFirst in new[] { false, true })
        {
            var arm = Slab("arm", 0f, 80f * Mm);
            var plate = Slab("plate", 0f, 25f * Mm, true);
            var log = Fly(fixedLogic, armorFirst ? new[] { plate, arm } : new[] { arm, plate },
                World - Vector3.UnitX * 0.3f, Vector3.UnitX);
            Check($"coincident faces, armor first, order={(armorFirst ? 1 : 0)}",
                log.Count > 0 && log[0] == ("plate", true) && Entries(log, "plate") == 1 && Entries(log, "arm") == 1, log);
        }

        ShortFirstSegment(fixedLogic);
    }

    /// <summary>
    /// Children get the parent's leftover frame time, so their first segment can be shorter than the 2 mm gap.
    /// Flies every shot as a short segment then long ones, and runs Shot.HandleCollision's time arithmetic on each hit.
    /// </summary>
    static void ShortFirstSegment(bool fixedLogic)
    {
        const float speed = 800f;
        foreach (float first in new[] { 0.05f * Mm, 0.15f * Mm, 0.5f * Mm, 1.5f * Mm })
        foreach (bool exit in new[] { false, true })
        {
            float face = (exit ? 80f : 0f) * Mm + 0.5f * Mm;
            Box[] boxes = { Slab("arm", 0f, 80f * Mm), Slab("plate", face, face + 25f * Mm, true) };
            var log = new List<(string name, bool forward)>();
            Shot parent = null;
            Vector3 origin = World - Vector3.UnitX * 0.3f;
            int overshoots = 0;
            bool timesValid = true;
            for (int generation = 0; generation < 8; generation++)
            {
                Vector3 prev = origin;
                float flown = 0f;
                bool found = false;
                Hit hit = default;
                for (int segment = 0; segment < 4 && !found; segment++)
                {
                    float length = segment == 0 && parent != null ? first : 1f;
                    Vector3 end = prev + Vector3.UnitX * length;
                    var scene = new Scene { Boxes = boxes, Parent = HitSelector.IsAtStart(prev, origin) ? parent : null, Buffer = Buffer };
                    bool forward;
                    found = fixedLogic
                        ? HitSelector.LinecastInBothSides(ref scene, prev, end, true, true, out hit, out forward)
                        : Vanilla.BothSides(scene, prev, end, out hit, out forward);
                    float deltaTime = length / speed;
                    flown += deltaTime;
                    if (!found)
                    {
                        prev = end;
                        continue;
                    }

                    log.Add((hit.Box.Name, forward));
                    float timeLeft = deltaTime * ((end - hit.Point).Length() / (end - prev).Length());
                    float timeSinceShot = flown - timeLeft;
                    if (timeLeft > deltaTime) overshoots++;
                    if (fixedLogic) HitSelector.ClampTimeOfFlight(deltaTime, ref timeLeft, ref timeSinceShot);
                    timesValid &= timeLeft >= 0f && timeLeft <= deltaTime && timeSinceShot >= -1e-9f
                        && !float.IsNaN(timeSinceShot);
                }

                if (!found) break;
                parent = new Shot { Parent = parent, HitBox = hit.Box, HitPoint = hit.Point };
                origin = hit.Point + Vector3.UnitX * 0.002f;
            }

            Check($"{(exit ? "exit " : "entry")} short first segment {first / Mm} mm, clamped {overshoots}",
                timesValid && Entries(log, "plate") == 1 && Entries(log, "arm") == 1, log);
        }
    }

    static int Main()
    {
        Run(false);
        int vanilla = _failures;
        _failures = 0;
        Run(true);
        Console.WriteLine($"vanilla failures: {vanilla}; HitSelector failures: {_failures}");
        return _failures == 0 && vanilla > 0 ? 0 : 1;
    }
}
