using System.Numerics;
using ExpandedFrontier.Sim;
using Xunit;

public class GalaxyTests
{
    [Fact]
    public void SameSeedGivesSameGalaxy()
    {
        var a = Galaxy.Generate(42);
        var b = Galaxy.Generate(42);
        Assert.Equal(a.Systems.Select(s => s.Name), b.Systems.Select(s => s.Name));
        Assert.Equal(a.Stations.Select(s => s.Position), b.Stations.Select(s => s.Position));
    }

    [Fact]
    public void EverySystemIsReachableAndGatesArePaired()
    {
        var g = Galaxy.Generate(7);
        foreach (var s in g.Systems)
            Assert.True(s.Id == 0 || g.Route(0, s.Id).Count > 0);
        foreach (var gate in g.Gates)
            Assert.NotNull(g.GateTo(gate.TargetSystemId, gate.SystemId));
    }

    [Fact]
    public void EveryTradedGoodHasAProducer()
    {
        var g = Galaxy.Generate(1);
        var produced = g.Stations.SelectMany(s => s.Type.Recipes).SelectMany(r => r.Outputs.Keys).ToHashSet();
        foreach (var st in g.Stations)
            foreach (var good in st.Type.Sells)
                Assert.Contains(good, produced);
    }
}

public class EconomyTests
{
    [Fact]
    public void ScarcityRaisesPrice()
    {
        var w = World.Create(3);
        var m = w.Economy.Markets[0];
        var good = m.Stock.Keys.First();
        m.Stock[good] = m.Target[good] * 2;
        int cheap = m.BuyPrice(good);
        m.Stock[good] = 5;
        Assert.True(m.BuyPrice(good) > cheap);
        Assert.True(m.BuyPrice(good) > m.SellPrice(good));
    }

    [Fact]
    public void ProductionConsumesInputsAndMakesOutputs()
    {
        var w = World.Create(3);
        var refinery = w.Galaxy.Stations.First(s => s.TypeId == "refinery");
        var m = w.Economy.Markets[refinery.Id];
        m.Stock["ore"] = 300; m.Stock["metals"] = 0;
        m.Produce(refinery.Type, 1f);
        Assert.True(m.Stock["metals"] > 5);
        Assert.True(m.Stock["ore"] < 300);
    }

    [Fact]
    public void BuyingThenSellingImmediatelyLosesMoney()
    {
        var w = World.Create(5);
        w.SpawnNpcs = false;
        var p = w.AddPlayer("Tester");
        var good = w.Economy.Markets[p.DockedStationId].Stock.Keys.First();
        int start = p.Credits;
        w.HandleCommand(p.Id, new Command(CommandType.Buy, good, 5));
        Assert.Equal(5, p.Ship.Cargo[good]);
        w.HandleCommand(p.Id, new Command(CommandType.Sell, good, 5));
        Assert.False(p.Ship.Cargo.ContainsKey(good));
        Assert.True(p.Credits < start);
    }
}

public class FittingTests
{
    [Fact]
    public void DefaultFitsAreWithinPowerBudget()
    {
        foreach (var h in Defs.Hulls)
        {
            var s = ShipStats.Compute(Fitting.Default(h.Id));
            Assert.True(s.PowerDraw <= s.PowerOutput, $"{h.Id} draws {s.PowerDraw} > {s.PowerOutput}");
        }
    }

    [Fact]
    public void WrongSlotIsRejected()
    {
        var f = Fitting.Default("sparrow");
        Assert.NotNull(f.CanFit(0, "shield_s"));      // weapon slot
        Assert.NotNull(f.CanFit(0, "heavy_laser"));   // M weapon in S slot
        Assert.Null(f.CanFit(0, "autocannon"));
    }

    [Fact]
    public void OverPowerIsRejected()
    {
        var f = Fitting.Default("sparrow");
        f.Modules[2] = "shield_m";                    // 4 power
        Assert.NotNull(f.CanFit(4, "engine_racer"));  // pushes draw over the compact reactor
    }
}

