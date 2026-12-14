using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace ExpandedFrontier.Sim;

// Persistent NPC captains (docs/LIVING_GALAXY_PLAN.md, phase 1). A captain who is not flying is a record at a station
// or lair. When they launch they become a real Ship, and when they dock again (or die) the record carries the result.
public sealed partial class World
{
    Dictionary<int, Captain> _captainIndex;

    public Captain CaptainById(int id)
    {
        if (_captainIndex == null || _captainIndex.Count != Living.Captains.Count) _captainIndex = Living.Captains.ToDictionary(c => c.Id);
        return _captainIndex.GetValueOrDefault(id);
    }

    public Captain CaptainOf(Ship s) => s != null && s.CaptainId >= 0 ? CaptainById(s.CaptainId) : null;

    public IEnumerable<Captain> Alive(CaptainRole role) => Living.Captains.Where(c => c.Alive && c.Role == role);

    void InitLiving()
    {
        foreach (var st in Galaxy.Stations)
        {
            Living.StationIntel[st.Id] = new Knowledge();
            Living.BoardLog[st.Id] = new List<BoardEntry>();
        }
        SeedRoster();
        // Every market starts out known everywhere, as of the day the game begins.
        foreach (var st in Galaxy.Stations) RecordOwnPrices(st);
        foreach (var st in Galaxy.Stations)
            foreach (var other in Galaxy.Stations)
                Living.StationIntel[st.Id].Learn(Living.StationIntel[other.Id].Prices[other.Id]);
        SeedHistory();
        RefreshJobs();
    }

    /// <summary>Takes over a saved living state. Captains who were in flight are back at their home base.</summary>
    public void LoadLiving(LivingState living)
    {
        Living = living;
        _captainIndex = null;
        _newsIndex = null;
        foreach (var st in Galaxy.Stations)
        {
            Living.StationIntel.TryAdd(st.Id, new Knowledge());
            Living.BoardLog.TryAdd(st.Id, new List<BoardEntry>());
        }
        foreach (var c in Living.Captains.Where(c => c.State == CaptainState.Flying))
        {
            if (c.JobId >= 0) ReleaseJob(c, "was delayed");
            c.State = CaptainState.Docked;
            c.StationId = c.HomeStationId;
            c.SystemId = c.HomeSystemId;
            c.ShipId = -1;
            c.HullFrac = 1;
            c.ReadyDay = Day + Rng.Range(0f, 0.3f);
        }
        Economy.Halted.Clear();
        foreach (var e in Living.Events.Where(e => !e.Over && e.Kind == EventKind.Accident)) Economy.Halted.Add(e.StationId);
        NextJobId = Math.Max(NextJobId, Living.OpenJobs.Concat(Living.NpcJobs).Select(j => j.Id + 1).DefaultIfEmpty(1).Max());
    }

    // ------------------------------------------------------------------ Creating captains

    static int HaulersWanted(Security s) => s switch { Security.Core => 3, Security.Border => 2, _ => 1 };
    static int PatrolsWanted(Security s) => s switch { Security.Core => 3, Security.Border => 2, _ => 0 };
    const int HuntersWanted = 3, GangSizeWanted = 5;

    IEnumerable<Station> CivilStations => Galaxy.Stations.Where(s => s.TypeId != "den");

    void SeedRoster()
    {
        var companies = new List<string>();
        while (companies.Count < 3)
        {
            var n = $"{Rng.Pick(Names.Last)} Haulage";
            if (!companies.Contains(n)) companies.Add(n);
        }
        companies.Add("the Free Traders' Guild");

        foreach (var st in CivilStations)
            for (int i = 0; i < HaulersWanted(Galaxy.Systems[st.SystemId].Security); i++)
                AddCaptain(NewHauler(st, Rng.Pick(companies), seeded: true));

        var gangs = Names.Gangs.OrderBy(_ => Rng.NextU64()).ToList();
        int g = 0;
        foreach (var sys in Galaxy.Systems.Where(s => s.Security == Security.Lawless))
        {
            string gang = gangs[g++ % gangs.Count];
            AddCaptain(NewPirate(sys.Id, gang, leader: true, seeded: true));
            for (int i = 0; i < 3; i++) AddCaptain(NewPirate(sys.Id, gang, leader: false, seeded: true));
        }
        foreach (var sys in Galaxy.Systems.Where(s => s.Security == Security.Border))
        {
            string gang = NearestGang(sys.Id);
            if (gang == null) continue;
            for (int i = 0; i < 2; i++) AddCaptain(NewPirate(sys.Id, gang, leader: false, seeded: true));
        }

        foreach (var sys in Galaxy.Systems)
            for (int i = 0; i < PatrolsWanted(sys.Security); i++) AddCaptain(NewPatrol(sys, seeded: true));

        var hunterBases = CivilStations.Where(s => Galaxy.Systems[s.SystemId].Security != Security.Lawless).ToList();
        for (int i = 0; i < HuntersWanted; i++) AddCaptain(NewHunter(Rng.Pick(hunterBases), seeded: true));
    }

