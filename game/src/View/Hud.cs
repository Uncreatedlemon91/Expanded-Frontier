using System.Collections.Generic;
using System.Linq;
using ExpandedFrontier.Net;
using ExpandedFrontier.Sim;
using Godot;

namespace ExpandedFrontier.View;

/// <summary>In-flight HUD: status bars, radar, labels over ships and places, prompts and the message log.</summary>
public partial class Hud : Control
{
    public GameView Game;
    public GameSession Session;

    Label _info, _jobs, _prompt, _banner, _status;
    VBoxContainer _log;
    readonly List<(Label label, double born)> _messages = new();
    double _clock;
    const float RadarRange = 320f;
    const float RadarSize = 190f;

    public override void _Ready()
    {
        UiTheme.Fill(this);
        MouseFilter = MouseFilterEnum.Ignore;

        var infoPanel = new PanelContainer { Position = new Vector2(16, 16) };
        AddChild(infoPanel);
        var infoBox = new VBoxContainer();
        infoPanel.AddChild(infoBox);
        _info = UiTheme.Label("", 16);
        infoBox.AddChild(_info);
        _jobs = UiTheme.Label("", 14, UiTheme.Dim);
        infoBox.AddChild(_jobs);

        _prompt = UiTheme.Anchor(UiTheme.Label("", 20, UiTheme.Accent, HorizontalAlignment.Center), 0.5f, 1f, -300, -175, 600, 30);
        AddChild(_prompt);

        _banner = UiTheme.Anchor(UiTheme.Label("", 22, UiTheme.Bad, HorizontalAlignment.Center), 0.5f, 0f, -400, 18, 800, 34);
        AddChild(_banner);

        _status = UiTheme.Anchor(UiTheme.Label("", 15, UiTheme.Dim, HorizontalAlignment.Center), 0.5f, 1f, -500, -34, 1000, 24);
        AddChild(_status);

        _log = UiTheme.Anchor(new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore }, 0f, 1f, 16, -330, 560, 200);
        _log.Alignment = BoxContainer.AlignmentMode.End;
        AddChild(_log);
    }

    public void AddMessage(string text)
    {
        var l = UiTheme.Label(text, 15, text.Contains("WANTED") || text.Contains("destroyed") ? UiTheme.Bad
                                       : text.Contains("Paid") || text.Contains("Bounty collected") || text.Contains("complete") ? UiTheme.Good : UiTheme.Text);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.CustomMinimumSize = new Vector2(560, 0);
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

        _info.Text = $"{sys.Name}  ·  {sys.Security} space\nDay {v.Day:0.0}   ·   {v.Credits:N0} cr" +
                     (v.Players.Count > 0 ? $"\nCaptains online: {v.Players.Count(p => p.Connected) + 1}" : "");
        _jobs.Text = v.Jobs.Count == 0 ? "" : "Jobs:\n" + string.Join("\n", v.Jobs.Select(j =>
            $"• {j.Title}{(j.Kind == JobKind.Bounty ? $" [{j.Progress}/{j.Amount}]" : "")} — {j.DaysLeft:0.0}d"));
        _jobs.Visible = v.Jobs.Count > 0;

        _banner.Text = v.Wanted.TryGetValue(v.SystemId, out var w)
            ? $"WANTED in {sys.Name} ({w:0}s) — bounty on you: {v.Bounty:N0} cr" : "";
        if (v.Dead) _banner.Text = $"SHIP DESTROYED — insurance replacement in {Mathf.Max(0, v.RespawnTimer):0.0}s";
        _banner.Visible = _banner.Text.Length > 0;

        _prompt.Text = "";
        if (Game.LocalShip is { } me && v.DockedStationId < 0)
        {
            var st = sys.Stations.FirstOrDefault(s => System.Numerics.Vector2.Distance(s.Position, me.Pos) < Defs.DockRange);
            var gate = sys.Gates.FirstOrDefault(x => System.Numerics.Vector2.Distance(x.Position, me.Pos) < Defs.GateRange);
            string key = Game.UsingGamepad ? "[A]" : "[E]";
            if (st != null) _prompt.Text = $"{key} Dock at {st.Name}";
            else if (gate != null) _prompt.Text = $"{key} Jump to {g.Systems[gate.TargetSystemId].Name} ({g.Systems[gate.TargetSystemId].Security})";
        }

        string cargo = v.Cargo.Count == 0 ? "empty" : string.Join(", ", v.Cargo.Select(kv => $"{kv.Value} {Defs.GoodById[kv.Key].Name}"));
        _status.Text = $"{Defs.HullById[v.HullId].Name}   ·   Cargo {v.Cargo.Values.Sum()}/{v.CargoCap}: {cargo}";
        _status.Visible = v.DockedStationId < 0;
        QueueRedraw();
    }

    public override void _Draw()
    {
        var v = Game.View;
        var g = Session.Galaxy;
        if (v == null || g == null || v.DockedStationId >= 0) return;
        var font = ThemeDB.FallbackFont;
        var sys = g.Systems[v.SystemId];

        // Labels for stations and gates.
        foreach (var st in sys.Stations)
            if (Game.ScreenPos(st.Position, 12) is { } p)
                DrawCenteredText(font, p + new Vector2(0, -18), st.Name, 14, st.TypeId == "den" ? Assets.Pirate : UiTheme.Text);
        foreach (var gate in sys.Gates)
            if (Game.ScreenPos(gate.Position, 14) is { } p)
            {
                var target = g.Systems[gate.TargetSystemId];
                DrawCenteredText(font, p + new Vector2(0, -22), $"Gate ▸ {target.Name}", 14, Assets.SecurityColor(target.Security));
            }

        // Ship names and shield/hull bars.
        foreach (var (s, pos) in Game.VisibleShips)
        {
            bool self = s.Id == v.ShipId;
            var sp = Game.Camera.UnprojectPosition(pos);
            var color = Assets.FactionColor(s.Faction, self);
            float w = 46;
            var origin = sp + new Vector2(-w / 2, 22);
            if (!self) DrawCenteredText(font, sp + new Vector2(0, -20), s.Name, 13, new Color(color, 0.9f));
            DrawRect(new Rect2(origin, new Vector2(w, 4)), new Color(0, 0, 0, 0.6f));
            DrawRect(new Rect2(origin, new Vector2(w * s.ShieldFrac, 4)), new Color(0.35f, 0.7f, 1f));
            DrawRect(new Rect2(origin + new Vector2(0, 5), new Vector2(w, 4)), new Color(0, 0, 0, 0.6f));
            DrawRect(new Rect2(origin + new Vector2(0, 5), new Vector2(w * s.HullFrac, 4)), s.HullFrac > 0.35f ? UiTheme.Good : UiTheme.Bad);
        }

        DrawStatusBars(v);
        DrawRadar(v, sys);
        if (!Game.UsingGamepad && Game.LocalShip != null) DrawCrosshair();
    }

    void DrawCenteredText(Font font, Vector2 at, string text, int size, Color color)
    {
        var w = font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X;
        DrawString(font, at + new Vector2(-w / 2 + 1, 1), text, HorizontalAlignment.Left, -1, size, new Color(0, 0, 0, 0.7f));
        DrawString(font, at + new Vector2(-w / 2, 0), text, HorizontalAlignment.Left, -1, size, color);
    }

    void DrawStatusBars(PlayerView v)
    {
        var size = GetViewportRect().Size;
        float w = 420, h = 14;
        var origin = new Vector2(size.X / 2 - w / 2, size.Y - 120);
        var bg = UiTheme.Box(UiTheme.Bg, new Color(UiTheme.Accent, 0.35f));
        DrawStyleBox(bg, new Rect2(origin - new Vector2(14, 12), new Vector2(w + 28, 3 * (h + 8) + 18)));
        var font = ThemeDB.FallbackFont;
        void Bar(int row, string name, float frac, Color c, string text)
        {
            var o = origin + new Vector2(0, row * (h + 8));
            DrawRect(new Rect2(o + new Vector2(70, 0), new Vector2(w - 70, h)), new Color(0, 0, 0, 0.5f));
            DrawRect(new Rect2(o + new Vector2(70, 0), new Vector2((w - 70) * Mathf.Clamp(frac, 0, 1), h)), c);
            DrawString(font, o + new Vector2(0, h - 2), name, HorizontalAlignment.Left, -1, 13, UiTheme.Dim);
            DrawString(font, o + new Vector2(76, h - 2), text, HorizontalAlignment.Left, -1, 12, Colors.White);
        }
        Bar(0, "SHIELD", v.ShieldMax > 0 ? v.Shield / v.ShieldMax : 0, new Color(0.3f, 0.65f, 1f), $"{v.Shield:0}/{v.ShieldMax:0}");
        Bar(1, "HULL", v.Hull / v.HullMax, v.Hull / v.HullMax > 0.35f ? new Color(0.35f, 0.85f, 0.5f) : UiTheme.Bad, $"{v.Hull:0}/{v.HullMax:0}");
        bool flash = v.Overheated && ((int)(_clock * 6) % 2 == 0);
        Bar(2, "HEAT", v.HeatCap > 0 ? v.Heat / v.HeatCap : 0, flash ? Colors.White : new Color(1f, 0.45f, 0.2f),
            v.Overheated ? "OVERHEATED — weapons offline" : $"{v.Heat:0}/{v.HeatCap:0}   ·   power {v.PowerDraw:0}/{v.PowerOut:0}");
    }

    void DrawRadar(PlayerView v, StarSystem sys)
    {
        if (Game.LocalShip is not { } me) return;
        var size = GetViewportRect().Size;
        var c = new Vector2(size.X - RadarSize / 2 - 20, RadarSize / 2 + 20);
        float r = RadarSize / 2;
        DrawCircle(c, r + 4, new Color(UiTheme.Bg, 0.85f));
        DrawArc(c, r + 4, 0, Mathf.Tau, 48, new Color(UiTheme.Accent, 0.5f), 1.5f);
        DrawArc(c, r * 0.5f, 0, Mathf.Tau, 32, new Color(UiTheme.Accent, 0.15f), 1);
        Vector2? Map(System.Numerics.Vector2 p, bool clamp)
        {
            var d = p - me.Pos;
            var q = new Vector2(d.X, d.Y) / RadarRange * r;
            if (q.Length() > r) { if (!clamp) return null; q = q.Normalized() * (r - 3); }
            return c + q;
        }
        if (Map(System.Numerics.Vector2.Zero, true) is { } star) DrawCircle(star, 4, Assets.Rgb(sys.StarColor));
        foreach (var st in sys.Stations) if (Map(st.Position, true) is { } p) DrawRect(new Rect2(p - new Vector2(4, 4), new Vector2(8, 8)), st.TypeId == "den" ? Assets.Pirate : UiTheme.Text);
        foreach (var gt in sys.Gates)
            if (Map(gt.Position, true) is { } p)
                DrawColoredPolygon(new[] { p + new Vector2(0, -5), p + new Vector2(5, 0), p + new Vector2(0, 5), p + new Vector2(-5, 0) },
                    Assets.SecurityColor(Session.Galaxy.Systems[gt.TargetSystemId].Security));
        foreach (var (s, _) in Game.VisibleShips)
        {
            if (s.Id == me.Id) continue;
            if (Map(s.Pos, false) is { } p) DrawCircle(p, 2.5f, Assets.FactionColor(s.Faction, false));
        }
        var fwd = new Vector2(Mathf.Cos(me.Heading), Mathf.Sin(me.Heading));
        DrawColoredPolygon(new[] { c + fwd * 7, c + fwd.Rotated(2.5f) * 5, c + fwd.Rotated(-2.5f) * 5 }, Assets.PlayerSelf);
    }

    void DrawCrosshair()
    {
        var m = GetViewport().GetMousePosition();
        var col = new Color(UiTheme.Accent, 0.85f);
        DrawArc(m, 9, 0, Mathf.Tau, 20, col, 1.5f);
        DrawLine(m + new Vector2(-15, 0), m + new Vector2(-5, 0), col, 1.5f);
        DrawLine(m + new Vector2(5, 0), m + new Vector2(15, 0), col, 1.5f);
        DrawLine(m + new Vector2(0, -15), m + new Vector2(0, -5), col, 1.5f);
        DrawLine(m + new Vector2(0, 5), m + new Vector2(0, 15), col, 1.5f);
    }
}
