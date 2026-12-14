using System.Numerics;
using ExpandedFrontier.Sim;
using Xunit;

/// <summary>The living galaxy (docs/LIVING_GALAXY_PLAN.md): persistent captains, needs-driven jobs, events, news and memory.</summary>
public class LivingTests
{
    static World Quiet(ulong seed = 21)
    {
        var w = World.Create(seed);
        w.SpawnNpcs = false;   // captains stay docked unless a test launches them
        return w;
    }

    static void Run(World w, float days)
    {
        for (int i = 0, n = (int)(days * Defs.DayLength * 30); i < n; i++) w.Step(World.FixedDt);
    }

    static Ship ShipOf(World w, Captain c) => w.Systems[c.SystemId].Get(c.ShipId);

    // ------------------------------------------------------------------ Phase 1: persistent captains

    [Fact]
    public void GalaxyStartsWithAHistoryAndThePlayerAtTheBottom()
    {
        var w = Quiet();
        var p = w.AddPlayer("Nobody");
        foreach (var role in new[] { CaptainRole.Hauler, CaptainRole.Pirate, CaptainRole.Patrol, CaptainRole.Hunter })
            Assert.NotEmpty(w.Alive(role));
        Assert.Contains(w.Alive(CaptainRole.Pirate), c => c.Leader && c.Kills >= 7);
        Assert.Equal(w.Notables().Count, w.RankOf(p));
        Assert.Contains(w.Living.News, n => n.Importance >= 2);
        // Every station already knows the seeded headlines.
        Assert.All(w.Galaxy.Stations, st => Assert.True(w.Living.StationIntel[st.Id].Knows(w.Living.News[0].Id)));
    }

    [Fact]
    public void FreightersDockAndFlyAgainInsteadOfVanishing()
    {
        var w = World.Create(21);
        int trips = w.Alive(CaptainRole.Hauler).Sum(c => c.Trips);
        Run(w, 1.5f);
        Assert.True(w.Alive(CaptainRole.Hauler).Sum(c => c.Trips) > trips);
        Assert.Contains(w.Alive(CaptainRole.Hauler), c => c.Trips > 0 && c.State == CaptainState.Flying);
        // Every flying captain has a real ship, and every NPC ship belongs to a captain.
        foreach (var c in w.Living.Captains.Where(c => c.State == CaptainState.Flying))
            Assert.NotNull(ShipOf(w, c));
        Assert.All(w.Systems.Values.SelectMany(s => s.Ships).Where(s => !s.IsPlayer), s => Assert.NotNull(w.CaptainOf(s)));
    }

    [Fact]
    public void ALostFreighterIsMissedForDays()
    {
        var w = Quiet();
        var c = w.Alive(CaptainRole.Hauler).First(h => w.Galaxy.Systems[h.SystemId].Security != Security.Lawless);
        c.ReadyDay = 0;
        w.Launch(c);
        var ship = ShipOf(w, c);
        Assert.NotNull(ship);
        var pirate = w.NewShip("wasp", Faction.Pirate, "Raider");
        pirate.Pos = ship.Pos + new Vector2(30, 0);
        w.Systems[ship.SystemId].Add(pirate);
        ship.WarpInTimer = 0;
        w.ApplyDamage(ship, 100000, DamageType.Kinetic, pirate.Id, ship.Pos);
        Assert.True(ship.Dead);
        Assert.True(c.State == CaptainState.Gone || (c.State == CaptainState.Docked && c.ReadyDay >= w.Day + 1.5f));
        Assert.Contains(w.Living.Losses, l => l.Company == c.Outfit);
        Assert.Contains(w.Living.News, n => n.Text.Contains(c.ShipName) && n.Text.Contains("Raider"));
    }

    [Fact]
    public void HurtPiratesGoHomeToRepairAndComeBackLater()
    {
        var w = Quiet();
        var c = w.Alive(CaptainRole.Pirate).First(p => p.HomeStationId < 0);
        w.Launch(c);
        var s = ShipOf(w, c);
        s.HullHp = s.Stats.HullMax * 0.2f;
        for (int i = 0; i < 30 * 120 && c.State == CaptainState.Flying; i++) w.Step(World.FixedDt);
        Assert.Equal(CaptainState.Docked, c.State);
        Assert.Equal(c.HomeSystemId, c.SystemId);
        Assert.True(c.ReadyDay > w.Day + 0.8f);
        Assert.Equal(1f, c.HullFrac);
    }

