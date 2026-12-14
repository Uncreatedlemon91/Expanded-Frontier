using System;
using System.Collections.Generic;
using System.Linq;

namespace ExpandedFrontier.Sim;

// The living galaxy (docs/LIVING_GALAXY_PLAN.md): persistent captains, a history log that spreads as news, dated price
// reports, world events and local memory of what players did. All plain data so the whole state saves as JSON.

public enum CaptainRole : byte { Hauler = 0, Pirate = 1, Patrol = 2, Hunter = 3 }

/// <summary>Docked = a record at a station or pirate lair (not simulated as a ship). Flying = a real Ship. Gone = dead or retired.</summary>
public enum CaptainState : byte { Docked = 0, Flying = 1, Gone = 2 }

/// <summary>A named NPC captain who exists whether or not anyone is watching.</summary>
public sealed class Captain
{
    public int Id;
    public string Name;            // personal name; for pirates, the alias they are known by
    public string ShipName;        // what the HUD shows
    public CaptainRole Role;
    public string Outfit;          // hauling company, pirate gang, patrol command or "independent"
    public string HullId;
    public bool Leader;            // a pirate gang's lord
    public float Caution;          // 0 = reckless, 1 = timid
    public bool Smuggler;

    public CaptainState State;
    public int HomeStationId = -1; // pirates without a den: -1 (they hide out in an asteroid field)
    public int HomeSystemId;
    public int StationId = -1;     // where they are docked now (-1 at a lair)
    public int SystemId;
    public float ReadyDay;         // stays docked until this in-game day
    public int ShipId = -1;
    public float HullFrac = 1;

    public int Credits, Kills, Trips, Renown, Bounty;
    public int JobId = -1;         // a contract this captain holds
    public int EventId = -1;       // a world event they are part of (blockade)
    public string Fate;            // how they left the story

    /// <summary>News and prices carried from the last station, delivered to the next (GDD §12: news travels).</summary>
    public Knowledge Carried = new();

    public bool Alive => State != CaptainState.Gone;
}

public sealed class NewsItem
{
    public int Id;
    public float Day;
    public int SystemId;
    public string Text;
    /// <summary>0 = local chatter (never leaves the system), 1 = minor, 2 = notable, 3 = major.</summary>
    public int Importance;
    public int EventId = -1;
    public bool EventEnd;
}

/// <summary>Prices at one station as somebody saw them on <see cref="Day"/>. Immutable once made.</summary>
public sealed class PriceReport
{
    public int StationId;
    public float Day;
    public int Hops;               // how many relays by word of mouth (each adds delay)
    public Dictionary<string, int> Buy = new(), Sell = new();
}

/// <summary>What one station, captain or player knows: which news items (and since when) and dated price reports.</summary>
public sealed class Knowledge
{
    public Dictionary<int, float> News = new();          // news id -> day learned
    public Dictionary<int, PriceReport> Prices = new();  // station id -> newest report known

    public bool Knows(int newsId) => News.ContainsKey(newsId);

    /// <summary>Returns true when this was new.</summary>
    public bool Learn(NewsItem n, float day) => News.TryAdd(n.Id, day);

    public bool Learn(PriceReport r)
    {
        if (r == null) return false;
        if (Prices.TryGetValue(r.StationId, out var old) && old.Day >= r.Day) return false;
        Prices[r.StationId] = r;
        return true;
    }

    public Knowledge Clone() => new() { News = new Dictionary<int, float>(News), Prices = new Dictionary<int, PriceReport>(Prices) };
}

public enum EventKind : byte { Blockade = 0, Accident = 1, Crackdown = 2 }

public sealed class WorldEvent
{
    public int Id;
    public EventKind Kind;
    public int SystemId;
    public int StationId = -1;
    public int GateId = -1;
    public int LeaderId = -1;
    public string Gang;
    public float StartDay, EndDay;
    public bool Over;
    public int StartNewsId = -1, EndNewsId = -1;
}

