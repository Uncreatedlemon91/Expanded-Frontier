using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace ExpandedFrontier.Sim;

public enum CommandType : byte
{
    Interact = 0, Undock = 1, Buy = 2, Sell = 3, BuyHull = 4, BuyModule = 5, SellModule = 6,
    Repair = 7, AcceptJob = 8, AbandonJob = 9, Respawn = 10,
}

public struct Command
{
    public CommandType Type;
    public string Arg;
    public int A;
    public int B;
    public Command(CommandType t, string arg = null, int a = 0, int b = 0) { Type = t; Arg = arg; A = a; B = b; }
}

/// <summary>
/// The authoritative game state. Runs only on the host (or a dedicated server); clients receive snapshots.
/// Plain C#, no engine types, so it can run headless and in unit tests.
/// </summary>
public sealed class World
{
    public const float FixedDt = 1f / 30f;
    const float AttackMemory = 15f;

    public Galaxy Galaxy;
    public Economy Economy;
    public Dictionary<int, SystemState> Systems = new();
    public Dictionary<int, Player> Players = new();
    public Dictionary<int, List<Job>> StationJobs = new();
    public float Time;
    public long Tick;
    public int NextShipId = 1, NextProjectileId = 1, NextJobId = 1, NextPlayerId = 1;
    public Rng Rng;
    public bool SpawnNpcs = true;

    float _spawnTimer, _jobTimer, _scanTimer;

    public float Day => Time / Defs.DayLength;
    public int StartStationId => Galaxy.Systems[0].Stations[0].Id;

    public static World Create(ulong seed)
    {
        var w = new World { Galaxy = Galaxy.Generate(seed), Rng = new Rng(seed * 31 + 7) };
        w.Economy = Economy.Create(w.Galaxy);
        foreach (var s in w.Galaxy.Systems) w.Systems[s.Id] = new SystemState { SystemId = s.Id };
        foreach (var st in w.Galaxy.Stations) w.StationJobs[st.Id] = new List<Job>();
        w.RefreshJobs();
        return w;
    }

    // ------------------------------------------------------------------ Simulation step

    public void Step(float dt)
    {
        Time += dt;
        Tick++;
        Economy.Step(Galaxy, dt);

        foreach (var sys in Systems.Values)
        {
            foreach (var s in sys.Ships.ToArray()) s.Ai?.Update(this, s, dt);
            foreach (var s in sys.Ships.ToArray()) if (!s.Dead) Combat.StepShip(this, s, dt);
            Combat.Collide(this, sys);
            Combat.StepProjectiles(this, sys, dt);
            sys.Ships.RemoveAll(s => s.Dead);
            foreach (var id in sys.ShipById.Where(kv => kv.Value.Dead).Select(kv => kv.Key).ToList()) sys.ShipById.Remove(id);
        }

        foreach (var p in Players.Values)
        {
            foreach (var k in p.Wanted.Keys.ToList())
            {
                p.Wanted[k] -= dt;
                if (p.Wanted[k] <= 0) { p.Wanted.Remove(k); p.Message($"You are no longer wanted in {Galaxy.Systems[k].Name}."); }
            }
            if (p.Dead)
            {
                p.RespawnTimer -= dt;
                if (p.RespawnTimer <= 0) Respawn(p);
            }
        }

        _spawnTimer -= dt;
        if (_spawnTimer <= 0) { _spawnTimer = 4f; if (SpawnNpcs) SpawnNpcsTick(); }

        _jobTimer -= dt;
        if (_jobTimer <= 0) { _jobTimer = Defs.DayLength; RefreshJobs(); CheckJobDeadlines(); }

        _scanTimer -= dt;
        if (_scanTimer <= 0) { _scanTimer = 2f; ContrabandScans(); }
    }

    // ------------------------------------------------------------------ Hostility & damage