public class CombatTests
{
    static (World w, Player p) Setup()
    {
        var w = World.Create(11);
        w.SpawnNpcs = false;
        var p = w.AddPlayer("Ace");
        w.HandleCommand(p.Id, new Command(CommandType.Undock));
        // Wait out launch protection (weapons are offline while it lasts).
        for (int i = 0; i < 90; i++) w.Step(World.FixedDt);
        return (w, p);
    }

    [Fact]
    public void ShootingAPirateDamagesAndKillsItAndPaysBounty()
    {
        var (w, p) = Setup();
        var pirate = w.NewShip("wasp", Faction.Pirate, "Target");
        pirate.Bounty = 300;
        pirate.Pos = p.Ship.Pos + new Vector2(40, 0);
        w.Systems[p.Ship.SystemId].Add(pirate);
        int credits = p.Credits;
        for (int i = 0; i < 30 * 20 && !pirate.Dead; i++)
        {
            pirate.Pos = p.Ship.Pos + new Vector2(40, 0);
            pirate.Vel = Vector2.Zero;
            w.SetInput(p.Id, new ShipInput { Aim = pirate.Pos, Fire = true });
            w.Step(World.FixedDt);
        }
        Assert.True(pirate.Dead);
        Assert.Equal(credits + 300, p.Credits);
        Assert.Empty(p.Wanted);
    }

    [Fact]
    public void AttackingATraderInCoreSpaceMakesYouWanted()
    {
        var (w, p) = Setup();
        Assert.Equal(Security.Core, w.Galaxy.Systems[p.Ship.SystemId].Security);
        var trader = w.NewShip("mule", Faction.Trader, "Victim");
        trader.Pos = p.Ship.Pos + new Vector2(30, 0);
        w.Systems[p.Ship.SystemId].Add(trader);
        for (int i = 0; i < 60; i++)
        {
            w.SetInput(p.Id, new ShipInput { Aim = trader.Pos, Fire = true });
            w.Step(World.FixedDt);
        }
        Assert.True(p.IsWanted(p.Ship.SystemId));
        Assert.True(p.Bounty > 0);
    }

    [Fact]
    public void HeatBuildsUpAndOverheats()
    {
        var (w, p) = Setup();
        for (int i = 0; i < 30 * 15 && !p.Ship.Overheated; i++)
        {
            w.SetInput(p.Id, new ShipInput { Aim = p.Ship.Pos + Vector2.UnitX * 100, Fire = true, Boost = true, Throttle = 1 });
            w.Step(World.FixedDt);
        }
        Assert.True(p.Ship.Overheated);
    }

    [Fact]
    public void LaunchProtectionBlocksDamageAndWeapons()
    {
        var w = World.Create(11);
        w.SpawnNpcs = false;
        var p = w.AddPlayer("Fresh");
        w.HandleCommand(p.Id, new Command(CommandType.Undock));
        w.ApplyDamage(p.Ship, 5, DamageType.Kinetic, -1, p.Ship.Pos);  // direct damage still applies...
        Assert.True(p.Ship.WarpInTimer > 0);
        w.SetInput(p.Id, new ShipInput { Aim = p.Ship.Pos + Vector2.UnitX * 50, Fire = true });
        w.Step(World.FixedDt);
        Assert.Empty(w.Systems[p.Ship.SystemId].Projectiles);           // ...but you cannot shoot yet
    }

    [Fact]
    public void PlayerDeathRespawnsAtHomeStation()
    {
        var (w, p) = Setup();
        w.ApplyDamage(p.Ship, 10000, DamageType.Kinetic, -1, p.Ship.Pos);
        Assert.True(p.Dead);
        for (int i = 0; i < 30 * 6; i++) w.Step(World.FixedDt);
        Assert.False(p.Dead);
        Assert.True(p.IsDocked);
        Assert.Equal("sparrow", p.Ship.Fitting.HullId);
    }
}

