using System.Collections.Generic;
using System.Linq;

namespace ExpandedFrontier.Sim;

// Static game data: goods, hulls, modules and station types.
// Everything here is read-only and identical on every machine.

public enum Faction : byte { Player = 0, Trader = 1, Pirate = 2, Patrol = 3, Hunter = 4 }

public enum Security : byte { Core = 0, Border = 1, Lawless = 2 }

public enum DamageType : byte { Energy = 0, Kinetic = 1, Explosive = 2 }

public enum SlotType : byte { Weapon = 0, Turret = 1, Shield = 2, Reactor = 3, Engine = 4, Utility = 5 }

public enum SlotSize : byte { S = 0, M = 1, L = 2 }

public sealed record GoodDef(string Id, string Name, int BasePrice, bool Contraband = false);

public sealed record SlotDef(SlotType Type, SlotSize Size);

public sealed record HullDef(
    string Id, string Name, string Model, string Role,
    float MaxSpeed, float Accel, float TurnRate, float Radius, float Mass,
    float Hull, int Cargo, float BasePower, float HeatCapacity, float HeatDissipation,
    int Price, SlotDef[] Slots, string[] DefaultFit);

public sealed record ModuleDef(
    string Id, string Name, SlotType Slot, SlotSize Size, int Price,
    float PowerDraw = 0, float Mass = 1,
    // Weapons
    float Damage = 0, float FireInterval = 0, float ProjectileSpeed = 0, float Range = 0,
    float HeatPerShot = 0, DamageType DamageType = DamageType.Energy, bool Homing = false,
    // Shields
    float ShieldCapacity = 0, float ShieldRegen = 0, float ShieldDelay = 0,
    // Reactor
    float PowerOutput = 0,
    // Engine
    float SpeedBonus = 0, float AccelBonus = 0,
    // Utility
    float HeatCapacityBonus = 0, float HeatDissipationBonus = 0, int CargoBonus = 0, float HullBonus = 0);

/// <summary>Floor: the share of output a skeleton crew still manages when inputs run out (0 = stops completely).</summary>
public sealed record Recipe(Dictionary<string, float> Inputs, Dictionary<string, float> Outputs, float Floor = 0);

public sealed record StationTypeDef(
    string Id, string Name, Recipe[] Recipes, string[] Sells, string[] HullsSold, string[] ModulesSold);

public static class Defs
{
    public const float DayLength = 60f;          // real seconds per in-game day (GDD §6.4)
    public const float EconomyTick = 10f;        // seconds between economy updates
    // Flight model (GDD §8.1: Newtonian with flight assist). Hull Accel is main-engine acceleration at the hull's
    // empty mass; TurnRate is the top rotation speed (rad/s) at empty mass.
    public const float ReverseThrustRatio = 0.4f;     // reverse thrusters vs main engine
    public const float LateralThrustRatio = 0.3f;     // strafe thrusters vs main engine
    public const float BoostThrustMultiplier = 1.8f;  // extra forward thrust while boosting
    public const float BoostSpeedMultiplier = 1.5f;   // boost max speed vs normal max speed
    public const float BoostHeatPerSecond = 14f;
    public const float OverspeedDecel = 0.5f;         // fraction of main accel used to ease back under the cap after a boost
    public const float AngularAccelFactor = 4f;       // angular acceleration = TurnRate * this (reach full spin in 0.25 s)
    public const float MinThrottle = -0.25f;          // small reverse range on the throttle
    public const float CargoUnitMass = 0.5f;
    public const float CollisionSafeSpeed = 9f;       // impact speed below which collisions do no damage
    public const float CollisionDamagePerSpeed = 1.5f;
    public const float CollisionRestitution = 0.45f;
    public const float StationCollisionRadius = 8f;
    public const float DockMaxSpeed = 16f;            // must be this slow (relative to the station) to dock
    public const float DockRange = 22f;
    public const float GateRange = 18f;
    public const int StartingCredits = 2000;
    public const string StartingHull = "sparrow";