    public bool IsHostile(Ship a, Ship b)
    {
        if (a == b || a.Dead || b.Dead) return false;
        if (a.Faction == Faction.Pirate) return b.Faction != Faction.Pirate;
        if (b.Faction == Faction.Pirate) return true;
        if (a.RecentAttackers.TryGetValue(b.Id, out var t) && Time - t < AttackMemory) return true;
        if (a.Faction == Faction.Patrol && b.IsPlayer && Players.TryGetValue(b.PlayerId, out var p) && p.IsWanted(a.SystemId)) return true;
        return false;
    }

    public Ship FindNearestHostile(Ship s, float range)
    {
        Ship best = null;
        float bestD = range * range;
        foreach (var o in Systems[s.SystemId].Ships)
        {
            if (o.WarpInTimer > 0 || !IsHostile(s, o)) continue;
            float d = Vector2.DistanceSquared(s.Pos, o.Pos);
            if (d < bestD) { bestD = d; best = o; }
        }
        return best;
    }

    public void ApplyDamage(Ship victim, float damage, DamageType type, int attackerShipId, Vector2 at, byte weapon = 0)
    {
        var sys = Systems[victim.SystemId];
        var attacker = sys.Get(attackerShipId);
        if (attacker != null)
        {
            bool legit = IsHostile(attacker, victim);
            victim.RecentAttackers[attacker.Id] = Time;
            victim.LastAttackerShipId = attacker.Id;
            if (attacker.IsPlayer && !legit) CommitCrime(attacker, victim, kill: false);
        }

        float dmg = damage;
        if (victim.Shield > 0)
        {
            float sMult = Defs.DamageMultiplier(type, true);
            float absorbed = MathF.Min(victim.Shield, dmg * sMult);
            victim.Shield -= absorbed;
            dmg -= absorbed / sMult;
            sys.Events.Add(new SimEvent { Kind = SimEventKind.HitShield, Pos = at, ShipId = victim.Id, Size = 1, Weapon = weapon });
        }
        if (dmg > 0.01f)
        {
            victim.HullHp -= dmg * Defs.DamageMultiplier(type, false);
            sys.Events.Add(new SimEvent { Kind = SimEventKind.HitHull, Pos = at, ShipId = victim.Id, Size = 1, Weapon = weapon });
        }
        victim.ShieldCooldown = victim.Stats.ShieldDelay;

        if (victim.HullHp <= 0 && !victim.Dead) DestroyShip(victim, attacker);
    }

    void CommitCrime(Ship attacker, Ship victim, bool kill)
    {
        var sec = Galaxy.Systems[attacker.SystemId].Security;
        if (sec == Security.Lawless) return;
        var p = Players[attacker.PlayerId];
        bool wasWanted = p.IsWanted(attacker.SystemId);
        p.Wanted[attacker.SystemId] = sec == Security.Core ? 120f : 60f;
        if (!wasWanted)
        {
            p.Bounty += sec == Security.Core ? 400 : 200;
            p.Message($"Crime reported! You are WANTED in {Galaxy.Systems[attacker.SystemId].Name}. Patrols will engage.");
        }
        if (kill) p.Bounty += 800;
    }

