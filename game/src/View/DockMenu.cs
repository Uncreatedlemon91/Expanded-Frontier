using System;
using System.Collections.Generic;
using System.Linq;
using ExpandedFrontier.Net;
using ExpandedFrontier.Sim;
using Godot;

namespace ExpandedFrontier.View;

/// <summary>The docked-station screen: market, shipyard, outfitter (slots + power budget), job board and the bar (news, talk, notables).</summary>
public partial class DockMenu : Control
{
    public GameSession Session;
    public GameView Game;

    Label _title, _summary;
    TabContainer _tabs;
    VBoxContainer _market, _shipyard, _outfit, _jobs, _bar;
    string _lastKey = "";
    /// <summary>Test helper (--dock-tab=N): the tab to show when the menu opens.</summary>
    public int InitialTab = -1;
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
        _bar = Tab("Bar");
        VisibilityChanged += () =>
        {
            if (!Visible) return;
            _lastKey = "";
            if (InitialTab >= 0) _tabs.CurrentTab = InitialTab;
            _undock.CallDeferred(Control.MethodName.GrabFocus);
        };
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
                     $"{string.Join(",", v.Market.Select(m => m.Stock + ":" + m.Buy))}|{string.Join(",", v.StationJobs.Select(j => j.Id))}|{string.Join(",", v.Jobs.Select(j => j.Id))}|" +
                     $"{v.News.Count}:{v.News.FirstOrDefault()?.Text}|{v.Remarks.Count}|{v.BoardLog.FirstOrDefault()}|{v.Renown}|{v.Rank}|{v.PriceIntel.Count}";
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
        BuildBar(v, st);
    }

    void BuildMarket(PlayerView v, Station st)
    {
        Clear(_market);
        var grid = new GridContainer { Columns = 9 };
        grid.AddThemeConstantOverride("h_separation", 14);
        grid.AddThemeConstantOverride("v_separation", 6);
        _market.AddChild(grid);
        foreach (var h in new[] { "Good", "Stock", "Buy", "Sell", "In hold", "Best known sale elsewhere", "", "", "" })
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
            grid.AddChild(BestKnown(v, row));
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
        _market.AddChild(Wrapped("Prices follow stock: green = good deal. Stations produce and consume goods every in-game day, " +
                                       "and only real freighters move goods between them. Prices elsewhere are what you have heard: " +
                                       "reports travel with ships and by word of mouth, so the further away, the older they are.", 13, UiTheme.Dim));
    }

    /// <summary>The best price you have heard of for this good at another station, with how old that report is.</summary>
    Control BestKnown(PlayerView v, MarketRow row)
    {
        var g = Session.Galaxy;
        var best = v.PriceIntel.Where(r => r.Sell.ContainsKey(row.Good)).OrderByDescending(r => r.Sell[row.Good]).FirstOrDefault();
        if (best == null) return UiTheme.Label("no reports", 14, UiTheme.Dim);
        int price = best.Sell[row.Good];
        var label = UiTheme.Label($"{price} cr at {g.StationById(best.StationId).Name} ({World.Age(best.AgeDays)})", 14,
            price > row.Buy ? UiTheme.Good : UiTheme.Dim);
        label.CustomMinimumSize = new Vector2(300, 0);
        return label;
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

    static string Tag(JobKind k) => k switch
    {
        JobKind.Bounty => "[Bounty]",
        JobKind.Supply => "[Supply]",
        JobKind.Wanted => "[Wanted]",
        _ => "[Courier]",
    };

    void BuildJobs(PlayerView v)
    {
        Clear(_jobs);
        var g = Session.Galaxy;
        _jobs.AddChild(UiTheme.Label("Posted here", 18, Colors.White));
        _jobs.AddChild(UiTheme.Label("Work comes from what the sector needs. Other captains read this board too: what you leave, someone else may take.", 13, UiTheme.Dim));
        if (v.StationJobs.Count == 0) _jobs.AddChild(UiTheme.Label("Nothing posted right now.", 15, UiTheme.Dim));
        foreach (var j in v.StationJobs)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 12);
            var info = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            var where = j.Kind is JobKind.Bounty or JobKind.Wanted ? g.Systems[j.TargetSystemId] : g.Systems[g.StationById(j.TargetStationId).SystemId];
            info.AddChild(UiTheme.Label($"{Tag(j.Kind)} {j.Title}", 16, j.Kind == JobKind.Wanted ? UiTheme.Warn : UiTheme.Text));
            string extra = j.Kind == JobKind.Supply ? $"  ·  you carry {v.Cargo.GetValueOrDefault(j.Good)}/{j.Amount}" : "";
            info.AddChild(UiTheme.Label($"{j.Poster}  ·  {j.Reward:N0} cr  ·  {j.DaysLeft:0.0} days  ·  {where.Security} space{extra}", 13, UiTheme.Dim));
            row.AddChild(info);
            int id = j.Id;
            row.AddChild(UiTheme.Button("Accept", () => Session.SendCommand(new Command(CommandType.AcceptJob, null, id)), 100));
            _jobs.AddChild(row);
        }
        _jobs.AddChild(new HSeparator());
        _jobs.AddChild(UiTheme.Label($"Your jobs ({v.Jobs.Count}/5)", 18, Colors.White));
        foreach (var j in v.Jobs)
        {
            var row = new HBoxContainer();
            string progress = j.Kind switch
            {
                JobKind.Bounty => $"  [{j.Progress}/{j.Amount}]",
                JobKind.Supply => $"  [carrying {v.Cargo.GetValueOrDefault(j.Good)}/{j.Amount}]",
                _ => "",
            };
            var l = UiTheme.Label($"{Tag(j.Kind)} {j.Title}{progress}  ·  {j.Reward:N0} cr  ·  {j.DaysLeft:0.0} days left", 16);
            l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.AddChild(l);
            int id = j.Id;
            row.AddChild(UiTheme.Button("Abandon", () => Session.SendCommand(new Command(CommandType.AbandonJob, null, id)), 100));
            _jobs.AddChild(row);
        }
        if (v.BoardLog.Count > 0)
        {
            _jobs.AddChild(new HSeparator());
            _jobs.AddChild(UiTheme.Label("Recently on this board", 18, Colors.White));
            foreach (var line in v.BoardLog) _jobs.AddChild(Wrapped(line, 14, UiTheme.Dim));
        }
    }

    static Label Wrapped(string text, int size, Color color)
    {
        var l = UiTheme.Label(text, size, color);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return l;
    }

    /// <summary>The bar: what people here are saying, about the sector and about you, and who matters out here.</summary>
    void BuildBar(PlayerView v, Station st)
    {
        Clear(_bar);
        var g = Session.Galaxy;

        if (v.Remarks.Count > 0)
        {
            _bar.AddChild(UiTheme.Label("They remember you here", 18, Colors.White));
            foreach (var r in v.Remarks) _bar.AddChild(Wrapped(r, 15, UiTheme.Warn));
            _bar.AddChild(new HSeparator());
        }

        _bar.AddChild(UiTheme.Label("What you've heard", 18, Colors.White));
        _bar.AddChild(UiTheme.Label("News reaches a station on the ships that dock there, and by word of mouth about a day and a half per jump. " +
                                    "The age is how long ago it happened.", 13, UiTheme.Dim));
        if (v.News.Count == 0) _bar.AddChild(UiTheme.Label("Nothing yet.", 15, UiTheme.Dim));
        foreach (var n in v.News)
        {
            var color = n.Importance >= 3 ? UiTheme.Warn : n.Importance == 2 ? Colors.White : n.Importance == 1 ? UiTheme.Text : UiTheme.Dim;
            _bar.AddChild(Wrapped($"{World.Age(n.AgeDays),-11} {g.Systems[n.SystemId].Name,-12} {n.Text}", 14, color));
        }

        _bar.AddChild(new HSeparator());
        _bar.AddChild(UiTheme.Label("Notable captains", 18, Colors.White));
        foreach (var n in v.Notables)
            _bar.AddChild(UiTheme.Label($"{n.Renown,4}  {n.Name}  —  {n.Role}  ·  {n.Record}", 15, n.IsYou ? UiTheme.Friendly : UiTheme.Text));
        bool inTop = v.Notables.Any(n => n.IsYou);
        _bar.AddChild(UiTheme.Label(inTop ? $"You are #{v.Rank} of {v.RankOutOf} named captains."
                                          : $"You: renown {v.Renown}, #{v.Rank} of {v.RankOutOf} named captains. Out here, few have heard of you yet.",
            15, inTop ? UiTheme.Good : UiTheme.Dim));
    }

}
