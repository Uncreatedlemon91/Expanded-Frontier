using System;
using System.Collections.Generic;
using System.Linq;
using ExpandedFrontier.Net;
using ExpandedFrontier.Sim;
using Godot;

namespace ExpandedFrontier.View;

/// <summary>
/// Renders the star system the local player is in, from host snapshots, and turns controls into ShipInput.
/// 3D models on a 2D plane, seen from an angled 3/4 camera (GDD §2, §14.1).
/// </summary>
public partial class GameView : Node3D
{
    const double InterpDelay = 0.075;
    const float ThrottleRate = 0.8f;   // throttle travel per second of held key
    // Closer than M1 so ships fill more of the screen (GDD §14.3); same ~57° angle.
    static readonly Vector3 CameraOffset = new(0, 50, 33);
    const float PlanetScale = 2.1f;   // visual only: planets sit well below the play plane

    public GameSession Session;
    public PlayerView View;
    public bool InputBlocked;                 // menus open
    public Func<ShipInput?> Autopilot;        // test/bot hook

    public Camera3D Camera { get; private set; }
    public int CurrentSystem { get; private set; } = -1;
    public ShipSnap? LocalShip { get; private set; }
    public readonly List<(ShipSnap snap, Vector3 pos)> VisibleShips = new();
    public bool UsingGamepad { get; private set; }

    readonly List<SystemSnapshot> _snaps = new();
    readonly Dictionary<int, ShipVisual> _ships = new();
    readonly Dictionary<int, ProjVisual> _projectiles = new();

    sealed class ProjVisual
    {
        public Node3D Node;
        public string Module;
        public Vector3 Origin;
        public Vector3 Last;
    }
    readonly HashSet<int> _seenProjectiles = new();
    readonly List<Node3D> _spinners = new();
    Node3D _systemRoot, _fx;
    double _clock, _offset;
    bool _haveOffset;
    float _zoom = 1f;
    float _speedZoom = 1f;
    /// <summary>The pilot's set-and-hold throttle (GDD §8.1), owned by the client and sent with every input.</summary>
    public float Throttle { get; private set; }
    public System.Numerics.Vector2 AimPoint { get; private set; }
    Vector3 _camTarget;
    Vector2 _lastAimDir = Vector2.Right;
    WorldEnvironment _env;
    DirectionalLight3D _sun;

    sealed class ShipVisual
    {
        public Node3D Root;
        public Node3D Model;
        public Effects.EngineRig Engine;
        public byte Hull;
        public float Radius;
    }

    public override void _Ready()
    {
        Camera = new Camera3D { Fov = 50, Far = 4000, Near = 0.5f, Current = true };
        AddChild(Camera);
        _env = new WorldEnvironment { Environment = BuildEnvironment() };
        AddChild(_env);
        // Key light from the system's star (tinted per system in BuildSystem), low enough to give planets a terminator.
        _sun = new DirectionalLight3D
        {
            LightEnergy = 1.35f, LightColor = new Color(1, 0.96f, 0.9f), ShadowEnabled = true,
            DirectionalShadowMaxDistance = 260, DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel2Splits,
        };
        AddChild(_sun);
        _sun.RotationDegrees = new Vector3(-38, -40, 0);
        var fill = new DirectionalLight3D { LightEnergy = 0.12f, LightColor = new Color(0.45f, 0.58f, 1f) };
        AddChild(fill);
        fill.RotationDegrees = new Vector3(-25, 140, 0);
        _fx = new Node3D { Name = "Fx" };
        AddChild(_fx);

        Session.SnapshotReceived += OnSnapshot;
        Session.ViewReceived += v => View = v;
    }

    public override void _ExitTree()
    {
        Session.SnapshotReceived -= OnSnapshot;
    }

    static Godot.Environment BuildEnvironment()
    {
        var shader = new Shader { Code = SkyShader };
        var mat = new ShaderMaterial { Shader = shader };
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = new Sky { SkyMaterial = mat },
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.22f, 0.27f, 0.38f),
            AmbientLightEnergy = 0.28f,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
            TonemapExposure = 1.05f,
            GlowEnabled = true,
            GlowIntensity = 1.0f,
            GlowStrength = 1.1f,
            GlowBloom = 0.05f,
            GlowHdrThreshold = 1.0f,
            GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Additive,
        };
        // A wider bloom level so bright bolts, plumes and flares spread a soft cinematic halo.
        env.SetGlowLevel(5, 0.6f);
        return env;
    }

    // Cold, realistic space (GDD §14.3): blue-black, a faint galactic band with dust lanes, dense small stars.
    const string SkyShader = @"