    void DestroyShip(Ship victim, Ship killer)
    {
        bool legit = killer != null && IsHostile(killer, victim);
        victim.Dead = true;
        var sys = Systems[victim.SystemId];
        sys.Events.Add(new SimEvent { Kind = SimEventKind.Explosion, Pos = victim.Pos, ShipId = victim.Id, Size = victim.Fitting.Hull.Radius });

        Player killerPlayer = killer != null && killer.IsPlayer ? Players[killer.PlayerId] : null;

        if (killerPlayer != null)
        {
            if (!legit) CommitCrime(killer, victim, kill: true);
            int bounty = victim.IsPlayer ? Players[victim.PlayerId].Bounty : victim.Bounty;
            if (bounty > 0)
            {
                killerPlayer.Credits += bounty;
                killerPlayer.Message($"Bounty collected: {bounty} cr for destroying {victim.Name}.");
            }
            killerPlayer.Kills++;
            if (victim.Faction == Faction.Pirate)
            {
                foreach (var job in killerPlayer.Jobs.Where(j => j.Kind == JobKind.Bounty && j.TargetSystemId == victim.SystemId).ToList())
                {
                    job.Progress++;
                    if (job.Progress >= job.Amount)
                    {
                        killerPlayer.Credits += job.Reward;
                        killerPlayer.Jobs.Remove(job);
                        killerPlayer.Message($"Job complete: {job.Title}. Paid {job.Reward} cr.");
                    }
                    else killerPlayer.Message($"Bounty job progress: {job.Progress}/{job.Amount}.");
                }
            }
        }

        if (victim.IsPlayer)
        {
            var vp = Players[victim.PlayerId];
            vp.Dead = true;
            vp.Deaths++;
            vp.RespawnTimer = 5f;
            vp.Bounty = 0;
            vp.Wanted.Clear();
            foreach (var job in vp.Jobs.Where(j => j.Kind == JobKind.Delivery).ToList())
            {
                vp.Jobs.Remove(job);
                vp.Message($"Job failed: {job.Title} (cargo lost).");
            }
            vp.Message(killer != null ? $"Your ship was destroyed by {killer.Name}." : "Your ship was destroyed.");
        }
    }

    // ------------------------------------------------------------------ Movement between places

    public void JumpShip(Ship s, Gate gate)
    {
        var from = Systems[s.SystemId];
        from.Events.Add(new SimEvent { Kind = SimEventKind.JumpOut, Pos = s.Pos, ShipId = s.Id, Size = s.Fitting.Hull.Radius });
        from.Remove(s);
        var arrival = Galaxy.GateTo(gate.TargetSystemId, gate.SystemId);
        var inward = -Vector2.Normalize(arrival.Position);
        s.Pos = arrival.Position + inward * 20f + Rng.InCircle(6f);
        s.Vel = inward * s.Stats.MaxSpeed * 0.5f;
        s.Heading = MathF.Atan2(inward.Y, inward.X);
        s.WarpInTimer = 1.2f;
        s.Input = default;
        s.Input.Aim = s.Pos + inward * 10;
        s.RecentAttackers.Clear();
        var to = Systems[gate.TargetSystemId];
        to.Add(s);
        to.Events.Add(new SimEvent { Kind = SimEventKind.JumpIn, Pos = s.Pos, ShipId = s.Id, Size = s.Fitting.Hull.Radius });
        if (s.IsPlayer)
        {
            var p = Players[s.PlayerId];
            var sysDef = Galaxy.Systems[gate.TargetSystemId];
            p.Message($"Jumped to {sysDef.Name} ({sysDef.Security} space).");
        }
    }

    public void TraderArrived(Ship s, Station st)
    {
        var m = Economy.Markets[st.Id];
        foreach (var (good, n) in s.Cargo) m.Give(good, n);
        s.Cargo.Clear();
        Systems[s.SystemId].Events.Add(new SimEvent { Kind = SimEventKind.Dock, Pos = s.Pos, ShipId = s.Id, Size = s.Fitting.Hull.Radius });
        s.Dead = true;   // leaves the simulation by docking
    }

    // ------------------------------------------------------------------ Players

    public Player AddPlayer(string name)
    {
        var p = new Player { Id = NextPlayerId++, Name = name, HomeStationId = StartStationId };
        p.Ship = NewShip(Defs.StartingHull, Faction.Player, name);
        p.Ship.PlayerId = p.Id;
        p.Ship.SystemId = Galaxy.StationById(p.HomeStationId).SystemId;
        p.DockedStationId = p.HomeStationId;
        Players[p.Id] = p;
        p.Message($"Welcome, Captain {name}. You are docked at {Galaxy.StationById(p.HomeStationId).Name}.");
        return p;
    }

    public void SetConnected(int playerId, bool connected)
    {
        if (!Players.TryGetValue(playerId, out var p)) return;
        p.Connected = connected;
        // MVP: a disconnected captain's ship leaves space (GDD officer stewardship comes in a later milestone).
        if (!connected && !p.IsDocked && !p.Dead)
        {
            Systems[p.Ship.SystemId].Remove(p.Ship);
            p.DockedStationId = p.HomeStationId;
            p.Ship.SystemId = Galaxy.StationById(p.HomeStationId).SystemId;
        }
    }

