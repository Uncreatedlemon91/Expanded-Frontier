using System;
using System.Collections.Generic;
using System.Numerics;

namespace ExpandedFrontier.Sim;

/// <summary>NPC pilots fill in ShipInput exactly as a player's controls do.</summary>
public abstract class AiBrain
{
    public int TargetId = -1;
    public abstract void Think(World w, Ship s, float dt);

    protected static void FlyTo(Ship s, Vector2 point, float arriveRadius, bool boost = false)
    {
        var to = point - s.Pos;
        float d = to.Length();
        s.Input.Aim = point;
        s.Input.Fire = false;
        if (d < arriveRadius) { s.Input.Move = Vector2.Zero; s.Input.Boost = false; return; }
        // Slow down near the destination.
        float speedFrac = Math.Clamp(d / (arriveRadius * 4 + 30), 0.25f, 1f);
        s.Input.Move = to / d * speedFrac;
        s.Input.Boost = boost && d > 150 && s.Heat < s.Stats.HeatCapacity * 0.5f;
    }

    /// <summary>Close to fighting range, circle the target and shoot when the nose is on it.</summary>
    protected static void Attack(Ship s, Ship t, float dt, float orbitDir)
    {
        float range = 100f;
        float projSpeed = 170f;
        foreach (var m in s.Fitting.Installed)
            if (m.Slot == SlotType.Weapon) { range = MathF.Min(range, m.Range); projSpeed = m.ProjectileSpeed; }

        var to = t.Pos - s.Pos;
        float d = to.Length();
        var dir = d > 0.01f ? to / d : Vector2.UnitX;
        var tangent = new Vector2(-dir.Y, dir.X) * orbitDir;
        float ideal = range * 0.55f;
        var move = d > ideal * 1.3f ? dir : d < ideal * 0.6f ? -dir * 0.7f + tangent * 0.7f : tangent * 0.9f + dir * 0.2f;
        s.Input.Move = move;
        s.Input.Aim = Combat.LeadPoint(s.Pos, t.Pos, t.Vel - s.Vel * 0.6f, projSpeed);
        var aimDir = s.Input.Aim - s.Pos;
        float angErr = MathF.Abs(Combat.WrapAngle(MathF.Atan2(aimDir.Y, aimDir.X) - s.Heading));
        bool hot = s.Heat > s.Stats.HeatCapacity * 0.85f;
        s.Input.Fire = d < range * 0.95f && angErr < 0.18f && !hot;
        s.Input.Boost = d > range * 1.4f && s.Heat < s.Stats.HeatCapacity * 0.4f;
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

        Vector2 goal;
        if (Route.Count > 0)
        {
            var gate = w.Galaxy.GateTo(s.SystemId, Route[0]);
            goal = gate.Position;
            if (Vector2.Distance(s.Pos, goal) < Defs.GateRange * 0.7f)
            {
                Route.RemoveAt(0);
                w.JumpShip(s, gate);
                return;
            }
        }
        else
        {
            var st = w.Galaxy.StationById(DestStationId);
            goal = st.Position;
            if (Vector2.Distance(s.Pos, goal) < Defs.DockRange * 0.8f)
            {
                w.TraderArrived(s, st);
                return;
            }
        }
        FlyTo(s, goal, 4f, boost: PanicTimer > 0);
    }
}

/// <summary>Lurks around a home point, attacks anything worth robbing, runs when badly hurt.</summary>
public sealed class PirateAi : AiBrain
{
    public Vector2 Home;
    public Vector2 Wander;
    public float WanderTimer, FleeTimer, ScanTimer;
    public float OrbitDir = 1;

    public override void Think(World w, Ship s, float dt)
    {
        ScanTimer -= dt;
        var target = TargetId >= 0 ? w.Systems[s.SystemId].Get(TargetId) : null;
        if (target == null || target.Dead || Vector2.Distance(target.Pos, Home) > 360) { TargetId = -1; target = null; }

        if (s.HullHp < s.Stats.HullMax * 0.25f && FleeTimer <= 0 && target != null) FleeTimer = 7f;
        if (FleeTimer > 0)
        {
            FleeTimer -= dt;
            var away = target != null ? Vector2.Normalize(s.Pos - target.Pos) : Vector2.UnitX;
            s.Input.Move = away;
            s.Input.Aim = s.Pos + away * 10;
            s.Input.Boost = true;
            s.Input.Fire = false;
            return;
        }

        if (target == null && ScanTimer <= 0)
        {
            ScanTimer = 0.7f;
            target = w.FindNearestHostile(s, 170f);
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
        FlyTo(s, Wander, 6f);
    }
}

/// <summary>Patrols between stations and gates, engaging pirates and wanted criminals.</summary>
public sealed class PatrolAi : AiBrain
{
    public int WaypointIndex;
    public float ScanTimer;

    public override void Think(World w, Ship s, float dt)
    {
        ScanTimer -= dt;
        var target = TargetId >= 0 ? w.Systems[s.SystemId].Get(TargetId) : null;
        if (target == null || target.Dead || !w.IsHostile(s, target)) { TargetId = -1; target = null; }
        if (ScanTimer <= 0)
        {
            ScanTimer = 0.6f;
            var t = w.FindNearestHostile(s, 230f);
            if (t != null) { TargetId = t.Id; target = t; }
        }
        if (target != null) { Attack(s, target, dt, s.Id % 2 == 0 ? 1 : -1); return; }

        var sys = w.Galaxy.Systems[s.SystemId];
        int n = sys.Stations.Count + sys.Gates.Count;
        int idx = WaypointIndex % n;
        var wp = idx < sys.Stations.Count ? sys.Stations[idx].Position + new Vector2(30, 0) : sys.Gates[idx - sys.Stations.Count].Position * 0.85f;
        if (Vector2.Distance(s.Pos, wp) < 15) WaypointIndex++;
        FlyTo(s, wp, 8f);
    }
}
