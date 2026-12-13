using System;
using System.Collections.Generic;
using System.Linq;
using ExpandedFrontier.Net;
using ExpandedFrontier.Sim;
using Godot;

namespace ExpandedFrontier.View;

/// <summary>The docked-station screen: market, shipyard, outfitter (slots + power budget) and job board.</summary>
public partial class DockMenu : Control
{
    public GameSession Session;
    public GameView Game;

    Label _title, _summary;
    TabContainer _tabs;
    VBoxContainer _market, _shipyard, _outfit, _jobs;
    string _lastKey = "";
    Button _undock;

    public override void _Ready()
    {
        UiTheme.Fill(this);
        AddChild(UiTheme.Fill(new ColorRect { Color = new Color(0, 0, 0, 0.45f), MouseFilter = MouseFilterEnum.Stop }));

        var panel = UiTheme.Fill(new PanelContainer(), 80, 50, 80, 50);
        panel.AddThemeStyleboxOverride("panel", UiTheme.Box(UiTheme.BgSolid, new Color(UiTheme.Accent, 0.5f), 1, 6, 18));
        AddChild(panel);
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 10);
        panel.AddChild(root);

        var header = new HBoxContainer();
        root.AddChild(header);
        var titles = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        header.AddChild(titles);
        _title = UiTheme.Label("", 26, Colors.White);
        titles.AddChild(_title);
        _summary = UiTheme.Label("", 15, UiTheme.Dim);
        titles.AddChild(_summary);
        header.AddChild(UiTheme.Button("Repair", () => Session.SendCommand(new Command(CommandType.Repair)), 120));
        _undock = UiTheme.Button("Undock  ▸", () => Session.SendCommand(new Command(CommandType.Undock)), 160);
        header.AddChild(_undock);