    /// <summary>A short invented past so the galaxy starts with famous names, grudges and a record to beat.</summary>
    void SeedHistory()
    {
        foreach (var lord in Alive(CaptainRole.Pirate).Where(c => c.Leader))
            SeedNews(lord.HomeSystemId, $"{lord.Name}, lord of {lord.Outfit}, now has {lord.Kills} confirmed kills. The bounty stands at {lord.Bounty:N0} cr.", 2, Rng.Range(1f, 6f));
        foreach (var h in Alive(CaptainRole.Hunter).OrderByDescending(c => c.Renown).Take(2))
            SeedNews(Galaxy.StationById(h.HomeStationId).SystemId, $"Bounty hunter {h.Name} has claimed {h.Kills} bounties on the frontier.", 1, Rng.Range(2f, 9f));
        var veteran = Alive(CaptainRole.Hauler).OrderByDescending(c => c.Trips).First();
        SeedNews(veteran.HomeSystemId, $"{veteran.Name} of {veteran.Outfit} celebrated {veteran.Trips} runs without losing a cargo.", 1, Rng.Range(1f, 8f));
    }

    void SeedNews(int systemId, string text, int importance, float daysAgo)
    {
        var n = new NewsItem { Id = Living.NextNewsId++, Day = Day - daysAgo, SystemId = systemId, Text = text, Importance = importance };
        Living.News.Add(n);
        foreach (var k in Living.StationIntel.Values) k.Learn(n, n.Day);
    }

    void AddCaptain(Captain c)
    {
        Living.Captains.Add(c);
        _captainIndex = null;
    }

    string UniqueShipName(string baseName)
    {
        string name = baseName;
        for (int i = 2; Living.Captains.Any(c => c.Alive && c.ShipName == name); i++) name = $"{baseName} {Roman(i)}";
        return name;
    }

    static string Roman(int n) => n switch { 2 => "II", 3 => "III", 4 => "IV", 5 => "V", 6 => "VI", _ => n.ToString() };

    Captain NewHauler(Station home, string company, bool seeded)
    {
        var c = new Captain
        {
            Id = Living.NextCaptainId++, Name = Names.Person(Rng), Role = CaptainRole.Hauler, Outfit = company, HullId = "mule",
            Caution = Rng.Range(0.2f, 0.95f), Smuggler = Rng.Chance(0.18f), Credits = seeded ? Rng.Range(2500, 9000) : 2500,
            HomeStationId = home.Id, HomeSystemId = home.SystemId, StationId = home.Id, SystemId = home.SystemId,
            ReadyDay = Day + (seeded ? Rng.Range(0f, 0.4f) : 0.2f),
        };
        c.ShipName = UniqueShipName($"Freighter {Rng.Pick(Names.FreighterNames)}");
        if (seeded) { c.Trips = Rng.Range(4, 80); c.Renown = c.Trips / 4; }
        return c;
    }

    Captain NewPirate(int systemId, string gang, bool leader, bool seeded)
    {
        var den = Galaxy.Systems[systemId].Stations.FirstOrDefault(s => s.TypeId == "den");
        string alias;
        do alias = $"{Rng.Pick(Names.PirateAdjective)} {Rng.Pick(Names.PirateNoun)}";
        while (Living.Captains.Any(c => c.Name == alias));
        var c = new Captain
        {
            Id = Living.NextCaptainId++, Name = alias, ShipName = alias, Role = CaptainRole.Pirate, Outfit = gang, Leader = leader,
            HullId = leader || (Galaxy.Systems[systemId].Security == Security.Lawless && Rng.Chance(0.2f)) ? "corsair" : "wasp",
            Caution = Rng.Range(0.1f, 0.7f), HomeStationId = den?.Id ?? -1, HomeSystemId = systemId, StationId = den?.Id ?? -1,
            SystemId = systemId, ReadyDay = Day + (seeded ? Rng.Range(0f, 0.5f) : 0.5f), Credits = 1000,
        };
        if (seeded) c.Kills = leader ? Rng.Range(7, 14) : Rng.Range(0, 6);
        c.Bounty = PirateBounty(c);
        c.Renown = c.Kills * 3 + (leader ? 10 : 0);
        return c;
    }

    static int PirateBounty(Captain c) => 300 + c.Kills * 200 + (c.Leader ? 600 : 0);

