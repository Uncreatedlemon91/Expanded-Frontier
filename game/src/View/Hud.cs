using System.Collections.Generic;
using System.Linq;
using ExpandedFrontier.Net;
using ExpandedFrontier.Sim;
using Godot;

namespace ExpandedFrontier.View;

/// <summary>
/// In-flight HUD in the thin-line military style (GDD §14.3): segmented arcs around the player's ship, hatched segment
/// bars, monospace numbers, cut-corner panels, corner brackets on contacts and a framed radar. Cyan is friendly, amber
/// neutral, red hostile.
/// </summary>
public partial class Hud : Control
{
    public GameView Game;
    public GameSession Session;

    Label _info, _jobs, _prompt, _banner, _status;
    VBoxContainer _log;
    readonly List<(Label label, double born)> _messages = new();
    double _clock;
    int? _targetId;
    const float RadarRange = 320f;
    const float RadarSize = 190f;

    static readonly Color Line = new(UiTheme.Accent, 0.55f);
    static readonly Color Faint = new(UiTheme.Accent, 0.16f);
    static readonly Color ShieldCol = new(0.35f, 0.72f, 1f);
    static readonly Color HullCol = new(0.45f, 0.9f, 0.55f);
    static readonly Color HeatCol = new(1f, 0.5f, 0.2f);

