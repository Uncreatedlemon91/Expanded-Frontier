using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace ExpandedFrontier.Sim;

// What the host sends to clients. Shared by the local host view and remote clients so both render the same way.

public struct ShipSnap
{
    public int Id, PlayerId;
    public byte Hull;              // index into Defs.Hulls
    public Faction Faction;
    public Vector2 Pos, Vel;
    public float Heading;
    public float ShieldFrac, HullFrac, Thrust, SideThrust, RevThrust;
    public float HeatFrac;         // 0..1 of heat capacity, for engine and weapon visuals
    public byte Engine;            // index into Defs.Modules + 1 of the fitted engine; 0 = none
    public bool Boosting, WarpIn, Overheated;
    public string Name;
}

public struct ProjectileSnap
{
    public int Id;
    public byte Kind;
    public Vector2 Pos, Vel;
    public float HeatFrac;         // the firing ship's heat when fired, for visuals
}

public sealed class SystemSnapshot
{
    public long Tick;
    public float Time;
    public int SystemId;
    public List<ShipSnap> Ships = new();
    public List<ProjectileSnap> Projectiles = new();
    public List<SimEvent> Events = new();

    public static SystemSnapshot Build(World w, SystemState sys)
    {
        var snap = new SystemSnapshot { Tick = w.Tick, Time = w.Time, SystemId = sys.SystemId };
        foreach (var s in sys.Ships)
        {
            snap.Ships.Add(new ShipSnap
            {
                Id = s.Id, PlayerId = s.PlayerId, Hull = (byte)Array.IndexOf(Defs.Hulls, s.Fitting.Hull), Faction = s.Faction,
                Pos = s.Pos, Vel = s.Vel, Heading = s.Heading,
                ShieldFrac = s.Stats.ShieldMax > 0 ? s.Shield / s.Stats.ShieldMax : 0, HullFrac = s.HullHp / s.Stats.HullMax,
                Thrust = s.Thrust, SideThrust = s.SideThrust, RevThrust = s.RevThrust,
                HeatFrac = s.Stats.HeatCapacity > 0 ? s.Heat / s.Stats.HeatCapacity : 0, Engine = EngineOf(s),
                Boosting = s.Boosting, WarpIn = s.WarpInTimer > 0, Overheated = s.Overheated, Name = s.Name,
            });
        }
        foreach (var p in sys.Projectiles)
            snap.Projectiles.Add(new ProjectileSnap { Id = p.Id, Kind = p.WeaponKind, Pos = p.Pos, Vel = p.Vel, HeatFrac = p.HeatFrac });
        snap.Events.AddRange(sys.Events);
        return snap;
    }

    /// <summary>The first fitted engine module, as index into Defs.Modules + 1 (0 = none).</summary>
    static byte EngineOf(Ship s)
    {
        foreach (var m in s.Fitting.Installed)
            if (m.Slot == SlotType.Engine) return (byte)(Array.IndexOf(Defs.Modules, m) + 1);
        return 0;
    }

    static byte Unit(float f) => (byte)(Math.Clamp(float.IsFinite(f) ? f : 0, 0, 1) * 255);

