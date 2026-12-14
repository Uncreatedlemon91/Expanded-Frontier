using System.Linq;
using ExpandedFrontier.Net;
using ExpandedFrontier.Sim;
using Godot;

namespace ExpandedFrontier.View;

/// <summary>The galaxy map: systems, hyperlanes, security, your position, other captains and job targets.</summary>
public partial class GalaxyMap : Control
{
    public GameSession Session;
    public GameView Game;

    public override void _Ready()
    {
        UiTheme.Fill(this);
        MouseFilter = MouseFilterEnum.Stop;
    }

    public override void _Process(double delta) { if (Visible) QueueRedraw(); }

    public override void _Draw()
    {
        var g = Session.Galaxy;
        var v = Game.View;
        if (g == null || v == null) return;
        var size = GetViewportRect().Size;
        DrawRect(new Rect2(Vector2.Zero, size), new Color(0.01f, 0.015f, 0.03f, 0.94f));
        var font = ThemeDB.FallbackFont;

        float minX = g.Systems.Min(s => s.MapPosition.X), maxX = g.Systems.Max(s => s.MapPosition.X);
        float minY = g.Systems.Min(s => s.MapPosition.Y), maxY = g.Systems.Max(s => s.MapPosition.Y);
        var area = new Rect2(160, 170, size.X - 420, size.Y - 400);
        Vector2 P(System.Numerics.Vector2 m) => new(
            area.Position.X + (m.X - minX) / Mathf.Max(0.01f, maxX - minX) * area.Size.X,
            area.Position.Y + (m.Y - minY) / Mathf.Max(0.01f, maxY - minY) * area.Size.Y);

        DrawString(font, new Vector2(60, 70), "GALAXY MAP", HorizontalAlignment.Left, -1, 30, Colors.White);
        DrawString(font, new Vector2(60, 102), "The charted sector. The frontier beyond is not yet surveyed.   [M] / [Back] to close",
            HorizontalAlignment.Left, -1, 15, UiTheme.Dim);

        // Frontier haze beyond the last system.
        var edge = P(g.Systems[^1].MapPosition);
        for (int i = 0; i < 6; i++) DrawCircle(new Vector2(size.X + 40, edge.Y - 120) + new Vector2(i * 30, 0), 80 + i * 25, new Color(0.3f, 0.2f, 0.5f, 0.035f));
        DrawString(font, new Vector2(size.X - 260, edge.Y - 200), "UNCHARTED FRONTIER ▸", HorizontalAlignment.Right, 230, 16, new Color(0.65f, 0.55f, 0.95f, 0.8f));

        foreach (var (a, b) in g.Lanes)
            DrawLine(P(g.Systems[a].MapPosition), P(g.Systems[b].MapPosition), new Color(UiTheme.Accent, 0.35f), 2f, true);

        var jobSystems = v.Jobs.Select(j => j.Kind == JobKind.Bounty ? j.TargetSystemId : g.StationById(j.TargetStationId).SystemId).ToHashSet();
        foreach (var s in g.Systems)
        {
            var p = P(s.MapPosition);
            var c = Assets.SecurityColor(s.Security);
            DrawCircle(p, 16, new Color(c, 0.15f));
            DrawCircle(p, 9, Assets.Rgb(s.StarColor));
            DrawArc(p, 16, 0, Mathf.Tau, 32, c, 2, true);
            if (s.Id == v.SystemId) DrawArc(p, 24, 0, Mathf.Tau, 32, Assets.PlayerSelf, 3, true);
            if (jobSystems.Contains(s.Id)) DrawArc(p, 30, 0, Mathf.Tau, 32, UiTheme.Warn, 1.5f, true);
            DrawString(font, p + new Vector2(-60, 42), s.Name, HorizontalAlignment.Center, 120, 17, Colors.White);
            DrawString(font, p + new Vector2(-60, 60), $"{s.Security}", HorizontalAlignment.Center, 120, 13, c);
            string stations = string.Join(", ", s.Stations.Select(x => x.Type.Name));
            DrawString(font, p + new Vector2(-110, 76), stations, HorizontalAlignment.Center, 220, 12, UiTheme.Dim);
            if (v.Wanted.ContainsKey(s.Id)) DrawString(font, p + new Vector2(-60, -28), "WANTED", HorizontalAlignment.Center, 120, 13, UiTheme.Bad);
            int e = 0;
            foreach (var ev in v.KnownEvents.Where(x => x.SystemId == s.Id))
            {
                string what = ev.Kind switch { EventKind.Blockade => "BLOCKADE", EventKind.Accident => "ACCIDENT", _ => "CRACKDOWN" };
                DrawString(font, p + new Vector2(-90, -46 - 16 * e++), $"! {what} (heard {World.Age(ev.AgeDays)})", HorizontalAlignment.Center, 180, 13,
                    ev.Kind == EventKind.Blockade ? UiTheme.Bad : UiTheme.Warn);
            }
            int k = 0;
            foreach (var o in v.Players.Where(o => o.Connected && o.SystemId == s.Id))
                DrawString(font, p + new Vector2(24, -10 + 14 * k++), o.Name, HorizontalAlignment.Left, -1, 13, Assets.PlayerOther);
        }

        float ly = size.Y - 70;
        DrawString(font, new Vector2(60, ly), "Core: patrols respond fast.   Border: slower law, pirates present.   Lawless: no law at all.",
            HorizontalAlignment.Left, -1, 14, UiTheme.Dim);
        DrawString(font, new Vector2(60, ly + 22), "Blue ring: you are here.   Yellow ring: a job target.   ! Events you have heard of (they may already be over).",
            HorizontalAlignment.Left, -1, 14, UiTheme.Dim);
    }
}
