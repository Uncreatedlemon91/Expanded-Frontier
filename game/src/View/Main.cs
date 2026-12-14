using System;
using System.Collections.Generic;
using System.Linq;
using ExpandedFrontier.Net;
using ExpandedFrontier.Sim;
using Godot;

namespace ExpandedFrontier.View;

/// <summary>
/// Root of the game: input bindings, main/pause menus, and wiring between the session and the views.
/// Command-line options (after "--"): --server, --host, --join=ADDR, --port=N, --name=NAME, --seed=N, --new,
/// --save=PATH, --autopilot, --screenshot=PATH, --shot-delay=S, --dock-shot=PATH, --dock-delay=S, --dock-tab=N, --map-shot=PATH, --menu-shot=PATH,
/// --quit-after=S, --start-system=N.
/// </summary>
public partial class Main : Node
{
    GameSession _session;
    GameView _game;
    Hud _hud;
    DockMenu _dock;
    GalaxyMap _map;
    Control _menu, _pause, _uiRoot;
    LineEdit _name, _seed, _address;
    Label _status;
    Button _continue, _newGalaxy;
    readonly Dictionary<string, string> _args = new();
    double _clock, _startedAt = -1;
    bool _shotTaken, _dockShotTaken, _mapShotTaken, _menuShotTaken;

    public override void _Ready()
    {
        RegisterInput();
        foreach (var a in OS.GetCmdlineUserArgs())
        {
            var kv = a.TrimStart('-').Split('=', 2);
            _args[kv[0]] = kv.Length > 1 ? kv[1] : "true";
        }

        AddChild(new AudioManager());
        _session = new GameSession { Name = "Session" };
        if (_args.TryGetValue("save", out var savePath)) _session.SavePath = savePath;
        AddChild(_session);
        _session.Connected += OnConnected;
        _session.Disconnected += reason => { ReturnToMenu(); _status.Text = reason; };

        var canvas = new CanvasLayer { Layer = 10 };
        AddChild(canvas);
        _uiRoot = new Control { Theme = UiTheme.Build(), MouseFilter = Control.MouseFilterEnum.Ignore };
        UiTheme.Fill(_uiRoot);
        canvas.AddChild(_uiRoot);
        BuildMainMenu();
        BuildPauseMenu();

        int port = _args.TryGetValue("port", out var ps) && int.TryParse(ps, out var pn) ? pn : GameSession.DefaultPort;
        string name = _args.GetValueOrDefault("name", "Captain");
        if (_args.ContainsKey("server")) StartHost(port, name, dedicated: true);
        else if (_args.ContainsKey("host")) StartHost(port, name, dedicated: false);
        else if (_args.TryGetValue("join", out var addr)) StartJoin(addr, port, name);
        else AudioManager.Instance.SetMood(MusicMood.Menu);
    }

    // ------------------------------------------------------------------ Input map (keyboard/mouse + gamepad, GDD §14.2)

    static void RegisterInput()
    {
        static void Add(string action, params InputEvent[] events)
        {
            if (!InputMap.HasAction(action)) InputMap.AddAction(action, 0.25f);
            foreach (var e in events) InputMap.ActionAddEvent(action, e);
        }
        static InputEventKey K(Key k) => new() { PhysicalKeycode = k };
        static InputEventJoypadButton B(JoyButton b) => new() { ButtonIndex = b, Device = -1 };
        static InputEventJoypadMotion A(JoyAxis a, float v) => new() { Axis = a, AxisValue = v, Device = -1 };
        static InputEventMouseButton M(MouseButton b) => new() { ButtonIndex = b };

        // Flight (GDD §8.1): set-and-hold throttle, ship-relative strafe; gamepad uses the triggers as throttle.
        Add("throttle_up", K(Key.W), K(Key.Up), A(JoyAxis.TriggerRight, 1));
        Add("throttle_down", K(Key.S), K(Key.Down), A(JoyAxis.TriggerLeft, 1));
        Add("throttle_cut", K(Key.X), B(JoyButton.LeftStick));
        Add("strafe_left", K(Key.A), K(Key.Left), A(JoyAxis.LeftX, -1));
        Add("strafe_right", K(Key.D), K(Key.Right), A(JoyAxis.LeftX, 1));
        Add("fire", M(MouseButton.Left), B(JoyButton.RightShoulder));
        Add("boost", K(Key.Shift), B(JoyButton.A));
        Add("interact", K(Key.E), B(JoyButton.B));
        Add("map", K(Key.M), B(JoyButton.Back));
        Add("menu", K(Key.Escape), B(JoyButton.Start));
        Add("zoom_in", M(MouseButton.WheelUp), B(JoyButton.DpadUp));
        Add("zoom_out", M(MouseButton.WheelDown), B(JoyButton.DpadDown));
    }

