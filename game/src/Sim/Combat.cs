using System;
using System.Collections.Generic;
using System.Numerics;

namespace ExpandedFrontier.Sim;

public sealed class Projectile
{
    public int Id;
    public Vector2 Pos, Vel;
    public float Ttl;
    public float Damage;
    public DamageType Type;
    public byte WeaponKind;         // index into Defs.Modules, for visuals and sound
    public int OwnerShipId;
    public int TargetShipId = -1;   // homing missiles
    public float Speed;
}

public enum SimEventKind : byte { Explosion = 0, HitShield = 1, HitHull = 2, JumpOut = 3, JumpIn = 4, Dock = 5, Undock = 6 }

public struct SimEvent
{
    public SimEventKind Kind;
    public Vector2 Pos;
    public float Size;
    public int ShipId;
}

/// <summary>The live contents of one star system: ships in space, projectiles and events since the last snapshot.</summary>
public sealed class SystemState
{
    public int SystemId;
    public List<Ship> Ships = new();
    public List<Projectile> Projectiles = new();
    public List<SimEvent> Events = new();
    public Dictionary<int, Ship> ShipById = new();

    public void Add(Ship s) { s.SystemId = SystemId; Ships.Add(s); ShipById[s.Id] = s; }
    public void Remove(Ship s) { Ships.Remove(s); ShipById.Remove(s.Id); }
    public Ship Get(int id) => ShipById.TryGetValue(id, out var s) ? s : null;
}

public static class Combat
{
    public const float BoundaryRadius = Galaxy.SystemRadius + 40f;

    public static void StepShip(World w, Ship s, float dt)
    {
        var st = s.Stats;

        // --- Movement (arcade: velocity eases toward the desired velocity, stops when input is released) ---
        var move = s.Input.Move;
        if (move.LengthSquared() > 1f) move = Vector2.Normalize(move);
        bool boost = s.Input.Boost && !s.Overheated && move.LengthSquared() > 0.01f;
        s.Boosting = boost;
        float maxSpeed = st.MaxSpeed * (boost ? Defs.BoostSpeedMultiplier : 1f);
        var desired = move * maxSpeed;
        float accel = st.Accel * (boost ? 1.6f : 1f);
        var dv = desired - s.Vel;
        float dvLen = dv.Length();
        float step = accel * dt;
        s.Vel = dvLen <= step ? desired : s.Vel + dv / dvLen * step;
        s.Pos += s.Vel * dt;
        s.Thrust = Math.Clamp(move.Length() * (boost ? 1.5f : 1f), 0, 1.5f);

        // Soft system boundary.
        float d = s.Pos.Length();
        if (d > BoundaryRadius)
        {
            var n = s.Pos / d;
            s.Pos = n * BoundaryRadius;
            float outward = Vector2.Dot(s.Vel, n);
            if (outward > 0) s.Vel -= n * outward;
        }

        // --- Nose turns toward the aim point (GDD §8.2: nose-aimed) ---
        var toAim = s.Input.Aim - s.Pos;
        if (toAim.LengthSquared() > 0.25f)
        {
            float want = MathF.Atan2(toAim.Y, toAim.X);
            float diff = WrapAngle(want - s.Heading);
            float maxTurn = st.TurnRate * dt;
            s.Heading = WrapAngle(s.Heading + Math.Clamp(diff, -maxTurn, maxTurn));
        }

        // --- Heat ---
        if (boost) s.Heat += Defs.BoostHeatPerSecond * dt;
        s.Heat = MathF.Max(0, s.Heat - st.HeatDissipation * dt);
        if (s.Heat >= st.HeatCapacity) { s.Heat = st.HeatCapacity; s.Overheated = true; }
        else if (s.Overheated && s.Heat < st.HeatCapacity * 0.4f) s.Overheated = false;

        // --- Shields ---
        if (s.ShieldCooldown > 0) s.ShieldCooldown -= dt;
        else s.Shield = MathF.Min(st.ShieldMax, s.Shield + st.ShieldRegen * dt);

        if (s.WarpInTimer > 0) s.WarpInTimer -= dt;

        // --- Weapons ---
        var hull = s.Fitting.Hull;
        for (int i = 0; i < s.Fitting.Modules.Length; i++)
        {
            if (s.Cooldowns[i] > 0) s.Cooldowns[i] -= dt;
            var mid = s.Fitting.Modules[i];
            if (mid == null || s.Cooldowns[i] > 0 || s.Overheated || s.WarpInTimer > 0) continue;
            var m = Defs.ModuleById[mid];
            if (m.Slot == SlotType.Weapon && s.Input.Fire)
            {
                int target = -1;
                if (m.Homing) target = FindTargetInCone(w, s, m.Range * 1.2f, 0.6f)?.Id ?? -1;
                Fire(w, s, i, m, s.Heading, target);
            }
            else if (m.Slot == SlotType.Turret)
            {
                var t = w.FindNearestHostile(s, m.Range);
                if (t == null) continue;
                var lead = LeadPoint(s.Pos, t.Pos, t.Vel - s.Vel * 0.5f, m.ProjectileSpeed);
                var dir = lead - s.Pos;
                Fire(w, s, i, m, MathF.Atan2(dir.Y, dir.X), -1);
            }
        }
    }