    [Fact]
    public void PirateKillsRaiseTheirBountyAndRenown()
    {
        var w = Quiet();
        var c = w.Alive(CaptainRole.Pirate).First();
        w.Launch(c);
        var s = ShipOf(w, c);
        int bounty = c.Bounty, renown = c.Renown;
        var victim = w.NewShip("mule", Faction.Trader, "Unlucky");
        victim.Pos = s.Pos + new Vector2(20, 0);
        w.Systems[s.SystemId].Add(victim);
        w.ApplyDamage(victim, 100000, DamageType.Kinetic, s.Id, victim.Pos);
        Assert.True(c.Bounty > bounty);
        Assert.True(c.Renown > renown);
        Assert.Equal(c.Bounty, s.Bounty);
    }

    [Fact]
    public void LossesAreReplacedSlowlyNotInstantly()
    {
        var w = Quiet();
        var st = w.Galaxy.Stations.First(s => s.TypeId == "capital");
        var locals = w.Alive(CaptainRole.Hauler).Where(c => c.HomeStationId == st.Id).ToList();
        foreach (var c in locals) { c.State = CaptainState.Gone; c.Fate = "test"; }
        w.Recruit();
        int after1 = w.Alive(CaptainRole.Hauler).Count(c => c.HomeStationId == st.Id);
        Assert.True(after1 <= 1);
        for (int i = 0; i < 40; i++) w.Recruit();   // about twenty days
        Assert.Equal(locals.Count, w.Alive(CaptainRole.Hauler).Count(c => c.HomeStationId == st.Id));
    }

    [Fact]
    public void OnlyCoreMarketsDriftBackOnTheirOwn()
    {
        var w = Quiet();
        var border = w.Galaxy.Stations.First(s => w.Galaxy.Systems[s.SystemId].Security == Security.Border && s.TypeId == "refinery");
        var core = w.Galaxy.Stations.First(s => s.TypeId == "capital");
        w.Economy.Markets[border.Id].Stock["food"] = 0;
        w.Economy.Markets[core.Id].Stock["metals"] = 0;
        Run(w, 1);
        Assert.Equal(0, w.Economy.Markets[border.Id].Stock["food"]);   // nobody brought any
        Assert.True(w.Economy.Markets[core.Id].Stock["metals"] > 0);  // imports from beyond the map
    }

    // ------------------------------------------------------------------ Phase 2: jobs from needs

    [Fact]
    public void ShortagesPostSupplyRunsThatRefillTheMarket()
    {
        var w = Quiet();
        var p = w.AddPlayer("Hauler");
        var mining = w.Galaxy.Stations.First(s => s.TypeId == "mining");
        var m = w.Economy.Markets[mining.Id];
        m.Stock["food"] = 5;
        w.RefreshJobs();
        var job = w.Living.OpenJobs.Single(j => j.Kind == JobKind.Supply && j.TargetStationId == mining.Id && j.Good == "food");
        Assert.Contains(mining.Id, job.Boards);
        Assert.True(job.Urgent);

        // Take it where the food is, then carry it there.
        var source = w.Galaxy.Stations.First(s => job.Boards.Contains(s.Id) && s.Id != mining.Id && w.Economy.Markets[s.Id].Trades("food"));
        p.DockedStationId = source.Id;
        p.Ship.SystemId = source.SystemId;
        w.HandleCommand(p.Id, new Command(CommandType.AcceptJob, null, job.Id));
        Assert.Contains(job, p.Jobs);
        Assert.DoesNotContain(job, w.Living.OpenJobs);
        p.Ship.AddCargo("food", job.Amount);
        int credits = p.Credits;
        w.HandleCommand(p.Id, new Command(CommandType.Undock));
        w.Systems[p.Ship.SystemId].Remove(p.Ship);
        w.Systems[mining.SystemId].Add(p.Ship);
        p.Ship.Pos = mining.Position + new Vector2(8, 0);
        p.Ship.Vel = Vector2.Zero;
        w.HandleCommand(p.Id, new Command(CommandType.Interact));
        Assert.Equal(credits + job.Reward, p.Credits);
        Assert.True(m.Stock["food"] >= 5 + job.Amount - 1);
        Assert.Contains(p.Deeds, d => d.Kind == DeedKind.Supplied);
        Assert.True(p.Renown >= 2);
    }

