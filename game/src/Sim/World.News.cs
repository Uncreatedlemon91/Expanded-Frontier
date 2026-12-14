using System;
using System.Collections.Generic;
using System.Linq;

namespace ExpandedFrontier.Sim;

// Information is local, delayed and carried (docs/LIVING_GALAXY_PLAN.md, phase 4), and the world remembers what the
// player did in proportion to how much it mattered (phase 5).
public sealed partial class World
{
    public const float NewsDaysPerJump = 1.5f;   // word of mouth along a hyperlane, without a ship to carry it
    const int NewsLogCap = 600;

    Dictionary<int, NewsItem> _newsIndex;
    readonly Dictionary<int, List<PriceReport>> _ownPriceHistory = new();   // recent snapshots of each station's own prices

    public NewsItem NewsById(int id)
    {
        if (_newsIndex == null || _newsIndex.Count != Living.News.Count) _newsIndex = Living.News.ToDictionary(n => n.Id);
        return _newsIndex.GetValueOrDefault(id);
    }

    /// <summary>
    /// Records something that happened. Stations in that system know at once, and so do players there:
    /// in space they hear it on comms (local chatter included); docked they hear it from the station (importance 1+).
    /// Players in <paramref name="silentPlayers"/> learn it without a message (they were told directly).
    /// </summary>
    public NewsItem Report(int systemId, string text, int importance, int eventId = -1, bool eventEnd = false, int[] silentPlayers = null)
    {
        var n = new NewsItem { Id = Living.NextNewsId++, Day = Day, SystemId = systemId, Text = text, Importance = importance, EventId = eventId, EventEnd = eventEnd };
        Living.News.Add(n);
        if (Living.News.Count > NewsLogCap) PruneNews();
        foreach (var st in Galaxy.Systems[systemId].Stations) Living.StationIntel[st.Id].Learn(n, Day);
        foreach (var p in Players.Values)
        {
            if (p.Dead || p.Ship.SystemId != systemId) continue;
            if (importance == 0 && p.IsDocked) continue;
            p.Intel.Learn(n, Day);
            if (silentPlayers != null && silentPlayers.Contains(p.Id)) continue;
            if (p.Connected) p.Message((p.IsDocked ? "Station news: " : "Comms: ") + text);
        }
        return n;
    }

    void PruneNews()
    {
        int drop = Living.News.Count - NewsLogCap + 100;
        var gone = Living.News.Take(drop).Select(n => n.Id).ToHashSet();
        // Never forget an active event's headline: it is how people know to avoid it.
        gone.ExceptWith(Living.Events.Where(e => !e.Over).Select(e => e.StartNewsId));
        Living.News.RemoveAll(n => gone.Contains(n.Id));
        void Forget(Knowledge k) { foreach (var id in gone) k.News.Remove(id); }
        foreach (var k in Living.StationIntel.Values) Forget(k);
        foreach (var p in Players.Values) Forget(p.Intel);
        foreach (var c in Living.Captains) Forget(c.Carried);
        _newsIndex = null;
    }

    /// <summary>A station always knows its own live prices.</summary>
    PriceReport RecordOwnPrices(Station st)
    {
        var m = Economy.Markets[st.Id];
        var r = new PriceReport { StationId = st.Id, Day = Day, Hops = 0 };
        foreach (var g in m.Stock.Keys)
        {
            r.Buy[g] = m.BuyPrice(g);
            r.Sell[g] = m.SellPrice(g);
        }
        Living.StationIntel[st.Id].Prices[st.Id] = r;
        return r;
    }

    /// <summary>What a ship leaving this station carries: recent news and every price report the station holds.</summary>
    Knowledge PackKnowledge(int stationId)
    {
        RecordOwnPrices(Galaxy.StationById(stationId));
        var k = Living.StationIntel[stationId];
        var pack = new Knowledge { Prices = new Dictionary<int, PriceReport>(k.Prices) };
        foreach (var (id, learned) in k.News)
            if (Day - learned < 15) pack.News[id] = learned;
        return pack;
    }