    public void SetInput(int playerId, ShipInput input)
    {
        if (Players.TryGetValue(playerId, out var p) && !p.IsDocked && !p.Dead) p.Ship.Input = input;
    }

    public Ship NewShip(string hullId, Faction faction, string name)
    {
        var s = new Ship { Id = NextShipId++, Faction = faction, Name = name };
        s.ApplyFitting(Fitting.Default(hullId), refill: true);
        return s;
    }

    void Respawn(Player p)
    {
        p.Dead = false;
        p.Ship = NewShip(Defs.StartingHull, Faction.Player, p.Name);
        p.Ship.PlayerId = p.Id;
        p.Ship.SystemId = Galaxy.StationById(p.HomeStationId).SystemId;
        p.DockedStationId = p.HomeStationId;
        p.Message($"Insurance provided a replacement Sparrow at {Galaxy.StationById(p.HomeStationId).Name}.");
    }

    void Undock(Player p)
    {
        var st = Galaxy.StationById(p.DockedStationId);
        var s = p.Ship;
        var dir = Vector2.Normalize(st.Position + new Vector2(0.001f, 0));
        s.Pos = st.Position + dir * 14f;
        s.Vel = dir * 10f;
        s.Heading = MathF.Atan2(dir.Y, dir.X);
        s.Input = default;
        s.Input.Aim = s.Pos + dir * 10;
        s.WarpInTimer = 2.5f;   // brief launch protection so a camped station can still be escaped
        s.Dead = false;
        p.DockedStationId = -1;
        Systems[st.SystemId].Add(s);
        Systems[st.SystemId].Events.Add(new SimEvent { Kind = SimEventKind.Undock, Pos = s.Pos, ShipId = s.Id, Size = s.Fitting.Hull.Radius });
    }

    void Dock(Player p, Station st)
    {
        var sys = Galaxy.Systems[st.SystemId];
        if (st.TypeId != "den" && p.IsWanted(st.SystemId))
        {
            p.Message($"{st.Name} denies docking: you are wanted in {sys.Name}.");
            return;
        }
        var s = p.Ship;
        Systems[st.SystemId].Events.Add(new SimEvent { Kind = SimEventKind.Dock, Pos = s.Pos, ShipId = s.Id, Size = s.Fitting.Hull.Radius });
        Systems[st.SystemId].Remove(s);
        s.Vel = Vector2.Zero;
        s.Input = default;
        p.DockedStationId = st.Id;
        if (st.TypeId != "den") p.HomeStationId = st.Id;
        p.Message($"Docked at {st.Name}.");

        foreach (var job in p.Jobs.Where(j => j.Kind == JobKind.Delivery && j.TargetStationId == st.Id).ToList())
        {
            if (s.Cargo.GetValueOrDefault("parcel") < job.Amount) continue;
            s.RemoveCargo("parcel", job.Amount);
            p.Credits += job.Reward;
            p.Jobs.Remove(job);
            p.Message($"Delivery complete: {job.Title}. Paid {job.Reward} cr.");
        }
    }

    // ------------------------------------------------------------------ Commands

