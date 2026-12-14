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
    public float HeatFrac;          // the firing ship's heat (0..1) when fired, for visuals
}

public enum SimEventKind : byte { Explosion = 0, HitShield = 1, HitHull = 2, JumpOut = 3, JumpIn = 4, Dock = 5, Undock = 6 }

public struct SimEvent
{
    public SimEventKind Kind;
    public Vector2 Pos;
    public float Size;
    public int ShipId;
    public byte Weapon;             // index into Defs.Modules + 1 of the shot that caused a hit; 0 = none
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

        // --- Rotation: the nose turns toward the aim point with angular inertia (GDD §8.1) ---
        float maxTurn = s.MaxTurnRate;
        float angAcc = maxTurn * Defs.AngularAccelFactor;
        float wantAngVel = 0;
        var toAim = s.Input.Aim - s.Pos;
        if (toAim.LengthSquared() > 0.25f)
        {
            float diff = WrapAngle(MathF.Atan2(toAim.Y, toAim.X) - s.Heading);
            // Fastest spin that can still stop on the target heading, eased in proportionally at the end.
            float mag = MathF.Min(maxTurn, MathF.Min(MathF.Sqrt(2 * angAcc * MathF.Abs(diff)), MathF.Abs(diff) * 10f));
            wantAngVel = MathF.Sign(diff) * mag;
        }
        s.AngVel = MoveToward(s.AngVel, wantAngVel, angAcc * dt);
        s.Heading = WrapAngle(s.Heading + s.AngVel * dt);

        // --- Translation: Newtonian, with the flight assist firing thrusters to hold the set speed ---
        var fwd = s.Forward;
        var right = s.Right;
        float accel = s.MainAccel;
        bool boost = s.Input.Boost && !s.Overheated;
        s.Boosting = boost;
        float throttle = Math.Clamp(float.IsFinite(s.Input.Throttle) ? s.Input.Throttle : 0, Defs.MinThrottle, 1f);
        float strafe = Math.Clamp(float.IsFinite(s.Input.Strafe) ? s.Input.Strafe : 0, -1f, 1f);

        float vFwd = Vector2.Dot(s.Vel, fwd);
        float vSide = Vector2.Dot(s.Vel, right);
        float wantFwd = boost ? s.BoostMaxSpeed : throttle * st.MaxSpeed;
        float wantSide = strafe * st.MaxSpeed * 0.6f;      // assist cancels drift unless the pilot strafes

        float fwdMax = accel * (boost ? Defs.BoostThrustMultiplier : 1f);
        float revMax = accel * Defs.ReverseThrustRatio;
        float latMax = accel * Defs.LateralThrustRatio;
        float aFwd = Math.Clamp((wantFwd - vFwd) / dt, -revMax, fwdMax);
        float aSide = Math.Clamp((wantSide - vSide) / dt, -latMax, latMax);

        float speedBefore = s.Vel.Length();
        s.Vel += (fwd * aFwd + right * aSide) * dt;

        // Hard caps: never past the boost max; when not boosting, ease back down to the normal max.
        float limit = boost ? s.BoostMaxSpeed
                            : MathF.Min(s.BoostMaxSpeed, MathF.Max(st.MaxSpeed, speedBefore - accel * Defs.OverspeedDecel * dt));
        float speed = s.Vel.Length();
        if (speed > limit) s.Vel *= limit / speed;

        s.Pos += s.Vel * dt;
        s.Thrust = aFwd > 0 ? Math.Clamp(aFwd / accel, 0, 1.5f) : 0;
        s.SideThrust = aSide / latMax;
        s.RevThrust = aFwd < 0 ? Math.Clamp(-aFwd / revMax, 0, 1) : 0;