    void Merge(Knowledge into, Knowledge from)
    {
        foreach (var id in from.News.Keys) into.News.TryAdd(id, Day);
        foreach (var r in from.Prices.Values) into.Learn(r);
    }

    /// <summary>
    /// Word of mouth: stations in one system share everything at once, and anything a station has known for
    /// <see cref="NewsDaysPerJump"/> days reaches the systems next door. Price reports slow down with every relay.
    /// </summary>
    internal void DiffuseNews()
    {
        foreach (var st in Galaxy.Stations)
        {
            var own = RecordOwnPrices(st);
            if (!_ownPriceHistory.TryGetValue(st.Id, out var hist)) _ownPriceHistory[st.Id] = hist = new List<PriceReport>();
            hist.Add(own);
            if (hist.Count > 12) hist.RemoveAt(0);
        }

        foreach (var sys in Galaxy.Systems)
            foreach (var a in sys.Stations)
                foreach (var b in sys.Stations)
                    if (a != b) Merge(Living.StationIntel[b.Id], Living.StationIntel[a.Id]);

        var pendingNews = new List<(Knowledge to, int id)>();
        var pendingPrices = new List<(Knowledge to, PriceReport r)>();
        foreach (var (x, y) in Galaxy.Lanes)
            foreach (var (from, to) in new[] { (x, y), (y, x) })
                foreach (var sa in Galaxy.Systems[from].Stations)
                {
                    var ka = Living.StationIntel[sa.Id];
                    foreach (var sb in Galaxy.Systems[to].Stations)
                    {
                        var kb = Living.StationIntel[sb.Id];
                        foreach (var (id, learned) in ka.News)
                            if (learned <= Day - NewsDaysPerJump && !kb.Knows(id) && NewsById(id) is { Importance: >= 1 })
                                pendingNews.Add((kb, id));
                        // A station's own prices leave as they were a jump's time ago; relayed reports slow with every hop.
                        var own = _ownPriceHistory.TryGetValue(sa.Id, out var hist) ? hist.LastOrDefault(r => r.Day <= Day - NewsDaysPerJump) : null;
                        foreach (var r in ka.Prices.Values.Where(r => r.StationId != sa.Id).Append(own))
                            if (r != null && r.Day <= Day - NewsDaysPerJump * (r.Hops + 1) && (!kb.Prices.TryGetValue(r.StationId, out var o) || o.Day < r.Day))
                                pendingPrices.Add((kb, r));
                    }
                }
        foreach (var (k, id) in pendingNews) k.News.TryAdd(id, Day);
        foreach (var (k, r) in pendingPrices)
            k.Learn(new PriceReport { StationId = r.StationId, Day = r.Day, Hops = r.Hops + 1, Buy = r.Buy, Sell = r.Sell });
    }

    public static string Age(float days) => days < 0.5f ? "today" : days < 1.5f ? "1 day old" : $"{days:0} days old";

    /// <summary>Docking swaps news: the player tells what they know, and hears what the station knows.</summary>
    void PlayerDockedIntel(Player p, Station st)
    {
        var intel = Living.StationIntel[st.Id];
        RecordOwnPrices(st);
        Merge(intel, p.Intel);
        var fresh = intel.News.Keys.Where(id => !p.Intel.Knows(id)).Select(NewsById).Where(n => n != null).ToList();
        foreach (var n in fresh) p.Intel.Learn(n, Day);
        foreach (var r in intel.Prices.Values) p.Intel.Learn(r);

        var headline = fresh.Where(n => n.Importance >= 1).OrderByDescending(n => n.Importance).ThenByDescending(n => n.Day).ToList();
        foreach (var n in headline.Take(3)) p.Message($"[{st.Name} · {Age(Day - n.Day)}] {n.Text}");
        if (headline.Count > 3) p.Message($"[{st.Name}] {headline.Count - 3} more reports in the station bar.");

        foreach (var d in p.Deeds.Where(d => d.SystemId == st.SystemId && Day - d.Day < 20 && !d.ToldAt.Contains(st.Id)).OrderByDescending(d => d.Day).Take(1))
        {
            d.ToldAt.Add(st.Id);
            p.Message($"{Speaker(d, st)} at {st.Name}: \"{d.Remark}\"");
        }
    }