    /// <summary>Applies a player's request. All validation happens here, on the host.</summary>
    public void HandleCommand(int playerId, Command c)
    {
        if (!Players.TryGetValue(playerId, out var p)) return;
        if (p.Dead) { if (c.Type == CommandType.Respawn) { p.RespawnTimer = 0; } return; }

        switch (c.Type)
        {
            case CommandType.Interact:
                if (p.IsDocked) return;
                var s = p.Ship;
                var sys = Galaxy.Systems[s.SystemId];
                var st = sys.Stations.FirstOrDefault(x => Vector2.Distance(x.Position, s.Pos) < Defs.DockRange);
                if (st != null)
                {
                    if (s.Vel.Length() > Defs.DockMaxSpeed) { p.Message($"Too fast to dock: slow below {Defs.DockMaxSpeed:0} (you are at {s.Vel.Length():0})."); return; }
                    Dock(p, st);
                    return;
                }
                var gate = sys.Gates.FirstOrDefault(x => Vector2.Distance(x.Position, s.Pos) < Defs.GateRange);
                if (gate != null) { JumpShip(s, gate); return; }
                p.Message("Nothing in range to dock with or jump through.");
                return;
            case CommandType.Undock:
                if (p.IsDocked) Undock(p);
                return;
        }

        if (!p.IsDocked) { p.Message("You must be docked to do that."); return; }
        var station = Galaxy.StationById(p.DockedStationId);
        var market = Economy.Markets[station.Id];
        var ship = p.Ship;

        switch (c.Type)
        {
            case CommandType.Buy:
            {
                if (!market.Trades(c.Arg)) { p.Message("Not sold here."); return; }
                int price = market.BuyPrice(c.Arg);
                int n = Math.Min(c.A, Math.Min(ship.CargoFree, (int)market.Stock[c.Arg]));
                if (price > 0) n = Math.Min(n, p.Credits / price);
                if (n <= 0) { p.Message("Cannot buy: check credits, cargo space and stock."); return; }
                // Buy one at a time so the price moves with the stock.
                int total = 0;
                for (int i = 0; i < n; i++)
                {
                    int unit = market.BuyPrice(c.Arg);
                    if (p.Credits < unit) break;
                    p.Credits -= unit; total += unit;
                    market.Take(c.Arg, 1);
                    ship.AddCargo(c.Arg, 1);
                }
                p.Message($"Bought {n} {Defs.GoodById[c.Arg].Name} for {total} cr.");
                return;
            }
            case CommandType.Sell:
            {
                if (!market.Trades(c.Arg)) { p.Message("No buyer for that here."); return; }
                int n = Math.Min(c.A, ship.Cargo.GetValueOrDefault(c.Arg));
                if (n <= 0) return;
                int total = 0;
                for (int i = 0; i < n; i++)
                {
                    total += market.SellPrice(c.Arg);
                    market.Give(c.Arg, 1);
                }
                ship.RemoveCargo(c.Arg, n);
                p.Credits += total;
                p.Message($"Sold {n} {Defs.GoodById[c.Arg].Name} for {total} cr.");
                return;
            }
            case CommandType.BuyHull:
            {
                if (!station.Type.HullsSold.Contains(c.Arg)) { p.Message("That hull is not sold here."); return; }
                var hull = Defs.HullById[c.Arg];
                int tradeIn = TradeInValue(ship.Fitting);
                int cost = hull.Price - tradeIn;
                if (p.Credits < cost) { p.Message($"You need {cost} cr (after {tradeIn} cr trade-in)."); return; }
                var newFit = Fitting.Default(c.Arg);
                if (ShipStats.Compute(newFit).Cargo < ship.CargoUsed) { p.Message("Sell some cargo first: it will not fit the new hull."); return; }
                p.Credits -= cost;
                var cargo = ship.Cargo;
                ship.ApplyFitting(newFit, refill: true);
                ship.Cargo = cargo;
                p.Message($"Purchased {hull.Name} for {cost} cr (trade-in {tradeIn} cr).");
                return;
            }
            case CommandType.BuyModule:
            {
                if (!station.Type.ModulesSold.Contains(c.Arg)) { p.Message("That module is not sold here."); return; }
                var why = ship.Fitting.CanFit(c.A, c.Arg);
                if (why != null) { p.Message(why); return; }
                var m = Defs.ModuleById[c.Arg];
                var old = ship.Fitting.Modules[c.A];
                int refund = old != null ? Defs.ModuleById[old].Price / 2 : 0;
                int cost = m.Price - refund;
                if (p.Credits < cost) { p.Message($"You need {cost} cr."); return; }
                var f = ship.Fitting.Clone();
                f.Modules[c.A] = c.Arg;
                if (ShipStats.Compute(f).Cargo < ship.CargoUsed) { p.Message("Not enough cargo space after the change."); return; }
                p.Credits -= cost;
                ship.ApplyFitting(f, refill: false);
                p.Message($"Installed {m.Name}{(old != null ? $", sold {Defs.ModuleById[old].Name}" : "")} ({cost} cr).");
                return;
            }
            case CommandType.SellModule:
            {
                if (c.A < 0 || c.A >= ship.Fitting.Modules.Length || ship.Fitting.Modules[c.A] == null) return;
                var m = Defs.ModuleById[ship.Fitting.Modules[c.A]];
                var f = ship.Fitting.Clone();
                f.Modules[c.A] = null;
                var stats = ShipStats.Compute(f);
                if (stats.PowerDraw > stats.PowerOutput) { p.Message("Removing that would leave the ship without enough power."); return; }
                if (stats.Cargo < ship.CargoUsed) { p.Message("Not enough cargo space after removing that."); return; }
                ship.ApplyFitting(f, refill: false);
                p.Credits += m.Price / 2;
                p.Message($"Sold {m.Name} for {m.Price / 2} cr.");
                return;
            }
            case CommandType.Repair:
            {
                float missing = ship.Stats.HullMax - ship.HullHp;
                int cost = (int)MathF.Ceiling(missing * 3);
                if (cost <= 0) { p.Message("Hull is already at full strength."); return; }
                if (p.Credits < cost) { p.Message($"Repairs cost {cost} cr."); return; }
                p.Credits -= cost;
                ship.HullHp = ship.Stats.HullMax;
                ship.Shield = ship.Stats.ShieldMax;
                p.Message($"Repaired for {cost} cr.");
                return;
            }
            case CommandType.AcceptJob:
            {
                var list = StationJobs[station.Id];
                var job = list.FirstOrDefault(j => j.Id == c.A);
                if (job == null) { p.Message("That job is no longer available."); return; }
                if (p.Jobs.Count >= 5) { p.Message("You already have 5 active jobs."); return; }
                if (job.Kind == JobKind.Delivery)
                {
                    if (ship.CargoFree < job.Amount) { p.Message($"You need {job.Amount} free cargo space."); return; }
                    ship.AddCargo("parcel", job.Amount);
                }
                list.Remove(job);
                p.Jobs.Add(job);
                p.Message($"Accepted: {job.Title}");
                return;
            }
            case CommandType.AbandonJob:
            {
                var job = p.Jobs.FirstOrDefault(j => j.Id == c.A);
                if (job == null) return;
                if (job.Kind == JobKind.Delivery) ship.RemoveCargo("parcel", job.Amount);
                p.Jobs.Remove(job);
                p.Message($"Abandoned: {job.Title}");
                return;
            }
        }
    }

