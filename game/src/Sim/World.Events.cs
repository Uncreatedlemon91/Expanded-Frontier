using System.Linq;

namespace ExpandedFrontier.Sim;

// Events that start, run and end on their own clock, whether or not a player is anywhere near
// (docs/LIVING_GALAXY_PLAN.md, phase 3).
public sealed partial class World
{
    public bool CrackdownIn(int systemId) => Living.Events.Any(e => !e.Over && e.Kind == EventKind.Crackdown && e.SystemId == systemId);

    internal void StepEvents()
    {
        foreach (var ev in Living.Events.Where(e => !e.Over && Day >= e.EndDay).ToList())
        {
            var sys = Galaxy.Systems[ev.SystemId];
            switch (ev.Kind)
            {
                case EventKind.Blockade:
                    var lord = CaptainById(ev.LeaderId);
                    EndEvent(ev, $"{lord?.Name ?? "The pirates"} and {ev.Gang} have lifted the blockade of {sys.Name}. The lanes are open again.", 1);
                    break;
                case EventKind.Accident:
                    EndEvent(ev, $"{Galaxy.StationById(ev.StationId).Name} is back in production after repairs.", 1);
                    break;
                case EventKind.Crackdown:
                    EndEvent(ev, $"{sys.Name} Patrol Command has ended its crackdown on smuggling.", 1);
                    break;
            }
        }
        Living.Events.RemoveAll(e => e.Over && Day - e.EndDay > 30);

        // Called twice a day: roughly a blockade every five days, an accident a week, a crackdown every ten days.
        if (!SpawnNpcs || Living.Events.Count(e => !e.Over) >= 2) return;
        float roll = Rng.NextFloat();
        if (roll < 0.10f) StartBlockade();
        else if (roll < 0.17f) StartAccident();
        else if (roll < 0.22f) StartCrackdown();
    }

    public void EndEvent(WorldEvent ev, string text, int importance)
    {
        if (ev.Over) return;
        ev.Over = true;
        ev.EndDay = Day;
        if (ev.Kind == EventKind.Accident) Economy.Halted.Remove(ev.StationId);
        foreach (var c in Living.Captains.Where(c => c.EventId == ev.Id)) c.EventId = -1;
        // Blockaders still out there go home when they hear.
        foreach (var sys in Systems.Values)
            foreach (var s in sys.Ships)
                if (s.Ai is PirateAi pa && pa.EventId == ev.Id) pa.RaidEnds = Time;
        ev.EndNewsId = Report(ev.SystemId, text, importance, ev.Id, eventEnd: true).Id;
    }

    WorldEvent NewEvent(EventKind kind, int systemId, float days)
    {
        var ev = new WorldEvent { Id = Living.NextEventId++, Kind = kind, SystemId = systemId, StartDay = Day, EndDay = Day + days };
        Living.Events.Add(ev);
        return ev;
    }

    /// <summary>A pirate lord takes their gang to sit on a gate in border space and rob everything that comes through.</summary>
    public WorldEvent StartBlockade()
    {
        var lord = Alive(CaptainRole.Pirate).Where(c => c.Leader && c.EventId < 0).OrderByDescending(c => c.Renown).FirstOrDefault();
        if (lord == null) return null;
        var targets = Galaxy.Systems.Where(s => s.Security == Security.Border && !Living.Events.Any(e => !e.Over && e.SystemId == s.Id)).ToList();
        if (targets.Count == 0) return null;
        var sys = targets.OrderBy(s => Galaxy.Route(lord.HomeSystemId, s.Id).Count).First();
        // Sit on the gate toward the core: that is where the freight comes from.
        var gate = sys.Gates.OrderBy(g => Galaxy.Systems[g.TargetSystemId].Security).First();

        var ev = NewEvent(EventKind.Blockade, sys.Id, Rng.Range(2.5f, 4f));
        ev.LeaderId = lord.Id;
        ev.Gang = lord.Outfit;
        ev.GateId = gate.Id;
        foreach (var c in Alive(CaptainRole.Pirate).Where(c => c.Outfit == lord.Outfit && c.EventId < 0)
                     .OrderByDescending(c => c.Leader).ThenByDescending(c => c.Renown).Take(3))
            JoinBlockade(c, ev);
        ev.StartNewsId = Report(sys.Id, $"{lord.Name} and {lord.Outfit} are blockading the {Galaxy.Systems[gate.TargetSystemId].Name} gate in {sys.Name}. " +
                                        "Freighters are advised to stay away.", 2, ev.Id).Id;
        return ev;
    }

    /// <summary>Docked pirates set out at once; ones already raiding change course for the gate.</summary>
    void JoinBlockade(Captain c, WorldEvent ev)
    {
        c.EventId = ev.Id;
        if (c.State == CaptainState.Docked) { c.ReadyDay = Day; return; }
        var s = c.ShipId >= 0 ? Systems[c.SystemId].Get(c.ShipId) : null;
        if (s?.Ai is not PirateAi ai || ai.Returning) return;
        ai.EventId = ev.Id;
        ai.Route = Galaxy.Route(s.SystemId, ev.SystemId);
        ai.Home = ai.Wander = Galaxy.GateById(ev.GateId).Position * 0.8f + Rng.InCircle(15);
        ai.RaidEnds = ev.EndDay * Defs.DayLength;
        ai.TargetId = -1;
    }

    static string Facility(string stationType) => stationType switch
    {
        "mining" => "ore processor",
        "refinery" => "smelter",
        "agri" => "hydroponics bay",
        "industrial" => "fabrication line",
        "capital" => "pharmaceutical plant",
        _ => "main reactor",
    };

    /// <summary>An accident stops a station's production for a few days, and shortages ripple out from it.</summary>
    public WorldEvent StartAccident()
    {
        var candidates = CivilStations.Where(s => !Economy.Halted.Contains(s.Id)).ToList();
        if (candidates.Count == 0) return null;
        var st = Rng.Pick(candidates);
        var ev = NewEvent(EventKind.Accident, st.SystemId, Rng.Range(2f, 4f));
        ev.StationId = st.Id;
        Economy.Halted.Add(st.Id);
        ev.StartNewsId = Report(st.SystemId, $"An explosion in the {Facility(st.TypeId)} at {st.Name} has stopped production. Repairs will take days.", 2, ev.Id).Id;
        return ev;
    }

    /// <summary>A patrol command puts every ship it has into space and scans everything that moves.</summary>
    public WorldEvent StartCrackdown()
    {
        var candidates = Galaxy.Systems.Where(s => s.Security != Security.Lawless && !CrackdownIn(s.Id)).ToList();
        if (candidates.Count == 0) return null;
        var sys = Rng.Pick(candidates);
        var ev = NewEvent(EventKind.Crackdown, sys.Id, Rng.Range(2f, 3f));
        foreach (var c in Alive(CaptainRole.Patrol).Where(c => c.HomeSystemId == sys.Id && c.State == CaptainState.Docked)) c.ReadyDay = Day;
        ev.StartNewsId = Report(sys.Id, $"{sys.Name} Patrol Command has announced a crackdown on smuggling. Expect every ship to be scanned.", 1, ev.Id).Id;
        return ev;
    }
}