    public override void _Ready()
    {
        UiTheme.Fill(this);
        MouseFilter = MouseFilterEnum.Ignore;
        // The HUD reads as instrumentation: every label inside it is set in the monospace face.
        Theme = new Theme { DefaultFont = UiTheme.Mono, DefaultFontSize = 14 };

        var infoPanel = new PanelContainer { Position = new Vector2(16, 16) };
        AddChild(infoPanel);
        var infoBox = new VBoxContainer();
        infoPanel.AddChild(infoBox);
        _info = UiTheme.Label("", 14);
        infoBox.AddChild(_info);
        _jobs = UiTheme.Label("", 12, UiTheme.Dim);
        infoBox.AddChild(_jobs);

        _prompt = UiTheme.Anchor(UiTheme.Label("", 17, UiTheme.Accent, HorizontalAlignment.Center), 0.5f, 1f, -300, -186, 600, 30);
        AddChild(_prompt);

        _banner = UiTheme.Anchor(UiTheme.Label("", 18, UiTheme.Bad, HorizontalAlignment.Center), 0.5f, 0f, -450, 18, 900, 34);
        _banner.AddThemeFontOverride("font", UiTheme.MonoBold);
        AddChild(_banner);

        _status = UiTheme.Anchor(UiTheme.Label("", 12, UiTheme.Dim, HorizontalAlignment.Center), 0.5f, 1f, -500, -30, 1000, 24);
        AddChild(_status);

        _log = UiTheme.Anchor(new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore }, 0f, 1f, 16, -330, 560, 200);
        _log.Alignment = BoxContainer.AlignmentMode.End;
        AddChild(_log);
    }

    public void AddMessage(string text)
    {
        var l = UiTheme.Label("› " + text, 13, text.Contains("WANTED") || text.Contains("destroyed") || text.Contains("Distress") || text.StartsWith("Contract void") ? UiTheme.Bad
                                       : text.Contains("Paid") || text.Contains("Bounty collected") || text.Contains("complete") ? UiTheme.Good : UiTheme.Text);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.CustomMinimumSize = new Vector2(560, 0);
        l.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.8f));
        _log.AddChild(l);
        _messages.Add((l, _clock));
        while (_messages.Count > 7) { _messages[0].label.QueueFree(); _messages.RemoveAt(0); }
    }

    public override void _Process(double delta)
    {
        _clock += delta;
        for (int i = _messages.Count - 1; i >= 0; i--)
        {
            double age = _clock - _messages[i].born;
            _messages[i].label.Modulate = new Color(1, 1, 1, (float)Mathf.Clamp(1.0 - (age - 10) / 3, 0, 1));
            if (age > 13) { _messages[i].label.QueueFree(); _messages.RemoveAt(i); }
        }

        var v = Game.View;
        var g = Session.Galaxy;
        if (v == null || g == null) { QueueRedraw(); return; }
        var sys = g.Systems[v.SystemId];

        _info.Text = $"{sys.Name.ToUpper()}  ·  {sys.Security.ToString().ToUpper()}\nDAY {v.Day,5:0.0}   CR {v.Credits,9:N0}" +
                     (v.Players.Count > 0 ? $"\nCAPTAINS ONLINE {v.Players.Count(p => p.Connected) + 1}" : "");
        _info.AddThemeColorOverride("font_color", UiTheme.Text);
        _jobs.Text = v.Jobs.Count == 0 ? "" : "JOBS\n" + string.Join("\n", v.Jobs.Select(j =>
            $"▸ {j.Title}{(j.Kind == JobKind.Bounty ? $" [{j.Progress}/{j.Amount}]" : "")} — {j.DaysLeft:0.0}d"));
        _jobs.Visible = v.Jobs.Count > 0;

        _banner.Text = v.Wanted.TryGetValue(v.SystemId, out var w)
            ? $"▲ WANTED IN {sys.Name.ToUpper()} ({w:0}s) — BOUNTY {v.Bounty:N0} CR ▲" : "";
        if (v.Dead) _banner.Text = $"SHIP DESTROYED — INSURANCE REPLACEMENT IN {Mathf.Max(0, v.RespawnTimer):0.0}s";
        _banner.Visible = _banner.Text.Length > 0;

        _prompt.Text = "";
        if (Game.LocalShip is { } me && v.DockedStationId < 0)
        {
            var st = sys.Stations.FirstOrDefault(s => System.Numerics.Vector2.Distance(s.Position, me.Pos) < Defs.DockRange);
            var gate = sys.Gates.FirstOrDefault(x => System.Numerics.Vector2.Distance(x.Position, me.Pos) < Defs.GateRange);
            string key = Game.UsingGamepad ? "[ B ]" : "[ E ]";
            if (st != null) _prompt.Text = $"{key}  DOCK · {st.Name.ToUpper()}";
            else if (gate != null) _prompt.Text = $"{key}  JUMP · {g.Systems[gate.TargetSystemId].Name.ToUpper()} ({g.Systems[gate.TargetSystemId].Security.ToString().ToUpper()})";
        }

        string cargo = v.Cargo.Count == 0 ? "EMPTY" : string.Join(", ", v.Cargo.Select(kv => $"{kv.Value} {Defs.GoodById[kv.Key].Name}"));
        _status.Text = $"{Defs.HullById[v.HullId].Name.ToUpper()}   ·   CARGO {v.Cargo.Values.Sum()}/{v.CargoCap}: {cargo}";
        _status.Visible = v.DockedStationId < 0;
        QueueRedraw();
    }

    // ------------------------------------------------------------------ Drawing

    public override void _Draw()
    {
        var v = Game.View;
        var g = Session.Galaxy;
        if (v == null || g == null || v.DockedStationId >= 0) return;
        var sys = g.Systems[v.SystemId];
        var screen = GetViewportRect().Grow(-4);

        // Stations and gates: a tick down to the structure and a monospace caption.
        foreach (var st in sys.Stations)
            if (Game.ScreenPos(st.Position, 12) is { } p && screen.HasPoint(p))
                Caption(p, st.Name.ToUpper(), st.TypeId == "den" ? UiTheme.Hostile : UiTheme.Text, 30);
        foreach (var gate in sys.Gates)
            if (Game.ScreenPos(gate.Position, 14) is { } p && screen.HasPoint(p))
            {
                var target = g.Systems[gate.TargetSystemId];
                Caption(p, $"GATE ▸ {target.Name.ToUpper()}", Assets.SecurityColor(target.Security), 34);
            }

        _targetId = DrawLeadMarker(v);

        foreach (var (s, pos) in Game.VisibleShips)
        {
            if (s.Id == v.ShipId) DrawOwnArcs(v, pos);
            else DrawContact(v, s, pos);
        }

        DrawStatusPanel(v);
        DrawRadar(v, sys);
        if (!Game.UsingGamepad && Game.LocalShip != null) DrawCrosshair();
    }

    void Text(Vector2 at, string text, int size, Color color, HorizontalAlignment align = HorizontalAlignment.Left, bool bold = false)
    {
        var font = bold ? UiTheme.MonoBold : UiTheme.Mono;
        float w = font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X;
        float x = align == HorizontalAlignment.Center ? -w / 2 : align == HorizontalAlignment.Right ? -w : 0;
        DrawString(font, at + new Vector2(x + 1, 1), text, HorizontalAlignment.Left, -1, size, new Color(0, 0, 0, 0.75f));
        DrawString(font, at + new Vector2(x, 0), text, HorizontalAlignment.Left, -1, size, color);
    }

    void Caption(Vector2 p, string text, Color color, float lift)
    {
        var top = p + new Vector2(0, -lift);
        DrawLine(p + new Vector2(0, -6), top + new Vector2(0, 4), new Color(color, 0.45f), 1);
        DrawLine(top + new Vector2(-4, 4), top + new Vector2(4, 4), new Color(color, 0.6f), 1);
        Text(top, text, 12, color, HorizontalAlignment.Center);
    }

    /// <summary>A cut-corner panel outline (and optional fill) drawn as a polygon.</summary>
    void CutPanel(Rect2 r, float cut, Color fill, Color line)
    {
        var pts = new[]
        {
            r.Position + new Vector2(cut, 0), r.Position + new Vector2(r.Size.X, 0), r.End - new Vector2(0, cut),
            r.End - new Vector2(cut, 0), r.Position + new Vector2(0, r.Size.Y), r.Position + new Vector2(0, cut),
        };
        if (fill.A > 0) DrawColoredPolygon(pts, fill);
        DrawPolyline(pts.Append(pts[0]).ToArray(), line, 1f, true);
    }

    /// <summary>A bar of discrete cells: lit cells in colour, unlit ones as faint hatched outlines.</summary>
    void SegmentBar(Rect2 r, float frac, Color col, int cells)
    {
        float gap = 2, cw = (r.Size.X - gap * (cells - 1)) / cells;
        int lit = Mathf.CeilToInt(Mathf.Clamp(frac, 0, 1) * cells - 0.001f);
        for (int i = 0; i < cells; i++)
        {
            var c = new Rect2(r.Position.X + i * (cw + gap), r.Position.Y, cw, r.Size.Y);
            if (i < lit) DrawRect(c, col);
            else
            {
                DrawRect(c, new Color(col, 0.07f));
                DrawLine(c.Position + new Vector2(0, c.Size.Y), c.Position + new Vector2(Mathf.Min(cw, c.Size.Y), 0), new Color(col, 0.22f), 1);
            }
        }
    }

    /// <summary>An arc broken into cells, filled from its start; the unlit remainder stays as a faint track.</summary>
    void SegmentArc(Vector2 c, float r, float from, float to, float frac, Color col, int cells, float width)
    {
        float span = (to - from) / cells, gap = 0.035f;
        int lit = Mathf.CeilToInt(Mathf.Clamp(frac, 0, 1) * cells - 0.001f);
        for (int i = 0; i < cells; i++)
        {
            float a0 = from + i * span + gap / 2, a1 = from + (i + 1) * span - gap / 2;
            DrawArc(c, r, a0, a1, 5, i < lit ? col : new Color(col, 0.14f), width, true);
        }
    }

    // ------------------------------------------------------------------ Player ship

    void DrawOwnArcs(PlayerView v, Vector3 pos)
    {
        var c = Game.Camera.UnprojectPosition(pos);
        float r = 46;
        // Shield on the left, hull on the right, heat underneath: all read without looking away from the ship.
        SegmentArc(c, r, Mathf.Pi * 0.62f, Mathf.Pi * 1.38f, v.ShieldMax > 0 ? v.Shield / v.ShieldMax : 0, ShieldCol, 12, 3);
        float hf = v.HullMax > 0 ? v.Hull / v.HullMax : 0;
        SegmentArc(c, r, Mathf.Pi * 0.38f, -Mathf.Pi * 0.38f, hf, hf > 0.35f ? HullCol : UiTheme.Bad, 12, 3);
        float heat = v.HeatCap > 0 ? v.Heat / v.HeatCap : 0;
        bool flash = v.Overheated && ((int)(_clock * 6) % 2 == 0);
        if (heat > 0.02f || v.Overheated) SegmentArc(c, r + 7, Mathf.Pi * 0.68f, Mathf.Pi * 0.32f, heat, flash ? Colors.White : HeatCol, 8, 2);
        // Fine reference ticks at the arc ends.
        foreach (float a in new[] { Mathf.Pi * 0.62f, Mathf.Pi * 1.38f, Mathf.Pi * 0.38f, -Mathf.Pi * 0.38f })
        {
            var d = Vector2.FromAngle(a);
            DrawLine(c + d * (r - 6), c + d * (r + 5), Line, 1);
        }
    }

    // ------------------------------------------------------------------ Contacts

    Color Iff(Faction f, PlayerView v)
    {
        bool wanted = v.Wanted.ContainsKey(v.SystemId);
        return f switch
        {
            Faction.Player => UiTheme.Friendly,
            Faction.Pirate => UiTheme.Hostile,
            Faction.Patrol when wanted => UiTheme.Hostile,
            _ => UiTheme.Neutral,
        };
    }

    void DrawContact(PlayerView v, ShipSnap s, Vector3 pos)
    {
        if (Game.Camera.IsPositionBehind(pos)) return;
        var c = Game.Camera.UnprojectPosition(pos);
        if (!GetViewportRect().Grow(40).HasPoint(c)) return;
        float radius = s.Hull < Defs.Hulls.Length ? Defs.Hulls[s.Hull].Radius : 2.5f;
        float px = (Game.Camera.UnprojectPosition(pos + Game.Camera.GlobalBasis.X * radius) - c).Length();
        float b = Mathf.Clamp(px * 1.35f, 13, 70);
        var col = Iff(s.Faction, v);
        bool locked = _targetId == s.Id;
        float a = locked ? 1f : 0.75f;
        float arm = Mathf.Max(5, b * 0.38f);
        // Corner brackets.
        for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            {
                var k = c + new Vector2(sx * b, sy * b);
                DrawLine(k, k - new Vector2(sx * arm, 0), new Color(col, a), locked ? 2f : 1.2f);
                DrawLine(k, k - new Vector2(0, sy * arm), new Color(col, a), locked ? 2f : 1.2f);
            }
        if (locked)
        {
            float spin = (float)_clock * 1.5f;
            for (int i = 0; i < 4; i++)
            {
                var d = Vector2.FromAngle(spin + i * Mathf.Pi / 2);
                DrawLine(c + d * (b + 5), c + d * (b + 11), new Color(col, 0.8f), 1.5f);
            }
        }

        // Name and range above; shield and hull cells below.
        float dist = Game.LocalShip is { } me ? System.Numerics.Vector2.Distance(me.Pos, s.Pos) : 0;
        string name = s.Name.ToUpper();
        Text(c + new Vector2(-b, -b - 5), name, 11, new Color(col, 0.95f));
        float nameW = UiTheme.Mono.GetStringSize(name, HorizontalAlignment.Left, -1, 11).X;
        Text(c + new Vector2(-b + nameW + 7, -b - 5), $"{dist:0}", 11, new Color(col, 0.55f));
        float w = b * 2;
        int cells = Mathf.Clamp((int)(w / 6), 5, 14);
        SegmentBar(new Rect2(c.X - b, c.Y + b + 4, w, 3), s.ShieldFrac, ShieldCol, cells);
        SegmentBar(new Rect2(c.X - b, c.Y + b + 9, w, 3), s.HullFrac, s.HullFrac > 0.35f ? HullCol : UiTheme.Bad, cells);
    }

    // ------------------------------------------------------------------ Status panel

    void DrawStatusPanel(PlayerView v)
    {
        var size = GetViewportRect().Size;
        float w = 440, rowH = 20;
        var panel = new Rect2(size.X / 2 - w / 2, size.Y - 146, w, 4 * rowH + 22);
        CutPanel(panel, 10, new Color(UiTheme.Bg, 0.82f), Line);
        // Header rule with end ticks.
        DrawLine(panel.Position + new Vector2(14, -4), panel.Position + new Vector2(w * 0.3f, -4), Faint, 1);
        DrawLine(panel.Position + new Vector2(w * 0.7f, -4), panel.Position + new Vector2(w - 14, -4), Faint, 1);

        var o = panel.Position + new Vector2(12, 12);
        float barX = 62, valW = 120, barW = w - 24 - barX - valW;
        void Row(int i, string name, float frac, Color col, string value, Color? valCol = null)
        {
            var y = o.Y + i * rowH;
            Text(new Vector2(o.X, y + 10), name, 11, UiTheme.Dim);
            SegmentBar(new Rect2(o.X + barX, y, barW, 11), frac, col, 24);
            Text(new Vector2(o.X + barX + barW + valW - 2, y + 10), value, 12, valCol ?? UiTheme.Text, HorizontalAlignment.Right);
        }
        Row(0, "SHLD", v.ShieldMax > 0 ? v.Shield / v.ShieldMax : 0, ShieldCol, $"{v.Shield,4:0}/{v.ShieldMax,-4:0}");
        float hf = v.HullMax > 0 ? v.Hull / v.HullMax : 0;
        Row(1, "HULL", hf, hf > 0.35f ? HullCol : UiTheme.Bad, $"{v.Hull,4:0}/{v.HullMax,-4:0}");
        bool flash = v.Overheated && ((int)(_clock * 6) % 2 == 0);
        Row(2, "HEAT", v.HeatCap > 0 ? v.Heat / v.HeatCap : 0, flash ? Colors.White : HeatCol,
            v.Overheated ? "OVERHEAT" : $"{v.Heat,3:0}  PWR {v.PowerDraw:0}/{v.PowerOut:0}", v.Overheated ? UiTheme.Bad : null);
        DrawSpeedRow(v, new Vector2(o.X, o.Y + 3 * rowH), barX, barW, valW);
    }

    /// <summary>Set throttle vs actual speed (GDD §8.1). The scale runs to the boost max, with a tick at the normal max.</summary>
    void DrawSpeedRow(PlayerView v, Vector2 o, float barX, float barW, float valW)
    {
        Text(new Vector2(o.X, o.Y + 10), "SPD", 11, UiTheme.Dim);
        if (Game.LocalShip is not { } me || v.MaxSpeed <= 0) return;
        float boostMax = v.MaxSpeed * Defs.BoostSpeedMultiplier;
        float left = o.X + barX;
        float X(float speed) => left + barW * Mathf.Clamp(speed / boostMax, 0, 1);
        var fwd = new System.Numerics.Vector2(Mathf.Cos(me.Heading), Mathf.Sin(me.Heading));
        float speed = me.Vel.Length();
        float forward = System.Numerics.Vector2.Dot(me.Vel, fwd);

        SegmentBar(new Rect2(left, o.Y, barW, 11), speed / boostMax, me.Boosting ? UiTheme.Warn : new Color(0.6f, 0.85f, 1f, 0.9f), 24);
        DrawLine(new Vector2(X(v.MaxSpeed), o.Y - 3), new Vector2(X(v.MaxSpeed), o.Y + 14), new Color(1, 1, 1, 0.55f), 1);
        float set = Game.Throttle * v.MaxSpeed;
        float sx = X(Mathf.Abs(set));
        var setCol = Game.Throttle < 0 ? UiTheme.Bad : UiTheme.Accent;
        DrawColoredPolygon(new[] { new Vector2(sx, o.Y + 12), new Vector2(sx - 4, o.Y + 18), new Vector2(sx + 4, o.Y + 18) }, setCol);
        DrawLine(new Vector2(sx, o.Y - 2), new Vector2(sx, o.Y + 12), setCol, 2);

        string setText = Game.Throttle < -0.01f ? $"R{-set:0}" : Game.Throttle < 0.01f ? "STOP" : $"{set:0}";
        string state = me.Boosting ? " BST" : forward < -0.5f ? " REV" : "";
        Text(new Vector2(left + barW + valW - 2, o.Y + 10), $"{speed,3:0} SET {setText}{state}", 12, me.Boosting ? UiTheme.Warn : UiTheme.Text, HorizontalAlignment.Right);
    }

    // ------------------------------------------------------------------ Targeting

    /// <summary>
    /// Lead indicator (GDD §8.2): where to point the nose so the primary gun's shots meet the target. The target is the
    /// ship nearest the aim point, or else the nearest threat in range. Returns the target's id for the brackets.
    /// </summary>
    int? DrawLeadMarker(PlayerView v)
    {
        if (Game.LocalShip is not { } me || v.Modules == null) return null;
        var gun = v.Modules.Where(m => m != null).Select(m => Defs.ModuleById[m]).FirstOrDefault(m => m.Slot == SlotType.Weapon);
        if (gun == null) return null;
        bool wanted = v.Wanted.ContainsKey(v.SystemId);
        ShipSnap? target = null;
        float best = float.MaxValue;
        foreach (var (s, _) in Game.VisibleShips)
        {
            if (s.Id == me.Id || s.WarpIn) continue;
            float toAim = System.Numerics.Vector2.Distance(s.Pos, Game.AimPoint);
            float toMe = System.Numerics.Vector2.Distance(s.Pos, me.Pos);
            bool threat = s.Faction == Faction.Pirate || (wanted && s.Faction == Faction.Patrol);
            float score = toAim < 25 ? toAim : threat && toMe < gun.Range * 1.6f ? 100 + toMe : float.MaxValue;
            if (score < best) { best = score; target = s; }
        }
        if (target is not { } t) return null;
        var lead = Combat.LeadPoint(me.Pos, t.Pos, t.Vel - me.Vel * 0.6f, gun.ProjectileSpeed);
        if (Game.ScreenPos(t.Pos) is not { } tp || Game.ScreenPos(lead) is not { } lp) return t.Id;
        // Points near the camera plane project to huge coordinates that the polygon triangulator rejects.
        if (!GetViewportRect().Grow(200).HasPoint(lp) || !GetViewportRect().Grow(200).HasPoint(tp)) return t.Id;
        bool inRange = System.Numerics.Vector2.Distance(me.Pos, t.Pos) <= gun.Range;
        var col = new Color(inRange ? UiTheme.Accent : UiTheme.Dim, 0.9f);
        DrawDashedLine(tp, lp, new Color(col, 0.4f), 1f, 3);
        var d = new[] { lp + new Vector2(0, -7), lp + new Vector2(7, 0), lp + new Vector2(0, 7), lp + new Vector2(-7, 0) };
        DrawColoredPolygon(d, new Color(col, 0.18f));
        DrawPolyline(d.Append(d[0]).ToArray(), col, 1.3f, true);
        DrawLine(lp + new Vector2(-11, 0), lp + new Vector2(-8, 0), col, 1);
        DrawLine(lp + new Vector2(8, 0), lp + new Vector2(11, 0), col, 1);
        return t.Id;
    }

    // ------------------------------------------------------------------ Radar

    void DrawRadar(PlayerView v, StarSystem sys)
    {
        if (Game.LocalShip is not { } me) return;
        var size = GetViewportRect().Size;
        var c = new Vector2(size.X - RadarSize / 2 - 22, RadarSize / 2 + 22);
        float r = RadarSize / 2;
        var frame = new Rect2(c - new Vector2(r + 10, r + 10), new Vector2(2 * r + 20, 2 * r + 34));
        CutPanel(frame, 12, new Color(UiTheme.Bg, 0.82f), Line);
        DrawCircle(c, r, new Color(0.02f, 0.05f, 0.08f, 0.6f));
        DrawArc(c, r, 0, Mathf.Tau, 64, Line, 1f, true);
        DrawArc(c, r * 2 / 3, 0, Mathf.Tau, 48, Faint, 1f, true);
        DrawArc(c, r / 3, 0, Mathf.Tau, 32, Faint, 1f, true);
        DrawLine(c - new Vector2(r, 0), c + new Vector2(r, 0), Faint, 1);
        DrawLine(c - new Vector2(0, r), c + new Vector2(0, r), Faint, 1);
        for (int i = 0; i < 36; i++)
        {
            var d = Vector2.FromAngle(i * Mathf.Tau / 36);
            DrawLine(c + d * r, c + d * (r - (i % 3 == 0 ? 6 : 3)), Line, 1);
        }
        Text(new Vector2(frame.Position.X + 10, frame.End.Y - 8), "SCAN", 11, UiTheme.Dim);
        Text(new Vector2(frame.End.X - 10, frame.End.Y - 8), $"RNG {RadarRange:0}", 11, UiTheme.Dim, HorizontalAlignment.Right);

        Vector2? Map(System.Numerics.Vector2 p, bool clamp)
        {
            var d = p - me.Pos;
            var q = new Vector2(d.X, d.Y) / RadarRange * r;
            if (q.Length() > r) { if (!clamp) return null; q = q.Normalized() * (r - 3); }
            return c + q;
        }
        if (Map(System.Numerics.Vector2.Zero, true) is { } star) DrawCircle(star, 3.5f, Assets.Rgb(sys.StarColor));
        foreach (var st in sys.Stations)
            if (Map(st.Position, true) is { } p)
                DrawRect(new Rect2(p - new Vector2(4, 4), new Vector2(8, 8)), st.TypeId == "den" ? UiTheme.Hostile : UiTheme.Text, false, 1.5f);
        foreach (var gt in sys.Gates)
            if (Map(gt.Position, true) is { } p)
            {
                var col = Assets.SecurityColor(Session.Galaxy.Systems[gt.TargetSystemId].Security);
                DrawArc(p, 5, 0, Mathf.Tau, 12, col, 1.5f, true);
            }
        foreach (var (s, _) in Game.VisibleShips)
        {
            if (s.Id == me.Id) continue;
            if (Map(s.Pos, false) is not { } p) continue;
            var col = Iff(s.Faction, v);
            if (col == UiTheme.Hostile)
                DrawColoredPolygon(new[] { p + new Vector2(0, -4), p + new Vector2(4, 0), p + new Vector2(0, 4), p + new Vector2(-4, 0) }, col);
            else DrawCircle(p, 2.5f, col);
            if (_targetId == s.Id) DrawRect(new Rect2(p - new Vector2(6, 6), new Vector2(12, 12)), col, false, 1);
        }
        var fwd = new Vector2(Mathf.Cos(me.Heading), Mathf.Sin(me.Heading));
        DrawLine(c, c + fwd * r * 0.3f, new Color(Assets.PlayerSelf, 0.35f), 1);
        DrawColoredPolygon(new[] { c + fwd * 7, c + fwd.Rotated(2.5f) * 5, c + fwd.Rotated(-2.5f) * 5 }, Assets.PlayerSelf);
    }

    void DrawCrosshair()
    {
        var m = GetViewport().GetMousePosition();
        var col = new Color(UiTheme.Accent, 0.85f);
        DrawLine(m + new Vector2(-16, 0), m + new Vector2(-6, 0), col, 1.2f);
        DrawLine(m + new Vector2(6, 0), m + new Vector2(16, 0), col, 1.2f);
        DrawLine(m + new Vector2(0, -16), m + new Vector2(0, -6), col, 1.2f);
        DrawLine(m + new Vector2(0, 6), m + new Vector2(0, 16), col, 1.2f);
        DrawRect(new Rect2(m - Vector2.One, Vector2.One * 2), col);
        for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            {
                var k = m + new Vector2(sx * 10, sy * 10);
                DrawLine(k, k - new Vector2(sx * 4, 0), new Color(col, 0.5f), 1);
                DrawLine(k, k - new Vector2(0, sy * 4), new Color(col, 0.5f), 1);
            }
    }
}