    /// <summary>Docked captains keep hearing what arrives at the station; only real headlines interrupt them.</summary>
    void ListenAtTheBar()
    {
        foreach (var p in Players.Values)
        {
            if (!p.IsDocked || p.Dead) continue;
            var st = Galaxy.StationById(p.DockedStationId);
            foreach (var r in Living.StationIntel[st.Id].Prices.Values) p.Intel.Learn(r);
            foreach (var id in Living.StationIntel[st.Id].News.Keys.Where(id => !p.Intel.Knows(id)).ToList())
            {
                var n = NewsById(id);
                if (n == null) continue;
                p.Intel.Learn(n, Day);
                if (n.Importance >= 2 && p.Connected) p.Message($"[{st.Name} · {Age(Day - n.Day)}] {n.Text}");
            }
        }
    }

    static readonly string[] Speakers = { "A dockhand", "The quartermaster", "A freighter pilot at the bar", "The bartender", "A mechanic" };

    public static string Speaker(Deed d, Station st) => Speakers[(int)(Math.Abs(d.Day * 7919) + st.Id * 31 + (int)d.Kind) % Speakers.Length];

    /// <summary>What the locals say about this player here (most recent first).</summary>
    public IEnumerable<string> RemarksAt(Player p, Station st) =>
        p.Deeds.Where(d => d.SystemId == st.SystemId && Day - d.Day < 20).OrderByDescending(d => d.Day).Take(5)
            .Select(d => $"{Speaker(d, st)}: \"{d.Remark}\"");

    void AddDeed(Player p, int systemId, DeedKind kind, string remark)
    {
        if (p.Deeds.Any(d => d.Kind == kind && d.SystemId == systemId && Day - d.Day < 1)) return;
        p.Deeds.Add(new Deed { Day = Day, SystemId = systemId, Kind = kind, Remark = remark });
        if (p.Deeds.Count > 40) p.Deeds.RemoveAt(0);
    }

    void RememberAttack(Player p, Ship victim) =>
        AddDeed(p, victim.SystemId, DeedKind.AttackedCivilian, $"Don't think we didn't see you open fire on {victim.Name}. Folk here have long memories.");

    // ------------------------------------------------------------------ Renown

    public sealed record Notable(string Name, string Role, int Renown, string Record, bool IsPlayer, int PlayerId);

    /// <summary>Everyone with a reputation, NPCs and players ranked by the same measure.</summary>
    public List<Notable> Notables()
    {
        var list = Living.Captains.Where(c => c.Alive).Select(c => new Notable(c.Name, c.Role switch
        {
            CaptainRole.Hauler => $"Hauler, {c.Outfit}",
            CaptainRole.Pirate => c.Leader ? $"Pirate lord of {c.Outfit}" : $"Pirate, {c.Outfit}",
            CaptainRole.Patrol => $"Patrol, {c.ShipName}",
            _ => "Bounty hunter",
        }, c.Renown, c.Role switch
        {
            CaptainRole.Hauler => $"{c.Trips} runs",
            CaptainRole.Pirate => $"{c.Kills} kills, bounty {c.Bounty:N0} cr",
            _ => $"{c.Kills} kills",
        }, false, -1)).ToList();
        list.AddRange(Players.Values.Select(p => new Notable($"Captain {p.Name}", "Independent captain", p.Renown, $"{p.Kills} kills", true, p.Id)));
        return list.OrderByDescending(n => n.Renown).ThenBy(n => n.IsPlayer).ToList();
    }

    /// <summary>The player's place among everyone with a name: 1 = the most famous.</summary>
    public int RankOf(Player p) => Notables().FindIndex(n => n.IsPlayer && n.PlayerId == p.Id) + 1;
}