    static void Fire(World w, Ship s, int slot, ModuleDef m, float angle, int target)
    {
        var sys = w.Systems[s.SystemId];
        var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        // Spread multiple fixed weapons slightly to the sides so twin guns look like twin guns.
        var side = new Vector2(-dir.Y, dir.X) * ((slot % 2 == 0 ? -1 : 1) * s.Fitting.Hull.Radius * 0.35f);
        float speed = m.ProjectileSpeed;
        sys.Projectiles.Add(new Projectile
        {
            Id = w.NextProjectileId++,
            Pos = s.Pos + dir * (s.Fitting.Hull.Radius + 0.8f) + (m.Slot == SlotType.Weapon ? side : Vector2.Zero),
            Vel = dir * speed + s.Vel * 0.6f,
            Speed = speed,
            Ttl = m.Range / speed,
            Damage = m.Damage,
            Type = m.DamageType,
            WeaponKind = (byte)Array.IndexOf(Defs.Modules, m),
            OwnerShipId = s.Id,
            TargetShipId = target,
        });
        s.Cooldowns[slot] = m.FireInterval;
        s.Heat += m.HeatPerShot;
    }

    public static void StepProjectiles(World w, SystemState sys, float dt)
    {
        var list = sys.Projectiles;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var p = list[i];
            if (p.TargetShipId >= 0)
            {
                var t = sys.Get(p.TargetShipId);
                if (t != null && !t.Dead)
                {
                    var want = Vector2.Normalize(t.Pos - p.Pos) * p.Speed;
                    p.Vel += (want - p.Vel) * MathF.Min(1, 2.5f * dt);
                }
            }
            var from = p.Pos;
            p.Pos += p.Vel * dt;
            p.Ttl -= dt;
            bool remove = p.Ttl <= 0;

            if (!remove)
            {
                foreach (var s in sys.Ships)
                {
                    if (s.Id == p.OwnerShipId || s.Dead) continue;
                    float r = s.Fitting.Hull.Radius + 0.4f;
                    if (SegmentCircle(from, p.Pos, s.Pos, r))
                    {
                        if (s.WarpInTimer <= 0) w.ApplyDamage(s, p.Damage, p.Type, p.OwnerShipId, p.Pos);
                        remove = true;
                        break;
                    }
                }
            }
            if (remove) list.RemoveAt(i);
        }
    }

    public static Ship FindTargetInCone(World w, Ship s, float range, float halfAngle)
    {
        Ship best = null;
        float bestScore = float.MaxValue;
        foreach (var o in w.Systems[s.SystemId].Ships)
        {
            if (o == s || o.Dead) continue;
            var to = o.Pos - s.Pos;
            float dist = to.Length();
            if (dist > range || dist < 0.01f) continue;
            float ang = MathF.Abs(WrapAngle(MathF.Atan2(to.Y, to.X) - s.Heading));
            if (ang > halfAngle) continue;
            float score = dist * (1 + ang) * (w.IsHostile(s, o) ? 0.5f : 1f);
            if (score < bestScore) { bestScore = score; best = o; }
        }
        return best;
    }

    public static Vector2 LeadPoint(Vector2 shooter, Vector2 target, Vector2 targetVel, float projSpeed)
    {
        var to = target - shooter;
        float t = to.Length() / MathF.Max(1, projSpeed);
        // One refinement step is plenty for arcade combat.
        t = (to + targetVel * t).Length() / MathF.Max(1, projSpeed);
        return target + targetVel * t;
    }

    public static bool SegmentCircle(Vector2 a, Vector2 b, Vector2 c, float r)
    {
        var ab = b - a;
        float len2 = ab.LengthSquared();
        float t = len2 > 0 ? Math.Clamp(Vector2.Dot(c - a, ab) / len2, 0, 1) : 0;
        return Vector2.DistanceSquared(a + ab * t, c) <= r * r;
    }

    public static float WrapAngle(float a)
    {
        while (a > MathF.PI) a -= MathF.Tau;
        while (a < -MathF.PI) a += MathF.Tau;
        return a;
    }
}