    // ------------------------------------------------------------------ Menus

    void BuildMainMenu()
    {
        _menu = new Control();
        UiTheme.Fill(_menu);
        _uiRoot.AddChild(_menu);
        var bg = new ColorRect { Color = new Color(0.01f, 0.015f, 0.03f) };
        UiTheme.Fill(bg);
        _menu.AddChild(bg);
        var stars = new StarBackdrop();
        UiTheme.Fill(stars);
        _menu.AddChild(stars);

        var center = new CenterContainer();
        UiTheme.Fill(center);
        _menu.AddChild(center);
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(460, 0) };
        box.AddThemeConstantOverride("separation", 12);
        center.AddChild(box);

        box.AddChild(UiTheme.Label("EXPANDED FRONTIER", 46, Colors.White, HorizontalAlignment.Center));
        box.AddChild(UiTheme.Label("A living galaxy. A frontier to claim.", 17, UiTheme.Accent, HorizontalAlignment.Center));
        box.AddChild(new Control { CustomMinimumSize = new Vector2(0, 20) });

        box.AddChild(UiTheme.Label("Captain name", 14, UiTheme.Dim));
        _name = new LineEdit { Text = _args.GetValueOrDefault("name", "Captain " + (char)('A' + (int)(GD.Randi() % 26))), MaxLength = 24 };
        box.AddChild(_name);