    Captain NewPatrol(StarSystem sys, bool seeded)
    {
        var home = sys.Stations.First(s => s.TypeId != "den");
        var c = new Captain
        {
            Id = Living.NextCaptainId++, Name = Names.Person(Rng), Role = CaptainRole.Patrol, Outfit = $"{sys.Name} Patrol Command",
            HullId = "lancer", Caution = Rng.Range(0.2f, 0.6f), HomeStationId = home.Id, HomeSystemId = sys.Id, StationId = home.Id,
            SystemId = sys.Id, ReadyDay = Day + (seeded ? Rng.Range(0f, 0.3f) : 0.3f),
        };
        c.ShipName = UniqueShipName($"Patrol {Rng.Pick(Names.PatrolNames)}-{Rng.Range(1, 40)}");
        if (seeded) { c.Kills = Rng.Range(0, 5); c.Renown = c.Kills * 2; }
        return c;
    }

    Captain NewHunter(Station home, bool seeded)
    {
        var c = new Captain
        {
            Id = Living.NextCaptainId++, Name = Names.Person(Rng), Role = CaptainRole.Hunter, Outfit = "independent",
            HullId = seeded && Rng.Chance(0.4f) ? "corsair" : "lancer", Caution = Rng.Range(0.2f, 0.6f),
            Credits = seeded ? Rng.Range(4000, 12000) : 3000, HomeStationId = home.Id, HomeSystemId = home.SystemId,
            StationId = home.Id, SystemId = home.SystemId, ReadyDay = Day + (seeded ? Rng.Range(0f, 0.5f) : 0.5f),
        };
        c.ShipName = UniqueShipName($"Hunter {Names.Surname(c.Name)}");
        if (seeded) { c.Kills = Rng.Range(3, 12); c.Renown = c.Kills * 3; }
        return c;
    }

    string NearestGang(int systemId)
    {
        var lords = Alive(CaptainRole.Pirate).Where(c => c.Leader).ToList();
        if (lords.Count == 0) return Alive(CaptainRole.Pirate).FirstOrDefault()?.Outfit;
        return lords.OrderBy(l => l.HomeSystemId == systemId ? 0 : Galaxy.Route(systemId, l.HomeSystemId).Count).First().Outfit;
    }

    /// <summary>How the news names a captain.</summary>
    public string Describe(Captain c) => c.Role switch
    {
        CaptainRole.Hauler => $"{c.ShipName} ({c.Outfit})",
        CaptainRole.Pirate => c.Leader ? $"{c.Name}, lord of {c.Outfit}" : $"{c.Name} of {c.Outfit}",
        CaptainRole.Patrol => c.ShipName,
        _ => $"hunter {c.Name}",
    };

    // ------------------------------------------------------------------ Launching

    internal void RosterTick()
    {
        foreach (var c in Living.Captains.ToList())
            if (c.State == CaptainState.Docked && c.ReadyDay <= Day) Launch(c);
    }

    internal void Launch(Captain c)
    {
        switch (c.Role)
        {
            case CaptainRole.Hauler: LaunchHauler(c); break;
            case CaptainRole.Pirate: LaunchPirate(c); break;
            case CaptainRole.Patrol: LaunchPatrol(c); break;
            case CaptainRole.Hunter: LaunchHunter(c); break;
        }
    }

    Ship SpawnCaptainShip(Captain c, Faction f, Vector2 pos, float heading)
    {
        var s = NewShip(c.HullId, f, c.ShipName);
        s.CaptainId = c.Id;
        s.HullHp = MathF.Max(1, c.HullFrac * s.Stats.HullMax);
        s.Bounty = c.Role == CaptainRole.Pirate ? c.Bounty : 0;
        s.Pos = pos;
        s.Heading = heading;
        c.Carried = c.StationId >= 0 ? PackKnowledge(c.StationId) : new Knowledge();
        c.State = CaptainState.Flying;
        c.ShipId = s.Id;
        Systems[c.SystemId].Add(s);
        return s;
    }

    Ship UndockCaptain(Captain c, Faction f)
    {
        var st = Galaxy.StationById(c.StationId);
        var dir = Vector2.Normalize(st.Position + new Vector2(0.001f, 0));
        var s = SpawnCaptainShip(c, f, st.Position + dir * 14f + Rng.InCircle(4), MathF.Atan2(dir.Y, dir.X));
        s.Vel = dir * 6f;
        s.Input.Aim = s.Pos + dir * 10;
        s.WarpInTimer = 1.5f;
        Systems[c.SystemId].Events.Add(new SimEvent { Kind = SimEventKind.Undock, Pos = s.Pos, ShipId = s.Id, Size = s.Fitting.Hull.Radius });
        return s;
    }

    /// <summary>Systems this station has heard are blockaded (and has not heard the blockade ended).</summary>
    public HashSet<int> KnownBlockades(Knowledge k) =>
        Living.Events.Where(e => e.Kind == EventKind.Blockade && e.StartNewsId >= 0 && k.Knows(e.StartNewsId) && (e.EndNewsId < 0 || !k.Knows(e.EndNewsId)))
            .Select(e => e.SystemId).ToHashSet();

