using System;
using System.Collections.Generic;
using System.Linq;

namespace ExpandedFrontier.Sim;

// Jobs come from what the galaxy needs, and NPC captains compete for them (docs/LIVING_GALAXY_PLAN.md, phase 2).
public sealed partial class World
{
    public IEnumerable<Job> JobsAt(int stationId) => Living.OpenJobs.Where(j => j.Boards.Contains(stationId));

    public IReadOnlyList<BoardEntry> BoardLogAt(int stationId) =>
        Living.BoardLog.TryGetValue(stationId, out var l) ? l : (IReadOnlyList<BoardEntry>)Array.Empty<BoardEntry>();

    public void LogBoard(Job job, string text)
    {
        foreach (var b in job.Boards)
        {
            if (!Living.BoardLog.TryGetValue(b, out var log)) Living.BoardLog[b] = log = new List<BoardEntry>();
            log.Add(new BoardEntry { Day = Day, Text = text });
            if (log.Count > 10) log.RemoveAt(0);
        }
    }

    /// <summary>Civil stations within <paramref name="jumps"/> of a system: the boards that would hear about a job there.</summary>
    List<int> BoardsNear(int systemId, int jumps, Func<Station, bool> filter = null) =>
        CivilStations.Where(st => (st.SystemId == systemId || Galaxy.Route(systemId, st.SystemId).Count <= jumps) && (filter == null || filter(st)))
            .Select(st => st.Id).ToList();

    bool JobExists(Func<Job, bool> f) => Living.OpenJobs.Any(f) || Living.NpcJobs.Any(f) || Players.Values.Any(p => p.Jobs.Any(f));

    Job Post(Job job)
    {
        job.Id = NextJobId++;
        job.PostedDay = Day;
        Living.OpenJobs.Add(job);
        LogBoard(job, $"Posted by {job.Poster}: {job.Title}");
        return job;
    }

    internal void RefreshJobs()
    {
        foreach (var j in Living.OpenJobs.Where(j => j.DeadlineDay - Day < 0.5f).ToList())
        {
            Living.OpenJobs.Remove(j);
            if (j.Kind != JobKind.Delivery) LogBoard(j, $"Nobody took it in time: {j.Title}");
        }
        foreach (var j in Living.NpcJobs.Where(j => j.DeadlineDay < Day).ToList())
        {
            Living.NpcJobs.Remove(j);
            foreach (var c in Living.Captains.Where(c => c.JobId == j.Id)) c.JobId = -1;
        }
        PostSupplyJobs();
        PostLaneBounties();
        PostWantedJobs();
        PostCourierJobs();
    }

    /// <summary>A station short of something it consumes asks for it, and withdraws the ask once the shortage ends.</summary>
    void PostSupplyJobs()
    {
        foreach (var st in CivilStations)
        {
            var m = Economy.Markets[st.Id];
            var sys = Galaxy.Systems[st.SystemId];
            foreach (var good in st.Type.Recipes.SelectMany(r => r.Inputs.Keys).Distinct())
            {
                if (!m.Trades(good)) continue;
                float level = m.Shortage(good);
                var open = Living.OpenJobs.FirstOrDefault(j => j.Kind == JobKind.Supply && j.TargetStationId == st.Id && j.Good == good);
                if (open != null && level > 0.8f)
                {
                    Living.OpenJobs.Remove(open);
                    LogBoard(open, $"Withdrawn, the shortage is over: {open.Title}");
                    continue;
                }
                if (level >= 0.45f || JobExists(j => j.Kind == JobKind.Supply && j.TargetStationId == st.Id && j.Good == good)) continue;
                var def = Defs.GoodById[good];
                int amount = Math.Clamp((int)(m.Target[good] * 0.7f - m.Stock[good]) / 5 * 5, 10, 40);
                Post(new Job
                {
                    Kind = JobKind.Supply, OriginStationId = st.Id, TargetStationId = st.Id, Good = good, Amount = amount, Urgent = level < 0.2f,
                    Reward = (int)(amount * def.BasePrice * 1.5f) + 150, DeadlineDay = Day + 4,
                    Poster = $"{st.Name} Quartermaster",
                    Title = $"Supply run: {amount} {def.Name} to {st.Name} ({sys.Name})",
                    Boards = BoardsNear(st.SystemId, 2, b => b.Id == st.Id || Economy.Markets[b.Id].Trades(good)),
                });
            }
        }
    }