    public static int TradeInValue(Fitting f) => f.Hull.Price / 2 + f.Installed.Sum(m => m.Price / 2);

    // ------------------------------------------------------------------ Jobs

    void RefreshJobs()
    {
        foreach (var st in Galaxy.Stations)
        {
            var list = StationJobs[st.Id];
            list.RemoveAll(j => j.DeadlineDay - Day < 1.5f);
            while (list.Count < 4) list.Add(MakeJob(st));
        }
    }

    Job MakeJob(Station st)
    {
        var job = new Job { Id = NextJobId++, OriginStationId = st.Id };
        var nearSystems = Galaxy.Systems.Where(s => Galaxy.Route(st.SystemId, s.Id).Count <= 2).ToList();
        var bountySystems = nearSystems.Where(s => s.Security != Security.Core).ToList();
        if (bountySystems.Count > 0 && Rng.Chance(0.4f))
        {
            var target = Rng.Pick(bountySystems);
            job.Kind = JobKind.Bounty;
            job.TargetSystemId = target.Id;
            job.Amount = Rng.Range(2, 6);
            job.Reward = 450 * job.Amount + (target.Security == Security.Lawless ? 600 : 0);
            job.DeadlineDay = Day + 5;
            job.Title = $"Destroy {job.Amount} pirates in {target.Name}";
        }
        else
        {
            var dests = Galaxy.Stations.Where(x => x.Id != st.Id && nearSystems.Any(s => s.Id == x.SystemId)).ToList();
            var dest = Rng.Pick(dests);
            int jumps = Galaxy.Route(st.SystemId, dest.SystemId).Count;
            job.Kind = JobKind.Delivery;
            job.TargetStationId = dest.Id;
            job.Amount = Rng.Range(3, 11);
            job.Reward = 220 + 260 * jumps + job.Amount * 20 + (Galaxy.Systems[dest.SystemId].Security == Security.Lawless ? 500 : 0);
            job.DeadlineDay = Day + 3 + jumps * 2;
            job.Title = $"Deliver {job.Amount} parcels to {dest.Name} ({Galaxy.Systems[dest.SystemId].Name})";
        }
        return job;
    }