    [Fact]
    public void ShortageJobsAreWithdrawnWhenTheShortageEnds()
    {
        var w = Quiet();
        var mining = w.Galaxy.Stations.First(s => s.TypeId == "mining");
        w.Economy.Markets[mining.Id].Stock["food"] = 5;
        w.RefreshJobs();
        Assert.Contains(w.Living.OpenJobs, j => j.Kind == JobKind.Supply && j.TargetStationId == mining.Id);
        w.Economy.Markets[mining.Id].Stock["food"] = 200;
        w.RefreshJobs();
        Assert.DoesNotContain(w.Living.OpenJobs, j => j.Kind == JobKind.Supply && j.TargetStationId == mining.Id && j.Good == "food");
        Assert.Contains(w.BoardLogAt(mining.Id), b => b.Text.StartsWith("Withdrawn"));
    }

    [Fact]
    public void NpcHaulersTakeSupplyRunsOnceWordReachesThem()
    {
        var w = Quiet();
        var mining = w.Galaxy.Stations.First(s => s.TypeId == "mining" && w.Galaxy.Systems[s.SystemId].Security == Security.Border);
        w.Economy.Markets[mining.Id].Stock["food"] = 5;
        w.RefreshJobs();
        var job = w.Living.OpenJobs.Single(j => j.Kind == JobKind.Supply && j.TargetStationId == mining.Id && j.Good == "food");
        var agri = w.Galaxy.Stations.First(s => s.TypeId == "agri" && job.Boards.Contains(s.Id));
        w.Economy.Markets[agri.Id].Stock["food"] = 300;
        var hauler = w.Alive(CaptainRole.Hauler).First(c => c.StationId == agri.Id);

        w.Launch(hauler);                              // too soon: the job was just posted
        Assert.NotEqual(job.Id, hauler.JobId);
        Run(w, 0.4f);
        var second = w.Alive(CaptainRole.Hauler).First(c => c.StationId == agri.Id && c.State == CaptainState.Docked);
        w.Launch(second);
        Assert.Equal(job.Id, second.JobId);
        Assert.Contains(job, w.Living.NpcJobs);
        Assert.Contains(w.BoardLogAt(agri.Id), b => b.Text.Contains(second.Name));
    }

    [Fact]
    public void LosingShipsInASystemMakesTheCompanyPostABounty()
    {
        var w = Quiet();
        var sys = w.Galaxy.Systems.First(s => s.Security == Security.Border);
        for (int i = 0; i < 2; i++) w.Living.Losses.Add(new LivingState.Loss { Day = w.Day, SystemId = sys.Id, Company = "Test Haulage" });
        w.RefreshJobs();
        var job = w.Living.OpenJobs.Single(j => j.Kind == JobKind.Bounty && j.TargetSystemId == sys.Id);
        Assert.Equal("Test Haulage", job.Poster);
    }

    [Fact]
    public void AWantedContractIsVoidIfSomeoneElseGetsThereFirst()
    {
        var w = Quiet();
        var p = w.AddPlayer("Late");
        var job = w.Living.OpenJobs.First(j => j.Kind == JobKind.Wanted);
        var quarry = w.CaptainById(job.TargetCaptainId);
        p.DockedStationId = job.Boards[0];
        p.Ship.SystemId = w.Galaxy.StationById(job.Boards[0]).SystemId;
        w.HandleCommand(p.Id, new Command(CommandType.AcceptJob, null, job.Id));
        Assert.Contains(job, p.Jobs);

        w.Launch(quarry);
        var qs = ShipOf(w, quarry);
        qs.WarpInTimer = 0;
        var patrol = w.NewShip("lancer", Faction.Patrol, "Patrol Lucky-1");
        patrol.Pos = qs.Pos + new Vector2(25, 0);
        w.Systems[qs.SystemId].Add(patrol);
        int credits = p.Credits;
        w.ApplyDamage(qs, 100000, DamageType.Kinetic, patrol.Id, qs.Pos);

        Assert.DoesNotContain(job, p.Jobs);
        Assert.Equal(credits, p.Credits);
        Assert.Contains(p.PendingMessages, m => m.StartsWith("Contract void") && m.Contains("Patrol Lucky-1"));
    }

    // ------------------------------------------------------------------ Phase 3: events

