using System;
using System.Collections.Generic;
using System.Numerics;

namespace ExpandedFrontier.Sim;

/// <summary>NPC pilots fill in ShipInput exactly as a player's controls do.</summary>
public abstract class AiBrain
{
    public int TargetId = -1;
    /// <summary>Where FlyTo is heading this tick (null in combat); the reflex never brakes for the goal itself.</summary>
    protected Vector2? Goal;
    public abstract void Think(World w, Ship s, float dt);

    /// <summary>Decide, then let the pilot's reflexes veto anything that is about to fly into a rock or station.</summary>
    public void Update(World w, Ship s, float dt)
    {
        Goal = null;
        Think(w, s, dt);
        if (!s.Dead) AvoidCollision(w, s, Goal);
    }

    /// <summary>
    /// If the ship's current course hits an obstacle within a few seconds at a damaging speed, brake and slide sideways
    /// with the strafe thrusters. Players get no such help (GDD §8.1: no pilot aids); NPCs are just competent pilots.
    /// </summary>
    static void AvoidCollision(World w, Ship s, Vector2? goal)
    {
        var v = s.Vel;
        float speed2 = v.LengthSquared();
        if (speed2 < Defs.CollisionSafeSpeed * Defs.CollisionSafeSpeed * 0.5f) return;
        const float Horizon = 2.5f;
        var def = w.Galaxy.Systems[s.SystemId];
        float shipR = s.Fitting.Hull.Radius;
        float soonest = float.MaxValue;
        Vector2 away = default;
        void Check(Vector2 c, float r)
        {
            if (goal is { } g && Vector2.Distance(c, g) < r + 20f) return;
            var rel = c - s.Pos;
            float t = Vector2.Dot(rel, v) / speed2;
            if (t < 0 || t > Horizon || t >= soonest) return;
            var closest = s.Pos + v * t;
            var off = closest - c;
            if (off.LengthSquared() >= (r + shipR + 2f) * (r + shipR + 2f)) return;
            soonest = t;
            away = off.LengthSquared() > 1e-4f ? Vector2.Normalize(off) : new Vector2(-v.Y, v.X) / MathF.Sqrt(speed2);
        }
        foreach (var st in def.Stations) Check(st.Position, Defs.StationCollisionRadius);
        foreach (var rock in def.Rocks) Check(rock.Pos, rock.Radius);

        // Other ships move, so look at the relative motion.
        foreach (var o in w.Systems[s.SystemId].Ships)
        {
            if (o == s || o.Dead) continue;
            var rel = o.Pos - s.Pos;
            if (rel.LengthSquared() > 120f * 120f) continue;
            var vrel = s.Vel - o.Vel;
            float vr2 = vrel.LengthSquared();
            if (vr2 < Defs.CollisionSafeSpeed * Defs.CollisionSafeSpeed * 0.5f) continue;
            float t = Vector2.Dot(rel, vrel) / vr2;
            if (t < 0 || t > 1.5f || t >= soonest) continue;
            var off = (s.Pos + vrel * t) - o.Pos;
            float r = o.Fitting.Hull.Radius + shipR + 2f;
            if (off.LengthSquared() >= r * r) continue;
            soonest = t;
            away = off.LengthSquared() > 1e-4f ? Vector2.Normalize(off) : new Vector2(-vrel.Y, vrel.X) / MathF.Sqrt(vr2);
        }

        if (soonest == float.MaxValue) return;
        s.Input.Throttle = MathF.Min(s.Input.Throttle, 0f);
        s.Input.Boost = false;
        s.Input.Strafe = Vector2.Dot(away, s.Right) >= 0 ? 1f : -1f;
    }

    /// <summary>
    /// Flies to a point like a player would: point the nose (around obstacles), set the throttle so the ship can still
    /// brake in time with its weaker reverse thrusters, and only open up when facing the right way.
    /// </summary>
    protected void FlyTo(World w, Ship s, Vector2 point, float arriveRadius, bool boost = false)
    {
        Goal = point;
        var to = point - s.Pos;
        float d = to.Length();
        s.Input.Fire = false;
        s.Input.Strafe = 0;
        var aim = AvoidObstacles(w, s, point);
        s.Input.Aim = aim;
        if (d < arriveRadius) { s.Input.Throttle = 0; s.Input.Boost = false; return; }

        float brake = s.MainAccel * Defs.ReverseThrustRatio * 0.75f;
        float stopSpeed = MathF.Sqrt(2 * brake * MathF.Max(0, d - arriveRadius));
        var aimDir = Vector2.Normalize(aim - s.Pos + new Vector2(1e-4f, 0));
        float facing = Vector2.Dot(s.Forward, aimDir);
        float want = MathF.Min(s.Stats.MaxSpeed, stopSpeed) * Math.Clamp(facing, 0.15f, 1f);
        s.Input.Throttle = want / s.Stats.MaxSpeed;
        s.Input.Boost = boost && d > 150 && facing > 0.95f && s.Heat < s.Stats.HeatCapacity * 0.5f;
    }