    void CheckJobDeadlines()
    {
        foreach (var p in Players.Values)
            foreach (var job in p.Jobs.Where(j => j.DeadlineDay < Day).ToList())
            {
                p.Jobs.Remove(job);
                if (job.Kind == JobKind.Delivery) p.Ship.RemoveCargo("parcel", job.Amount);
                p.Message($"Job expired: {job.Title}");
            }
    }

    // ------------------------------------------------------------------ Law: contraband scans

    void ContrabandScans()
    {
        foreach (var sys in Systems.Values)
        {
            var sec = Galaxy.Systems[sys.SystemId].Security;
            if (sec == Security.Lawless) continue;
            foreach (var ship in sys.Ships)
            {
                if (!ship.IsPlayer || ship.Cargo.GetValueOrDefault("stims") <= 0) continue;
                if (ship.ScanCooldown > Time) continue;
                bool patrolNear = sys.Ships.Any(o => o.Faction == Faction.Patrol && Vector2.Distance(o.Pos, ship.Pos) < 45f);
                if (!patrolNear) continue;
                ship.ScanCooldown = Time + 60f;
                var p = Players[ship.PlayerId];
                int n = ship.RemoveCargo("stims", 9999);
                int fine = n * Defs.GoodById["stims"].BasePrice / 2;
                if (p.Credits >= fine) { p.Credits -= fine; p.Message($"Patrol scan: {n} Combat Stims confiscated, fined {fine} cr."); }
                else { p.Credits = 0; p.Wanted[sys.SystemId] = 90f; p.Bounty += 300; p.Message("Patrol scan: contraband confiscated. You could not pay the fine and are now WANTED."); }
            }
        }
    }

    // ------------------------------------------------------------------ NPC spawning

    static (int traders, int patrols, int pirates) Population(Security s) => s switch
    {
        Security.Core => (4, 3, 0),
        Security.Border => (3, 2, 3),
        _ => (1, 0, 5),
    };

    void SpawnNpcsTick()
    {
        foreach (var sysDef in Galaxy.Systems)
        {
            var sys = Systems[sysDef.Id];
            var (tWant, cWant, pWant) = Population(sysDef.Security);
            int traders = sys.Ships.Count(s => s.Faction == Faction.Trader);
            int patrols = sys.Ships.Count(s => s.Faction == Faction.Patrol);
            int pirates = sys.Ships.Count(s => s.Faction == Faction.Pirate);
            if (traders < tWant && Rng.Chance(0.5f)) SpawnTrader(sysDef);
            if (patrols < cWant && Rng.Chance(0.35f)) SpawnPatrol(sysDef);
            if (pirates < pWant && Rng.Chance(0.3f)) SpawnPirate(sysDef);
            // Occasional pirate raid into core space.
            if (sysDef.Security == Security.Core && pirates == 0 && Rng.Chance(0.01f)) SpawnPirate(sysDef);
        }
    }