    public static readonly GoodDef[] Goods =
    {
        new("ore",         "Ore",          18),
        new("ice",         "Ice",          14),
        new("metals",      "Metals",       55),
        new("fuel",        "Fuel",         40),
        new("food",        "Food",         30),
        new("electronics", "Electronics", 140),
        new("machinery",   "Machinery",   190),
        new("medicine",    "Medicine",    120),
        new("stims",       "Combat Stims", 260, Contraband: true),
        new("parcel",      "Courier Parcels", 0),   // job cargo, never traded on markets
    };

    public static readonly Dictionary<string, GoodDef> GoodById = Goods.ToDictionary(g => g.Id);

    static SlotDef W(SlotSize s) => new(SlotType.Weapon, s);
    static SlotDef T(SlotSize s) => new(SlotType.Turret, s);
    static readonly SlotDef Sh = new(SlotType.Shield, SlotSize.S);
    static readonly SlotDef Re = new(SlotType.Reactor, SlotSize.S);
    static readonly SlotDef En = new(SlotType.Engine, SlotSize.S);
    static readonly SlotDef Ut = new(SlotType.Utility, SlotSize.S);

    public static readonly HullDef[] Hulls =
    {
        new("sparrow", "Sparrow Light Fighter", "sparrow", "Starter fighter",
            MaxSpeed: 42, Accel: 48, TurnRate: 3.6f, Radius: 2.2f, Mass: 20, Hull: 120, Cargo: 12,
            BasePower: 2, HeatCapacity: 100, HeatDissipation: 18, Price: 6000,
            Slots: new[] { W(SlotSize.S), W(SlotSize.S), Sh, Re, En, Ut },
            DefaultFit: new[] { "pulse_laser", "pulse_laser", "shield_s", "reactor_s", "engine_s", null }),
        new("mule", "Mule Freighter", "mule", "Hauler",
            MaxSpeed: 30, Accel: 24, TurnRate: 1.8f, Radius: 3.6f, Mass: 55, Hull: 260, Cargo: 70,
            BasePower: 3, HeatCapacity: 110, HeatDissipation: 16, Price: 14000,
            Slots: new[] { W(SlotSize.S), T(SlotSize.S), Sh, Re, En, Ut, Ut },
            DefaultFit: new[] { "pulse_laser", "point_turret", "shield_s", "reactor_s", "engine_s", "cargo_pod", null }),
        new("wasp", "Wasp Raider", "wasp", "Fast attack",
            MaxSpeed: 50, Accel: 58, TurnRate: 4.2f, Radius: 2.0f, Mass: 16, Hull: 100, Cargo: 8,
            BasePower: 2, HeatCapacity: 95, HeatDissipation: 20, Price: 9000,
            Slots: new[] { W(SlotSize.S), W(SlotSize.S), W(SlotSize.S), Sh, Re, En },
            DefaultFit: new[] { "autocannon", "autocannon", "pulse_laser", "shield_s", "reactor_s", "engine_s" }),
        new("lancer", "Lancer Gunship", "lancer", "Patrol gunship",
            MaxSpeed: 38, Accel: 38, TurnRate: 2.7f, Radius: 2.8f, Mass: 38, Hull: 240, Cargo: 16,
            BasePower: 3, HeatCapacity: 140, HeatDissipation: 22, Price: 26000,
            Slots: new[] { W(SlotSize.M), W(SlotSize.S), W(SlotSize.S), T(SlotSize.S), Sh, Re, En, Ut },
            DefaultFit: new[] { "heavy_laser", "autocannon", "autocannon", "point_turret", "shield_m", "reactor_m", "engine_s", "heat_sink" }),
        new("corsair", "Corsair Corvette", "corsair", "Heavy multirole",
            MaxSpeed: 34, Accel: 32, TurnRate: 2.2f, Radius: 3.4f, Mass: 60, Hull: 380, Cargo: 30,
            BasePower: 4, HeatCapacity: 160, HeatDissipation: 24, Price: 48000,
            Slots: new[] { W(SlotSize.M), W(SlotSize.M), T(SlotSize.S), T(SlotSize.S), Sh, Re, En, Ut, Ut },
            DefaultFit: new[] { "railgun", "heavy_laser", "point_turret", "point_turret", "shield_m", "reactor_m", "engine_s", "heat_sink", null }),
    };