    /// <summary>A route that avoids <paramref name="avoid"/>, or null when there is none (or the destination itself is avoided).</summary>
    List<int> SafeRoute(int from, int to, HashSet<int> avoid)
    {
        if (avoid.Contains(to) && to != from) return null;
        var r = Galaxy.Route(from, to, avoid);
        return from != to && r.Count == 0 ? null : r;
    }

    void LaunchHauler(Captain c)
    {
        var st = Galaxy.StationById(c.StationId);
        var market = Economy.Markets[st.Id];
        var intel = Living.StationIntel[st.Id];
        var avoid = c.Caution > 0.25f ? KnownBlockades(intel) : new HashSet<int>();
        int cap = ShipStats.Compute(Fitting.Default(c.HullId)).Cargo;

        string good = null;
        int amount = 0, dest = -1;
        List<int> route = null;

        // 1. A supply contract this station can fill.
        // Word of a shortage takes a few hours to reach the haulers' bars: players who are on the spot get first refusal.
        foreach (var job in JobsAt(st.Id).Where(j => j.Kind == JobKind.Supply && j.TargetStationId != st.Id && Day - j.PostedDay > 0.35f)
                     .OrderByDescending(j => j.Reward).ToList())
        {
            if (!market.Trades(job.Good) || market.Stock[job.Good] < job.Amount + 10 || job.Amount > cap) continue;
            var r = SafeRoute(st.SystemId, Galaxy.StationById(job.TargetStationId).SystemId, avoid);
            if (r == null || r.Count > 3) continue;
            Living.OpenJobs.Remove(job);
            Living.NpcJobs.Add(job);
            c.JobId = job.Id;
            LogBoard(job, $"Taken by {c.Name} ({c.Outfit}): {job.Title}");
            good = job.Good; amount = job.Amount; dest = job.TargetStationId; route = r;
            break;
        }

        // 2. A smuggling run out of a pirate den.
        if (good == null && c.Smuggler && st.TypeId == "den" && market.Stock.GetValueOrDefault("stims") >= 10)
        {
            var targets = CivilStations.Where(x => Galaxy.Systems[x.SystemId].Security != Security.Lawless).ToList();
            var target = targets.Count > 0 ? Rng.Pick(targets) : null;
            var r = target != null ? SafeRoute(st.SystemId, target.SystemId, avoid) : null;
            if (r != null) { good = "stims"; amount = Math.Min(20, (int)market.Stock["stims"] - 5); dest = target.Id; route = r; }
        }

        // 3. The best trade this station's (possibly stale) price reports suggest.
        if (good == null)
        {
            float best = 0;
            foreach (var other in Galaxy.Stations)
            {
                if (other.Id == st.Id || (other.TypeId == "den" && !c.Smuggler)) continue;
                if (!intel.Prices.TryGetValue(other.Id, out var report)) continue;
                var r = SafeRoute(st.SystemId, other.SystemId, avoid);
                if (r == null || r.Count > 2) continue;
                foreach (var g in market.Stock.Keys)
                {
                    if (Defs.GoodById[g].Contraband || market.Stock[g] < 25 || !report.Sell.TryGetValue(g, out int sell)) continue;
                    int buy = market.BuyPrice(g);
                    int n = Math.Min(cap, (int)market.Stock[g] - 20);
                    float profit = (sell - buy) * n - r.Count * 60;
                    if (sell - buy > 4 && profit > best) { best = profit; good = g; amount = n; dest = other.Id; route = r; }
                }
            }
        }

        // 4. Nothing pays: head home empty, or wait for prices to move.
        if (good == null)
        {
            if (c.StationId != c.HomeStationId && SafeRoute(st.SystemId, c.HomeSystemId, avoid) is { } home) { dest = c.HomeStationId; route = home; }
            else { c.ReadyDay = Day + 0.25f; return; }
        }

        var s = UndockCaptain(c, Faction.Trader);
        if (good != null)
        {
            int price = market.BuyPrice(good);
            if (c.JobId < 0 && price > 0) amount = Math.Min(amount, Math.Max(5, c.Credits / price));
            amount = (int)market.Take(good, amount);
            c.Credits -= price * amount;
            s.AddCargo(good, amount);
        }
        s.Ai = new TraderAi { DestStationId = dest, Route = route };
    }

    /// <summary>The hideout a den-less pirate returns to: deep in an asteroid field.</summary>
    public Vector2 LairPoint(Captain c)
    {
        if (c.HomeStationId >= 0) return Galaxy.StationById(c.HomeStationId).Position;
        var sys = Galaxy.Systems[c.HomeSystemId];
        return sys.Asteroids.Count > 0 ? sys.Asteroids[c.Id % sys.Asteroids.Count].Center : new Vector2(0, 260);
    }