public class FlowTests
{
    [Fact]
    public void DockingAndJumpingWork()
    {
        var w = World.Create(9);
        w.SpawnNpcs = false;
        var p = w.AddPlayer("Nav");
        w.HandleCommand(p.Id, new Command(CommandType.Undock));
        Assert.False(p.IsDocked);
        var gate = w.Galaxy.Systems[p.Ship.SystemId].Gates[0];
        p.Ship.Pos = gate.Position;
        w.HandleCommand(p.Id, new Command(CommandType.Interact));
        Assert.Equal(gate.TargetSystemId, p.Ship.SystemId);
        var st = w.Galaxy.Systems[p.Ship.SystemId].Stations[0];
        p.Ship.Pos = st.Position + new Vector2(12, 0);
        p.Ship.Vel = new Vector2(30, 0);
        w.HandleCommand(p.Id, new Command(CommandType.Interact));
        Assert.Equal(-1, p.DockedStationId);                  // too fast to dock
        p.Ship.Vel = new Vector2(5, 0);
        w.HandleCommand(p.Id, new Command(CommandType.Interact));
        Assert.Equal(st.Id, p.DockedStationId);
    }

    [Fact]
    public void DeliveryJobPaysOnArrival()
    {
        var w = World.Create(9);
        w.SpawnNpcs = false;
        var p = w.AddPlayer("Courier");
        var job = w.StationJobs[p.DockedStationId].FirstOrDefault(j => j.Kind == JobKind.Delivery);
        if (job == null) return;
        w.HandleCommand(p.Id, new Command(CommandType.AcceptJob, null, job.Id));
        Assert.Contains(job, p.Jobs);
        int credits = p.Credits;
        w.HandleCommand(p.Id, new Command(CommandType.Undock));
        var dest = w.Galaxy.StationById(job.TargetStationId);
        w.Systems[p.Ship.SystemId].Remove(p.Ship);
        w.Systems[dest.SystemId].Add(p.Ship);
        p.Ship.Pos = dest.Position;
        w.HandleCommand(p.Id, new Command(CommandType.Interact));
        Assert.Equal(credits + job.Reward, p.Credits);
    }

    [Fact]
    public void NpcWorldRunsForTenMinutesWithoutErrors()
    {
        var w = World.Create(123);
        for (int i = 0; i < 30 * 600; i++) w.Step(World.FixedDt);
        int ships = w.Systems.Values.Sum(s => s.Ships.Count);
        Assert.True(ships > 10, $"only {ships} ships alive");
    }

    [Fact]
    public void SnapshotRoundTrips()
    {
        var w = World.Create(77);
        for (int i = 0; i < 30 * 30; i++) w.Step(World.FixedDt);
        var sys = w.Systems.Values.OrderByDescending(s => s.Ships.Count).First();
        var snap = SystemSnapshot.Build(w, sys);
        var back = SystemSnapshot.Deserialize(snap.Serialize());
        Assert.Equal(snap.Ships.Count, back.Ships.Count);
        Assert.Equal(snap.Ships[0].Name, back.Ships[0].Name);
        Assert.Equal(snap.Projectiles.Count, back.Projectiles.Count);
    }

    [Fact]
    public void SaveAndLoadKeepsPlayerProgress()
    {
        var w = World.Create(5);
        var p = w.AddPlayer("Saver");
        p.Credits = 12345;
        p.Ship.AddCargo("ore", 4);
        var json = SaveGame.From(w).ToJson();
        var save = SaveGame.FromJson(json);
        var w2 = save.ToWorld();
        var p2 = SaveGame.Restore(w2, save.Players.Single(x => x.Name == "Saver"));
        Assert.Equal(12345, p2.Credits);
        Assert.Equal(4, p2.Ship.Cargo["ore"]);
    }
}

/// <summary>The sim-lite flight model (GDD §8.1): inertia, flight assist, uneven thrusters, caps, mass, collisions.</summary>
public class FlightTests
{
    /// <summary>A player ship alone in open space, well away from stations, gates and rocks.</summary>
    [Fact]
    public void SnapshotCarriesEngineHeatAndHitWeapon()
    {
        var (w, p) = OpenSpace();
        var s = p.Ship;
        s.Heat = s.Stats.HeatCapacity * 0.5f;
        s.RevThrust = 0.75f;
        var sys = w.Systems[s.SystemId];
        sys.Projectiles.Add(new Projectile { Id = 999, WeaponKind = 0, HeatFrac = 0.8f });
        sys.Events.Add(new SimEvent { Kind = SimEventKind.HitHull, Weapon = 3 });
        var back = SystemSnapshot.Deserialize(SystemSnapshot.Build(w, sys).Serialize());
        var ss = back.Ships.Single(x => x.Id == s.Id);
        Assert.InRange(ss.HeatFrac, 0.48f, 0.52f);
        Assert.InRange(ss.RevThrust, 0.73f, 0.77f);
        Assert.Equal("engine_s", Defs.Modules[ss.Engine - 1].Id);
        Assert.InRange(back.Projectiles.Single(x => x.Id == 999).HeatFrac, 0.78f, 0.82f);
        Assert.Equal(3, back.Events.Last().Weapon);
    }

