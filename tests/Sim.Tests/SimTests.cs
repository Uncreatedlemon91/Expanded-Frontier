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
    public void ShipMovesTowardInputAndStopsWhenReleased()
    {
        var (w, p) = Setup();
        var start = p.Ship.Pos;
        w.SetInput(p.Id, new ShipInput { Move = Vector2.UnitX, Aim = p.Ship.Pos + Vector2.UnitX * 50 });
        for (int i = 0; i < 60; i++) w.Step(World.FixedDt);
        Assert.True(p.Ship.Pos.X > start.X + 20);
        w.SetInput(p.Id, new ShipInput { Aim = p.Ship.Pos + Vector2.UnitX * 50 });
        for (int i = 0; i < 60; i++) w.Step(World.FixedDt);
        Assert.True(p.Ship.Vel.Length() < 0.01f);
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
            w.SetInput(p.Id, new ShipInput { Aim = p.Ship.Pos + Vector2.UnitX * 100, Fire = true, Boost = true, Move = Vector2.UnitY });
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
        p.Ship.Pos = st.Position;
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