    /// <summary>A spot on a trade lane (between a station and a gate) where freighters pass.</summary>
    Vector2 AmbushPoint(int systemId)
    {
        var sys = Galaxy.Systems[systemId];
        var stations = sys.Stations.Where(s => s.TypeId != "den").ToList();
        if (stations.Count == 0 || sys.Gates.Count == 0)
            return sys.Asteroids.Count > 0 ? Rng.Pick(sys.Asteroids).Center : Rng.InCircle(300);
        var a = Rng.Pick(stations).Position;
        var b = Rng.Pick(sys.Gates).Position;
        return Vector2.Lerp(a, b, Rng.Range(0.4f, 0.75f)) + Rng.InCircle(30);
    }

    void LaunchPirate(Captain c)
    {
        Ship s;
        if (c.StationId >= 0) s = UndockCaptain(c, Faction.Pirate);
        else
        {
            s = SpawnCaptainShip(c, Faction.Pirate, LairPoint(c) + Rng.InCircle(8), Rng.Range(0, MathF.Tau));
            if (Systems[c.SystemId].Ships.Any(o => o.IsPlayer && Vector2.Distance(o.Pos, s.Pos) < 60)) s.WarpInTimer = 1.5f;
        }
        var ai = new PirateAi { LairSystemId = c.HomeSystemId, LairStationId = c.HomeStationId, Lair = LairPoint(c), EventId = c.EventId };
        var ev = c.EventId >= 0 ? Living.Events.FirstOrDefault(e => e.Id == c.EventId && !e.Over) : null;
        int target;
        if (ev != null)
        {
            target = ev.SystemId;
            ai.Home = Galaxy.GateById(ev.GateId).Position * 0.8f + Rng.InCircle(15);
            ai.RaidEnds = ev.EndDay * Defs.DayLength;
        }
        else
        {
            c.EventId = -1;
            target = c.HomeSystemId;
            if (Rng.Chance(0.3f))
            {
                var near = Galaxy.Systems[c.HomeSystemId].Gates.Select(g => g.TargetSystemId)
                    .Where(id => Galaxy.Systems[id].Security != Security.Core || c.Caution < 0.2f).ToList();
                if (near.Count > 0) target = Rng.Pick(near);
            }
            ai.Home = AmbushPoint(target);
            ai.RaidEnds = Time + Rng.Range(1f, 2f) * Defs.DayLength;
        }
        ai.Wander = ai.Home;
        ai.Route = Galaxy.Route(c.SystemId, target);
        s.Ai = ai;
    }

    void LaunchPatrol(Captain c)
    {
        var s = UndockCaptain(c, Faction.Patrol);
        s.Ai = new PatrolAi { WaypointIndex = Rng.Next(8), HomeStationId = c.HomeStationId, DutyEnds = Time + Rng.Range(1f, 1.6f) * Defs.DayLength };
    }

    void LaunchHunter(Captain c)
    {
        var st = Galaxy.StationById(c.StationId);
        Job job = null;
        foreach (var j in JobsAt(st.Id).Where(j => j.Kind is JobKind.Wanted or JobKind.Bounty).OrderByDescending(j => j.Reward).ToList())
        {
            if (j.Kind == JobKind.Wanted)
            {
                var quarry = CaptainById(j.TargetCaptainId);
                if (quarry == null || !quarry.Alive) continue;
                // Hunters know their limits, more or less.
                if (quarry.Renown > c.Renown * (1.6f - c.Caution) + 12) continue;
            }
            job = j;
            break;
        }
        if (job == null) { c.ReadyDay = Day + 0.3f; return; }

        Living.OpenJobs.Remove(job);
        Living.NpcJobs.Add(job);
        c.JobId = job.Id;
        LogBoard(job, $"Taken by hunter {c.Name}: {job.Title}");
        int huntSystem = job.TargetSystemId;
        var s = UndockCaptain(c, Faction.Hunter);
        s.Ai = new HunterAi
        {
            JobId = job.Id, QuarryId = job.TargetCaptainId, HuntSystemId = huntSystem, Route = Galaxy.Route(st.SystemId, huntSystem),
            HomeStationId = c.HomeStationId, GiveUpAt = Time + Rng.Range(1.2f, 2f) * Defs.DayLength,
        };
    }

    public bool NpcJobLive(int jobId) => Living.NpcJobs.Any(j => j.Id == jobId);

    Job HeldJob(Captain c) => c.JobId >= 0 ? Living.NpcJobs.FirstOrDefault(j => j.Id == c.JobId) : null;

    /// <summary>A contract an NPC drops (they gave up or died) goes back on the board if there is still time.</summary>
    void ReleaseJob(Captain c, string why)
    {
        var job = HeldJob(c);
        c.JobId = -1;
        if (job == null) return;
        Living.NpcJobs.Remove(job);
        if (job.DeadlineDay - Day > 0.5f && (job.Kind != JobKind.Wanted || CaptainById(job.TargetCaptainId)?.Alive == true))
        {
            Living.OpenJobs.Add(job);
            LogBoard(job, $"{c.Name} {why}. Back on the board: {job.Title}");
        }
    }