    public byte[] Serialize()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(Tick); bw.Write(Time); bw.Write(SystemId);
        bw.Write((ushort)Ships.Count);
        foreach (var s in Ships)
        {
            bw.Write(s.Id); bw.Write(s.PlayerId); bw.Write(s.Hull); bw.Write((byte)s.Faction);
            bw.Write(s.Pos.X); bw.Write(s.Pos.Y); bw.Write(s.Vel.X); bw.Write(s.Vel.Y); bw.Write(s.Heading);
            bw.Write((byte)(Math.Clamp(s.ShieldFrac, 0, 1) * 255)); bw.Write((byte)(Math.Clamp(s.HullFrac, 0, 1) * 255));
            bw.Write((byte)(Math.Clamp(s.Thrust, 0, 2.5f) * 100));
            bw.Write((sbyte)(Math.Clamp(s.SideThrust, -1, 1) * 127));
            bw.Write(Unit(s.RevThrust)); bw.Write(Unit(s.HeatFrac)); bw.Write(s.Engine);
            bw.Write((byte)((s.Boosting ? 1 : 0) | (s.WarpIn ? 2 : 0) | (s.Overheated ? 4 : 0)));
            bw.Write(s.Name ?? "");
        }
        bw.Write((ushort)Projectiles.Count);
        foreach (var p in Projectiles)
        {
            bw.Write(p.Id); bw.Write(p.Kind);
            bw.Write(p.Pos.X); bw.Write(p.Pos.Y); bw.Write(p.Vel.X); bw.Write(p.Vel.Y); bw.Write(Unit(p.HeatFrac));
        }
        bw.Write((ushort)Events.Count);
        foreach (var e in Events)
        {
            bw.Write((byte)e.Kind); bw.Write(e.Pos.X); bw.Write(e.Pos.Y); bw.Write(e.Size); bw.Write(e.ShipId); bw.Write(e.Weapon);
        }
        return ms.ToArray();
    }

    public static SystemSnapshot Deserialize(byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var br = new BinaryReader(ms);
        var snap = new SystemSnapshot { Tick = br.ReadInt64(), Time = br.ReadSingle(), SystemId = br.ReadInt32() };
        int n = br.ReadUInt16();
        for (int i = 0; i < n; i++)
        {
            var s = new ShipSnap
            {
                Id = br.ReadInt32(), PlayerId = br.ReadInt32(), Hull = br.ReadByte(), Faction = (Faction)br.ReadByte(),
                Pos = new Vector2(br.ReadSingle(), br.ReadSingle()), Vel = new Vector2(br.ReadSingle(), br.ReadSingle()),
                Heading = br.ReadSingle(), ShieldFrac = br.ReadByte() / 255f, HullFrac = br.ReadByte() / 255f, Thrust = br.ReadByte() / 100f,
                SideThrust = br.ReadSByte() / 127f, RevThrust = br.ReadByte() / 255f, HeatFrac = br.ReadByte() / 255f, Engine = br.ReadByte(),
            };
            byte flags = br.ReadByte();
            s.Boosting = (flags & 1) != 0; s.WarpIn = (flags & 2) != 0; s.Overheated = (flags & 4) != 0;
            s.Name = br.ReadString();
            snap.Ships.Add(s);
        }
        n = br.ReadUInt16();
        for (int i = 0; i < n; i++)
            snap.Projectiles.Add(new ProjectileSnap
            {
                Id = br.ReadInt32(), Kind = br.ReadByte(),
                Pos = new Vector2(br.ReadSingle(), br.ReadSingle()), Vel = new Vector2(br.ReadSingle(), br.ReadSingle()),
                HeatFrac = br.ReadByte() / 255f,
            });
        n = br.ReadUInt16();
        for (int i = 0; i < n; i++)
            snap.Events.Add(new SimEvent
            {
                Kind = (SimEventKind)br.ReadByte(), Pos = new Vector2(br.ReadSingle(), br.ReadSingle()), Size = br.ReadSingle(), ShipId = br.ReadInt32(), Weapon = br.ReadByte(),
            });
        return snap;
    }
}

public sealed class MarketRow { public string Good; public int Stock, Buy, Sell; }
public sealed class JobView { public int Id; public JobKind Kind; public string Title, Poster, Good; public int Reward, Progress, Amount; public float DaysLeft; public int TargetStationId, TargetSystemId; }
public sealed class NewsView { public string Text; public float AgeDays; public int Importance, SystemId; }
public sealed class PriceIntelView { public int StationId; public float AgeDays; public Dictionary<string, int> Buy = new(), Sell = new(); }
public sealed class EventView { public int SystemId; public EventKind Kind; public float AgeDays; public string Text; }
public sealed class NotableView { public string Name, Role, Record; public int Renown; public bool IsYou; }
public sealed class OtherPlayerView { public int Id; public string Name; public int SystemId; public bool Docked, Connected; }

/// <summary>Private state for one player: credits, ship, cargo, jobs and, when docked, the station's market.</summary>
public sealed class PlayerView
{
    public int PlayerId;
    public string Name;
    public int Credits;
    public int SystemId;
    public int ShipId;
    public int DockedStationId = -1;
    public bool Dead;
    public float RespawnTimer;
    public float Day;
    public string HullId;
    public string[] Modules;
    public float Hull, HullMax, Shield, ShieldMax, Heat, HeatCap, PowerDraw, PowerOut, MaxSpeed;
    public bool Overheated;
    public Dictionary<string, int> Cargo = new();
    public int CargoCap;
    public int Bounty;
    public Dictionary<int, float> Wanted = new();
    public List<JobView> Jobs = new();
    public List<string> Messages = new();
    public List<MarketRow> Market = new();
    public List<JobView> StationJobs = new();
    public List<OtherPlayerView> Players = new();
    // The living galaxy: what this captain knows, and who they are in it.
    public int Renown, Rank, RankOutOf;
    public List<EventView> KnownEvents = new();     // active events this captain has heard of (always sent, for the map)
    public List<NewsView> News = new();             // docked only: news this captain has heard, newest first
    public List<string> Remarks = new();            // docked only: what the locals say about you
    public List<NotableView> Notables = new();      // docked only: the most famous names in the sector
    public List<string> BoardLog = new();           // docked only: who posted and took work here
    public List<PriceIntelView> PriceIntel = new(); // docked only: last-known prices elsewhere