    [Fact]
    public void AnAccidentStopsProductionUntilRepaired()
    {
        var w = Quiet();
        w.SpawnNpcs = true;
        var ev = w.StartAccident();
        w.SpawnNpcs = false;
        var m = w.Economy.Markets[ev.StationId];
        var st = w.Galaxy.StationById(ev.StationId);
        var output = st.Type.Recipes.SelectMany(r => r.Outputs.Keys).First(m.Trades);
        float before = m.Stock[output];
        m.Produce(st.Type, 1f, imports: false, halted: w.Economy.Halted.Contains(st.Id));
        Assert.Equal(before, m.Stock[output]);
        w.Living.Events.Single().EndDay = w.Day;
        w.StepEvents();
        Assert.True(ev.Over);
        Assert.DoesNotContain(st.Id, w.Economy.Halted);
    }

    [Fact]
    public void ABlockadeEndsWhenItsLordDies()
    {
        var w = Quiet();
        var ev = w.StartBlockade();
        Assert.NotNull(ev);
        var lord = w.CaptainById(ev.LeaderId);
        Assert.Equal(ev.Id, lord.EventId);
        w.Launch(lord);
        var s = ShipOf(w, lord);
        s.WarpInTimer = 0;
        w.ApplyDamage(s, 100000, DamageType.Kinetic, -1, s.Pos);
        Assert.True(ev.Over);
        Assert.Contains(w.Living.News, n => n.Id == ev.EndNewsId && n.Text.Contains("broken"));
    }

    [Fact]
    public void OnlyInformedHaulersRouteAroundABlockade()
    {
        var w = Quiet();
        var ev = w.StartBlockade();
        var near = w.Galaxy.Systems[ev.SystemId].Stations.First();
        var far = w.Galaxy.Stations.OrderByDescending(s => w.Galaxy.Route(ev.SystemId, s.SystemId).Count).First();
        Assert.Contains(ev.SystemId, w.KnownBlockades(w.Living.StationIntel[near.Id]));
        Assert.DoesNotContain(ev.SystemId, w.KnownBlockades(w.Living.StationIntel[far.Id]));
        for (int i = 0; i < 40; i++) { w.Time += Defs.DayLength / 4; w.DiffuseNews(); }
        Assert.Contains(ev.SystemId, w.KnownBlockades(w.Living.StationIntel[far.Id]));
    }

    // ------------------------------------------------------------------ Phase 4: information

    [Fact]
    public void NewsTravelsAboutOneAndAHalfDaysPerJump()
    {
        var w = Quiet();
        var far = w.Galaxy.Systems[^1];
        var home = w.Galaxy.Stations[0];
        int jumps = w.Galaxy.Route(far.Id, home.SystemId).Count;
        var item = w.Report(far.Id, "Something happened far away.", 2);
        Assert.False(w.Living.StationIntel[home.Id].Knows(item.Id));
        float start = w.Day;
        while (!w.Living.StationIntel[home.Id].Knows(item.Id))
        {
            w.Time += Defs.DayLength / 4;
            w.DiffuseNews();
            Assert.True(w.Day - start < 20, "news never arrived");
        }
        Assert.InRange(w.Day - start, World.NewsDaysPerJump * jumps, World.NewsDaysPerJump * jumps + 1);
    }

    [Fact]
    public void LocalChatterStaysLocal()
    {
        var w = Quiet();
        var item = w.Report(w.Galaxy.Systems[^1].Id, "A minor scuffle.", 0);
        w.Time += Defs.DayLength * 10;
        for (int i = 0; i < 20; i++) w.DiffuseNews();
        Assert.False(w.Living.StationIntel[w.Galaxy.Stations[0].Id].Knows(item.Id));
    }

    [Fact]
    public void ShipsCarryNewsFasterThanWordOfMouth()
    {
        var w = Quiet();
        var hauler = w.Alive(CaptainRole.Hauler).First();
        var from = w.Galaxy.StationById(hauler.StationId);
        var item = w.Report(from.SystemId, "Fresh gossip.", 1);
        w.Launch(hauler);
        var s = ShipOf(w, hauler);
        Assert.NotNull(s);
        var dest = w.Galaxy.Stations.First(x => w.Galaxy.Route(from.SystemId, x.SystemId).Count == 2);
        Assert.False(w.Living.StationIntel[dest.Id].Knows(item.Id));
        w.Systems[s.SystemId].Remove(s);
        w.Systems[dest.SystemId].Add(s);
        w.ShipDocks(s, dest);
        Assert.True(w.Living.StationIntel[dest.Id].Knows(item.Id));
    }

