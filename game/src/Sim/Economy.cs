using System;
using System.Collections.Generic;
using System.Linq;

namespace ExpandedFrontier.Sim;

/// <summary>A station's market: stock levels drive prices (GDD §10.1).</summary>
public sealed class Market
{
    public int StationId;
    public Dictionary<string, float> Stock = new();
    public Dictionary<string, float> Target = new();

    public const float BuySpread = 1.06f;   // player pays this much over mid price
    public const float SellSpread = 0.94f;  // player receives this much of mid price
    public const float DriftPerTick = 0.004f;   // core stations only: imports from beyond the map

    public bool Trades(string good) => Target.ContainsKey(good);

    public float MidPrice(string good)
    {
        var def = Defs.GoodById[good];
        if (!Target.TryGetValue(good, out var target)) return def.BasePrice;
        float r = Stock[good] / target;
        float mult = Math.Clamp(1.8f - 0.8f * r, 0.45f, 2.2f);
        return def.BasePrice * mult;
    }

    public int BuyPrice(string good) => (int)MathF.Ceiling(MidPrice(good) * BuySpread);
    public int SellPrice(string good) => (int)MathF.Floor(MidPrice(good) * SellSpread);

    public static Market Create(Station st)
    {
        var m = new Market { StationId = st.Id };
        foreach (var good in st.Type.Sells)
        {
            m.Target[good] = 120;
            m.Stock[good] = 120;
        }
        // Stations start rich in what they make and short of what they use.
        foreach (var r in st.Type.Recipes)
        {
            foreach (var o in r.Outputs.Keys) if (m.Stock.ContainsKey(o)) m.Stock[o] = 190;
            foreach (var i in r.Inputs.Keys) if (m.Stock.ContainsKey(i)) m.Stock[i] = 60;
        }
        return m;
    }

    /// <summary>
    /// Run production for <paramref name="days"/> in-game days. Markets only change through production, consumption and
    /// real deliveries, except that <paramref name="imports"/> (core stations, fed by the wider human space beyond the map)
    /// slowly pulls stock back toward normal. A <paramref name="halted"/> station (an accident, GDD §6.2) makes nothing.
    /// </summary>
    public void Produce(StationTypeDef type, float days, bool imports = true, bool halted = false)
    {
        if (!halted)
        {
            foreach (var r in type.Recipes)
            {
                float eff = 1f;
                foreach (var (good, perDay) in r.Inputs)
                {
                    float need = perDay * days;
                    float have = Stock.GetValueOrDefault(good);
                    if (need > 0) eff = MathF.Min(eff, have / need);
                }
                eff = Math.Clamp(eff, 0f, 1f);
                foreach (var (good, perDay) in r.Inputs)
                    if (Stock.ContainsKey(good)) Stock[good] = MathF.Max(0, Stock[good] - perDay * days * eff);
                // A skeleton crew keeps some output going on its own (e.g. miners with hand tools).
                float outEff = MathF.Max(eff, r.Floor);
                foreach (var (good, perDay) in r.Outputs)
                    if (Stock.ContainsKey(good)) Stock[good] = MathF.Min(Target[good] * 4, Stock[good] + perDay * days * outEff);
            }
        }
        if (!imports) return;
        foreach (var good in Target.Keys.ToList())
            Stock[good] += (Target[good] - Stock[good]) * DriftPerTick;
    }

    public float Shortage(string good) => Target.TryGetValue(good, out var t) ? Stock.GetValueOrDefault(good) / t : 1f;

    public float Take(string good, float amount)
    {
        float have = Stock.GetValueOrDefault(good);
        float t = MathF.Min(have, amount);
        Stock[good] = have - t;
        return t;
    }

    public void Give(string good, float amount)
    {
        if (!Stock.ContainsKey(good)) return;
        Stock[good] = MathF.Min(Target[good] * 4, Stock[good] + amount);
    }
}

public sealed class Economy
{
    public Dictionary<int, Market> Markets = new();
    public float TickTimer;

    public static Economy Create(Galaxy g)
    {
        var e = new Economy();
        foreach (var st in g.Stations) e.Markets[st.Id] = Market.Create(st);
        return e;
    }

    /// <summary>Stations whose production is stopped (by world events).</summary>
    public HashSet<int> Halted = new();

    public void Step(Galaxy g, float dt)
    {
        TickTimer += dt;
        while (TickTimer >= Defs.EconomyTick)
        {
            TickTimer -= Defs.EconomyTick;
            float days = Defs.EconomyTick / Defs.DayLength;
            foreach (var st in g.Stations)
                Markets[st.Id].Produce(st.Type, days, imports: g.Systems[st.SystemId].Security == Security.Core, halted: Halted.Contains(st.Id));
        }
    }

    /// <summary>Best profitable trade between two markets, used by NPC traders. Returns null when nothing pays.</summary>
    public (string good, float profitPerUnit)? BestTrade(int fromStation, int toStation)
    {
        var a = Markets[fromStation];
        var b = Markets[toStation];
        string best = null;
        float bestProfit = 4f;
        foreach (var good in a.Stock.Keys)
        {
            if (!b.Trades(good) || a.Stock[good] < 25) continue;
            if (Defs.GoodById[good].Contraband) continue;
            float profit = b.SellPrice(good) - a.BuyPrice(good);
            if (profit > bestProfit) { bestProfit = profit; best = good; }
        }
        return best == null ? null : (best, bestProfit);
    }
}