public sealed class BoardEntry { public float Day; public string Text; }

public enum DeedKind : byte { Supplied = 0, KilledRaider = 1, AttackedCivilian = 2, WatchedBurn = 3, KilledNotorious = 4 }

/// <summary>Something a player did that the locals remember (and will mention).</summary>
public sealed class Deed
{
    public float Day;
    public int SystemId;
    public DeedKind Kind;
    public string Remark;
    public HashSet<int> ToldAt = new();
}

/// <summary>Everything about the living galaxy that changes and must be saved.</summary>
public sealed class LivingState
{
    public List<Captain> Captains = new();
    public List<NewsItem> News = new();
    public Dictionary<int, Knowledge> StationIntel = new();
    public List<Job> OpenJobs = new();
    public List<Job> NpcJobs = new();           // contracts held by NPC captains
    public List<WorldEvent> Events = new();
    public Dictionary<int, List<BoardEntry>> BoardLog = new();
    public List<Loss> Losses = new();           // recent civilian losses, which make companies post bounties
    public int NextCaptainId = 1, NextNewsId = 1, NextEventId = 1;

    public sealed class Loss { public float Day; public int SystemId; public string Company; }
}

/// <summary>Name pools drawn from many Earth cultures, mixed as GDD §6.6 describes.</summary>
public static class Names
{
    public static readonly string[] First =
    {
        "Amara", "Ines", "Tomasz", "Kenji", "Sora", "Lucía", "Oluwaseun", "Mirela", "Arjun", "Freya", "Dmitri", "Nadia",
        "Kwame", "Yuki", "Mateo", "Hana", "Rashid", "Ingrid", "Thabo", "Leila", "Bjorn", "Priya", "Joaquín", "Aiyana",
        "Emeka", "Svetlana", "Kaito", "Zainab", "Ruairi", "Ximena", "Anh", "Tariq", "Elif", "Kofi", "Marisol", "Tane",
    };

    public static readonly string[] Last =
    {
        "Okafor", "Duarte", "Nowak", "Takeda", "Ibe", "Fernández", "Adeyemi", "Popescu", "Rao", "Lindqvist", "Volkov",
        "Haddad", "Mensah", "Sato", "Quispe", "Kim", "Farouk", "Halvorsen", "Ndlovu", "Karimi", "Eriksen", "Iyer",
        "Castillo", "Begay", "Nwosu", "Orlova", "Morioka", "Bello", "Ó Briain", "Huerta", "Tran", "Aziz", "Demir",
        "Asante", "Reyes", "Ngata",
    };

    public static readonly string[] PirateAdjective = { "Red", "Grim", "Lucky", "Iron", "Mad", "Silent", "Black", "Pale", "Rusty", "Old", "Cold", "Smiling" };
    public static readonly string[] PirateNoun = { "Jack", "Vex", "Morrigan", "Kestrel", "Hound", "Teodora", "Rook", "Anansi", "Magpie", "Saint", "Widow", "Coyote" };
    public static readonly string[] Gangs = { "the Rust Fangs", "the Hollow Crown", "the Silent Choir", "the Ninth Tide" };
    public static readonly string[] FreighterNames =
    {
        "Ceres", "Odyssey", "Bounty", "Marigold", "Tortoise", "Lantern", "Ardent", "Juniper", "Kittiwake", "Patience",
        "Old Faithful", "Sunrise", "Tamarind", "Bellwether", "Good Hope", "Saffron", "Magnolia", "Steady Hand",
    };
    public static readonly string[] PatrolNames = { "Vigil", "Aegis", "Warden", "Sentinel", "Lictor", "Bulwark", "Halberd" };

    public static string Person(Rng r) => $"{r.Pick(First)} {r.Pick(Last)}";
    public static string Surname(string person) => person.Contains(' ') ? person[(person.IndexOf(' ') + 1)..] : person;
}