        var hostRow = new HBoxContainer();
        hostRow.AddThemeConstantOverride("separation", 8);
        box.AddChild(hostRow);
        _seed = new LineEdit { PlaceholderText = "Galaxy seed (blank = random)", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        hostRow.AddChild(_seed);
        _newGalaxy = UiTheme.Button("New Galaxy", () => StartHost(GameSession.DefaultPort, _name.Text, false, forceNew: true), 150);
        hostRow.AddChild(_newGalaxy);

        _continue = UiTheme.Button("Continue Saved Galaxy", () => StartHost(GameSession.DefaultPort, _name.Text, false));
        box.AddChild(_continue);

        var joinRow = new HBoxContainer();
        joinRow.AddThemeConstantOverride("separation", 8);
        box.AddChild(joinRow);
        _address = new LineEdit { Text = "127.0.0.1", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        joinRow.AddChild(_address);
        joinRow.AddChild(UiTheme.Button("Join Game", () => StartJoin(_address.Text, GameSession.DefaultPort, _name.Text), 150));

        box.AddChild(UiTheme.Button("Quit", () => GetTree().Quit()));
        _status = UiTheme.Label("", 15, UiTheme.Warn, HorizontalAlignment.Center);
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(_status);
        box.AddChild(UiTheme.Label(
            "Hosting opens port 24680 so friends can join. Solo games pause; multiplayer never does.\n" +
            "W/S or triggers: throttle (held)   ·   X / L3: stop   ·   A/D or left stick: strafe   ·   Mouse / right stick: aim\n" +
            "LMB / RB: fire   ·   Shift / A: boost   ·   E / B: dock or jump   ·   M / Back: map   ·   Esc / Start: menu   ·   Wheel / D-pad: zoom",
            13, UiTheme.Dim, HorizontalAlignment.Center));
        var credit = UiTheme.Anchor(UiTheme.Label("Music by Scott Buckley (www.scottbuckley.com.au), CC-BY 4.0   ·   Sound effects by Kenney and RubberDuck, CC0",
            12, UiTheme.Dim, HorizontalAlignment.Center), 0.5f, 1f, -500, -30, 1000, 20);
        _menu.AddChild(credit);
        RefreshContinue();
    }

    void RefreshContinue()
    {
        bool has = FileAccess.FileExists(_session.SavePath);
        _continue.Disabled = !has;
        _continue.Text = has ? "Continue Saved Galaxy" : "Continue (no save yet)";
        (has ? _continue : _newGalaxy).CallDeferred(Control.MethodName.GrabFocus);
    }

    void BuildPauseMenu()
    {
        _pause = new Control { Visible = false };
        UiTheme.Fill(_pause);
        _uiRoot.AddChild(_pause);
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.55f) };
        UiTheme.Fill(dim);
        _pause.AddChild(dim);
        var center = new CenterContainer();
        UiTheme.Fill(center);
        _pause.AddChild(center);
        var panel = new PanelContainer();
        center.AddChild(panel);
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(320, 0) };
        box.AddThemeConstantOverride("separation", 10);
        panel.AddChild(box);
        var title = UiTheme.Label("PAUSED", 26, Colors.White, HorizontalAlignment.Center);
        title.Name = "Title";
        box.AddChild(title);
        box.AddChild(UiTheme.Button("Resume", () => SetPause(false)));
        var save = UiTheme.Button("Save Galaxy", () => { _session.SaveNow(); _hud?.AddMessage("Galaxy saved."); SetPause(false); });
        save.Name = "Save";
        box.AddChild(save);
        box.AddChild(UiTheme.Button("Quit to Main Menu", () => { _session.Leave(); ReturnToMenu(); }));
        box.AddChild(UiTheme.Button("Quit Game", () => { _session.Leave(); GetTree().Quit(); }));
    }

    void SetPause(bool open)
    {
        _pause.Visible = open;
        bool solo = _session.IsHost && _session.RemotePeerCount == 0;
        _session.Paused = open && solo;
        _pause.FindChild("Title", true, false).Set("text", solo ? "PAUSED" : "MENU — the galaxy keeps running");
        ((Button)_pause.FindChild("Save", true, false)).Visible = _session.IsHost;
        if (open) _pause.FindChildren("*", "Button", true, false).OfType<Button>().First().GrabFocus();
        AudioManager.Instance.PlayUi(open ? "ui_open" : "ui_close", -10);
    }

    // ------------------------------------------------------------------ Session lifecycle

    void StartHost(int port, string name, bool dedicated, bool forceNew = false)
    {
        SaveGame save = null;
        if (!forceNew && !_args.ContainsKey("new")) save = GameSession.LoadSave(_session.SavePath);
        ulong seed;
        if (_args.TryGetValue("seed", out var s) && ulong.TryParse(s, out var parsed)) seed = parsed;
        else if (_seed != null && ulong.TryParse(_seed.Text, out var typed)) seed = typed;
        else seed = ((ulong)GD.Randi() << 32) | GD.Randi();
        var err = _session.Host(port, seed, save, string.IsNullOrWhiteSpace(name) ? "Captain" : name.StripEdges(), dedicated);
        if (err != null) { _status.Text = err; GD.PrintErr(err); return; }
        // Test helper: start docked in another system (e.g. a pirate-infested one) instead of the capital.
        if (_args.TryGetValue("start-system", out var ss) && int.TryParse(ss, out var sysId) && _session.LocalPlayerId >= 0
            && sysId >= 0 && sysId < _session.Galaxy.Systems.Count)
        {
            var p = _session.World.Players[_session.LocalPlayerId];
            var st = _session.Galaxy.Systems[sysId].Stations[0];
            p.DockedStationId = p.HomeStationId = st.Id;
            p.Ship.SystemId = sysId;
        }
    }

    void StartJoin(string address, int port, string name)
    {
        _status.Text = $"Connecting to {address}:{port}…";
        var err = _session.Join(address.StripEdges(), port, string.IsNullOrWhiteSpace(name) ? "Captain" : name.StripEdges());
        if (err != null) _status.Text = err;
    }

    void OnConnected()
    {
        _startedAt = _clock;
        _menu.Visible = false;
        if (_session.IsDedicated)
        {
            GD.Print("[server] dedicated server running. Ctrl+C to stop.");
            AudioManager.Instance.SetMood(MusicMood.None);
            return;
        }
        _game = new GameView { Session = _session, Name = "GameView" };
        AddChild(_game);
        _hud = new Hud { Game = _game, Session = _session };
        _uiRoot.AddChild(_hud);
        _uiRoot.MoveChild(_hud, 0);
        _dock = new DockMenu { Session = _session, Game = _game, Visible = false };
        if (_args.TryGetValue("dock-tab", out var tab) && int.TryParse(tab, out var tabIndex)) _dock.InitialTab = tabIndex;
        _uiRoot.AddChild(_dock);
        _uiRoot.MoveChild(_dock, 1);
        _map = new GalaxyMap { Session = _session, Game = _game, Visible = false };
        _uiRoot.AddChild(_map);
        _uiRoot.MoveChild(_map, 2);
        _session.ViewReceived += OnView;
        if (_args.ContainsKey("autopilot")) _game.Autopilot = Autopilot;
        AudioManager.Instance.SetMood(MusicMood.Explore);
    }

    void OnView(PlayerView v)
    {
        foreach (var m in v.Messages) { _hud.AddMessage(m); GD.Print($"[msg] {m}"); }
        bool docked = v.DockedStationId >= 0 && !v.Dead;
        if (docked != _dock.Visible)
        {
            _dock.Visible = docked;
            if (docked) _map.Visible = false;
        }
    }

    void ReturnToMenu()
    {
        if (_game != null) { _session.ViewReceived -= OnView; _game.QueueFree(); _game = null; }
        _hud?.QueueFree(); _hud = null;
        _dock?.QueueFree(); _dock = null;
        _map?.QueueFree(); _map = null;
        _pause.Visible = false;
        _menu.Visible = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        AudioManager.Instance.SetEngine(0, false);
        AudioManager.Instance.SetMood(MusicMood.Menu);
        RefreshContinue();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (_game == null) return;
        if (e.IsActionPressed("menu"))
        {
            if (_map.Visible) _map.Visible = false;
            else SetPause(!_pause.Visible);
            GetViewport().SetInputAsHandled();
        }
        else if (e.IsActionPressed("map") && !_pause.Visible)
        {
            _map.Visible = !_map.Visible;
            AudioManager.Instance.PlayUi(_map.Visible ? "ui_open" : "ui_close", -10);
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        _clock += delta;
        if (_game != null)
        {
            bool menus = _pause.Visible || _map.Visible || _dock.Visible;
            _game.InputBlocked = menus;
            bool flying = !menus && _game.LocalShip != null && !_game.UsingGamepad;
            Input.MouseMode = flying ? Input.MouseModeEnum.Hidden : Input.MouseModeEnum.Visible;
        }
        RunAutomation();
    }

    // ------------------------------------------------------------------ Automation for tests and screenshots

    void RunAutomation()
    {
        if (_args.TryGetValue("quit-after", out var qa) && double.TryParse(qa, out var q) && _clock > q)
        {
            _session.Leave();
            GetTree().Quit();
            return;
        }
        if (_args.TryGetValue("menu-shot", out var menuPath) && !_menuShotTaken && _clock > 2.0)
        {
            _menuShotTaken = true;
            Screenshot(menuPath);
        }
        if (_startedAt < 0 || _game == null) return;
        double since = _clock - _startedAt;
        double dockDelay = _args.TryGetValue("dock-delay", out var dd2) && double.TryParse(dd2, out var ddv) ? ddv : 2.5;
        if (_args.TryGetValue("dock-shot", out var dockPath) && !_dockShotTaken && since > dockDelay && _dock.Visible)
        {
            _dockShotTaken = true;
            Screenshot(dockPath);
        }
        double delay = _args.TryGetValue("shot-delay", out var d) && double.TryParse(d, out var dd) ? dd : 12;
        if (_args.TryGetValue("map-shot", out var mapPath) && !_mapShotTaken && since > delay - 1.5)
        {
            if (!_map.Visible) _map.Visible = true;
            else if (since > delay - 1.0) { _mapShotTaken = true; Screenshot(mapPath); _map.Visible = false; }
        }
        if (_args.TryGetValue("screenshot", out var path) && !_shotTaken && since > delay && !_map.Visible)
        {
            _shotTaken = true;
            Screenshot(path);
        }
    }

    void Screenshot(string path)
    {
        var img = GetViewport().GetTexture().GetImage();
        var err = img.SavePng(path);
        GD.Print($"[shot] {path}: {err}");
    }

    double _autoUndockAt = -1;
    Vector2 _wander = new(200, 0);

    /// <summary>A simple bot pilot: undocks, hunts the nearest pirate, otherwise cruises around.</summary>
    ShipInput? Autopilot()
    {
        var v = _game.View;
        if (v == null) return null;
        var me = _game.LocalShip;
        if (me == null) return new ShipInput();
        ShipSnap? target = null;
        float best = 260;
        foreach (var (s, _) in _game.VisibleShips)
        {
            if (s.Faction != Faction.Pirate) continue;
            float dist = System.Numerics.Vector2.Distance(s.Pos, me.Value.Pos);
            if (dist < best) { best = dist; target = s; }
        }
        var input = new ShipInput();
        if (target is { } t)
        {
            var to = t.Pos - me.Value.Pos;
            float dist = to.Length();
            var dir = to / Math.Max(dist, 0.01f);
            input.Throttle = dist > 60 ? 1f : dist < 30 ? Defs.MinThrottle : 0.3f;
            input.Strafe = dist < 60 ? 0.8f : 0f;
            input.Aim = Combat.LeadPoint(me.Value.Pos, t.Pos, t.Vel - me.Value.Vel * 0.6f, 170f);
            input.Fire = dist < 85 && v.Heat < v.HeatCap * 0.8f;
        }
        else
        {
            var w = new System.Numerics.Vector2(_wander.X, _wander.Y);
            if (System.Numerics.Vector2.Distance(me.Value.Pos, w) < 30) _wander = _wander.Rotated(1.3f) * 1.05f;
            var to = w - me.Value.Pos;
            var fwd = new System.Numerics.Vector2(MathF.Cos(me.Value.Heading), MathF.Sin(me.Value.Heading));
            float facing = System.Numerics.Vector2.Dot(fwd, System.Numerics.Vector2.Normalize(to));
            input.Throttle = Math.Clamp(facing, 0.1f, 1f);
            input.Aim = w;
            input.Boost = to.Length() > 120 && facing > 0.95f && v.Heat < v.HeatCap * 0.3f;
        }
        return input;
    }

    public override void _PhysicsProcess(double delta)
    {
        // The autopilot also undocks so automated runs reach open space.
        if (_game?.View is { } v && _game.Autopilot != null && v.DockedStationId >= 0 && !v.Dead)
        {
            if (_autoUndockAt < 0) _autoUndockAt = _clock + 4.0;
            if (_clock > _autoUndockAt) { _session.SendCommand(new Command(CommandType.Undock)); _autoUndockAt = -1; }
        }
    }
}

/// <summary>Slowly drifting stars behind the main menu.</summary>
public partial class StarBackdrop : Control
{
    readonly List<(Vector2 p, float s, float b)> _stars = new();
    double _t;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        var rng = new RandomNumberGenerator { Seed = 42 };
        for (int i = 0; i < 400; i++) _stars.Add((new Vector2(rng.Randf(), rng.Randf()), rng.RandfRange(0.5f, 2.2f), rng.RandfRange(0.2f, 1f)));
    }

    public override void _Process(double delta) { _t += delta; QueueRedraw(); }

    public override void _Draw()
    {
        var size = GetViewportRect().Size;
        foreach (var (p, s, b) in _stars)
        {
            float x = Mathf.PosMod(p.X * size.X - (float)_t * s * 6f, size.X);
            DrawCircle(new Vector2(x, p.Y * size.Y), s * 0.8f, new Color(0.75f, 0.85f, 1f, b));
        }
    }
}