    [Fact]
    public void ShotsCarryShooterHeatAndHitsNameTheWeapon()
    {
        var (w, p) = OpenSpace();
        var a = p.Ship;
        var sys = w.Systems[a.SystemId];
        a.Heat = a.Stats.HeatCapacity * 0.3f;
        a.Input.Fire = true;
        Combat.StepShip(w, a, World.FixedDt);
        var shot = sys.Projectiles.First(x => x.OwnerShipId == a.Id);
        Assert.InRange(shot.HeatFrac, 0.29f, 0.5f);

        // A shot landing on a ship reports which weapon hit it.
        w.ApplyDamage(a, 1, DamageType.Energy, -1, a.Pos, (byte)(shot.WeaponKind + 1));
        Assert.Contains(sys.Events, e => (e.Kind == SimEventKind.HitShield || e.Kind == SimEventKind.HitHull) && e.Weapon == shot.WeaponKind + 1);
    }

    [Fact]
    public void ReverseThrustShowsWhenBraking()
    {
        var (w, p) = OpenSpace();
        p.Ship.Vel = p.Ship.Forward * 20;
        p.Ship.Input.Throttle = 0;
        Combat.StepShip(w, p.Ship, World.FixedDt);
        Assert.True(p.Ship.RevThrust > 0.5f);
        Assert.Equal(0, p.Ship.Thrust);
    }

    static (World w, Player p) OpenSpace()
    {
        var w = World.Create(11);
        w.SpawnNpcs = false;
        var p = w.AddPlayer("Pilot");
        w.HandleCommand(p.Id, new Command(CommandType.Undock));
        for (int i = 0; i < 90; i++) w.Step(World.FixedDt);
        var def = w.Galaxy.Systems[p.Ship.SystemId];
        // Find a clear spot.
        var rng = new Rng(5);
        for (int i = 0; i < 1000; i++)
        {
            var c = rng.InCircle(400);
            if (def.Rocks.All(r => Vector2.Distance(r.Pos, c) > 200) && def.Stations.All(st => Vector2.Distance(st.Position, c) > 200)
                && def.Gates.All(g => Vector2.Distance(g.Position, c) > 200) && c.Length() > 80)
            { p.Ship.Pos = c; break; }
        }
        p.Ship.Vel = Vector2.Zero;
        p.Ship.Heading = 0;
        p.Ship.AngVel = 0;
        return (w, p);
    }

    static void Fly(World w, Player p, ShipInput input, float seconds, bool aimAhead = true)
    {
        for (int i = 0; i < seconds * 30; i++)
        {
            if (aimAhead) input.Aim = p.Ship.Pos + new Vector2(1000, 0);
            w.SetInput(p.Id, input);
            w.Step(World.FixedDt);
        }
    }

    [Fact]
    public void ThrottleIsSetAndHeld()
    {
        var (w, p) = OpenSpace();
        Fly(w, p, new ShipInput { Throttle = 0.5f }, 4);
        Assert.InRange(p.Ship.Vel.X, p.Ship.Stats.MaxSpeed * 0.5f - 0.5f, p.Ship.Stats.MaxSpeed * 0.5f + 0.5f);
        Assert.InRange(p.Ship.Vel.Y, -0.5f, 0.5f);
    }

    [Fact]
    public void ShipAcceleratesGraduallyNotInstantly()
    {
        var (w, p) = OpenSpace();
        Fly(w, p, new ShipInput { Throttle = 1 }, 0.2f);
        Assert.True(p.Ship.Vel.Length() < p.Ship.Stats.MaxSpeed * 0.5f, $"too snappy: {p.Ship.Vel.Length()}");
    }