    static readonly JsonSerializerOptions Opts = new() { IncludeFields = true };

    static JobView ToView(World w, Job j) => new()
    {
        Id = j.Id, Kind = j.Kind, Title = j.Title, Poster = j.Poster, Good = j.Good, Reward = j.Reward, Progress = j.Progress, Amount = j.Amount,
        DaysLeft = j.DeadlineDay - w.Day, TargetStationId = j.TargetStationId, TargetSystemId = j.TargetSystemId,
    };

    /// <summary>Builds the view and drains the player's pending messages.</summary>
    public static PlayerView Build(World w, Player p)
    {
        var s = p.Ship;
        var v = new PlayerView
        {
            PlayerId = p.Id, Name = p.Name, Credits = p.Credits, SystemId = s.SystemId, ShipId = s.Id,
            DockedStationId = p.DockedStationId, Dead = p.Dead, RespawnTimer = p.RespawnTimer, Day = w.Day,
            HullId = s.Fitting.HullId, Modules = (string[])s.Fitting.Modules.Clone(),
            Hull = MathF.Max(0, s.HullHp), HullMax = s.Stats.HullMax, Shield = s.Shield, ShieldMax = s.Stats.ShieldMax,
            Heat = s.Heat, HeatCap = s.Stats.HeatCapacity, PowerDraw = s.Stats.PowerDraw, PowerOut = s.Stats.PowerOutput,
            MaxSpeed = s.Stats.MaxSpeed, Overheated = s.Overheated, Cargo = new Dictionary<string, int>(s.Cargo), CargoCap = s.Stats.Cargo,
            Bounty = p.Bounty, Wanted = new Dictionary<int, float>(p.Wanted),
            Jobs = p.Jobs.Select(j => ToView(w, j)).ToList(),
            Messages = p.PendingMessages.ToList(),
            Players = w.Players.Values.Where(o => o.Id != p.Id).Select(o => new OtherPlayerView
                { Id = o.Id, Name = o.Name, SystemId = o.Ship.SystemId, Docked = o.IsDocked, Connected = o.Connected }).ToList(),
        };
        p.PendingMessages.Clear();
        v.Renown = p.Renown;
        foreach (var e in w.Living.Events)
        {
            if (e.StartNewsId < 0 || !p.Intel.Knows(e.StartNewsId) || (e.EndNewsId >= 0 && p.Intel.Knows(e.EndNewsId))) continue;
            v.KnownEvents.Add(new EventView { SystemId = e.SystemId, Kind = e.Kind, AgeDays = w.Day - e.StartDay, Text = w.NewsById(e.StartNewsId)?.Text });
        }
        if (p.IsDocked)
        {
            var st = w.Galaxy.StationById(p.DockedStationId);
            v.News = p.Intel.News.Keys.Select(w.NewsById).Where(n => n != null).OrderByDescending(n => n.Day).Take(30)
                .Select(n => new NewsView { Text = n.Text, AgeDays = w.Day - n.Day, Importance = n.Importance, SystemId = n.SystemId }).ToList();
            v.Remarks = w.RemarksAt(p, st).ToList();
            var notables = w.Notables();
            v.Rank = notables.FindIndex(n => n.IsPlayer && n.PlayerId == p.Id) + 1;
            v.RankOutOf = notables.Count;
            v.Notables = notables.Take(10).Select(n => new NotableView { Name = n.Name, Role = n.Role, Record = n.Record, Renown = n.Renown, IsYou = n.IsPlayer && n.PlayerId == p.Id }).ToList();
            v.BoardLog = w.BoardLogAt(st.Id).Reverse().Select(b => $"{World.Age(w.Day - b.Day)}: {b.Text}").ToList();
            v.PriceIntel = p.Intel.Prices.Values.Where(r => r.StationId != st.Id)
                .Select(r => new PriceIntelView { StationId = r.StationId, AgeDays = w.Day - r.Day, Buy = r.Buy, Sell = r.Sell }).ToList();
            var m = w.Economy.Markets[p.DockedStationId];
            foreach (var g in Defs.Goods)
                if (m.Trades(g.Id))
                    v.Market.Add(new MarketRow { Good = g.Id, Stock = (int)m.Stock[g.Id], Buy = m.BuyPrice(g.Id), Sell = m.SellPrice(g.Id) });
            v.StationJobs = w.JobsAt(p.DockedStationId).Select(j => ToView(w, j)).ToList();
        }
        return v;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Opts);
    public static PlayerView FromJson(string json) => JsonSerializer.Deserialize<PlayerView>(json, Opts);
}