    public static readonly Dictionary<string, HullDef> HullById = Hulls.ToDictionary(h => h.Id);

    public static readonly ModuleDef[] Modules =
    {
        // Fixed forward weapons
        new("pulse_laser", "Pulse Laser", SlotType.Weapon, SlotSize.S, 1500, PowerDraw: 2,
            Damage: 9, FireInterval: 0.22f, ProjectileSpeed: 170, Range: 88, HeatPerShot: 4, DamageType: DamageType.Energy),
        new("autocannon", "Autocannon", SlotType.Weapon, SlotSize.S, 1800, PowerDraw: 1,
            Damage: 7, FireInterval: 0.14f, ProjectileSpeed: 150, Range: 78, HeatPerShot: 2.6f, DamageType: DamageType.Kinetic),
        new("heavy_laser", "Heavy Laser", SlotType.Weapon, SlotSize.M, 6500, PowerDraw: 5, Mass: 3,
            Damage: 26, FireInterval: 0.55f, ProjectileSpeed: 190, Range: 108, HeatPerShot: 12, DamageType: DamageType.Energy),
        new("railgun", "Railgun", SlotType.Weapon, SlotSize.M, 7800, PowerDraw: 4, Mass: 4,
            Damage: 34, FireInterval: 0.9f, ProjectileSpeed: 260, Range: 125, HeatPerShot: 15, DamageType: DamageType.Kinetic),
        new("missile_rack", "Missile Rack", SlotType.Weapon, SlotSize.M, 8800, PowerDraw: 2, Mass: 3,
            Damage: 40, FireInterval: 1.6f, ProjectileSpeed: 85, Range: 115, HeatPerShot: 8, DamageType: DamageType.Explosive, Homing: true),
        // Turrets (auto-targeting)
        new("point_turret", "Point Turret", SlotType.Turret, SlotSize.S, 2600, PowerDraw: 2,
            Damage: 5, FireInterval: 0.35f, ProjectileSpeed: 160, Range: 66, HeatPerShot: 1.5f, DamageType: DamageType.Kinetic),
        new("beam_turret", "Beam Turret", SlotType.Turret, SlotSize.S, 4200, PowerDraw: 3,
            Damage: 8, FireInterval: 0.5f, ProjectileSpeed: 200, Range: 76, HeatPerShot: 3, DamageType: DamageType.Energy),
        // Shields
        new("shield_s", "Light Shield", SlotType.Shield, SlotSize.S, 1200, PowerDraw: 2,
            ShieldCapacity: 70, ShieldRegen: 9, ShieldDelay: 3f),
        new("shield_m", "Military Shield", SlotType.Shield, SlotSize.S, 5200, PowerDraw: 4, Mass: 2,
            ShieldCapacity: 140, ShieldRegen: 14, ShieldDelay: 3.5f),
        // Reactors
        new("reactor_s", "Compact Reactor", SlotType.Reactor, SlotSize.S, 1000, PowerOutput: 8),
        new("reactor_m", "Fusion Reactor", SlotType.Reactor, SlotSize.S, 5000, Mass: 2, PowerOutput: 14),
        // Engines
        new("engine_s", "Standard Thrusters", SlotType.Engine, SlotSize.S, 900, PowerDraw: 1, SpeedBonus: 0, AccelBonus: 0),
        new("engine_racer", "Racing Thrusters", SlotType.Engine, SlotSize.S, 4800, PowerDraw: 3, Mass: 1, SpeedBonus: 9, AccelBonus: 16),
        // Utility
        new("heat_sink", "Heat Sink", SlotType.Utility, SlotSize.S, 1600, HeatCapacityBonus: 60, HeatDissipationBonus: 8),
        new("cargo_pod", "Cargo Pod", SlotType.Utility, SlotSize.S, 1100, Mass: 3, CargoBonus: 20),
        new("armor_plate", "Armor Plating", SlotType.Utility, SlotSize.S, 2400, Mass: 10, HullBonus: 80),
    };