    [Fact]
    public void BrakingWithWeakReverseThrustersTakesLongerThanAccelerating()
    {
        var (w, p) = OpenSpace();
        int up = 0, down = 0;
        for (; p.Ship.Vel.Length() < p.Ship.Stats.MaxSpeed * 0.95f && up < 600; up++) Fly(w, p, new ShipInput { Throttle = 1 }, 1f / 30);
        for (; p.Ship.Vel.Length() > 0.5f && down < 600; down++) Fly(w, p, new ShipInput { Throttle = 0 }, 1f / 30);
        Assert.True(down > up * 1.8f, $"accel {up} ticks, brake {down} ticks");
    }

    [Fact]
    public void TurningLeavesTheShipDriftingUntilTheAssistCatchesUp()
    {
        var (w, p) = OpenSpace();
        Fly(w, p, new ShipInput { Throttle = 1 }, 4);
        // Turn the nose 90 degrees: the old velocity carries on for a while.
        var input = new ShipInput { Throttle = 1 };
        for (int i = 0; i < 15; i++)
        {
            input.Aim = p.Ship.Pos + new Vector2(0, 1000);
            w.SetInput(p.Id, input);
            w.Step(World.FixedDt);
        }
        Assert.True(p.Ship.Vel.X > p.Ship.Stats.MaxSpeed * 0.5f, $"momentum lost too fast: {p.Ship.Vel}");
        for (int i = 0; i < 30 * 8; i++)
        {
            input.Aim = p.Ship.Pos + new Vector2(0, 1000);
            w.SetInput(p.Id, input);
            w.Step(World.FixedDt);
        }
        Assert.InRange(p.Ship.Vel.X, -0.5f, 0.5f);   // the assist has cancelled the sideways drift
        Assert.True(p.Ship.Vel.Y > p.Ship.Stats.MaxSpeed * 0.9f);
    }

    [Fact]
    public void RotationHasAngularInertia()
    {
        var (w, p) = OpenSpace();
        var input = new ShipInput { Aim = p.Ship.Pos + new Vector2(-1000, 1) };
        w.SetInput(p.Id, input);
        w.Step(World.FixedDt);
        Assert.True(MathF.Abs(p.Ship.AngVel) < p.Ship.MaxTurnRate * 0.5f, "spun up instantly");
        for (int i = 0; i < 30 * 3; i++) { w.SetInput(p.Id, input); w.Step(World.FixedDt); }
        Assert.True(MathF.Abs(Combat.WrapAngle(p.Ship.Heading - MathF.PI)) < 0.05f, $"heading {p.Ship.Heading}");
        Assert.True(MathF.Abs(p.Ship.AngVel) < 0.05f);
    }

    [Fact]
    public void SpeedCapsAreHardAndBoostEasesBack()
    {
        var (w, p) = OpenSpace();
        var s = p.Ship;
        float peak = 0;
        for (int i = 0; i < 30 * 3; i++)
        {
            Fly(w, p, new ShipInput { Throttle = 1, Strafe = 1 }, 1f / 30);
            peak = MathF.Max(peak, s.Vel.Length());
        }
        Assert.True(peak <= s.Stats.MaxSpeed + 0.01f, $"normal cap broken: {peak}");

        s.Heat = 0;
        for (int i = 0; i < 30 * 3; i++)
        {
            Fly(w, p, new ShipInput { Throttle = 1, Boost = true }, 1f / 30);
            peak = MathF.Max(peak, s.Vel.Length());
        }
        Assert.True(peak > s.Stats.MaxSpeed * 1.2f, $"boost too weak: {peak}");
        Assert.True(peak <= s.BoostMaxSpeed + 0.01f, $"boost cap broken: {peak}");

        Fly(w, p, new ShipInput { Throttle = 1 }, 0.1f);
        Assert.True(s.Vel.Length() > s.Stats.MaxSpeed, "dropped to the normal cap instantly");
        Fly(w, p, new ShipInput { Throttle = 1 }, 5);
        Assert.True(s.Vel.Length() <= s.Stats.MaxSpeed + 0.01f);
    }