    [Fact]
    public void PriceReportsGetOlderWithDistance()
    {
        var w = Quiet();
        w.Time += Defs.DayLength * 6;
        for (int i = 0; i < 24; i++) { w.Time += Defs.DayLength / 4; w.DiffuseNews(); }
        var here = w.Galaxy.Stations[0];
        var k = w.Living.StationIntel[here.Id];
        var near = w.Galaxy.Stations.First(s => w.Galaxy.Route(here.SystemId, s.SystemId).Count == 1);
        var far = w.Galaxy.Stations.First(s => w.Galaxy.Route(here.SystemId, s.SystemId).Count >= 3);
        Assert.Equal(w.Day, k.Prices[here.Id].Day, 3);
        Assert.True(w.Day - k.Prices[near.Id].Day >= World.NewsDaysPerJump - 0.01f, $"day {w.Day} near {k.Prices[near.Id].Day} hops {k.Prices[near.Id].Hops}");
        Assert.True(k.Prices[far.Id].Day < k.Prices[near.Id].Day);
    }

    [Fact]
    public void DockingTellsThePlayerTheNewsWithItsAge()
    {
        var w = Quiet();
        var p = w.AddPlayer("Listener");
        w.HandleCommand(p.Id, new Command(CommandType.Undock));
        p.PendingMessages.Clear();
        var st = w.Galaxy.StationById(p.HomeStationId);
        w.Time += Defs.DayLength * 2;
        w.Report(w.Galaxy.Systems[^1].Id, "Old news from the frontier.", 2);
        w.Living.StationIntel[st.Id].Learn(w.Living.News[^1], w.Day);
        p.Ship.Pos = st.Position + new Vector2(8, 0);
        p.Ship.Vel = Vector2.Zero;
        p.Ship.WarpInTimer = 0;
        w.HandleCommand(p.Id, new Command(CommandType.Interact));
        Assert.True(p.IsDocked);
        Assert.Contains(p.PendingMessages, m => m.StartsWith($"[{st.Name} · today] Old news"));
        var view = PlayerView.Build(w, p);
        Assert.NotEmpty(view.News);
        Assert.NotEmpty(view.PriceIntel);
        Assert.NotEmpty(view.Notables);
    }

    [Fact]
    public void DistressCallsAreHeardOnlyInTheSameSystem()
    {
        var w = Quiet();
        var here = w.AddPlayer("Here");
        var there = w.AddPlayer("There");
        w.HandleCommand(here.Id, new Command(CommandType.Undock));
        w.HandleCommand(there.Id, new Command(CommandType.Undock));
        w.Systems[there.Ship.SystemId].Remove(there.Ship);
        w.Systems[w.Galaxy.Systems[^1].Id].Add(there.Ship);
        here.PendingMessages.Clear(); there.PendingMessages.Clear();
        var sys = w.Systems[here.Ship.SystemId];
        var trader = w.NewShip("mule", Faction.Trader, "Freighter Help");
        var pirate = w.NewShip("wasp", Faction.Pirate, "Bad News");
        trader.Pos = here.Ship.Pos + new Vector2(300, 0);
        pirate.Pos = trader.Pos + new Vector2(20, 0);
        sys.Add(trader); sys.Add(pirate);
        w.ApplyDamage(trader, 1, DamageType.Kinetic, pirate.Id, trader.Pos);
        Assert.Contains(here.PendingMessages, m => m.StartsWith("Comms: Distress call") && m.Contains("Freighter Help"));
        Assert.DoesNotContain(there.PendingMessages, m => m.Contains("Distress"));
    }

    // ------------------------------------------------------------------ Phase 5: proportion and memory

    [Fact]
    public void KillingANamelessRaiderIsLocalChatterButANotoriousOneIsNews()
    {
        var w = Quiet();
        var p = w.AddPlayer("Gunner");
        w.HandleCommand(p.Id, new Command(CommandType.Undock));
        var sys = w.Systems[p.Ship.SystemId];
        var nobody = w.NewShip("wasp", Faction.Pirate, "Some Pirate");
        nobody.Pos = p.Ship.Pos + new Vector2(40, 0);
        sys.Add(nobody);
        w.ApplyDamage(nobody, 100000, DamageType.Kinetic, p.Ship.Id, nobody.Pos);
        Assert.Equal(0, w.Living.News[^1].Importance);

        var lord = w.Alive(CaptainRole.Pirate).First(c => c.Leader);
        w.Launch(lord);
        var ls = ShipOf(w, lord);
        w.Systems[ls.SystemId].Remove(ls);
        sys.Add(ls);
        lord.SystemId = sys.SystemId;
        ls.WarpInTimer = 0;
        int renown = p.Renown;
        w.ApplyDamage(ls, 100000, DamageType.Kinetic, p.Ship.Id, ls.Pos);
        Assert.True(w.Living.News.First(n => n.Text.Contains(lord.Name) && n.Text.Contains("destroyed")).Importance >= 2);
        Assert.True(p.Renown >= renown + 1 + lord.Renown / 4);
        Assert.Contains(p.Deeds, d => d.Kind == DeedKind.KilledNotorious);
    }