    // ------------------------------------------------------------------ Coming home

    void HaulerDelivered(Captain c, Ship s, Station st)
    {
        c.Trips++;
        if (c.Trips % 4 == 0) c.Renown++;
        var job = HeldJob(c);
        if (job == null || job.TargetStationId != st.Id) return;
        Living.NpcJobs.Remove(job);
        c.JobId = -1;
        c.Credits += job.Reward;
        c.Renown += 2;
        SupplyDelivered(job, $"{c.Name} of {c.Outfit}", st, playerId: -1);
    }

    void CaptainDocked(Captain c, Ship s, Station st)
    {
        c.State = CaptainState.Docked;
        c.ShipId = -1;
        c.StationId = st.Id;
        c.SystemId = st.SystemId;
        float frac = s.HullHp / s.Stats.HullMax;
        if (frac < 0.999f) c.Credits -= (int)((1 - frac) * s.Stats.HullMax * 3);   // repairs
        c.HullFrac = 1;
        if (c.Role == CaptainRole.Pirate) c.Bounty = Math.Max(c.Bounty, s.Bounty);
        if (c.Role == CaptainRole.Hunter && c.JobId >= 0) ReleaseJob(c, "came home empty-handed");
        c.ReadyDay = Day + c.Role switch
        {
            CaptainRole.Hauler => Rng.Range(0.15f, 0.5f),
            CaptainRole.Pirate => Rng.Range(0.6f, 1.2f) + (1 - frac),
            CaptainRole.Patrol => CrackdownIn(st.SystemId) ? 0.05f : Rng.Range(0.3f, 0.6f),
            _ => Rng.Range(0.3f, 0.8f),
        };
        var intel = Living.StationIntel[st.Id];
        Merge(intel, c.Carried);
        c.Carried = new Knowledge();
    }

    /// <summary>A pirate slips back into their hideout to repair and lie low.</summary>
    public void ShipToLair(Ship s)
    {
        var c = CaptainOf(s);
        s.Dead = true;
        if (c == null) return;
        float frac = s.HullHp / s.Stats.HullMax;
        c.State = CaptainState.Docked;
        c.ShipId = -1;
        c.StationId = -1;
        c.SystemId = s.SystemId;
        c.Bounty = Math.Max(c.Bounty, s.Bounty);
        c.HullFrac = 1;
        c.ReadyDay = Day + Rng.Range(0.8f, 1.4f) + (1 - frac) * 1.5f;
    }

    // ------------------------------------------------------------------ Losses

    /// <summary>Records, news, renown, contracts and fates when any ship dies. The same rules apply to NPCs and players.</summary>
    void ShipDestroyed(Ship victim, Ship killer)
    {
        var vc = CaptainOf(victim);
        var kc = CaptainOf(killer);
        Player kp = killer != null && killer.IsPlayer ? Players[killer.PlayerId] : null;
        Player vp = victim.IsPlayer ? Players[victim.PlayerId] : null;
        var sysDef = Galaxy.Systems[victim.SystemId];
        string killerName = kp != null ? $"Captain {kp.Name}" : kc != null ? Describe(kc) : killer?.Name;
        string victimName = vp != null ? $"Captain {vp.Name}'s {victim.Fitting.Hull.Name}" : vc != null ? Describe(vc) : victim.Name;
        int victimRenown = vc?.Renown ?? vp?.Renown ?? 0;

        if (killer != null && killer != victim)
        {
            int gain = 1 + victimRenown / 4;
            if (kc != null)
            {
                kc.Kills++;
                kc.Renown += gain;
                if (kc.Role == CaptainRole.Pirate)
                {
                    kc.Bounty = Math.Max(kc.Bounty, PirateBounty(kc)) + victimRenown * 10;
                    killer.Bounty = kc.Bounty;
                }
                if (kc.Role is CaptainRole.Hunter or CaptainRole.Patrol && victim.Bounty > 0) kc.Credits += victim.Bounty;
                if (kc.Role == CaptainRole.Hunter && victim.Faction == Faction.Pirate) HunterKill(kc, victim);
            }
            if (kp != null) kp.Renown += gain;
        }

        // The news, ranked by who died, not by who was involved.
        bool civil = victim.Faction is Faction.Trader or Faction.Patrol or Faction.Hunter or Faction.Player;
        int importance = civil ? 1 : 0;
        if (victimRenown >= 15) importance = 2;
        if (victimRenown >= 35) importance = 3;
        if (vc?.Leader == true) importance = Math.Max(importance, 2);
        string text = killerName != null ? $"{victimName} was destroyed by {killerName} in {sysDef.Name}" : $"{victimName} was destroyed in {sysDef.Name}";
        text += victim.Outlaw ? " after running from a patrol scan." : ".";
        var silent = new List<int>();
        if (kp != null) silent.Add(kp.Id);
        if (vp != null) silent.Add(vp.Id);
        Report(victim.SystemId, text, importance, silentPlayers: silent.ToArray());

        if (victim.Faction == Faction.Trader && vc != null && killer?.Faction == Faction.Pirate)
            Living.Losses.Add(new LivingState.Loss { Day = Day, SystemId = victim.SystemId, Company = vc.Outfit });

        // Bystanders: players who were close and never fired on the attacker.
        if (victim.Faction == Faction.Trader && killer != null && killer.Faction == Faction.Pirate)
            foreach (var p in Players.Values)
            {
                var ps = p.Ship;
                if (p.Dead || p.IsDocked || ps.SystemId != victim.SystemId || Vector2.Distance(ps.Pos, victim.Pos) > 160) continue;
                if (killer.RecentAttackers.ContainsKey(ps.Id)) continue;
                AddDeed(p, victim.SystemId, DeedKind.WatchedBurn, $"You were right there when {victim.Name} went up. Folk say you just watched.");
            }

        if (kp != null && victim.Faction == Faction.Pirate && vc != null)
        {
            if (victimRenown >= 20)
                AddDeed(kp, victim.SystemId, DeedKind.KilledNotorious, $"{vc.Name}? Dead? You did that? Huh. I thought you'd be taller.");
            else if (vc.Kills >= 1)
                AddDeed(kp, victim.SystemId, DeedKind.KilledRaider, $"Heard you put {vc.Name} down. Our haulers will sleep easier.");
        }

        if (vc != null)
        {
            ResolveContractsOnDeath(vc, kc, kp, killerName ?? "unknown causes");
            CaptainLost(vc, killerName ?? "unknown causes");
        }
    }