    /// <summary>A hauling company that keeps losing ships in a system pays someone to clear it.</summary>
    void PostLaneBounties()
    {
        Living.Losses.RemoveAll(l => Day - l.Day > 3);
        foreach (var g in Living.Losses.GroupBy(l => l.SystemId))
        {
            int losses = g.Count();
            if (losses < 2 || JobExists(j => j.Kind == JobKind.Bounty && j.TargetSystemId == g.Key)) continue;
            var sys = Galaxy.Systems[g.Key];
            string company = g.GroupBy(l => l.Company).OrderByDescending(x => x.Count()).First().Key;
            int amount = Math.Min(4, losses + 1);
            Post(new Job
            {
                Kind = JobKind.Bounty, OriginStationId = -1, TargetSystemId = g.Key, Amount = amount,
                Reward = 450 * amount + 100 * losses + (sys.Security == Security.Lawless ? 600 : 0), DeadlineDay = Day + 5,
                Poster = Capitalise(company),
                Title = $"Clear the raiders from {sys.Name}: destroy {amount} pirates ({losses} of our ships lost there)",
                Boards = BoardsNear(g.Key, 2),
            });
        }
    }

    static string Capitalise(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>A pirate who has made a name gets a name on the wanted list.</summary>
    void PostWantedJobs()
    {
        foreach (var c in Alive(CaptainRole.Pirate).Where(c => c.Kills >= 4 || c.Leader).ToList())
        {
            if (JobExists(j => j.Kind == JobKind.Wanted && j.TargetCaptainId == c.Id)) continue;
            var sys = Galaxy.Systems[c.HomeSystemId];
            var command = Galaxy.Systems.Where(s => s.Security != Security.Lawless)
                .OrderBy(s => s.Id == c.HomeSystemId ? 0 : Galaxy.Route(c.HomeSystemId, s.Id).Count).First();
            Post(new Job
            {
                Kind = JobKind.Wanted, OriginStationId = -1, TargetCaptainId = c.Id, TargetSystemId = c.HomeSystemId, Amount = 1,
                Reward = c.Bounty / 2 + 400, DeadlineDay = Day + 8, Poster = $"{command.Name} Patrol Command",
                Title = $"WANTED: {c.Name}{(c.Leader ? $", lord of {c.Outfit}" : $" of {c.Outfit}")}, {c.Kills} kills, operates around {sys.Name}. " +
                        "Contract pays on top of the bounty",
                Boards = BoardsNear(c.HomeSystemId, 2),
            });
        }
    }

    /// <summary>Mail always needs carrying: a little courier work at every station.</summary>
    void PostCourierJobs()
    {
        foreach (var st in CivilStations)
        {
            int have = Living.OpenJobs.Count(j => j.Kind == JobKind.Delivery && j.OriginStationId == st.Id);
            for (; have < 2; have++)
            {
                var near = Galaxy.Systems.Where(s => Galaxy.Route(st.SystemId, s.Id).Count <= 2).Select(s => s.Id).ToHashSet();
                var dests = Galaxy.Stations.Where(x => x.Id != st.Id && near.Contains(x.SystemId)).ToList();
                if (dests.Count == 0) break;
                var dest = Rng.Pick(dests);
                var destSys = Galaxy.Systems[dest.SystemId];
                int jumps = Galaxy.Route(st.SystemId, dest.SystemId).Count;
                int amount = Rng.Range(3, 11);
                Post(new Job
                {
                    Kind = JobKind.Delivery, OriginStationId = st.Id, TargetStationId = dest.Id, Amount = amount,
                    Reward = 220 + 260 * jumps + amount * 20 + (destSys.Security == Security.Lawless ? 500 : 0),
                    DeadlineDay = Day + 3 + jumps * 2, Poster = "Sector Post",
                    Title = $"Deliver {amount} parcels to {dest.Name} ({destSys.Name})", Boards = new List<int> { st.Id },
                });
            }
        }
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

    void SupplyDelivered(Job job, string deliverer, Station st, int playerId)
    {
        string good = Defs.GoodById[job.Good].Name;
        LogBoard(job, $"Completed by {deliverer}: {job.Title}");
        // Routine resupply is local talk; breaking a severe shortage is news.
        Report(st.SystemId, $"{deliverer} delivered {job.Amount} {good} to {st.Name}, easing the shortage there.", job.Urgent ? 1 : 0,
            silentPlayers: playerId >= 0 ? new[] { playerId } : Array.Empty<int>());
        if (playerId < 0 || !Players.TryGetValue(playerId, out var p)) return;
        p.Renown += 2;
        AddDeed(p, st.SystemId, DeedKind.Supplied, $"You're the one who brought {good} when our shelves were empty. Drinks are on us.");
    }

    void HunterKill(Captain hunter, Ship pirate)
    {
        var job = HeldJob(hunter);
        if (job == null || job.Kind != JobKind.Bounty || job.TargetSystemId != pirate.SystemId) return;
        job.Progress++;
        if (job.Progress < job.Amount) return;
        Living.NpcJobs.Remove(job);
        hunter.JobId = -1;
        hunter.Credits += job.Reward;
        hunter.Renown += 2;
        LogBoard(job, $"Completed by hunter {hunter.Name}: {job.Title}");
        Report(pirate.SystemId, $"Hunter {hunter.Name} has cleared the raiders from {Galaxy.Systems[pirate.SystemId].Name} for {job.Poster}.", 1);
    }

    /// <summary>A wanted captain is dead: whoever holds the contract and fired the shot is paid; everyone else's is void.</summary>
    void ResolveContractsOnDeath(Captain dead, Captain killerCaptain, Player killerPlayer, string killerName)
    {
        foreach (var job in Living.OpenJobs.Where(j => j.Kind == JobKind.Wanted && j.TargetCaptainId == dead.Id).ToList())
        {
            Living.OpenJobs.Remove(job);
            LogBoard(job, $"Closed: {dead.Name} was killed by {killerName}.");
        }
        foreach (var job in Living.NpcJobs.Where(j => j.Kind == JobKind.Wanted && j.TargetCaptainId == dead.Id).ToList())
        {
            Living.NpcJobs.Remove(job);
            var holder = Living.Captains.FirstOrDefault(c => c.JobId == job.Id);
            if (holder != null) holder.JobId = -1;
            if (holder != null && holder == killerCaptain)
            {
                holder.Credits += job.Reward;
                holder.Renown += 3;
                LogBoard(job, $"Completed by hunter {holder.Name}: {job.Title}");
            }
            else LogBoard(job, $"Void: {dead.Name} was killed by {killerName} before {holder?.Name ?? "the contract holder"} found them.");
        }
        foreach (var p in Players.Values)
            foreach (var job in p.Jobs.Where(j => j.Kind == JobKind.Wanted && j.TargetCaptainId == dead.Id).ToList())
            {
                p.Jobs.Remove(job);
                if (p == killerPlayer)
                {
                    p.Credits += job.Reward;
                    p.Renown += 3;
                    p.Message($"Contract complete: {dead.Name} is dead. {job.Poster} paid {job.Reward} cr.");
                    LogBoard(job, $"Completed by Captain {p.Name}: {job.Title}");
                }
                else p.Message($"Contract void: {dead.Name} was killed by {killerName}.");
            }
    }
}