        // Soft system boundary.
        float d = s.Pos.Length();
        if (d > BoundaryRadius)
        {
            var n = s.Pos / d;
            s.Pos = n * BoundaryRadius;
            float outward = Vector2.Dot(s.Vel, n);
            if (outward > 0) s.Vel -= n * outward;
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
            HeatFrac = s.Stats.HeatCapacity > 0 ? Math.Clamp(s.Heat / s.Stats.HeatCapacity, 0, 1) : 0,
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
                        if (s.WarpInTimer <= 0) w.ApplyDamage(s, p.Damage, p.Type, p.OwnerShipId, p.Pos, (byte)(p.WeaponKind + 1));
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

    public static float MoveToward(float from, float to, float maxDelta) =>
        MathF.Abs(to - from) <= maxDelta ? to : from + MathF.Sign(to - from) * maxDelta;

    // ------------------------------------------------------------------ Collisions (GDD §8.1: bounce + damage by speed)

    /// <summary>Resolves ship-vs-ship, ship-vs-station and ship-vs-asteroid contacts after everything has moved.</summary>
    public static void Collide(World w, SystemState sys)
    {
        var def = w.Galaxy.Systems[sys.SystemId];
        var ships = sys.Ships;
        for (int i = 0; i < ships.Count; i++)
        {
            var a = ships[i];
            if (a.Dead) continue;
            float ra = a.Fitting.Hull.Radius;

            for (int j = i + 1; j < ships.Count; j++)
            {
                var b = ships[j];
                if (b.Dead) continue;
                float r = ra + b.Fitting.Hull.Radius;
                var delta = a.Pos - b.Pos;
                float d2 = delta.LengthSquared();
                if (d2 >= r * r) continue;
                float dist = MathF.Sqrt(d2);
                var n = dist > 1e-4f ? delta / dist : Vector2.UnitX;   // from b to a
                ShipShip(w, a, b, n, r - dist);
            }

            foreach (var st in def.Stations)
                Static(w, a, st.Position, Defs.StationCollisionRadius);
            foreach (var rock in def.Rocks)
                Static(w, a, rock.Pos, rock.Radius);
        }
    }

    static void ShipShip(World w, Ship a, Ship b, Vector2 n, float penetration)
    {
        float ma = a.TotalMass, mb = b.TotalMass;
        float inv = 1 / ma + 1 / mb;
        // Push apart in proportion to the other's mass.
        a.Pos += n * (penetration * (1 / ma) / inv);
        b.Pos -= n * (penetration * (1 / mb) / inv);

        float vn = Vector2.Dot(a.Vel - b.Vel, n);
        if (vn >= 0) return;   // already separating
        float jImpulse = -(1 + Defs.CollisionRestitution) * vn / inv;
        a.Vel += n * (jImpulse / ma);
        b.Vel -= n * (jImpulse / mb);

        float impact = -vn;
        if (impact <= Defs.CollisionSafeSpeed) return;
        float baseDmg = (impact - Defs.CollisionSafeSpeed) * Defs.CollisionDamagePerSpeed;
        // Who rammed whom: a ship is blamed for the other's damage only if it supplied at least half the closing speed.
        float aApproach = Vector2.Dot(a.Vel - n * (jImpulse / ma), -n);   // pre-impulse velocities
        float bApproach = Vector2.Dot(b.Vel + n * (jImpulse / mb), n);
        var contact = b.Pos + n * b.Fitting.Hull.Radius;
        if (a.WarpInTimer <= 0)
            w.ApplyDamage(a, baseDmg * 2 * mb / (ma + mb), DamageType.Kinetic, bApproach >= impact * 0.5f ? b.Id : -1, contact);
        if (b.WarpInTimer <= 0 && !b.Dead)
            w.ApplyDamage(b, baseDmg * 2 * ma / (ma + mb), DamageType.Kinetic, aApproach >= impact * 0.5f ? a.Id : -1, contact);
    }

    static void Static(World w, Ship s, Vector2 center, float radius)
    {
        if (s.Dead) return;
        float r = radius + s.Fitting.Hull.Radius;
        var delta = s.Pos - center;
        float d2 = delta.LengthSquared();
        if (d2 >= r * r) return;
        float dist = MathF.Sqrt(d2);
        var n = dist > 1e-4f ? delta / dist : Vector2.UnitX;
        s.Pos = center + n * r;
        float vn = Vector2.Dot(s.Vel, n);
        if (vn >= 0) return;
        s.Vel -= n * ((1 + Defs.CollisionRestitution) * vn);
        float impact = -vn;
        if (impact > Defs.CollisionSafeSpeed && s.WarpInTimer <= 0)
            w.ApplyDamage(s, (impact - Defs.CollisionSafeSpeed) * Defs.CollisionDamagePerSpeed * 2, DamageType.Kinetic, -1, center + n * radius);
    }

    public static float WrapAngle(float a)
    {
        while (a > MathF.PI) a -= MathF.Tau;
        while (a < -MathF.PI) a += MathF.Tau;
        return a;
    }
}