/// <summary>Host save file: the seed regenerates the galaxy; only dynamic state is stored.</summary>
public sealed class SaveGame
{
    public int Version = 2;
    public ulong Seed;
    public float Time;
    public int NextJobId;
    public Dictionary<int, Dictionary<string, float>> MarketStock = new();
    public List<SavedPlayer> Players = new();
    /// <summary>v2: the whole living galaxy (captains, news, station knowledge, jobs, events). Null in v1 saves.</summary>
    public LivingState Living;

    public sealed class SavedPlayer
    {
        public string Name;
        public int Credits, HomeStationId, Bounty, Kills, Deaths;
        public string HullId;
        public string[] Modules;
        public float HullHp;
        public Dictionary<string, int> Cargo = new();
        public List<Job> Jobs = new();
        public int Renown;
        public Knowledge Intel;
        public List<Deed> Deeds;
    }

    static readonly JsonSerializerOptions Opts = new() { IncludeFields = true, WriteIndented = true };

    public static SaveGame From(World w)
    {
        var s = new SaveGame { Seed = w.Galaxy.Seed, Time = w.Time, NextJobId = w.NextJobId, Living = w.Living };
        foreach (var (id, m) in w.Economy.Markets) s.MarketStock[id] = new Dictionary<string, float>(m.Stock);
        foreach (var p in w.Players.Values)
            s.Players.Add(new SavedPlayer
            {
                Name = p.Name, Credits = p.Credits, HomeStationId = p.HomeStationId, Bounty = p.Bounty, Kills = p.Kills, Deaths = p.Deaths,
                HullId = p.Dead ? Defs.StartingHull : p.Ship.Fitting.HullId,
                Modules = p.Dead ? null : p.Ship.Fitting.Modules,
                HullHp = p.Dead ? -1 : p.Ship.HullHp,
                Cargo = p.Dead ? new() : new Dictionary<string, int>(p.Ship.Cargo),
                Jobs = p.Jobs.ToList(),
                Renown = p.Renown, Intel = p.Intel, Deeds = p.Deeds,
            });
        return s;
    }

    public World ToWorld()
    {
        var w = World.Create(Seed);
        w.Time = Time;
        w.NextJobId = Math.Max(w.NextJobId, NextJobId);
        foreach (var (id, stock) in MarketStock)
            if (w.Economy.Markets.TryGetValue(id, out var m))
                foreach (var (g, v) in stock) if (m.Stock.ContainsKey(g)) m.Stock[g] = v;
        if (Living != null) w.LoadLiving(Living);
        return w;
    }

    /// <summary>Returns a saved captain to the world when that player rejoins (matched by name).</summary>
    public static Player Restore(World w, SavedPlayer sp)
    {
        var p = w.AddPlayer(sp.Name);
        p.PendingMessages.Clear();
        p.Credits = sp.Credits; p.HomeStationId = sp.HomeStationId; p.Bounty = sp.Bounty; p.Kills = sp.Kills; p.Deaths = sp.Deaths;
        var fit = sp.Modules != null ? new Fitting { HullId = sp.HullId, Modules = sp.Modules } : Fitting.Default(sp.HullId);
        p.Ship.ApplyFitting(fit, refill: true);
        if (sp.HullHp > 0) p.Ship.HullHp = MathF.Min(sp.HullHp, p.Ship.Stats.HullMax);
        p.Ship.Cargo = new Dictionary<string, int>(sp.Cargo);
        p.Jobs = sp.Jobs.ToList();
        p.Renown = sp.Renown;
        if (sp.Intel != null) p.Intel = sp.Intel;
        if (sp.Deeds != null) p.Deeds = sp.Deeds;
        p.DockedStationId = p.HomeStationId;
        p.Ship.SystemId = w.Galaxy.StationById(p.HomeStationId).SystemId;
        p.Message($"Welcome back, Captain {p.Name}. Docked at {w.Galaxy.StationById(p.HomeStationId).Name}.");
        return p;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Opts);
    public static SaveGame FromJson(string json) => JsonSerializer.Deserialize<SaveGame>(json, Opts);
}