    void CaptainLost(Captain c, string killerName)
    {
        c.ShipId = -1;
        if (c.JobId >= 0) ReleaseJob(c, "was shot down");
        var ev = c.EventId >= 0 ? Living.Events.FirstOrDefault(e => e.Id == c.EventId && !e.Over) : null;
        c.EventId = -1;
        if (ev != null && ev.LeaderId == c.Id)
            EndEvent(ev, $"The blockade of {Galaxy.Systems[ev.SystemId].Name} is broken: {c.Name} was killed by {killerName}.", 2);

        float survive = c.Role switch { CaptainRole.Pirate => 0.3f, CaptainRole.Patrol => 0.6f, _ => 0.5f };
        if (Rng.Chance(survive))
        {
            c.State = CaptainState.Docked;
            c.StationId = c.HomeStationId;
            c.SystemId = c.HomeSystemId;
            c.HullFrac = 1;
            c.ReadyDay = Day + Rng.Range(1.5f, 3f);
            if (c.Role is CaptainRole.Hauler or CaptainRole.Hunter)
            {
                c.Credits -= Defs.HullById[c.HullId].Price / 2;
                if (c.Credits < 0)
                {
                    Retire(c, $"sold up and left the frontier after losing {c.ShipName}");
                    return;
                }
            }
            Report(c.HomeSystemId, $"{c.Name} survived the loss of {c.ShipName} in an escape pod.", 0);
            return;
        }
        c.State = CaptainState.Gone;
        c.Fate = $"killed by {killerName} on day {Day:0}";
        if (c.Leader) Succession(c);
    }

    void Retire(Captain c, string why)
    {
        c.State = CaptainState.Gone;
        c.Fate = why;
        Report(c.HomeSystemId, $"{c.Name} of {c.Outfit} has {why}.", 1);
    }

    void Succession(Captain fallen)
    {
        fallen.Leader = false;
        var heir = Alive(CaptainRole.Pirate).Where(p => p.Outfit == fallen.Outfit).OrderByDescending(p => p.Renown).FirstOrDefault();
        if (heir == null)
        {
            Report(fallen.HomeSystemId, $"With {fallen.Name} gone, {fallen.Outfit} are no more.", 2);
            return;
        }
        heir.Leader = true;
        heir.HullId = "corsair";
        heir.Bounty = Math.Max(heir.Bounty, PirateBounty(heir));
        heir.Renown += 10;
        Report(heir.HomeSystemId, $"{heir.Name} has taken command of {heir.Outfit} after the death of {fallen.Name}.", 2);
    }

    // ------------------------------------------------------------------ Recruitment