shader_type sky;
uniform vec3 deep : source_color = vec3(0.006, 0.009, 0.02);
uniform vec3 band_col : source_color = vec3(0.035, 0.05, 0.08);
uniform vec3 neb_col : source_color = vec3(0.02, 0.045, 0.09);
float hash(vec3 p) { p = fract(p * 0.3183099 + 0.1); p *= 17.0; return fract(p.x * p.y * p.z * (p.x + p.y + p.z)); }
float noise(vec3 x) {
    vec3 i = floor(x); vec3 f = fract(x); f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(hash(i), hash(i + vec3(1,0,0)), f.x), mix(hash(i + vec3(0,1,0)), hash(i + vec3(1,1,0)), f.x), f.y),
               mix(mix(hash(i + vec3(0,0,1)), hash(i + vec3(1,0,1)), f.x), mix(hash(i + vec3(0,1,1)), hash(i + vec3(1,1,1)), f.x), f.y), f.z);
}
float fbm(vec3 p) { float v = 0.0; float a = 0.5; for (int i = 0; i < 5; i++) { v += a * noise(p); p *= 2.03; a *= 0.5; } return v; }
vec3 stars(vec3 d, float scale, float density, float size) {
    vec3 sd = d * scale; vec3 cell = floor(sd); float h = hash(cell);
    if (h < 1.0 - density) return vec3(0.0);
    vec3 off = vec3(hash(cell + 1.7), hash(cell + 3.1), hash(cell + 5.3)) - 0.5;
    float dist = length(fract(sd) - 0.5 - off * 0.6);
    float b = smoothstep(size, 0.0, dist) * pow(hash(cell + 7.0), 3.0) * 3.0;
    float t = hash(cell + 11.0);
    vec3 tint = t < 0.15 ? vec3(1.0, 0.78, 0.6) : (t < 0.45 ? vec3(0.75, 0.85, 1.0) : vec3(1.0, 0.97, 0.94));
    return tint * b;
}
void sky() {
    vec3 d = EYEDIR;
    float band = exp(-pow(dot(d, normalize(vec3(0.8, 0.25, -0.55))) * 2.6, 2.0));
    float n = fbm(d * 3.0);
    vec3 col = deep + band_col * band * (0.35 + n);
    col *= 1.0 - 0.65 * band * smoothstep(0.48, 0.72, fbm(d * 6.5 + 2.0));
    col += neb_col * smoothstep(0.42, 0.85, fbm(d * 1.8 + 9.0));
    col += stars(d, 520.0, 0.09 + 0.12 * band, 0.24) * 0.7;
    col += stars(d, 210.0, 0.025, 0.2);
    col += stars(d, 90.0, 0.012, 0.16) * 1.6;
    COLOR = col;
}";

    static GradientTexture2D _softDot;
    static GradientTexture2D SoftDot => _softDot ??= new GradientTexture2D
    {
        Width = 32, Height = 32, Fill = GradientTexture2D.FillEnum.Radial,
        FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(0.5f, 0f),
        Gradient = new Gradient { Offsets = new[] { 0f, 0.35f, 1f }, Colors = new[] { Colors.White, new Color(1, 1, 1, 0.35f), new Color(1, 1, 1, 0) } },
    };

    static Shader _planetShader;
    static Shader PlanetShader => _planetShader ??= new Shader { Code = @"
shader_type spatial;
render_mode shadows_disabled;   // ships far above would leave blocky shadow patches
uniform vec3 base_col : source_color;
uniform vec3 atmo_col : source_color;
uniform float seed = 0.0;
varying vec3 obj_n;
float hash(vec3 p) { p = fract(p * 0.3183099 + 0.1); p *= 17.0; return fract(p.x * p.y * p.z * (p.x + p.y + p.z)); }
float noise(vec3 x) {
    vec3 i = floor(x); vec3 f = fract(x); f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(hash(i), hash(i + vec3(1,0,0)), f.x), mix(hash(i + vec3(0,1,0)), hash(i + vec3(1,1,0)), f.x), f.y),
               mix(mix(hash(i + vec3(0,0,1)), hash(i + vec3(1,0,1)), f.x), mix(hash(i + vec3(0,1,1)), hash(i + vec3(1,1,1)), f.x), f.y), f.z);
}
float fbm(vec3 p) { float v = 0.0; float a = 0.5; for (int i = 0; i < 6; i++) { v += a * noise(p); p *= 2.07; a *= 0.5; } return v; }
void vertex() { obj_n = VERTEX; }
void fragment() {
    vec3 p = normalize(obj_n) * 2.2 + seed;
    float warp = fbm(p * 1.3);
    float bands = sin((obj_n.y + warp * 0.35) * 14.0) * 0.5 + 0.5;
    float detail = fbm(p * 3.5 + warp);
    vec3 col = base_col * (0.55 + 0.35 * detail + 0.2 * bands);
    col = mix(col, col * vec3(0.8, 0.85, 0.95), smoothstep(0.55, 0.7, fbm(p * 6.0)));
    ALBEDO = col;
    ROUGHNESS = 0.92;
    float rim = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 3.0);
    EMISSION = atmo_col * rim * 0.35;
}
" };

    // ------------------------------------------------------------------ Snapshots

    void OnSnapshot(SystemSnapshot snap)
    {
        if (snap.SystemId != CurrentSystem) BuildSystem(snap.SystemId);
        if (_snaps.Count > 0 && snap.Time <= _snaps[^1].Time) return;   // stale / out of order
        _snaps.Add(snap);
        if (_snaps.Count > 12) _snaps.RemoveAt(0);

        double est = snap.Time - _clock;
        // Network delay only ever makes snapshots late, so track the earliest arrival and drift down slowly.
        if (!_haveOffset || Math.Abs(est - _offset) > 0.4) { _offset = est; _haveOffset = true; }
        else if (est > _offset) _offset = est;
        else _offset = _offset * 0.995 + est * 0.005;

        foreach (var e in snap.Events) PlayEvent(e);
    }

    void PlayEvent(SimEvent e)
    {
        var pos = Assets.To3(e.Pos, 0.5f);
        var audio = AudioManager.Instance;
        // Laser hits add a flare in the weapon's own colour on top of the shared shield/hull hit.
        if (e.Kind is SimEventKind.HitShield or SimEventKind.HitHull && e.Weapon > 0 && e.Weapon <= Defs.Modules.Length
            && Effects.IsEnergyLook(Defs.Modules[e.Weapon - 1].Id))
            Effects.WeaponImpact(_fx, pos, Defs.Modules[e.Weapon - 1].Id);
        switch (e.Kind)
        {
            case SimEventKind.Explosion:
                // The reactor flash takes the colour of the dying ship's engines.
                Effects.Explosion(_fx, pos, e.Size, _ships.TryGetValue(e.ShipId, out var dying) ? Effects.EngineColor(dying.Engine) : null);
                audio?.Play3D(e.Size > 3 ? "explosion_large" : (e.ShipId % 2 == 0 ? "explosion_medium" : "explosion_small"), pos, 2, 1, 0.02f);
                break;
            case SimEventKind.HitShield:
                Effects.ShieldHit(_fx, pos, _ships.TryGetValue(e.ShipId, out var sv) ? sv.Root : null, sv?.Radius ?? 2f);
                audio?.Play3D(e.ShipId % 2 == 0 ? "hit_shield_a" : "hit_shield_b", pos, -8, 1, 0.08f);
                break;
            case SimEventKind.HitHull:
                Effects.HullHit(_fx, pos);
                audio?.Play3D(e.ShipId % 2 == 0 ? "hit_hull_a" : "hit_hull_b", pos, -6, 1, 0.08f);
                break;
            case SimEventKind.JumpIn:
            case SimEventKind.JumpOut:
                Effects.Warp(_fx, pos, e.Size);
                audio?.Play3D("jump", pos, -2, e.Kind == SimEventKind.JumpIn ? 1.1f : 0.9f, 0.05f);
                break;
            case SimEventKind.Dock:
            case SimEventKind.Undock:
                Effects.Dock(_fx, pos);
                if (View != null && e.ShipId == View.ShipId) audio?.PlayUi(e.Kind == SimEventKind.Dock ? "dock" : "undock", -6);
                break;
        }
    }

    // ------------------------------------------------------------------ Static system content

    void BuildSystem(int systemId)
    {
        _systemRoot?.QueueFree();
        foreach (var v in _ships.Values) v.Root.QueueFree();
        foreach (var p in _projectiles.Values) p.Node.QueueFree();
        foreach (var c in _fx.GetChildren()) c.QueueFree();
        _ships.Clear(); _projectiles.Clear(); _seenProjectiles.Clear(); _snaps.Clear(); _spinners.Clear();
        _haveOffset = false;
        CurrentSystem = systemId;

        var sys = Session.Galaxy.Systems[systemId];
        _systemRoot = new Node3D { Name = "System" };
        AddChild(_systemRoot);

        // Star
        var starColor = Assets.Rgb(sys.StarColor);
        _sun.LightColor = starColor.Lerp(Colors.White, 0.55f);
        var star = new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = sys.StarRadius, Height = sys.StarRadius * 2, RadialSegments = 24, Rings = 12 },
            MaterialOverride = Assets.Glow(starColor, 2.2f),
        };
        _systemRoot.AddChild(star);
        star.Position = new Vector3(0, -30, 0);
        var corona = new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = sys.StarRadius * 1.6f, Height = sys.StarRadius * 3.2f, RadialSegments = 24, Rings = 12 },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                BlendMode = BaseMaterial3D.BlendModeEnum.Add, AlbedoColor = new Color(starColor, 0.1f),
            },
        };
        _systemRoot.AddChild(corona);
        corona.Position = star.Position;
        var starLight = new OmniLight3D { LightColor = starColor, LightEnergy = 1.6f, OmniRange = 900, OmniAttenuation = 0.8f };
        _systemRoot.AddChild(starLight);
        starLight.Position = new Vector3(0, 40, 0);

        // Planets: smooth lit spheres with surface bands and an atmosphere rim, larger and deeper than the sim radius.
        foreach (var pl in sys.Planets)
        {
            var pcol = Assets.Rgb(pl.Color);
            float r = pl.Radius * PlanetScale;
            var mat = new ShaderMaterial { Shader = PlanetShader };
            mat.SetShaderParameter("base_col", pcol);
            mat.SetShaderParameter("atmo_col", pcol.Lerp(new Color(0.55f, 0.75f, 1f), 0.6f));
            mat.SetShaderParameter("seed", pl.Position.X * 0.013f + pl.Position.Y * 0.007f);
            var planet = new MeshInstance3D { Mesh = new SphereMesh { Radius = 1, Height = 2, RadialSegments = 64, Rings = 32 }, MaterialOverride = mat };
            _systemRoot.AddChild(planet);
            planet.Position = Assets.To3(pl.Position, -r * 1.15f);
            planet.Scale = Vector3.One * r;
            planet.RotationDegrees = new Vector3(0, (float)GD.RandRange(0, 360), 15);
            _spinners.Add(planet);
            if (pl.Ringed)
            {
                var ring = Assets.Model("planet_ring");
                Assets.Recolor(ring, new() { ["Planet"] = new StandardMaterial3D
                {
                    AlbedoColor = new Color(pcol.Lerp(new Color(0.8f, 0.78f, 0.72f), 0.6f), 0.45f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled, Roughness = 1,
                } });
                _systemRoot.AddChild(ring);
                ring.Position = planet.Position;
                ring.Scale = Vector3.One * r;
                ring.RotationDegrees = new Vector3(18, 0, 10);
            }
        }

        // Stations
        foreach (var st in sys.Stations)
        {
            var model = Assets.Model(st.TypeId == "den" ? "pirate_den" : "station");
            bool den = st.TypeId == "den";
            HullPaint.Structure(model, den ? HullPaint.Den : HullPaint.Station, den ? Assets.Pirate : Assets.SecurityColor(sys.Security));
            _systemRoot.AddChild(model);
            model.Position = Assets.To3(st.Position);   // docking hub at flight level, bulk below (GDD §14.3)
            _spinners.Add(model);
            var beacon = new OmniLight3D { LightColor = new Color(0.6f, 0.9f, 1f), LightEnergy = 1.5f, OmniRange = 45 };
            _systemRoot.AddChild(beacon);
            beacon.Position = Assets.To3(st.Position, 10);
            // Work lights on the structure below the plane.
            var under = new OmniLight3D { LightColor = den ? new Color(1f, 0.55f, 0.35f) : new Color(0.75f, 0.85f, 1f), LightEnergy = 2.5f, OmniRange = 70 };
            _systemRoot.AddChild(under);
            under.Position = Assets.To3(st.Position, -10);
        }

        // Gates face outward, toward the system they lead to.
        foreach (var gate in sys.Gates)
        {
            var model = Assets.Model("jump_gate");
            var target = Session.Galaxy.Systems[gate.TargetSystemId];
            HullPaint.Structure(model, HullPaint.Gate, Assets.SecurityColor(target.Security));
            _systemRoot.AddChild(model);
            model.Position = Assets.To3(gate.Position, 0);
            model.Rotation = new Vector3(0, -MathF.Atan2(gate.Position.Y, gate.Position.X), 0);
        }

        // Asteroid fields: one MultiMesh per rock shape.
        // The rocks come from the simulation, because they are solid (GDD §8.1).
        for (int shape = 0; shape < 3; shape++)
        {
            var rocks = sys.Rocks.Where(r => r.Shape == shape).ToList();
            if (rocks.Count == 0) continue;
            var src = Assets.Model($"asteroid_{shape}");
            var mesh = src.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>().First().Mesh;
            src.Free();
            mesh = (Mesh)mesh.Duplicate();
            mesh.SurfaceSetMaterial(0, HullPaint.Rock);
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = rocks.Count };
            for (int i = 0; i < rocks.Count; i++)
            {
                var r = rocks[i];
                var basis = new Basis(new Vector3(r.Axis.X, r.Axis.Y, r.Axis.Z).Normalized(), r.Angle).Scaled(Vector3.One * r.Size);
                mm.SetInstanceTransform(i, new Transform3D(basis, Assets.To3(r.Pos, r.Depth)));
            }
            _systemRoot.AddChild(new MultiMeshInstance3D { Multimesh = mm });
        }

        // Parallax dust far below the play plane so movement reads against the background.
        var dust = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true,
            Mesh = new QuadMesh { Size = new Vector2(1.0f, 1.0f), Material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, VertexColorUseAsAlbedo = true,
                AlbedoTexture = SoftDot,
                BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            } },
            InstanceCount = 2600,
        };
        var drng = new Rng((ulong)(systemId * 977 + 13));
        for (int i = 0; i < dust.InstanceCount; i++)
        {
            var p = drng.InCircle(Galaxy.SystemRadius * 1.6f);
            float depth = drng.Range(-260f, -60f);
            float s = drng.Range(0.6f, 2.2f) * (-depth / 120f);
            dust.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(Vector3.One * s), new Vector3(p.X, depth, p.Y)));
            float b = drng.Range(0.12f, 0.45f);
            dust.SetInstanceColor(i, new Color(b * 0.75f, b * 0.85f, b, 1));
        }
        _systemRoot.AddChild(new MultiMeshInstance3D { Multimesh = dust, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
    }

    // ------------------------------------------------------------------ Per-frame rendering

    public override void _Process(double delta)
    {
        _clock += delta;
        foreach (var s in _spinners) s.RotateY((float)delta * 0.05f);
        if (_snaps.Count == 0 || Session.Galaxy == null) return;

        double serverNow = _clock + _offset;
        double renderTime = serverNow - InterpDelay;
        var newest = _snaps[^1];

        // Find the pair of snapshots around renderTime.
        SystemSnapshot a = _snaps[0], b = newest;
        for (int i = _snaps.Count - 1; i > 0; i--)
        {
            if (_snaps[i - 1].Time <= renderTime) { a = _snaps[i - 1]; b = _snaps[i]; break; }
        }
        float t = b.Time > a.Time ? Mathf.Clamp((float)((renderTime - a.Time) / (b.Time - a.Time)), 0, 1.5f) : 1f;
        var aShips = a.Ships.ToDictionary(s => s.Id);

        VisibleShips.Clear();
        LocalShip = null;
        var alive = new HashSet<int>();
        foreach (var sb in b.Ships)
        {
            alive.Add(sb.Id);
            bool self = View != null && sb.Id == View.ShipId;
            Vector3 pos; float heading;
            if (self)
            {
                // Own ship: extrapolate from the newest snapshot to cut perceived latency.
                var ns = newest.Ships.FirstOrDefault(x => x.Id == sb.Id);
                float dt = (float)Math.Clamp(serverNow - newest.Time, 0, 0.2);
                pos = Assets.To3(ns.Pos + ns.Vel * dt);
                heading = ns.Heading;
                LocalShip = ns;
            }
            else if (aShips.TryGetValue(sb.Id, out var sa))
            {
                pos = Assets.To3(sa.Pos).Lerp(Assets.To3(sb.Pos), t);
                heading = Mathf.LerpAngle(sa.Heading, sb.Heading, Mathf.Min(t, 1));
            }
            else { pos = Assets.To3(sb.Pos); heading = sb.Heading; }

            var vis = GetShipVisual(sb, self);
            vis.Root.Position = pos;
            // Bank into turns a little for feel.
            float bank = Mathf.Clamp(Mathf.AngleDifference(vis.Root.Rotation.Y, -heading) * 6f - sb.SideThrust * 0.3f, -0.55f, 0.55f);
            vis.Root.Rotation = new Vector3(0, -heading, 0);
            vis.Model.Rotation = new Vector3(Mathf.Lerp(vis.Model.Rotation.X, -bank, 0.15f), 0, 0);
            string engine = sb.Engine > 0 && sb.Engine <= Defs.Modules.Length ? Defs.Modules[sb.Engine - 1].Id : "";
            Effects.UpdateEngine(vis.Engine, engine, sb.Thrust, sb.Boosting, sb.HeatFrac, sb.Overheated, sb.SideThrust, sb.RevThrust, (float)delta, _clock);
            vis.Root.Visible = !(sb.WarpIn && ((int)(_clock * 20) % 2 == 0));
            VisibleShips.Add((sb, pos));
        }
        foreach (var id in _ships.Keys.Where(id => !alive.Contains(id)).ToList())
        {
            _ships[id].Root.QueueFree();
            _ships.Remove(id);
        }

        // Projectiles: extrapolated from the newest snapshot to the render time.
        var live = new HashSet<int>();
        float pdt = (float)(renderTime - newest.Time);
        foreach (var p in newest.Projectiles)
        {
            live.Add(p.Id);
            var pos = Assets.To3(p.Pos + p.Vel * pdt, 0.6f);
            var v = Assets.To3(p.Vel);
            if (!_projectiles.TryGetValue(p.Id, out var pv))
            {
                string module = p.Kind < Defs.Modules.Length ? Defs.Modules[p.Kind].Id : "";
                pv = new ProjVisual { Node = Effects.Tracer(module, p.HeatFrac, p.Id), Module = module, Origin = pos };
                AddChild(pv.Node);
                _projectiles[p.Id] = pv;
                if (_seenProjectiles.Add(p.Id))
                {
                    PlayFireSound(p);
                    // Shots are first seen a tick after firing: put the flash back at the muzzle.
                    pv.Origin = Assets.To3(p.Pos - p.Vel * (1f / 30f), 0.6f);
                    Effects.MuzzleFlash(_fx, pv.Origin, v.Normalized(), Effects.ProjectileLook(module).Color, module);
                }
            }
            pv.Node.Position = pos;
            pv.Last = pos;
            if (v.LengthSquared() > 0.01f) pv.Node.Rotation = new Vector3(0, -Mathf.Atan2(v.Z, v.X), 0);
            Effects.SetTracer(pv.Node, pv.Module, pos.DistanceTo(pv.Origin));
        }
        foreach (var id in _projectiles.Keys.Where(id => !live.Contains(id)).ToList())
        {
            var pv = _projectiles[id];
            if (pv.Module == "railgun") Effects.IonTrail(_fx, pv.Origin, pv.Last);
            Effects.ReleaseSmoke(pv.Node, _fx);
            pv.Node.QueueFree();
            _projectiles.Remove(id);
        }
        if (_seenProjectiles.Count > 4000) _seenProjectiles.Clear();

        UpdateCamera(delta);
        UpdateMusicAndEngine();
    }

    ShipVisual GetShipVisual(ShipSnap s, bool self)
    {
        if (_ships.TryGetValue(s.Id, out var v) && v.Hull == s.Hull) return v;
        if (v != null) { v.Root.QueueFree(); _ships.Remove(s.Id); }
        var hull = Defs.Hulls[s.Hull];
        var color = Assets.FactionColor(s.Faction, self);
        v = new ShipVisual { Root = new Node3D(), Hull = s.Hull, Radius = hull.Radius };
        v.Model = Assets.Model(hull.Model);
        HullPaint.Ship(v.Model, hull.Model, s.Faction, self, s.Id, color);
        v.Root.AddChild(v.Model);
        v.Engine = Effects.BuildEngine(v.Model, v.Root, Nozzles(hull.Model, hull.Radius), hull.Radius, s.Id);
        if (self)
        {
            var light = new OmniLight3D { LightColor = new Color(0.7f, 0.85f, 1f), LightEnergy = 0.5f, OmniRange = 14 };
            v.Root.AddChild(light);
            light.Position = new Vector3(0, 8, 0);
        }
        AddChild(v.Root);
        _ships[s.Id] = v;
        return v;
    }

    /// <summary>Engine nozzle positions (model space) and plume radii, matching tools/blender/build_models.py.</summary>
    static IEnumerable<(Vector3 pos, float r)> Nozzles(string model, float radius) => model switch
    {
        "sparrow" => new[] { (new Vector3(-2.05f, 0, 0), 0.38f) },
        "mule" => new[] { (new Vector3(-4.47f, 0, 0.6f), 0.42f), (new Vector3(-4.47f, 0, -0.6f), 0.42f) },
        "wasp" => new[] { (new Vector3(-1.88f, 0, 0.35f), 0.22f), (new Vector3(-1.88f, 0, -0.35f), 0.22f) },
        "lancer" => new[] { (new Vector3(-2.28f, -0.1f, 1.35f), 0.3f), (new Vector3(-2.28f, -0.1f, -1.35f), 0.3f) },
        "corsair" => new[] { (new Vector3(-3.62f, 0, 0.6f), 0.36f), (new Vector3(-3.62f, 0, -0.6f), 0.36f), (new Vector3(-3.62f, 0.35f, 0), 0.3f) },
        _ => new[] { (new Vector3(-radius * 0.95f, 0, 0), radius * 0.15f) },
    };

    void PlayFireSound(ProjectileSnap p)
    {
        if (p.Kind >= Defs.Modules.Length) return;
        var pos = Assets.To3(p.Pos);
        var a = AudioManager.Instance;
        switch (Defs.Modules[p.Kind].Id)
        {
            case "pulse_laser": a?.Play3D(p.Id % 2 == 0 ? "laser_small_a" : "laser_small_b", pos, -10, 1, 0.06f); break;
            case "autocannon": a?.Play3D("cannon", pos, -12, 1.2f, 0.07f); break;
            case "heavy_laser": a?.Play3D("laser_heavy", pos, -7, 1, 0.1f); break;
            case "railgun": a?.Play3D("laser_heavy", pos, -5, 0.6f, 0.1f); break;
            case "missile_rack": a?.Play3D("missile", pos, -6, 1, 0.1f); break;
            default: a?.Play3D("turret", pos, -14, 1, 0.09f); break;
        }
    }

    void UpdateCamera(double delta)
    {
        // Look ahead along the direction of travel and pull back a little at speed (GDD §14.1).
        float wantSpeedZoom = 1f;
        if (LocalShip is { } me)
        {
            float speed = me.Vel.Length();
            wantSpeedZoom = 1f + 0.22f * Mathf.Clamp(speed / 50f, 0f, 1.3f);
            _camTarget = _camTarget.Lerp(Assets.To3(me.Pos) + Assets.To3(me.Vel) * 0.7f, 1f - Mathf.Exp(-(float)delta * 3f));
        }
        else if (View != null && View.DockedStationId >= 0)
            _camTarget = Assets.To3(Session.Galaxy.StationById(View.DockedStationId).Position);
        _speedZoom = Mathf.Lerp(_speedZoom, wantSpeedZoom, 1f - Mathf.Exp(-(float)delta * 1.5f));
        Camera.Position = _camTarget + CameraOffset * _zoom * _speedZoom;
        Camera.LookAt(_camTarget, Vector3.Up);
    }

    void UpdateMusicAndEngine()
    {
        var audio = AudioManager.Instance;
        if (audio == null) return;
        bool combat = false;
        if (LocalShip is { } me && View != null)
        {
            bool wanted = View.Wanted.ContainsKey(CurrentSystem);
            foreach (var (s, _) in VisibleShips)
            {
                if (s.Id == me.Id) continue;
                bool threat = s.Faction == Faction.Pirate || (wanted && s.Faction == Faction.Patrol);
                if (threat && System.Numerics.Vector2.Distance(s.Pos, me.Pos) < 220) { combat = true; break; }
            }
            audio.SetEngine(me.Thrust, true);
        }
        else audio.SetEngine(0, false);
        audio.SetMood(combat ? MusicMood.Combat : MusicMood.Explore);
    }

    // ------------------------------------------------------------------ Input

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventMouseMotion or InputEventMouseButton or InputEventKey) UsingGamepad = false;
        if (e is InputEventJoypadButton || (e is InputEventJoypadMotion jm && Mathf.Abs(jm.AxisValue) > 0.3f)) UsingGamepad = true;
        if (InputBlocked) return;
        if (e.IsActionPressed("zoom_in")) _zoom = Mathf.Clamp(_zoom - 0.1f, 0.55f, 1.7f);
        if (e.IsActionPressed("zoom_out")) _zoom = Mathf.Clamp(_zoom + 0.1f, 0.55f, 1.7f);
        if (e.IsActionPressed("interact")) Session.SendCommand(new Command(CommandType.Interact));
    }

    public override void _PhysicsProcess(double delta)
    {
        if (View == null || View.Dead || View.DockedStationId >= 0) { Throttle = 0; return; }
        if (Autopilot?.Invoke() is { } auto) { Throttle = auto.Throttle; Session.SendInput(auto); return; }
        var input = new ShipInput();
        var me = LocalShip;
        var shipPos = me?.Pos ?? System.Numerics.Vector2.Zero;
        if (!InputBlocked)
        {
            // Set-and-hold throttle: W/S (or the analogue triggers) move the setting; X / L3 cuts it.
            float dt = (float)delta;
            float change = Input.GetActionStrength("throttle_up") - Input.GetActionStrength("throttle_down");
            Throttle = Mathf.Clamp(Throttle + change * ThrottleRate * dt, Defs.MinThrottle, 1f);
            if (Input.IsActionJustPressed("throttle_cut")) Throttle = 0;
            input.Strafe = Input.GetAxis("strafe_left", "strafe_right");
            input.Fire = Input.IsActionPressed("fire");
            input.Boost = Input.IsActionPressed("boost");
        }
        input.Throttle = Throttle;
        var stick = new Vector2(Input.GetJoyAxis(0, JoyAxis.RightX), Input.GetJoyAxis(0, JoyAxis.RightY));
        if (stick.Length() > 0.3f) { _lastAimDir = stick.Normalized(); UsingGamepad = true; }
        if (UsingGamepad)
            input.Aim = shipPos + new System.Numerics.Vector2(_lastAimDir.X, _lastAimDir.Y) * 40f;
        else
        {
            var mouse = GetViewport().GetMousePosition();
            var from = Camera.ProjectRayOrigin(mouse);
            var dir = Camera.ProjectRayNormal(mouse);
            if (Mathf.Abs(dir.Y) > 1e-4f)
            {
                float k = -from.Y / dir.Y;
                var hit = from + dir * k;
                input.Aim = new System.Numerics.Vector2(hit.X, hit.Z);
                var d = input.Aim - shipPos;
                if (d.LengthSquared() > 0.01f) _lastAimDir = new Vector2(d.X, d.Y).Normalized();
            }
        }
        AimPoint = input.Aim;
        Session.SendInput(input);
    }

    /// <summary>Screen position of a sim point, or null when behind the camera.</summary>
    public Vector2? ScreenPos(System.Numerics.Vector2 p, float y = 0)
    {
        var v = Assets.To3(p, y);
        if (Camera.IsPositionBehind(v)) return null;
        return Camera.UnprojectPosition(v);
    }
}