    [Fact]
    public void CargoMakesTheShipSluggish()
    {
        var w = World.Create(1);
        var empty = w.NewShip("mule", Faction.Trader, "A");
        var full = w.NewShip("mule", Faction.Trader, "B");
        full.AddCargo("ore", full.Stats.Cargo);
        Assert.True(full.MainAccel < empty.MainAccel * 0.75f);
        Assert.True(full.MaxTurnRate < empty.MaxTurnRate);
    }

    [Fact]
    public void RammingARockBouncesAndDamagesBySpeed()
    {
        var (w, p) = OpenSpace();
        var def = w.Galaxy.Systems[p.Ship.SystemId];
        var rock = def.Rocks.OrderByDescending(r => r.Radius).First();
        var s = p.Ship;

        // Gentle bump: bounce, no damage.
        s.Pos = rock.Pos - new Vector2(rock.Radius + s.Fitting.Hull.Radius + 1, 0);
        s.Vel = new Vector2(5, 0);
        float hp = s.HullHp + s.Shield;
        Fly(w, p, new ShipInput { Throttle = 0.12f }, 0.5f);
        Assert.Equal(hp, s.HullHp + s.Shield, 3);
        Assert.True(Vector2.Distance(s.Pos, rock.Pos) >= rock.Radius + s.Fitting.Hull.Radius - 0.01f);

        // Full-speed crash: hurts, and the ship bounces back.
        s.Pos = rock.Pos - new Vector2(rock.Radius + s.Fitting.Hull.Radius + 1, 0);
        s.Vel = new Vector2(40, 0);
        w.SetInput(p.Id, new ShipInput { Throttle = 1, Aim = rock.Pos });
        for (int i = 0; i < 3; i++) w.Step(World.FixedDt);
        Assert.True(s.HullHp + s.Shield < hp - 20, "crash did no real damage");
        Assert.True(s.Vel.X < 0, "did not bounce");
    }

    [Fact]
    public void RammingATraderMakesTheRammerWantedButNotTheVictim()
    {
        var (w, p) = OpenSpace();
        var trader = w.NewShip("mule", Faction.Trader, "Victim");
        trader.Pos = p.Ship.Pos + new Vector2(8, 0);
        w.Systems[p.Ship.SystemId].Add(trader);
        p.Ship.Vel = new Vector2(40, 0);
        w.SetInput(p.Id, new ShipInput { Throttle = 1, Aim = trader.Pos });
        for (int i = 0; i < 6; i++) w.Step(World.FixedDt);
        Assert.True(p.IsWanted(p.Ship.SystemId), "rammer should be wanted in core space");

        var (w2, p2) = OpenSpace();
        var rammer = w2.NewShip("mule", Faction.Trader, "Clumsy");
        rammer.Pos = p2.Ship.Pos - new Vector2(8, 0);
        rammer.Vel = new Vector2(30, 0);
        w2.Systems[p2.Ship.SystemId].Add(rammer);
        for (int i = 0; i < 6; i++) w2.Step(World.FixedDt);
        Assert.False(p2.IsWanted(p2.Ship.SystemId), "a player hit by someone else must not be wanted");
    }

    [Fact]
    public void RocksNeverBlockStationsOrGates()
    {
        foreach (ulong seed in new ulong[] { 1, 2, 3, 11, 42, 99 })
        {
            var g = Galaxy.Generate(seed);
            foreach (var sys in g.Systems)
                foreach (var r in sys.Rocks)
                {
                    Assert.All(sys.Stations, st => Assert.True(Vector2.Distance(st.Position, r.Pos) > 30));
                    Assert.All(sys.Gates, gt => Assert.True(Vector2.Distance(gt.Position, r.Pos) > 30));
                }
        }
    }

    [Fact]
    public void NpcTradersReachTheirDestinations()
    {
        var w = World.Create(123);
        int arrived = 0;
        var seen = new HashSet<int>();
        for (int i = 0; i < 30 * 300; i++)
        {
            foreach (var sys in w.Systems.Values)
                foreach (var e in sys.Events)
                    if (e.Kind == SimEventKind.Dock && seen.Add(e.ShipId)) arrived++;
            foreach (var sys in w.Systems.Values) sys.Events.Clear();
            w.Step(World.FixedDt);
        }
        Assert.True(arrived >= 5, $"only {arrived} traders arrived in 5 minutes");
    }
}