    /// <summary>The galaxy refills slowly: about one new face per role per day where people are missing.</summary>
    internal void Recruit()
    {
        // The roster remembers the fallen for a while (news and board logs name them), then lets the oldest go.
        var gone = Living.Captains.Where(c => !c.Alive).ToList();
        if (gone.Count > 80)
        {
            var drop = gone.Take(gone.Count - 80).Select(c => c.Id).ToHashSet();
            Living.Captains.RemoveAll(c => drop.Contains(c.Id));
            _captainIndex = null;
        }

        foreach (var st in CivilStations)
        {
            var sec = Galaxy.Systems[st.SystemId].Security;
            if (Alive(CaptainRole.Hauler).Count(c => c.HomeStationId == st.Id) >= HaulersWanted(sec) || !Rng.Chance(0.2f)) continue;
            var companies = Alive(CaptainRole.Hauler).Select(c => c.Outfit).Distinct().ToList();
            var c = NewHauler(st, companies.Count > 0 && Rng.Chance(0.8f) ? Rng.Pick(companies) : $"{Rng.Pick(Names.Last)} Haulage", seeded: false);
            AddCaptain(c);
            Report(st.SystemId, $"{c.Name} has signed on with {c.Outfit} and will fly {c.ShipName} out of {st.Name}.", 0);
        }

        foreach (var sys in Galaxy.Systems)
        {
            if (Alive(CaptainRole.Patrol).Count(c => c.HomeSystemId == sys.Id) >= PatrolsWanted(sys.Security) || !Rng.Chance(0.25f)) continue;
            var c = NewPatrol(sys, seeded: false);
            AddCaptain(c);
            Report(sys.Id, $"{c.Outfit} has commissioned a new patrol ship, {c.ShipName}.", 0);
        }

        foreach (var gang in Alive(CaptainRole.Pirate).Select(p => p.Outfit).Distinct().ToList())
        {
            var members = Alive(CaptainRole.Pirate).Where(p => p.Outfit == gang).ToList();
            if (!members.Any(m => m.Leader)) Succession(new Captain { Outfit = gang, Name = "their old lord", HomeSystemId = members[0].HomeSystemId, Leader = true });
            if (members.Count >= GangSizeWanted || !Rng.Chance(0.45f)) continue;
            int home = (members.FirstOrDefault(m => m.Leader) ?? members[0]).HomeSystemId;
            var c = NewPirate(home, gang, leader: false, seeded: false);
            AddCaptain(c);
            Report(home, $"Word is a new face called {c.Name} has joined {gang}.", 0);
        }

        // A lawless system without a gang does not stay quiet for long.
        foreach (var sys in Galaxy.Systems.Where(s => s.Security == Security.Lawless))
        {
            if (Alive(CaptainRole.Pirate).Any(p => p.HomeSystemId == sys.Id) || !Rng.Chance(0.05f)) continue;
            var used = Alive(CaptainRole.Pirate).Select(p => p.Outfit).ToHashSet();
            string gang = Names.Gangs.FirstOrDefault(g => !used.Contains(g)) ?? $"the {Rng.Pick(Names.PirateNoun)} Boys";
            var lord = NewPirate(sys.Id, gang, leader: true, seeded: false);
            AddCaptain(lord);
            Report(sys.Id, $"A new gang, {gang}, has taken over {sys.Name} under {lord.Name}.", 2);
        }

        if (Alive(CaptainRole.Hunter).Count() < HuntersWanted && Rng.Chance(0.12f))
        {
            var bases = CivilStations.Where(s => Galaxy.Systems[s.SystemId].Security != Security.Lawless).ToList();
            var c = NewHunter(Rng.Pick(bases), seeded: false);
            AddCaptain(c);
            Report(c.HomeSystemId, $"A new bounty hunter, {c.Name}, is taking contracts out of {Galaxy.StationById(c.HomeStationId).Name}.", 1);
        }
    }

    // ------------------------------------------------------------------ Law between NPCs

    void NpcScanned(Ship ship, Ship patrol)
    {
        var c = CaptainOf(ship);
        float boldness = c != null ? 1 - c.Caution : 0.5f;
        if (Rng.Chance(boldness * 0.6f))
        {
            ship.Outlaw = true;
            ship.LastAttackerShipId = patrol.Id;   // panics and runs
            ship.RecentAttackers[patrol.Id] = Time;
            Report(ship.SystemId, $"{patrol.Name} ordered {ship.Name} to stop for a cargo scan. It ran.", 0);
            return;
        }
        int n = ship.RemoveCargo("stims", 9999);
        if (c != null) c.Credits -= n * 40;
        Report(ship.SystemId, $"{patrol.Name} caught {ship.Name} smuggling {n} Combat Stims. Cargo confiscated.", 0);
    }

    public string NearestPlace(Ship s)
    {
        var sys = Galaxy.Systems[s.SystemId];
        var st = sys.Stations.OrderBy(x => Vector2.Distance(x.Position, s.Pos)).FirstOrDefault();
        var gate = sys.Gates.OrderBy(x => Vector2.Distance(x.Position, s.Pos)).FirstOrDefault();
        if (gate != null && (st == null || Vector2.Distance(gate.Position, s.Pos) < Vector2.Distance(st.Position, s.Pos)))
            return $"the {Galaxy.Systems[gate.TargetSystemId].Name} gate";
        return st?.Name ?? sys.Name;
    }
}