    /// <summary>Follows a route gate by gate. Returns true while still travelling (do nothing else this tick).</summary>
    protected bool Travel(World w, Ship s, List<int> route, bool boost = false)
    {
        if (route == null || route.Count == 0) return false;
        if (route[0] == s.SystemId) { route.RemoveAt(0); return route.Count > 0; }
        var gate = w.Galaxy.GateTo(s.SystemId, route[0]);
        if (Vector2.Distance(s.Pos, gate.Position) < Defs.GateRange * 0.7f)
        {
            route.RemoveAt(0);
            w.JumpShip(s, gate);
            return true;
        }
        FlyTo(w, s, gate.Position, 4f, boost);
        return true;
    }

    List<int> _homeRoute;

    /// <summary>Flies back to a home station (and docks) or to a hideout point (and disappears into it).</summary>
    protected void ReturnHome(World w, Ship s, int systemId, int stationId, Vector2 point, bool boost = false)
    {
        if (s.SystemId != systemId)
        {
            _homeRoute ??= w.Galaxy.Route(s.SystemId, systemId);
            if (!Travel(w, s, _homeRoute, boost)) _homeRoute = null;
            return;
        }
        if (stationId >= 0)
        {
            var st = w.Galaxy.StationById(stationId);
            FlyTo(w, s, st.Position, 4f, boost);
            if (Vector2.Distance(s.Pos, st.Position) < Defs.DockRange * 0.8f) w.ShipDocks(s, st);
        }
        else
        {
            FlyTo(w, s, point, 6f, boost);
            if (Vector2.Distance(s.Pos, point) < 14f) w.ShipToLair(s);
        }
    }

    /// <summary>If a station or asteroid sits on the path to the goal, aim past its edge instead.</summary>
    protected static Vector2 AvoidObstacles(World w, Ship s, Vector2 goal)
    {
        var def = w.Galaxy.Systems[s.SystemId];
        var to = goal - s.Pos;
        float dist = to.Length();
        if (dist < 1f) return goal;
        var dir = to / dist;
        float look = MathF.Min(dist, 30f + s.Vel.Length() * 2.5f);
        float shipR = s.Fitting.Hull.Radius;

        float bestAlong = float.MaxValue;
        Vector2 detour = goal;
        void Check(Vector2 c, float r)
        {
            float clear = r + shipR + 3f;
            if (Vector2.Distance(c, goal) < clear) return;          // the goal itself (e.g. the destination station)
            var rel = c - s.Pos;
            float along = Vector2.Dot(rel, dir);
            if (along < -clear || along > look) return;
            var perp = rel - dir * along;
            float off = perp.Length();
            if (off >= clear || along >= bestAlong) return;
            bestAlong = along;
            // Pass on whichever side of the obstacle the ship is already on.
            var side = off > 1e-3f ? -perp / off : new Vector2(-dir.Y, dir.X);
            detour = c + side * (clear + 4f);
        }
        foreach (var st in def.Stations) Check(st.Position, Defs.StationCollisionRadius);
        foreach (var rock in def.Rocks) Check(rock.Pos, rock.Radius);
        return detour;
    }

    /// <summary>Close to fighting range, circle the target with the strafe thrusters and shoot when the nose is on it.</summary>
    protected static void Attack(Ship s, Ship t, float dt, float orbitDir)
    {
        float range = 80f;
        float projSpeed = 170f;
        foreach (var m in s.Fitting.Installed)
            if (m.Slot == SlotType.Weapon) { range = MathF.Min(range, m.Range); projSpeed = m.ProjectileSpeed; }

        var to = t.Pos - s.Pos;
        float d = to.Length();
        float ideal = range * 0.55f;
        s.Input.Aim = Combat.LeadPoint(s.Pos, t.Pos, t.Vel - s.Vel * 0.6f, projSpeed);
        float targetSpeed = t.Vel.Length() / s.Stats.MaxSpeed;
        if (d > ideal * 1.3f) { s.Input.Throttle = 1f; s.Input.Strafe = orbitDir * 0.25f; }
        else if (d < ideal * 0.6f) { s.Input.Throttle = Defs.MinThrottle; s.Input.Strafe = orbitDir; }
        else { s.Input.Throttle = Math.Clamp(targetSpeed, 0.2f, 0.7f); s.Input.Strafe = orbitDir * 0.8f; }

        var aimDir = s.Input.Aim - s.Pos;
        float angErr = MathF.Abs(Combat.WrapAngle(MathF.Atan2(aimDir.Y, aimDir.X) - s.Heading));
        bool hot = s.Heat > s.Stats.HeatCapacity * 0.85f;
        s.Input.Fire = d < range * 0.95f && angErr < 0.18f && !hot;
        s.Input.Boost = d > range * 1.4f && angErr < 0.3f && s.Heat < s.Stats.HeatCapacity * 0.4f;
    }
}