    void SpawnTrader(StarSystem sysDef)
    {
        if (sysDef.Stations.Count == 0) return;
        var origin = Rng.Pick(sysDef.Stations);
        var candidates = Galaxy.Stations.Where(x => x.Id != origin.Id && Galaxy.Route(origin.SystemId, x.SystemId).Count <= 2).ToList();
        if (candidates.Count == 0) return;
        Station best = null; string good = null; float bestProfit = 0;
        for (int i = 0; i < 4; i++)
        {
            var dest = Rng.Pick(candidates);
            var trade = Economy.BestTrade(origin.Id, dest.Id);
            if (trade != null && trade.Value.profitPerUnit > bestProfit) { best = dest; good = trade.Value.good; bestProfit = trade.Value.profitPerUnit; }
        }
        if (best == null) return;

        var s = NewShip("mule", Faction.Trader, $"Freighter {Rng.Pick(new[] { "Ceres", "Odyssey", "Bounty", "Marigold", "Tortoise", "Lantern", "Ardent", "Juniper" })}-{Rng.Range(10, 99)}");
        int amount = (int)Economy.Markets[origin.Id].Take(good, MathF.Min(s.CargoFree, 50));
        s.AddCargo(good, amount);
        s.Ai = new TraderAi { DestStationId = best.Id, Route = Galaxy.Route(origin.SystemId, best.SystemId) };
        var dir = Vector2.Normalize(origin.Position + new Vector2(0.001f, 0));
        s.Pos = origin.Position + dir * 14f + Rng.InCircle(4);
        s.Heading = MathF.Atan2(dir.Y, dir.X);
        s.Bounty = 0;
        Systems[sysDef.Id].Add(s);
        Systems[sysDef.Id].Events.Add(new SimEvent { Kind = SimEventKind.Undock, Pos = s.Pos, ShipId = s.Id, Size = s.Fitting.Hull.Radius });
    }

    void SpawnPatrol(StarSystem sysDef)
    {
        if (sysDef.Stations.Count == 0) return;
        var origin = Rng.Pick(sysDef.Stations);
        var s = NewShip("lancer", Faction.Patrol, $"Patrol {Rng.Pick(new[] { "Vigil", "Aegis", "Warden", "Sentinel", "Lictor" })}-{Rng.Range(1, 30)}");
        s.Ai = new PatrolAi { WaypointIndex = Rng.Next(8) };
        s.Pos = origin.Position + Rng.InCircle(20);
        Systems[sysDef.Id].Add(s);
    }

    void SpawnPirate(StarSystem sysDef)
    {
        bool heavy = sysDef.Security == Security.Lawless && Rng.Chance(0.25f);
        var s = NewShip(heavy ? "corsair" : "wasp", Faction.Pirate,
            $"{Rng.Pick(new[] { "Red", "Grim", "Lucky", "Iron", "Mad", "Silent", "Black" })} {Rng.Pick(new[] { "Jack", "Vex", "Morrigan", "Kestrel", "Hound", "Teodora", "Rook", "Anansi" })}");
        s.Bounty = heavy ? 900 : 300;
        Vector2 home = sysDef.Asteroids.Count > 0 ? Rng.Pick(sysDef.Asteroids).Center : Rng.InCircle(300);
        bool viaGate = Rng.Chance(0.4f) && sysDef.Gates.Count > 0;
        s.Pos = viaGate ? Rng.Pick(sysDef.Gates).Position * 0.92f : home + Rng.InCircle(40);
        s.Ai = new PirateAi { Home = home, Wander = home };
        // Don't spawn on top of a player.
        if (Systems[sysDef.Id].Ships.Any(o => o.IsPlayer && Vector2.Distance(o.Pos, s.Pos) < 120)) return;
        Systems[sysDef.Id].Add(s);
        if (viaGate)
        {
            s.WarpInTimer = 1.2f;
            Systems[sysDef.Id].Events.Add(new SimEvent { Kind = SimEventKind.JumpIn, Pos = s.Pos, ShipId = s.Id, Size = s.Fitting.Hull.Radius });
        }
    }
}
