using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace ExpandedFrontier.Sim;

/// <summary>What a pilot (player or AI) wants the ship to do this tick.</summary>
public struct ShipInput
{
    /// <summary>Set-and-hold throttle: the forward speed the flight assist holds, as a fraction of max speed
    /// (Defs.MinThrottle..1; negative values fly backwards slowly). The pilot owns the setting and sends it every tick.</summary>
    public float Throttle;
    public float Strafe;      // -1..1, lateral thrust relative to the nose (+ = toward Right; on screen that is starboard)
    public Vector2 Aim;       // world point the nose turns toward
    public bool Fire;
    public bool Boost;
}

/// <summary>A hull plus the modules in its slots (GDD §8.4: slots + power/heat budget).</summary>
public sealed class Fitting
{
    public string HullId;
    public string[] Modules;   // one entry per hull slot, null = empty

    public HullDef Hull => Defs.HullById[HullId];

    public static Fitting Default(string hullId)
    {
        var h = Defs.HullById[hullId];
        return new Fitting { HullId = hullId, Modules = (string[])h.DefaultFit.Clone() };
    }

    public Fitting Clone() => new() { HullId = HullId, Modules = (string[])Modules.Clone() };

    public IEnumerable<ModuleDef> Installed => Modules.Where(m => m != null).Select(m => Defs.ModuleById[m]);

    public static bool SlotAccepts(SlotDef slot, ModuleDef m) => slot.Type == m.Slot && m.Size <= slot.Size;

    /// <summary>Returns null when the module may be placed in that slot, otherwise the reason it cannot.</summary>
    public string CanFit(int slot, string moduleId)
    {
        if (slot < 0 || slot >= Modules.Length) return "No such slot.";
        var m = Defs.ModuleById[moduleId];
        if (!SlotAccepts(Hull.Slots[slot], m)) return $"{m.Name} does not fit a {Hull.Slots[slot].Type} {Hull.Slots[slot].Size} slot.";
        var test = Clone();
        test.Modules[slot] = moduleId;
        var s = ShipStats.Compute(test);
        if (s.PowerDraw > s.PowerOutput) return $"Not enough power ({s.PowerDraw:0}/{s.PowerOutput:0}).";
        return null;
    }
}

public sealed class ShipStats
{
    public float MaxSpeed, Accel, TurnRate, HullMax, Mass, Thrust, ShieldMax, ShieldRegen, ShieldDelay;
    public float PowerOutput, PowerDraw, HeatCapacity, HeatDissipation;
    public int Cargo;

    public static ShipStats Compute(Fitting f)
    {
        var h = f.Hull;
        var s = new ShipStats
        {
            MaxSpeed = h.MaxSpeed, Accel = h.Accel, TurnRate = h.TurnRate, HullMax = h.Hull, Mass = h.Mass,
            PowerOutput = h.BasePower, HeatCapacity = h.HeatCapacity, HeatDissipation = h.HeatDissipation, Cargo = h.Cargo,
        };
        foreach (var m in f.Installed)
        {
            s.PowerDraw += m.PowerDraw;
            s.PowerOutput += m.PowerOutput;
            s.ShieldMax += m.ShieldCapacity;
            s.ShieldRegen += m.ShieldRegen;
            s.ShieldDelay = MathF.Max(s.ShieldDelay, m.ShieldDelay);
            s.MaxSpeed += m.SpeedBonus;
            s.Accel += m.AccelBonus;
            s.HeatCapacity += m.HeatCapacityBonus;
            s.HeatDissipation += m.HeatDissipationBonus;
            s.Cargo += m.CargoBonus;
            s.HullMax += m.HullBonus;
            s.Mass += m.Mass;
        }
        // Main-engine force: the hull's rated acceleration (plus engine upgrades) at its empty hull mass.
        s.Thrust = s.Accel * h.Mass;
        if (s.ShieldDelay <= 0) s.ShieldDelay = 3f;
        return s;
    }
}

public sealed class Ship
{
    public int Id;
    public int SystemId;
    public Faction Faction;
    public int PlayerId = -1;           // owning player, -1 for NPCs
    public string Name;

    public Fitting Fitting;
    public ShipStats Stats;

    public Vector2 Pos, Vel;
    public float Heading;               // radians; 0 = +X
    public float AngVel;                // radians per second
    public float HullHp, Shield, Heat;
    public bool Overheated;
    public float ShieldCooldown;
    public float[] Cooldowns;
    public float Thrust;                // main engine output 0..1.5 for visuals (above 1 = boosting)
    public float SideThrust;            // lateral thruster output -1..1 for visuals
    public float RevThrust;             // reverse thruster output 0..1 for visuals
    public bool Boosting;

    public ShipInput Input;
    public AiBrain Ai;
    public Dictionary<string, int> Cargo = new();
    public int Bounty;                  // paid to whoever destroys this ship
    public bool Dead;
    public int LastAttackerShipId = -1;
    public Dictionary<int, float> RecentAttackers = new();   // shipId -> world time of last hit
    public float ScanCooldown;
    public float WarpInTimer;
    public int CaptainId = -1;          // the persistent NPC captain flying it (Living.cs)
    public bool Outlaw;                 // an NPC that ran from a patrol: fair game for patrols and hunters
    public bool DistressSent;           // seconds of jump-in effect remaining (visual + brief invulnerability)

    public bool IsPlayer => PlayerId >= 0;
    public Vector2 Forward => new(MathF.Cos(Heading), MathF.Sin(Heading));
    public int CargoUsed => Cargo.Values.Sum();
    public int CargoFree => Stats.Cargo - CargoUsed;

    // Handling depends on total mass: hull + modules + cargo (GDD §8.1).
    public float TotalMass => Stats.Mass + CargoUsed * Defs.CargoUnitMass;
    public float MainAccel => Stats.Thrust / TotalMass;
    /// <summary>Top rotation speed. Turning slows with the square root of extra mass, so heavy loads are felt but not crippling.</summary>
    public float MaxTurnRate => Stats.TurnRate * MathF.Sqrt(Fitting.Hull.Mass / TotalMass);
    public float BoostMaxSpeed => Stats.MaxSpeed * Defs.BoostSpeedMultiplier;
    /// <summary>The nose rotated +90°. The sim plane maps +Y to screen-down, so on screen this is the ship's starboard side.</summary>
    public Vector2 Right => new(-MathF.Sin(Heading), MathF.Cos(Heading));

    public void ApplyFitting(Fitting f, bool refill)
    {
        float hullFrac = Stats == null ? 1 : HullHp / Stats.HullMax;
        Fitting = f;
        Stats = ShipStats.Compute(f);
        Cooldowns = new float[f.Modules.Length];
        HullHp = refill ? Stats.HullMax : MathF.Min(Stats.HullMax, hullFrac * Stats.HullMax);
        Shield = refill ? Stats.ShieldMax : MathF.Min(Shield, Stats.ShieldMax);
    }

    public void AddCargo(string good, int n)
    {
        if (n <= 0) return;
        Cargo[good] = Cargo.GetValueOrDefault(good) + n;
    }

    public int RemoveCargo(string good, int n)
    {
        int have = Cargo.GetValueOrDefault(good);
        int t = Math.Min(have, n);
        if (have - t <= 0) Cargo.Remove(good); else Cargo[good] = have - t;
        return t;
    }
}