/// <summary>Carries goods along a route of gates to a destination station, then sells them there.</summary>
public sealed class TraderAi : AiBrain
{
    public int DestStationId;
    public List<int> Route = new();   // systems still to enter
    public float PanicTimer;

    public override void Think(World w, Ship s, float dt)
    {
        if (s.LastAttackerShipId >= 0) { PanicTimer = 6f; s.LastAttackerShipId = -1; }
        if (PanicTimer > 0) PanicTimer -= dt;

        if (Travel(w, s, Route, boost: PanicTimer > 0)) return;
        var st = w.Galaxy.StationById(DestStationId);
        if (Vector2.Distance(s.Pos, st.Position) < Defs.DockRange * 0.8f)
        {
            w.TraderArrived(s, st);
            return;
        }
        FlyTo(w, s, st.Position, 4f, boost: PanicTimer > 0);
    }
}

/// <summary>Lurks around a home point, attacks anything worth robbing, runs when badly hurt.</summary>
public sealed class PirateAi : AiBrain
{
    public Vector2 Home;
    public Vector2 Wander;
    public float WanderTimer, FleeTimer, ScanTimer;
    public float OrbitDir = 1;
    // A captain's raid: travel out along Route, hunt around Home until RaidEnds, then go back to the lair to repair.
    public List<int> Route = new();
    public float RaidEnds = float.MaxValue;
    public int LairSystemId = -1, LairStationId = -1, EventId = -1;
    public Vector2 Lair;
    public bool Returning;

    public override void Think(World w, Ship s, float dt)
    {
        ScanTimer -= dt;
        bool canGoHome = LairSystemId >= 0;
        if (canGoHome && !Returning && FleeTimer <= 0 && (w.Time > RaidEnds || s.HullHp < s.Stats.HullMax * 0.4f)) { Returning = true; TargetId = -1; }
        if (Returning)
        {
            if (s.LastAttackerShipId >= 0 && FleeTimer <= 0) { FleeTimer = 3f; s.LastAttackerShipId = -1; }
            if (FleeTimer > 0) FleeTimer -= dt;
            ReturnHome(w, s, LairSystemId, LairStationId, Lair, boost: FleeTimer > 0);
            return;
        }
        var target = TargetId >= 0 ? w.Systems[s.SystemId].Get(TargetId) : null;
        if (target == null || target.Dead || Vector2.Distance(target.Pos, Home) > 360) { TargetId = -1; target = null; }

        if (s.HullHp < s.Stats.HullMax * 0.25f && FleeTimer <= 0 && target != null) FleeTimer = 7f;
        if (FleeTimer > 0)
        {
            FleeTimer -= dt;
            var away = target != null ? Vector2.Normalize(s.Pos - target.Pos) : Vector2.UnitX;
            s.Input.Aim = AvoidObstacles(w, s, s.Pos + away * 60);
            s.Input.Throttle = 1f;
            s.Input.Strafe = 0;
            s.Input.Boost = true;
            s.Input.Fire = false;
            return;
        }

        if (target == null && Travel(w, s, Route)) return;

        if (target == null && ScanTimer <= 0)
        {
            ScanTimer = 0.7f;
            target = w.FindNearestHostile(s, 130f);
            TargetId = target?.Id ?? -1;
            if (target != null) OrbitDir = (s.Id % 2 == 0) ? 1 : -1;
        }

        if (target != null) { Attack(s, target, dt, OrbitDir); return; }

        WanderTimer -= dt;
        if (WanderTimer <= 0 || Vector2.Distance(s.Pos, Wander) < 10)
        {
            WanderTimer = 12f;
            float a = (s.Id * 2.39996f + w.Time * 0.37f) % MathF.Tau;
            Wander = Home + new Vector2(MathF.Cos(a), MathF.Sin(a)) * 70f;
        }
        FlyTo(w, s, Wander, 6f);
    }
}