    public static readonly Dictionary<string, ModuleDef> ModuleById = Modules.ToDictionary(m => m.Id);

    static Dictionary<string, float> D(params (string, float)[] kv) => kv.ToDictionary(p => p.Item1, p => p.Item2);

    // Production per in-game day.
    public static readonly StationTypeDef[] StationTypes =
    {
        new("mining", "Mining Outpost",
            new[] { new Recipe(D(("food", 4), ("fuel", 3)), D(("ore", 30), ("ice", 18)), Floor: 0.3f),
                    new Recipe(D(("machinery", 0.5f)), D()) },
            new[] { "ore", "ice", "food", "fuel", "machinery" },
            new string[0], new[] { "pulse_laser", "autocannon", "cargo_pod", "shield_s", "reactor_s", "engine_s" }),
        new("refinery", "Refinery Station",
            new[] { new Recipe(D(("ore", 20)), D(("metals", 9))), new Recipe(D(("ice", 12)), D(("fuel", 8))),
                    new Recipe(D(("food", 4)), D()) },
            new[] { "ore", "ice", "metals", "fuel", "food" },
            new[] { "mule" }, new[] { "cargo_pod", "heat_sink", "shield_s", "reactor_s", "engine_s", "armor_plate" }),
        new("agri", "Agricultural Habitat",
            new[] { new Recipe(D(("ice", 8), ("machinery", 0.4f)), D(("food", 26))), new Recipe(D(("medicine", 1.5f), ("electronics", 1)), D()) },
            new[] { "ice", "food", "machinery", "medicine", "electronics" },
            new string[0], new[] { "shield_s", "reactor_s", "engine_s", "cargo_pod" }),
        new("industrial", "Industrial Complex",
            new[] { new Recipe(D(("metals", 10), ("fuel", 3)), D(("machinery", 3), ("electronics", 2.5f))),
                    new Recipe(D(("food", 6)), D()) },
            new[] { "metals", "fuel", "food", "machinery", "electronics" },
            new[] { "sparrow", "mule", "lancer" },
            new[] { "pulse_laser", "autocannon", "heavy_laser", "railgun", "point_turret", "shield_s", "shield_m",
                    "reactor_s", "reactor_m", "engine_s", "engine_racer", "heat_sink", "cargo_pod", "armor_plate" }),
        new("capital", "Trade Capital",
            new[] { new Recipe(D(("food", 14), ("electronics", 2), ("machinery", 1)), D(("medicine", 4))),
                    new Recipe(D(("fuel", 3)), D()) },
            new[] { "food", "electronics", "machinery", "medicine", "fuel", "metals" },
            new[] { "sparrow", "mule", "lancer", "corsair" },
            new[] { "pulse_laser", "autocannon", "heavy_laser", "railgun", "missile_rack", "point_turret", "beam_turret",
                    "shield_s", "shield_m", "reactor_s", "reactor_m", "engine_s", "engine_racer", "heat_sink", "cargo_pod", "armor_plate" }),
        new("den", "Pirate Den",
            new[] { new Recipe(D(("medicine", 1)), D(("stims", 3))), new Recipe(D(("food", 3), ("fuel", 2)), D()) },
            new[] { "stims", "food", "fuel", "medicine", "metals", "electronics" },
            new[] { "wasp" }, new[] { "autocannon", "missile_rack", "heat_sink", "engine_racer", "armor_plate", "shield_s", "reactor_s" }),
    };

    public static readonly Dictionary<string, StationTypeDef> StationTypeById = StationTypes.ToDictionary(s => s.Id);

    public static float DamageMultiplier(DamageType type, bool vsShield) => (type, vsShield) switch
    {
        (DamageType.Energy, true) => 1.4f,
        (DamageType.Energy, false) => 0.8f,
        (DamageType.Kinetic, true) => 0.75f,
        (DamageType.Kinetic, false) => 1.3f,
        _ => 1f,
    };
}