        _tabs = new TabContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        root.AddChild(_tabs);
        _market = Tab("Market");
        _shipyard = Tab("Shipyard");
        _outfit = Tab("Outfitter");
        _jobs = Tab("Jobs");
        VisibilityChanged += () => { if (Visible) { _lastKey = ""; _undock.CallDeferred(Control.MethodName.GrabFocus); } };
    }

    VBoxContainer Tab(string name)
    {
        var scroll = new ScrollContainer { Name = name, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _tabs.AddChild(scroll);
        var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(box);
        return box;
    }

    public override void _Process(double delta)
    {
        var v = Game.View;
        if (v == null || v.DockedStationId < 0) return;
        // Rebuild only when something the player can see has changed, so hover/focus survive.
        string key = $"{v.Credits}|{string.Join(",", v.Cargo)}|{string.Join(",", v.Modules)}|{v.HullId}|{v.Hull:0}|" +
                     $"{string.Join(",", v.Market.Select(m => m.Stock + ":" + m.Buy))}|{string.Join(",", v.StationJobs.Select(j => j.Id))}|{string.Join(",", v.Jobs.Select(j => j.Id))}";
        if (key == _lastKey) return;
        _lastKey = key;
        Rebuild(v);
    }

    static void Clear(Node n) { foreach (var c in n.GetChildren()) { n.RemoveChild(c); c.QueueFree(); } }

    void Rebuild(PlayerView v)
    {
        var g = Session.Galaxy;
        var st = g.StationById(v.DockedStationId);
        var sys = g.Systems[st.SystemId];
        _title.Text = $"{st.Name}";
        int cargoUsed = v.Cargo.Values.Sum();
        int repair = (int)Mathf.Ceil((v.HullMax - v.Hull) * 3);
        _summary.Text = $"{st.Type.Name} · {sys.Name} ({sys.Security})     Credits: {v.Credits:N0} cr     Cargo: {cargoUsed}/{v.CargoCap}     " +
                        $"Hull: {v.Hull:0}/{v.HullMax:0}{(repair > 0 ? $" (repair {repair} cr)" : "")}";
        BuildMarket(v, st);
        BuildShipyard(v, st);
        BuildOutfitter(v, st);
        BuildJobs(v);
    }

    void BuildMarket(PlayerView v, Station st)
    {
        Clear(_market);
        var grid = new GridContainer { Columns = 8 };
        grid.AddThemeConstantOverride("h_separation", 14);
        grid.AddThemeConstantOverride("v_separation", 6);
        _market.AddChild(grid);
        foreach (var h in new[] { "Good", "Stock", "Buy", "Sell", "In hold", "", "", "" })
            grid.AddChild(UiTheme.Label(h, 14, UiTheme.Dim));
        foreach (var row in v.Market)
        {
            var good = Defs.GoodById[row.Good];
            int have = v.Cargo.GetValueOrDefault(row.Good);
            var name = UiTheme.Label(good.Name + (good.Contraband ? "  (contraband)" : ""), 16, good.Contraband ? UiTheme.Warn : UiTheme.Text);
            name.CustomMinimumSize = new Vector2(220, 0);
            grid.AddChild(name);
            grid.AddChild(UiTheme.Label($"{row.Stock}", 16));
            float r = row.Buy / (float)Math.Max(1, good.BasePrice);
            grid.AddChild(UiTheme.Label($"{row.Buy} cr", 16, r < 0.85f ? UiTheme.Good : r > 1.25f ? UiTheme.Bad : UiTheme.Text));
            float s = row.Sell / (float)Math.Max(1, good.BasePrice);
            grid.AddChild(UiTheme.Label($"{row.Sell} cr", 16, s > 1.25f ? UiTheme.Good : s < 0.85f ? UiTheme.Bad : UiTheme.Text));
            grid.AddChild(UiTheme.Label(have > 0 ? $"{have}" : "-", 16));
            string id = row.Good;
            grid.AddChild(UiTheme.Button("Buy 1", () => Session.SendCommand(new Command(CommandType.Buy, id, 1)), 80));
            grid.AddChild(UiTheme.Button("Buy 10", () => Session.SendCommand(new Command(CommandType.Buy, id, 10)), 80));
            var sell = UiTheme.Button(have > 0 ? $"Sell all ({have})" : "Sell", () => Session.SendCommand(new Command(CommandType.Sell, id, 9999)), 130);
            sell.Disabled = have <= 0;
            grid.AddChild(sell);
        }
        var unsellable = v.Cargo.Keys.Where(k => v.Market.All(m => m.Good != k) && k != "parcel").ToList();
        if (unsellable.Count > 0)
            _market.AddChild(UiTheme.Label($"No buyer here for: {string.Join(", ", unsellable.Select(k => Defs.GoodById[k].Name))}", 14, UiTheme.Dim));
        _market.AddChild(UiTheme.Label("Prices follow stock: green = good deal. Stations produce and consume goods every in-game day, " +
                                       "and NPC freighters move goods between them.", 13, UiTheme.Dim));
    }

    void BuildShipyard(PlayerView v, Station st)
    {
        Clear(_shipyard);
        if (st.Type.HullsSold.Length == 0) { _shipyard.AddChild(UiTheme.Label("This station has no shipyard.", 16, UiTheme.Dim)); return; }
        var current = new Fitting { HullId = v.HullId, Modules = v.Modules };
        int tradeIn = World.TradeInValue(current);
        _shipyard.AddChild(UiTheme.Label($"Trade-in value of your {Defs.HullById[v.HullId].Name} and its modules: {tradeIn:N0} cr", 15, UiTheme.Dim));
        foreach (var hid in st.Type.HullsSold)
        {
            var h = Defs.HullById[hid];
            var stats = ShipStats.Compute(Fitting.Default(hid));
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 16);
            var info = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            info.AddChild(UiTheme.Label($"{h.Name}  —  {h.Role}", 18, Colors.White));
            info.AddChild(UiTheme.Label(
                $"Hull {stats.HullMax:0} · Shield {stats.ShieldMax:0} · Speed {stats.MaxSpeed:0} · Cargo {stats.Cargo} · Slots: {SlotSummary(h)}", 14, UiTheme.Dim));
            row.AddChild(info);
            int cost = h.Price - tradeIn;
            row.AddChild(UiTheme.Label($"{h.Price:N0} cr\n(you pay {Math.Max(0, cost):N0})", 15));
            var buy = UiTheme.Button(hid == v.HullId ? "Owned" : "Buy", () => Session.SendCommand(new Command(CommandType.BuyHull, hid)), 100);
            buy.Disabled = hid == v.HullId || v.Credits < cost;
            row.AddChild(buy);
            _shipyard.AddChild(row);
            _shipyard.AddChild(new HSeparator());
        }
    }

    static string SlotSummary(HullDef h) => string.Join(" ", h.Slots.GroupBy(s => (s.Type, s.Size)).Select(gp => $"{gp.Count()}×{gp.Key.Type}{(gp.Key.Type is SlotType.Weapon ? "-" + gp.Key.Size : "")}"));

    void BuildOutfitter(PlayerView v, Station st)
    {
        Clear(_outfit);
        var fit = new Fitting { HullId = v.HullId, Modules = v.Modules };
        var stats = ShipStats.Compute(fit);
        _outfit.AddChild(UiTheme.Label(
            $"Power {stats.PowerDraw:0}/{stats.PowerOutput:0}   ·   Heat capacity {stats.HeatCapacity:0} (−{stats.HeatDissipation:0}/s)   ·   Shield {stats.ShieldMax:0}   ·   Speed {stats.MaxSpeed:0}   ·   Cargo {stats.Cargo}",
            15, stats.PowerDraw > stats.PowerOutput ? UiTheme.Bad : UiTheme.Accent));
        var hull = fit.Hull;
        for (int i = 0; i < hull.Slots.Length; i++)
        {
            int slot = i;
            var sd = hull.Slots[i];
            var installed = v.Modules[i] != null ? Defs.ModuleById[v.Modules[i]] : null;
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 12);
            var tag = UiTheme.Label($"[{sd.Type} {sd.Size}]", 15, UiTheme.Dim);
            tag.CustomMinimumSize = new Vector2(140, 0);
            row.AddChild(tag);
            var name = UiTheme.Label(installed != null ? $"{installed.Name}  — {Describe(installed)}" : "(empty)", 16, installed != null ? Colors.White : UiTheme.Dim);
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(name);
            if (installed != null)
                row.AddChild(UiTheme.Button($"Sell (+{installed.Price / 2})", () => Session.SendCommand(new Command(CommandType.SellModule, null, slot)), 130));
            _outfit.AddChild(row);

            var options = new HFlowContainer();
            options.AddThemeConstantOverride("h_separation", 8);
            foreach (var mid in st.Type.ModulesSold)
            {
                var m = Defs.ModuleById[mid];
                if (!Fitting.SlotAccepts(sd, m) || mid == v.Modules[i]) continue;
                string why = fit.CanFit(slot, mid);
                int refund = installed != null ? installed.Price / 2 : 0;
                var b = UiTheme.Button($"{m.Name} ({m.Price - refund:N0} cr)", () => Session.SendCommand(new Command(CommandType.BuyModule, mid, slot)));
                b.TooltipText = Describe(m) + (why != null ? "\n" + why : "");
                b.Disabled = why != null || v.Credits < m.Price - refund;
                options.AddChild(b);
            }
            if (options.GetChildCount() > 0) _outfit.AddChild(options);
            _outfit.AddChild(new HSeparator());
        }
    }

    static string Describe(ModuleDef m) => m.Slot switch
    {
        SlotType.Weapon or SlotType.Turret => $"{m.Damage:0} {m.DamageType} dmg, {1 / m.FireInterval:0.0}/s, range {m.Range:0}, heat {m.HeatPerShot:0.#}/shot, power {m.PowerDraw:0}{(m.Homing ? ", homing" : "")}",
        SlotType.Shield => $"{m.ShieldCapacity:0} shield, regen {m.ShieldRegen:0}/s, power {m.PowerDraw:0}",
        SlotType.Reactor => $"+{m.PowerOutput:0} power",
        SlotType.Engine => $"speed +{m.SpeedBonus:0}, accel +{m.AccelBonus:0}, power {m.PowerDraw:0}",
        _ => string.Join(", ", new[]
        {
            m.HeatCapacityBonus > 0 ? $"+{m.HeatCapacityBonus:0} heat cap, +{m.HeatDissipationBonus:0} cooling" : null,
            m.CargoBonus > 0 ? $"+{m.CargoBonus} cargo" : null,
            m.HullBonus > 0 ? $"+{m.HullBonus:0} hull" : null,
        }.Where(x => x != null)),
    };

    void BuildJobs(PlayerView v)
    {
        Clear(_jobs);
        var g = Session.Galaxy;
        _jobs.AddChild(UiTheme.Label("Available here", 18, Colors.White));
        if (v.StationJobs.Count == 0) _jobs.AddChild(UiTheme.Label("No work posted today.", 15, UiTheme.Dim));
        foreach (var j in v.StationJobs)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 12);
            var where = j.Kind == JobKind.Bounty ? g.Systems[j.TargetSystemId] : g.Systems[g.StationById(j.TargetStationId).SystemId];
            var l = UiTheme.Label($"{(j.Kind == JobKind.Bounty ? "[Bounty]" : "[Delivery]")} {j.Title}  ·  {j.Reward:N0} cr  ·  {j.DaysLeft:0.0} days  ·  {where.Security} space", 16);
            l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(l);
            int id = j.Id;
            row.AddChild(UiTheme.Button("Accept", () => Session.SendCommand(new Command(CommandType.AcceptJob, null, id)), 100));
            _jobs.AddChild(row);
        }
        _jobs.AddChild(new HSeparator());
        _jobs.AddChild(UiTheme.Label($"Your jobs ({v.Jobs.Count}/5)", 18, Colors.White));
        foreach (var j in v.Jobs)
        {
            var row = new HBoxContainer();
            var l = UiTheme.Label($"{j.Title}{(j.Kind == JobKind.Bounty ? $"  [{j.Progress}/{j.Amount}]" : "")}  ·  {j.Reward:N0} cr  ·  {j.DaysLeft:0.0} days left", 16);
            l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(l);
            int id = j.Id;
            row.AddChild(UiTheme.Button("Abandon", () => Session.SendCommand(new Command(CommandType.AbandonJob, null, id)), 100));
            _jobs.AddChild(row);
        }
    }
}