/// <summary>Patrols between stations and gates, engaging pirates and wanted criminals.</summary>
public sealed class PatrolAi : AiBrain
{
    public int WaypointIndex;
    public float ScanTimer;
    public int HomeStationId = -1;
    public float DutyEnds = float.MaxValue;   // after a tour of duty the crew docks to rest

    public override void Think(World w, Ship s, float dt)
    {
        ScanTimer -= dt;
        var target = TargetId >= 0 ? w.Systems[s.SystemId].Get(TargetId) : null;
        if (target == null || target.Dead || !w.IsHostile(s, target)) { TargetId = -1; target = null; }
        if (ScanTimer <= 0)
        {
            ScanTimer = 0.6f;
            var t = w.FindNearestHostile(s, 170f);
            if (t != null) { TargetId = t.Id; target = t; }
        }
        if (target != null) { Attack(s, target, dt, s.Id % 2 == 0 ? 1 : -1); return; }

        if (HomeStationId >= 0 && w.Time > DutyEnds)
        {
            var home = w.Galaxy.StationById(HomeStationId);
            ReturnHome(w, s, home.SystemId, HomeStationId, home.Position);
            return;
        }

        var sys = w.Galaxy.Systems[s.SystemId];
        int n = sys.Stations.Count + sys.Gates.Count;
        int idx = WaypointIndex % n;
        var wp = idx < sys.Stations.Count ? sys.Stations[idx].Position + new Vector2(30, 0) : sys.Gates[idx - sys.Stations.Count].Position * 0.85f;
        if (Vector2.Distance(s.Pos, wp) < 15) WaypointIndex++;
        FlyTo(w, s, wp, 8f);
    }
}

/// <summary>
/// A bounty hunter on a contract: travels to the hunting ground, goes after the named quarry (or any pirate there),
/// and heads home when the contract is done, voided, out of time, or the ship is too badly hurt.
/// </summary>
public sealed class HunterAi : AiBrain
{
    public int JobId = -1, QuarryId = -1, HuntSystemId, HomeStationId;
    public List<int> Route = new();
    public float GiveUpAt, ScanTimer, LoiterTimer;
    public Vector2 Loiter;
    public bool Returning;

    public override void Think(World w, Ship s, float dt)
    {
        if (!Returning && (w.Time > GiveUpAt || !w.NpcJobLive(JobId) || s.HullHp < s.Stats.HullMax * 0.35f)) { Returning = true; TargetId = -1; }
        if (Returning)
        {
            var home = w.Galaxy.StationById(HomeStationId);
            ReturnHome(w, s, home.SystemId, HomeStationId, home.Position, boost: s.HullHp < s.Stats.HullMax * 0.35f);
            return;
        }
        if (Travel(w, s, Route)) return;
        if (s.SystemId != HuntSystemId) { Route = w.Galaxy.Route(s.SystemId, HuntSystemId); return; }

        var target = TargetId >= 0 ? w.Systems[s.SystemId].Get(TargetId) : null;
        if (target == null || target.Dead || !w.IsHostile(s, target)) { TargetId = -1; target = null; }
        ScanTimer -= dt;
        if (ScanTimer <= 0)
        {
            ScanTimer = 0.6f;
            var quarry = QuarryId >= 0 ? w.CaptainById(QuarryId) : null;
            var qs = quarry != null && quarry.State == CaptainState.Flying ? w.Systems[s.SystemId].Get(quarry.ShipId) : null;
            var t = qs != null && qs.WarpInTimer <= 0 ? qs : w.FindNearestHostile(s, 220f);
            if (t != null) { TargetId = t.Id; target = t; }
        }
        if (target != null) { Attack(s, target, dt, s.Id % 2 == 0 ? 1 : -1); return; }

        // Nobody in sight: sweep the places pirates hide.
        LoiterTimer -= dt;
        if (LoiterTimer <= 0 || Vector2.Distance(s.Pos, Loiter) < 15)
        {
            LoiterTimer = 20f;
            var sys = w.Galaxy.Systems[s.SystemId];
            var quarry = QuarryId >= 0 ? w.CaptainById(QuarryId) : null;
            if (quarry != null && quarry.HomeSystemId == s.SystemId && (s.Id + (int)w.Time) % 2 == 0) Loiter = w.LairPoint(quarry) + new Vector2(30, 0);
            else if (sys.Asteroids.Count > 0) Loiter = sys.Asteroids[(int)(w.Time / 20) % sys.Asteroids.Count].Center + new Vector2(0, 40);
            else Loiter = sys.Gates.Count > 0 ? sys.Gates[0].Position * 0.7f : Vector2.Zero;
        }
        FlyTo(w, s, Loiter, 8f);
    }
}