    [Fact]
    public void BystandersWhoWatchAFreighterBurnAreRemembered()
    {
        var w = Quiet();
        var p = w.AddPlayer("Watcher");
        w.HandleCommand(p.Id, new Command(CommandType.Undock));
        var sys = w.Systems[p.Ship.SystemId];
        var trader = w.NewShip("mule", Faction.Trader, "Freighter Doomed");
        var pirate = w.NewShip("wasp", Faction.Pirate, "Bad News");
        trader.Pos = p.Ship.Pos + new Vector2(60, 0);
        pirate.Pos = trader.Pos + new Vector2(20, 0);
        sys.Add(trader); sys.Add(pirate);
        w.ApplyDamage(trader, 100000, DamageType.Kinetic, pirate.Id, trader.Pos);
        var deed = Assert.Single(p.Deeds);
        Assert.Equal(DeedKind.WatchedBurn, deed.Kind);

        // The locals mention it once at each station in that system.
        var st = w.Galaxy.Systems[sys.SystemId].Stations[0];
        p.Ship.Pos = st.Position + new Vector2(8, 0);
        p.Ship.Vel = Vector2.Zero;
        p.Ship.WarpInTimer = 0;
        p.PendingMessages.Clear();
        w.HandleCommand(p.Id, new Command(CommandType.Interact));
        Assert.Contains(p.PendingMessages, m => m.Contains("Freighter Doomed went up"));
        Assert.Contains(w.RemarksAt(p, st), r => r.Contains("just watched"));
    }

    [Fact]
    public void LivingStateSurvivesSaveAndLoad()
    {
        var w = World.Create(33);
        var p = w.AddPlayer("Keeper");
        Run(w, 1);
        p.Renown = 17;
        p.Deeds.Add(new Deed { Day = w.Day, SystemId = 0, Kind = DeedKind.Supplied, Remark = "Thanks." });
        var flying = w.Living.Captains.Count(c => c.State == CaptainState.Flying);
        Assert.True(flying > 0);
        var save = SaveGame.FromJson(SaveGame.From(w).ToJson());
        var w2 = save.ToWorld();
        var p2 = SaveGame.Restore(w2, save.Players.Single());
        Assert.Equal(w.Living.Captains.Select(c => (c.Name, c.Renown, c.Alive)), w2.Living.Captains.Select(c => (c.Name, c.Renown, c.Alive)));
        Assert.Equal(w.Living.News.Count, w2.Living.News.Count);
        Assert.DoesNotContain(w2.Living.Captains, c => c.State == CaptainState.Flying);
        Assert.Equal(17, p2.Renown);
        Assert.Single(p2.Deeds);
        Assert.Equal(p.Intel.News.Count, p2.Intel.News.Count);
        Run(w2, 0.5f);
        Assert.Contains(w2.Living.Captains, c => c.State == CaptainState.Flying);
    }

    [Fact]
    public void TheGalaxyNeitherCollapsesNorExplodesOverTwoWeeks()
    {
        var w = World.Create(4242);
        int captains = w.Living.Captains.Count;
        Run(w, 14);
        foreach (var role in new[] { CaptainRole.Hauler, CaptainRole.Pirate, CaptainRole.Patrol })
        {
            int alive = w.Alive(role).Count();
            Assert.InRange(alive, 3, 30);
        }
        Assert.InRange(w.Systems.Values.Sum(s => s.Ships.Count), 8, 80);
        // Markets still have something to sell somewhere.
        foreach (var good in new[] { "food", "ore", "metals", "fuel" })
            Assert.True(w.Economy.Markets.Values.Where(m => m.Trades(good)).Max(m => m.Stock[good]) > 30, good);
        Assert.True(w.Living.News.Count > 20);
    }
}
