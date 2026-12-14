using System.Collections.Generic;
using Godot;

namespace ExpandedFrontier.View;

/// <summary>
/// Weapon and combat effects (GDD §14.3): tracers and laser bolts with per-weapon signatures, muzzle flashes, laser impact
/// flares, sparks and debris, shield ripples, layered explosions with lingering smoke, missile smoke, and engines (plume,
/// core, flare, ribbon trail, manoeuvring jets) coloured by engine module and showing boost and heat. CPU particles so they work on every renderer.
/// </summary>
public static class Effects
{
    // ------------------------------------------------------------------ Shared resources

    static GradientTexture2D _softDot;
    public static GradientTexture2D SoftDot => _softDot ??= new GradientTexture2D
    {
        Width = 32, Height = 32, Fill = GradientTexture2D.FillEnum.Radial,
        FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(0.5f, 0f),
        Gradient = new Gradient { Offsets = new[] { 0f, 0.35f, 1f }, Colors = new[] { Colors.White, new Color(1, 1, 1, 0.35f), new Color(1, 1, 1, 0) } },
    };

    static readonly Dictionary<string, Material> Mats = new();

    static StandardMaterial3D Particle(string key, BaseMaterial3D.BlendModeEnum blend)
    {
        if (Mats.TryGetValue(key, out var m)) return (StandardMaterial3D)m;
        var s = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = blend,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles, BillboardKeepScale = true,
            AlbedoTexture = SoftDot,
        };
        Mats[key] = s;
        return s;
    }

    static StandardMaterial3D Glow => Particle("glow", BaseMaterial3D.BlendModeEnum.Add);
    static StandardMaterial3D Smoke => Particle("smoke", BaseMaterial3D.BlendModeEnum.Mix);

    static StandardMaterial3D SparkMat => (StandardMaterial3D)(Mats.TryGetValue("spark", out var m) ? m : Mats["spark"] = new StandardMaterial3D
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, VertexColorUseAsAlbedo = true,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add,
    });

    static StandardMaterial3D DebrisMat => (StandardMaterial3D)(Mats.TryGetValue("debris", out var m) ? m : Mats["debris"] = new StandardMaterial3D
    {
        AlbedoColor = new Color(0.16f, 0.15f, 0.14f), Metallic = 0.6f, Roughness = 0.6f,
        EmissionEnabled = true, Emission = new Color(1f, 0.35f, 0.08f), EmissionEnergyMultiplier = 0.6f,
    });

    static Gradient Ramp(params (float t, Color c)[] stops)
    {
        var g = new Gradient();
        var offsets = new float[stops.Length];
        var colors = new Color[stops.Length];
        for (int i = 0; i < stops.Length; i++) { offsets[i] = stops[i].t; colors[i] = stops[i].c; }
        g.Offsets = offsets;
        g.Colors = colors;
        return g;
    }

    static Curve Curve(float start, float end)
    {
        var c = new Curve();
        c.AddPoint(new Vector2(0, start)); c.AddPoint(new Vector2(1, end));
        return c;
    }

    static CpuParticles3D Burst(Node parent, Vector3 pos, int amount, float lifetime, float speedMin, float speedMax,
                                float size, Gradient ramp, Mesh mesh, float spread = 180f, Curve scale = null, float damping = 0.7f)
    {
        var p = new CpuParticles3D
        {
            Amount = Mathf.Max(1, amount), Lifetime = lifetime, OneShot = true, Explosiveness = 1f, Randomness = 0.5f,
            Direction = Vector3.Up, Spread = spread, Gravity = Vector3.Zero,
            InitialVelocityMin = speedMin, InitialVelocityMax = speedMax,
            DampingMin = speedMin * damping, DampingMax = speedMax * damping,
            ScaleAmountMin = size * 0.6f, ScaleAmountMax = size * 1.4f,
            ColorRamp = ramp, Mesh = mesh, LocalCoords = false,
            ScaleAmountCurve = scale ?? Curve(1, 0.15f), Emitting = false,
        };
        // Place the emitter before it enters the tree and starts emitting: otherwise a one-shot burst can record its
        // particles at the world origin.
        p.Position = parent is Node3D n3 && n3.IsInsideTree() ? n3.ToLocal(pos) : pos;
        parent.AddChild(p);
        p.GlobalPosition = pos;
        p.Emitting = true;
        FreeLater(p, lifetime + 0.3f);
        return p;
    }

    static void Flash(Node parent, Vector3 pos, Color c, float energy, float range, float time)
    {
        var l = new OmniLight3D { LightColor = c, LightEnergy = energy, OmniRange = range, ShadowEnabled = false };
        parent.AddChild(l);
        l.GlobalPosition = pos + Vector3.Up * 3;
        var tw = l.CreateTween();
        tw.TweenProperty(l, "light_energy", 0f, time);
        tw.TweenCallback(Callable.From(l.QueueFree));
    }

    static void Sphere(Node parent, Vector3 pos, Color c, float from, float to, float time)
    {
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add, AlbedoColor = c,
        };
        var mi = new MeshInstance3D { Mesh = new SphereMesh { Radius = 1, Height = 2, RadialSegments = 16, Rings = 8 }, MaterialOverride = mat };
        parent.AddChild(mi);
        mi.GlobalPosition = pos;
        mi.Scale = Vector3.One * from;
        var tw = mi.CreateTween().SetParallel();
        tw.TweenProperty(mi, "scale", Vector3.One * to, time).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        tw.TweenProperty(mat, "albedo_color", new Color(c, 0), time);
        tw.Chain().TweenCallback(Callable.From(mi.QueueFree));
    }

    /// <summary>A soft camera-facing glow that swells and fades: muzzle flashes, impact flashes, explosion cores.</summary>
    static void Glint(Node parent, Vector3 pos, Color c, float from, float to, float time)
    {
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add, AlbedoColor = c, AlbedoTexture = SoftDot,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, BillboardKeepScale = true, NoDepthTest = false,
        };
        var mi = new MeshInstance3D { Mesh = new QuadMesh { Size = Vector2.One * 2 }, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        parent.AddChild(mi);
        mi.GlobalPosition = pos + Vector3.Up * 0.5f;
        mi.Scale = Vector3.One * from;
        var tw = mi.CreateTween().SetParallel();
        tw.TweenProperty(mi, "scale", Vector3.One * to, time).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        tw.TweenProperty(mat, "albedo_color", new Color(c, 0), time).SetEase(Tween.EaseType.In);
        tw.Chain().TweenCallback(Callable.From(mi.QueueFree));
    }

    static void FreeLater(Node n, float seconds)
    {
        var t = n.GetTree().CreateTimer(seconds);
        t.Timeout += () => { if (GodotObject.IsInstanceValid(n)) n.QueueFree(); };
    }

    // ------------------------------------------------------------------ Shaders

    static Shader _tracer, _plume, _shield, _ring, _flare, _ribbon;

    /// <summary>
    /// A laser bolt or tracer on a flat quad along local X (mesh spans -0.5..0.5, head at +X): a white-hot core inside a
    /// coloured halo, fading toward the tail. Per weapon: core width, halo strength, shimmer (the beam lance) and taper.
    /// Per shot: heat of the ship that fired it (redder and more unstable) and a seed so shots don't flicker in step.
    /// </summary>
    static Shader TracerShader => _tracer ??= new Shader { Code = @"
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;
uniform vec3 color : source_color;
uniform float energy = 3.0;
uniform float core = 0.3;
uniform float halo = 0.6;
uniform float shimmer = 0.0;
uniform float taper = 1.6;
instance uniform float fade = 1.0;
instance uniform float heat = 0.0;
instance uniform float seed = 0.0;
varying float u;
varying float v;
void vertex() { u = VERTEX.x + 0.5; v = VERTEX.z * 2.0; }
void fragment() {
    float uu = clamp(u, 0.0, 1.0);
    float time = TIME + seed * 7.31;
    float wob = 1.0 + shimmer * 0.2 * sin(uu * 30.0 - time * 45.0);
    float d = abs(v) * wob;
    float body = pow(uu, taper) * (1.0 - smoothstep(0.95, 1.0, uu));
    float core_i = 1.0 - smoothstep(core * 0.45, core, d);
    float halo_i = exp(-d * d * 5.0) * halo;
    float fl = 1.0 + (0.1 + 0.4 * heat) * sin(time * 70.0) * sin(time * 29.0 + 2.0);
    float bands = 1.0 + shimmer * 0.25 * sin(uu * 90.0 - time * 80.0);
    vec3 hue = mix(color, vec3(1.0, 0.22, 0.06), heat * 0.8);
    // A coloured core only slightly lighter than the halo, kept below where the ACES tonemapper bleaches it to white.
    vec3 c = mix(hue, vec3(1.0), 0.3 - 0.2 * heat) * core_i * 1.2 + hue * halo_i * (1.1 + heat * 0.4);
    c += mix(hue, vec3(1.0), 0.35) * pow(uu, 12.0) * core_i * 0.5;
    ALBEDO = c * energy * body * fl * bands * fade;
}" };

    /// <summary>
    /// Engine plume: a cone whose wide end sits on the nozzle, fading to the tip. Flickers, streams licks of flame, shows
    /// standing shock diamonds (strongest when boosting) and turns red and sputters as the ship overheats.
    /// </summary>
    static Shader PlumeShader => _plume ??= new Shader { Code = @"
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;
instance uniform vec3 color : source_color = vec3(0.5, 0.8, 1.0);
instance uniform float power = 1.0;
instance uniform float heat = 0.0;
instance uniform float boost = 0.0;
instance uniform float seed = 0.0;
instance uniform float flicker = 1.0;
instance uniform float diamonds = 1.0;
varying float t;
varying float ang;
float hash(float n) { return fract(sin(n) * 43758.5453); }
void vertex() { t = 0.5 - VERTEX.y; ang = atan(VERTEX.z, VERTEX.x); }
void fragment() {
    float tt = clamp(t, 0.0, 1.0);
    float k = 1.0 - tt;   // pow() of a negative is NaN, which bloom smears into white discs
    float time = TIME + seed * 10.0;
    float fl = 1.0 + flicker * (0.07 + 0.25 * heat) * sin(time * 47.0) * sin(time * 31.0 + 1.7);
    float drop = step(hash(floor(time * 18.0) + seed), heat * heat * 0.55);
    fl *= 1.0 - drop * 0.75;
    float streaks = 0.82 + 0.18 * sin(ang * 5.0 + tt * 9.0 - time * 38.0);
    float spacing = mix(5.0, 7.0, boost);
    float dia = pow(0.5 + 0.5 * cos(tt * spacing * 6.2831), mix(8.0, 14.0, boost))
              * smoothstep(0.02, 0.12, tt) * k * diamonds * (0.3 + 0.7 * boost);
    float a = pow(k, mix(1.8, 1.2, boost)) * power * fl;
    float rim = pow(abs(dot(NORMAL, VIEW)), 1.5);
    vec3 hot = mix(color, vec3(1.0, 0.25, 0.08), heat * 0.85);
    // Saturated all the way through: only a faint lift right at the nozzle. Kept below the point where the ACES
    // tonemapper bleaches colour to white.
    vec3 c = mix(hot, hot * 0.6 + vec3(0.4), clamp(pow(k, 10.0) * 0.25 + boost * 0.12 * k, 0.0, 1.0));
    ALBEDO = c * (a * streaks * (0.25 + 0.75 * rim) + dia * 1.2 * power) * (1.0 + boost * 0.4);
}" };

    /// <summary>Engine ribbon trail: a soft-edged band across V, coloured and faded per vertex.</summary>
    static Shader RibbonShader => _ribbon ??= new Shader { Code = @"
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;
uniform float energy = 1.6;
void fragment() {
    float across = abs(UV.y * 2.0 - 1.0);
    float glow = exp(-across * across * 3.5) * 0.65 + exp(-across * across * 22.0) * 0.55;
    ALBEDO = COLOR.rgb * glow * COLOR.a * energy;
}" };

    /// <summary>A camera-facing glow with an optional horizontal lens streak: nozzle flares, bolt coronas.</summary>
    static Shader FlareShader => _flare ??= new Shader { Code = @"
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;
instance uniform vec3 color : source_color = vec3(1.0);
instance uniform float intensity = 1.0;
instance uniform float streak = 0.0;
instance uniform float seed = 0.0;
instance uniform float pulse = 0.0;
void vertex() {
    vec3 sc = vec3(length(MODEL_MATRIX[0].xyz), length(MODEL_MATRIX[1].xyz), length(MODEL_MATRIX[2].xyz));
    MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0] * sc.x, INV_VIEW_MATRIX[1] * sc.y, INV_VIEW_MATRIX[2] * sc.z, MODEL_MATRIX[3]);
    MODELVIEW_NORMAL_MATRIX = mat3(MODELVIEW_MATRIX);
}
void fragment() {
    vec2 p = (UV - 0.5) * 2.0;
    float r2 = dot(p, p);
    float glow = exp(-r2 * 5.0) + 0.6 * exp(-r2 * 40.0);
    float s = exp(-abs(p.y) * 28.0) * (1.0 - smoothstep(0.0, 1.0, abs(p.x))) * streak;
    float pl = 1.0 + pulse * 0.3 * sin((TIME + seed * 3.7) * 40.0);
    vec3 c = mix(color, vec3(1.0), exp(-r2 * 40.0) * 0.25);
    ALBEDO = c * (glow + s) * intensity * pl;
}" };

    /// <summary>Shield bubble: fresnel rim plus a bright patch facing the hit, fading out.</summary>
    static Shader ShieldShader => _shield ??= new Shader { Code = @"
shader_type spatial;
render_mode unshaded, blend_add, cull_back, depth_draw_never, shadows_disabled;
instance uniform vec3 hit_dir = vec3(1.0, 0.0, 0.0);
instance uniform float fade = 1.0;
varying vec3 n_obj;
void vertex() { n_obj = normalize(VERTEX); }
void fragment() {
    float rim = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 2.5);
    float spot = pow(clamp(dot(n_obj, normalize(hit_dir)), 0.0, 1.0), 6.0);
    float hex = abs(sin(n_obj.x * 40.0) * sin(n_obj.y * 40.0) * sin(n_obj.z * 40.0));
    float a = (rim * 0.35 + spot * (0.8 + 0.6 * hex)) * fade;
    ALBEDO = vec3(0.35, 0.7, 1.0) * a * 2.0;
}" };

    /// <summary>Expanding shockwave ring on the play plane (a flat quad).</summary>
    static Shader RingShader => _ring ??= new Shader { Code = @"
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;
instance uniform float progress = 0.0;
instance uniform vec3 color : source_color = vec3(1.0, 0.7, 0.4);
void fragment() {
    float d = length(UV - 0.5) * 2.0;
    float w = 0.06 + 0.1 * progress;
    float ring = smoothstep(progress - w, progress, d) * (1.0 - smoothstep(progress, progress + 0.02, d));
    ALBEDO = color * ring * (1.0 - progress) * 2.5;
}" };

    // ------------------------------------------------------------------ Projectiles

    /// <summary>
    /// How each weapon's shot looks. Width is the full glow width (halo included); Core is the white core's share of it.
    /// Darts: parallel bolts per shot (the pulse laser's paired darts). Corona: size of a pulsing glow on the bolt's head.
    /// </summary>
    public sealed record Look(Color Color, float Length, float Width, float Energy = 3f, float Core = 0.35f, float Halo = 0.6f,
                              float Shimmer = 0f, int Darts = 1, float Corona = 0f, float Taper = 1.6f, float Impact = 1f);

    public static Look ProjectileLook(string moduleId) => moduleId switch
    {
        // Quick paired darts.
        "pulse_laser" => new(new Color(0.15f, 0.7f, 1f), 4.5f, 0.8f, 2.2f, Core: 0.3f, Halo: 1f, Darts: 2, Taper: 1.3f, Impact: 1f),
        // A thick bolt with a pulsing corona and a heavy impact.
        "heavy_laser" => new(new Color(0.4f, 0.35f, 1f), 9f, 1.8f, 2.4f, Core: 0.32f, Halo: 1.1f, Corona: 2.4f, Impact: 2f),
        // A thin, long, shimmering lance.
        "beam_turret" => new(new Color(0.2f, 1f, 0.9f), 18f, 0.65f, 2.2f, Core: 0.22f, Halo: 0.95f, Shimmer: 1f, Taper: 0.7f, Impact: 0.8f),
        "autocannon" => new(new Color(1f, 0.6f, 0.2f), 7f, 0.4f, 2.2f, Core: 0.5f, Halo: 0.35f),
        "point_turret" => new(new Color(1f, 0.72f, 0.3f), 5f, 0.34f, 2.2f, Core: 0.5f, Halo: 0.35f),
        // Railgun: a bright, hard core; it also leaves an ion trail.
        "railgun" => new(new Color(0.45f, 1f, 0.65f), 16f, 0.85f, 2.8f, Core: 0.22f, Halo: 1f, Corona: 1.1f, Impact: 1.4f),
        "missile_rack" => new(new Color(1f, 0.5f, 0.15f), 1.2f, 0.8f, 2.2f, Core: 0.4f, Halo: 0.6f),
        _ => new(Colors.White, 4f, 0.4f),
    };

    /// <summary>Lasers get the coloured impact flare on top of the shared shield/hull hit; kinetic rounds don't.</summary>
    public static bool IsEnergyLook(string moduleId) => moduleId is "pulse_laser" or "heavy_laser" or "beam_turret" or "railgun";

    static readonly Dictionary<string, ShaderMaterial> TracerMats = new();
    static readonly PlaneMesh UnitQuad = new() { Size = Vector2.One };
    static readonly QuadMesh FlareQuad = new() { Size = Vector2.One };
    static ShaderMaterial _flareMat;
    static ShaderMaterial FlareMat => _flareMat ??= new ShaderMaterial { Shader = FlareShader };

    static ShaderMaterial TracerMat(string moduleId)
    {
        if (TracerMats.TryGetValue(moduleId, out var mat)) return mat;
        var look = ProjectileLook(moduleId);
        mat = new ShaderMaterial { Shader = TracerShader };
        mat.SetShaderParameter("color", look.Color);
        mat.SetShaderParameter("energy", look.Energy);
        mat.SetShaderParameter("core", look.Core);
        mat.SetShaderParameter("halo", look.Halo);
        mat.SetShaderParameter("shimmer", look.Shimmer);
        mat.SetShaderParameter("taper", look.Taper);
        TracerMats[moduleId] = mat;
        return mat;
    }

    /// <summary>Maps 0..1 ship heat to how strongly effects show it: nothing until it builds, full when overheated.</summary>
    public static float HeatLook(float heatFrac, bool overheated = false) => overheated ? 1f : Mathf.SmoothStep(0.4f, 1f, heatFrac) * 0.85f;

    static MeshInstance3D Flare(Color c, float intensity, float seed)
    {
        var mi = new MeshInstance3D { Mesh = FlareQuad, MaterialOverride = FlareMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        mi.SetInstanceShaderParameter("color", c);
        mi.SetInstanceShaderParameter("intensity", intensity);
        mi.SetInstanceShaderParameter("seed", seed);
        return mi;
    }

    /// <summary>
    /// A shot. Its head sits at the node origin; GameView stretches it along the flight path. heatFrac is the firing
    /// ship's heat when it fired; seed (the projectile id) keeps neighbouring shots from flickering in step.
    /// </summary>
    public static Node3D Tracer(string moduleId, float heatFrac = 0f, int seed = 0)
    {
        var look = ProjectileLook(moduleId);
        var mat = TracerMat(moduleId);
        float heat = HeatLook(heatFrac);
        float sd = (seed * 0.618034f) % 1f;
        var root = new Node3D();
        for (int i = 0; i < look.Darts; i++)
        {
            var streak = new MeshInstance3D { Mesh = UnitQuad, MaterialOverride = mat, Name = $"Streak{i}", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            streak.SetInstanceShaderParameter("heat", heat);
            streak.SetInstanceShaderParameter("seed", sd + i * 0.37f);
            root.AddChild(streak);
        }
        if (look.Corona > 0)
        {
            var hue = look.Color.Lerp(new Color(1f, 0.3f, 0.1f), heat * 0.6f);
            var corona = Flare(hue, 0.8f, sd);
            corona.Name = "Corona";
            corona.Scale = Vector3.One * look.Corona;
            corona.SetInstanceShaderParameter("pulse", 1f + heat * 2f);
            corona.SetInstanceShaderParameter("streak", 0.35f);
            root.AddChild(corona);
        }
        if (moduleId == "missile_rack")
        {
            var body = new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.12f, BottomRadius = 0.16f, Height = 1.1f, RadialSegments = 6, Rings = 1 },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.55f, 0.55f, 0.5f), Metallic = 0.5f, Roughness = 0.5f },
                RotationDegrees = new Vector3(0, 0, -90), Position = new Vector3(-0.2f, 0, 0),
            };
            root.AddChild(body);
            var smoke = new CpuParticles3D
            {
                Name = "Smoke", Amount = 40, Lifetime = 1.6f, LocalCoords = false, Emitting = true,
                Direction = Vector3.Left, Spread = 8, Gravity = Vector3.Zero, InitialVelocityMin = 0.5f, InitialVelocityMax = 1.5f,
                ScaleAmountMin = 0.6f, ScaleAmountMax = 0.9f, ScaleAmountCurve = Curve(0.4f, 2.0f),
                ColorRamp = Ramp((0, new Color(1f, 0.6f, 0.25f, 0.5f)), (0.06f, new Color(0.42f, 0.42f, 0.44f, 0.28f)), (1, new Color(0.25f, 0.25f, 0.27f, 0))),
                Mesh = new QuadMesh { Size = Vector2.One, Material = Smoke },
                Position = new Vector3(-0.8f, 0, 0),
            };
            root.AddChild(smoke);
        }
        return root;
    }

    /// <summary>
    /// Stretches a shot so its tail trails the head by up to its full length, never behind the muzzle. Paired darts sit
    /// side by side, the second a little behind the first.
    /// </summary>
    public static void SetTracer(Node3D tracer, string moduleId, float travelled)
    {
        var look = ProjectileLook(moduleId);
        for (int i = 0; i < look.Darts; i++)
        {
            var streak = tracer.GetNode<MeshInstance3D>($"Streak{i}");
            float back = i * look.Length * 0.45f;
            float lateral = look.Darts > 1 ? (i - (look.Darts - 1) / 2f) * look.Width * 0.8f : 0f;
            float len = Mathf.Min(travelled - back, look.Length);
            streak.Visible = len > 0.15f;
            len = Mathf.Max(len, 0.15f);
            streak.Scale = new Vector3(len, 1, look.Width);
            streak.Position = new Vector3(-back - len / 2, 0, lateral);
        }
    }

    /// <summary>Lets a missile's smoke trail linger after the missile is gone.</summary>
    public static void ReleaseSmoke(Node3D tracer, Node fx)
    {
        if (tracer.GetNodeOrNull<CpuParticles3D>("Smoke") is not { } smoke) return;
        var at = smoke.GlobalTransform;
        tracer.RemoveChild(smoke);
        fx.AddChild(smoke);
        smoke.GlobalTransform = at;
        smoke.Emitting = false;
        FreeLater(smoke, (float)smoke.Lifetime + 0.2f);
    }

    /// <summary>A railgun slug leaves an ion trail along its whole path that fades out.</summary>
    public static void IonTrail(Node parent, Vector3 from, Vector3 to)
    {
        var d = to - from;
        float len = d.Length();
        if (len < 1f) return;
        var mi = new MeshInstance3D { Mesh = UnitQuad, MaterialOverride = TracerMat("railgun"), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        parent.AddChild(mi);
        mi.GlobalPosition = (from + to) / 2;
        mi.Rotation = new Vector3(0, -Mathf.Atan2(d.Z, d.X), 0);
        mi.Scale = new Vector3(len, 1, 0.55f);
        mi.SetInstanceShaderParameter("fade", 0.55f);
        mi.SetInstanceShaderParameter("seed", GD.Randf());
        var tw = mi.CreateTween();
        tw.TweenMethod(Callable.From<float>(f => mi.SetInstanceShaderParameter("fade", f)), 0.55f, 0f, 0.8f).SetEase(Tween.EaseType.In);
        tw.TweenCallback(Callable.From(mi.QueueFree));
    }

    /// <summary>Muzzle flash sized to the weapon; heavy guns also light up their surroundings for a moment.</summary>
    public static void MuzzleFlash(Node parent, Vector3 pos, Vector3 dir, Color c, string moduleId = "")
    {
        var look = ProjectileLook(moduleId);
        float k = Mathf.Clamp(look.Width / 0.75f, 0.6f, 2.2f);
        var p = Burst(parent, pos, (int)(5 + 3 * k), 0.14f, 6, 18 * k, 0.5f * k,
            Ramp((0, new Color(c.Lerp(Colors.White, 0.3f), 1)), (0.4f, new Color(c, 0.85f)), (1, new Color(c, 0))), new QuadMesh { Size = Vector2.One, Material = Glow }, 25f);
        p.Direction = dir;
        Glint(parent, pos, new Color(c.Lerp(Colors.White, 0.15f), 0.9f), 0.5f * k, 1.3f * k, 0.1f);
        if (moduleId is "heavy_laser" or "railgun") Flash(parent, pos, c, 3f, 14f, 0.12f);
    }

    /// <summary>The weapon-coloured part of a laser hit: a flare, sparks in the beam's colour, and for heavy weapons a ring and light.</summary>
    public static void WeaponImpact(Node parent, Vector3 pos, string moduleId)
    {
        var look = ProjectileLook(moduleId);
        var c = look.Color;
        float k = look.Impact;
        Glint(parent, pos, new Color(c.Lerp(Colors.White, 0.15f), 1f), 0.5f * k, 2.2f * k, 0.16f + 0.06f * k);
        var sp = Sparks(parent, pos, (int)(6 * k), 8, 22 * k, 0.35f, c);
        sp.ScaleAmountMin = 0.5f; sp.ScaleAmountMax = 0.9f;
        sp.ColorRamp = Ramp((0, new Color(c.Lerp(Colors.White, 0.3f), 1)), (0.4f, new Color(c, 0.9f)), (1, new Color(c, 0)));
        if (k >= 1.4f)
        {
            Shockwave(parent, pos, 1.8f * k, c, 0.3f);
            Flash(parent, pos, c, 4f * k, 10f * k, 0.18f);
        }
    }

    // ------------------------------------------------------------------ Impacts and explosions

    static Mesh SparkMesh => new BoxMesh { Size = new Vector3(0.05f, 0.9f, 0.05f), Material = SparkMat };
    static Mesh DebrisMesh => new BoxMesh { Size = new Vector3(0.35f, 0.2f, 0.25f), Material = DebrisMat };

    static CpuParticles3D Sparks(Node parent, Vector3 pos, int n, float speedMin, float speedMax, float life, Color c)
    {
        var p = Burst(parent, pos, n, life, speedMin, speedMax, 1f,
            Ramp((0, new Color(1, 1, 0.9f, 1)), (0.3f, new Color(c, 1)), (1, new Color(c, 0))), SparkMesh, 180f, Curve(1, 0.3f), 0.9f);
        p.ParticleFlagAlignY = true;
        return p;
    }

    static void Debris(Node parent, Vector3 pos, int n, float speedMin, float speedMax, float life, float size)
    {
        var p = Burst(parent, pos, n, life, speedMin, speedMax, size, Ramp((0, Colors.White), (1, Colors.White)), DebrisMesh, 180f, Curve(1, 0.7f), 0.25f);
        p.ParticleFlagRotateY = true;
        p.AngularVelocityMin = -360; p.AngularVelocityMax = 360;
        p.AngleMin = 0; p.AngleMax = 360;
    }

    static void SmokePuff(Node parent, Vector3 pos, int n, float life, float speed, float size, float darkness)
    {
        float g = 0.35f * (1 - darkness) + 0.12f;
        Burst(parent, pos, n, life, speed * 0.3f, speed, size,
            Ramp((0, new Color(g, g, g, 0.0f)), (0.12f, new Color(g, g * 0.97f, g * 0.94f, 0.4f)), (1, new Color(g * 0.6f, g * 0.6f, g * 0.6f, 0))),
            new QuadMesh { Size = Vector2.One, Material = Smoke }, 180f, Curve(0.5f, 1.8f), 0.8f);
    }

    static void Shockwave(Node parent, Vector3 pos, float radius, Color c, float time)
    {
        var mi = new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(radius * 2, radius * 2) },
            MaterialOverride = new ShaderMaterial { Shader = RingShader }, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        parent.AddChild(mi);
        mi.GlobalPosition = pos;
        mi.SetInstanceShaderParameter("color", c);
        var tw = mi.CreateTween();
        tw.TweenMethod(Callable.From<float>(f => mi.SetInstanceShaderParameter("progress", f)), 0f, 1f, time).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        tw.TweenCallback(Callable.From(mi.QueueFree));
    }

    /// <summary>
    /// A ship dying: an amber core, a saturated fireball that cools from gold through orange and crimson to a violet
    /// ember, a plasma burst and ring in the colour of the ship's engines (its reactor letting go), gold sparks, drifting
    /// embers, debris and lingering smoke. Colours stay below where the ACES tonemapper bleaches them to white.
    /// </summary>
    public static void Explosion(Node parent, Vector3 pos, float size, Color? plasma = null)
    {
        float s = Mathf.Max(1.5f, size);
        var pc = plasma ?? new Color(1f, 0.45f, 0.1f);
        Glint(parent, pos, new Color(1f, 0.72f, 0.3f, 1f), s * 0.6f, s * 2.6f, 0.3f);                            // amber core
        Burst(parent, pos, (int)(22 * s), 1.0f, 3 * s, 10 * s, 1.5f * s,                                          // fireball
            Ramp((0, new Color(1f, 0.82f, 0.35f, 1)), (0.15f, new Color(1f, 0.48f, 0.06f, 0.95f)), (0.45f, new Color(0.9f, 0.16f, 0.04f, 0.7f)),
                 (0.75f, new Color(0.5f, 0.05f, 0.18f, 0.4f)), (1, new Color(0.18f, 0.02f, 0.14f, 0))),
            new QuadMesh { Size = Vector2.One, Material = Glow }, 180f, Curve(0.6f, 1.25f));
        Burst(parent, pos, (int)(14 * s), 1.3f, 6 * s, 16 * s, 0.9f * s,                                         // plasma burst
            Ramp((0, new Color(pc.Lerp(Colors.White, 0.25f), 1)), (0.25f, new Color(pc, 0.9f)), (0.7f, new Color(pc * 0.8f, 0.5f)), (1, new Color(pc * 0.4f, 0))),
            new QuadMesh { Size = Vector2.One, Material = Glow }, 180f, Curve(1f, 0.45f), 0.7f);
        var sp = Sparks(parent, pos, (int)(14 * s), 12 * s, 30 * s, 0.9f, new Color(1f, 0.5f, 0.1f));
        sp.ColorRamp = Ramp((0, new Color(1f, 0.85f, 0.4f, 1)), (0.35f, new Color(1f, 0.45f, 0.08f, 1)), (1, new Color(0.8f, 0.1f, 0.05f, 0)));
        Burst(parent, pos, (int)(10 * s), 2.4f, 2 * s, 7 * s, 0.35f,                                             // drifting embers
            Ramp((0, new Color(1f, 0.7f, 0.2f, 1)), (0.5f, new Color(1f, 0.3f, 0.05f, 0.8f)), (1, new Color(0.6f, 0.05f, 0.1f, 0))),
            new QuadMesh { Size = Vector2.One, Material = Glow }, 180f, Curve(1f, 0.4f), 0.3f);
        Debris(parent, pos, (int)(4 * s), 3 * s, 10 * s, 3.0f, 0.5f + s * 0.15f);
        SmokePuff(parent, pos, (int)(10 * s), 3.2f, 3 * s, 1.6f * s, 0.6f);                                     // lingering smoke
        Shockwave(parent, pos, s * 7f, new Color(0.6f, 0.25f, 0.06f), 0.5f);
        Shockwave(parent, pos, s * 5f, pc * 1.2f, 0.45f);
        Flash(parent, pos, new Color(1f, 0.5f, 0.15f), 10, 45 * s, 0.7f);
    }

    public static void HullHit(Node parent, Vector3 pos)
    {
        Sparks(parent, pos, 10, 6, 18, 0.4f, new Color(1f, 0.65f, 0.25f));
        Debris(parent, pos, 2, 2, 6, 1.2f, 0.35f);
        SmokePuff(parent, pos, 3, 1.0f, 1.5f, 0.8f, 0.7f);
        Glint(parent, pos, new Color(1f, 0.75f, 0.45f, 0.7f), 0.3f, 1.0f, 0.12f);
    }

    /// <summary>Shield hit: a ripple on the bubble around the struck ship, plus a small blue splash.</summary>
    public static void ShieldHit(Node parent, Vector3 pos, Node3D ship, float radius)
    {
        Burst(parent, pos, 6, 0.3f, 3, 8, 0.6f, Ramp((0, new Color(0.6f, 0.9f, 1, 1)), (1, new Color(0.2f, 0.4f, 1, 0))), new QuadMesh { Size = Vector2.One, Material = Glow });
        if (ship == null) { Sphere(parent, pos, new Color(0.35f, 0.7f, 1f, 0.5f), 0.3f, 1.6f, 0.25f); return; }
        var bubble = new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 1, Height = 2, RadialSegments = 24, Rings = 12 },
            MaterialOverride = new ShaderMaterial { Shader = ShieldShader }, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Scale = new Vector3(radius * 1.35f, radius * 0.8f, radius * 1.35f),
        };
        ship.AddChild(bubble);
        var local = ship.ToLocal(pos);
        bubble.SetInstanceShaderParameter("hit_dir", local.LengthSquared() > 0.001f ? local.Normalized() : Vector3.Right);
        var tw = bubble.CreateTween();
        tw.TweenMethod(Callable.From<float>(f => bubble.SetInstanceShaderParameter("fade", f)), 1f, 0f, 0.4f);
        tw.TweenCallback(Callable.From(bubble.QueueFree));
    }

    public static void Warp(Node parent, Vector3 pos, float size)
    {
        Sphere(parent, pos, new Color(0.6f, 0.85f, 1f, 0.9f), size * 0.5f, size * 4f, 0.5f);
        Burst(parent, pos, 24, 0.6f, 6, 20, 0.6f, Ramp((0, new Color(0.8f, 0.95f, 1, 1)), (1, new Color(0.3f, 0.5f, 1, 0))), new QuadMesh { Size = Vector2.One, Material = Glow });
        Shockwave(parent, pos, size * 6f, new Color(0.5f, 0.8f, 1f), 0.5f);
        Flash(parent, pos, new Color(0.6f, 0.85f, 1f), 6, 50, 0.5f);
    }

    public static void Dock(Node parent, Vector3 pos)
    {
        Sphere(parent, pos, new Color(0.4f, 1f, 0.8f, 0.6f), 1f, 4f, 0.4f);
    }

    // ------------------------------------------------------------------ Engines

    /// <summary>How an engine module burns: outer flame and core colours, plume length and flicker.</summary>
    public sealed record EngineLook(Color Outer, Color Core, float Length, float Flicker);

    public static EngineLook EngineLookFor(string engineId) => engineId switch
    {
        "engine_s" => new(new Color(0.2f, 0.5f, 1f), new Color(0.35f, 0.75f, 1f), 1f, 1f),
        "engine_racer" => new(new Color(1f, 0.18f, 0.55f), new Color(1f, 0.5f, 0.2f), 1.3f, 1.5f),
        _ => new(new Color(0.45f, 0.55f, 0.75f), new Color(0.6f, 0.72f, 0.9f), 0.8f, 1f),
    };

    /// <summary>Everything that makes up one ship's engines. Built once per ship visual, updated every frame.</summary>
    public sealed class EngineRig
    {
        internal sealed class Nozzle
        {
            public MeshInstance3D Outer, Core, Flare;
            public Vector3 Pos;
            public float R, Seed;
            public MeshInstance3D Ribbon;
            public ImmediateMesh RibbonMesh;
            public readonly List<(Vector3 p, double t, Color c)> Points = new();   // newest first
            public double LastSample = -1;
        }
        internal readonly List<Nozzle> Nozzles = new();
        internal Node3D Model;
        internal readonly CpuParticles3D[] Jets = new CpuParticles3D[4];   // left side, right side, nose left, nose right
        internal OmniLight3D Light;
        internal string EngineId;
        internal EngineLook Look;
        internal float Radius, Thrust, Boost, Heat;
    }

    static readonly CylinderMesh PlumeMesh = new() { TopRadius = 1f, BottomRadius = 0.25f, Height = 1f, RadialSegments = 12, Rings = 1, CapTop = false, CapBottom = false };
    static readonly CylinderMesh CoreMesh = new() { TopRadius = 1f, BottomRadius = 0.1f, Height = 1f, RadialSegments = 10, Rings = 1, CapTop = false, CapBottom = false };

    static MeshInstance3D PlumeCone(Mesh mesh, float seed)
    {
        var mi = new MeshInstance3D
        {
            Mesh = mesh, MaterialOverride = new ShaderMaterial { Shader = PlumeShader }, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            RotationDegrees = new Vector3(0, 0, -90),
        };
        mi.SetInstanceShaderParameter("seed", seed);
        return mi;
    }

    static CpuParticles3D Jet(Vector3 pos, Vector3 dir, float radius)
    {
        return new CpuParticles3D
        {
            Amount = 14, Lifetime = 0.35f, LocalCoords = false, Emitting = false, Position = pos,
            Direction = dir, Spread = 12, Gravity = Vector3.Zero,
            InitialVelocityMin = 6, InitialVelocityMax = 11, DampingMin = 12, DampingMax = 20,
            ScaleAmountMin = radius * 0.3f, ScaleAmountMax = radius * 0.45f, ScaleAmountCurve = Curve(0.4f, 1.8f),
            ColorRamp = Ramp((0, new Color(1f, 1f, 1f, 0.9f)), (0.3f, new Color(0.75f, 0.85f, 1f, 0.5f)), (1, new Color(0.6f, 0.7f, 0.9f, 0))),
            Mesh = new QuadMesh { Size = Vector2.One, Material = Glow },
        };
    }

    /// <summary>
    /// Builds a ship's engines: per nozzle an outer flame, a white-hot core and a flare; the exhaust wake; manoeuvring
    /// jets on the flanks and nose; and a light that washes the hull. Nozzles are in model space, pointing aft (-X).
    /// </summary>
    public static EngineRig BuildEngine(Node3D model, Node3D root, IEnumerable<(Vector3 pos, float r)> nozzles, float radius, int seed)
    {
        var rig = new EngineRig { Radius = radius, Model = model };
        int n = 0;
        foreach (var (pos, r) in nozzles)
        {
            float sd = (seed * 0.618034f + n++ * 0.31f) % 1f;
            var nz = new EngineRig.Nozzle { Pos = pos, R = r, Seed = sd, Outer = PlumeCone(PlumeMesh, sd), Core = PlumeCone(CoreMesh, sd + 0.5f), Flare = Flare(Colors.White, 0, sd) };
            nz.Core.SetInstanceShaderParameter("diamonds", 0f);
            model.AddChild(nz.Outer);
            model.AddChild(nz.Core);
            model.AddChild(nz.Flare);
            nz.Flare.Position = pos + new Vector3(-r * 0.4f, 0, 0);
            nz.RibbonMesh = new ImmediateMesh();
            nz.Ribbon = new MeshInstance3D
            {
                Mesh = nz.RibbonMesh, MaterialOverride = RibbonMat, TopLevel = true,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            root.AddChild(nz.Ribbon);
            rig.Nozzles.Add(nz);
        }

        // Sim "right" is local +Z: thrusting right vents gas out of the left (-Z) flank, and braking vents from the nose.
        rig.Jets[0] = Jet(new Vector3(radius * 0.2f, 0, -radius * 0.55f), Vector3.Forward, radius);
        rig.Jets[1] = Jet(new Vector3(radius * 0.2f, 0, radius * 0.55f), Vector3.Back, radius);
        rig.Jets[2] = Jet(new Vector3(radius * 0.75f, 0, -radius * 0.2f), new Vector3(1, 0, -0.35f).Normalized(), radius);
        rig.Jets[3] = Jet(new Vector3(radius * 0.75f, 0, radius * 0.2f), new Vector3(1, 0, 0.35f).Normalized(), radius);
        foreach (var j in rig.Jets) root.AddChild(j);

        rig.Light = new OmniLight3D { LightEnergy = 0, OmniRange = radius * 4.5f, ShadowEnabled = false, Position = new Vector3(-radius * 1.3f, radius * 0.4f, 0) };
        root.AddChild(rig.Light);
        return rig;
    }

    /// <summary>
    /// Per-frame engine update. thrust is main-engine output (0..1.5), side -1..1 (positive = thrusting toward local +Z),
    /// rev 0..1 braking thrust, heatFrac 0..1 of heat capacity.
    /// </summary>
    public static void UpdateEngine(EngineRig rig, string engineId, float thrust, bool boosting, float heatFrac, bool overheated,
                                    float side, float rev, float dt, double time)
    {
        if (rig.EngineId != engineId)
        {
            rig.EngineId = engineId;
            rig.Look = EngineLookFor(engineId);
        }
        var look = rig.Look;
        // Ease toward the targets so plumes swell and die smoothly rather than popping.
        float e = 1f - Mathf.Exp(-dt * 8f);
        rig.Thrust = Mathf.Lerp(rig.Thrust, Mathf.Max(0, thrust), e);
        rig.Boost = Mathf.Lerp(rig.Boost, boosting ? 1f : 0f, 1f - Mathf.Exp(-dt * 6f));
        rig.Heat = Mathf.Lerp(rig.Heat, HeatLook(heatFrac, overheated), 1f - Mathf.Exp(-dt * 3f));
        float th = Mathf.Clamp(rig.Thrust, 0f, 1.5f), boost = rig.Boost, heat = rig.Heat;

        // A ragged length wobble; much worse when hot.
        float wobble = 1f + (0.03f + 0.12f * heat) * Mathf.Sin((float)time * 23f) * Mathf.Sin((float)time * 37f + 1.3f);
        var hot = new Color(1f, 0.25f, 0.08f);
        foreach (var nz in rig.Nozzles)
        {
            float r = nz.R;
            float len = r * (1.5f + 7f * th) * look.Length * (1f + 0.7f * boost) * wobble;
            float power = 0.1f + 0.9f * th;

            nz.Outer.Scale = new Vector3(r * 0.95f, len, r * 0.95f);
            nz.Outer.Position = nz.Pos + new Vector3(-len / 2, 0, 0);
            SetPlumeParams(nz.Outer, look.Outer.Lerp(Colors.White, 0.15f), power, heat, boost, look.Flicker);

            float clen = len * (0.45f + 0.15f * boost);
            nz.Core.Scale = new Vector3(r * 0.5f, clen, r * 0.5f);
            nz.Core.Position = nz.Pos + new Vector3(-clen / 2, 0, 0);
            SetPlumeParams(nz.Core, look.Core, power * 1.3f, heat * 0.7f, boost, look.Flicker);

            nz.Flare.Scale = Vector3.One * r * (2f + 2.5f * th + 3.5f * boost);
            nz.Flare.SetInstanceShaderParameter("color", look.Core.Lerp(look.Outer, 0.3f).Lerp(hot, heat * 0.7f));
            nz.Flare.SetInstanceShaderParameter("intensity", 0.15f + 0.35f * th + 0.4f * boost);
            nz.Flare.SetInstanceShaderParameter("streak", boost * 0.6f);
            nz.Flare.SetInstanceShaderParameter("pulse", 0.3f + 2f * heat);

            var ribbonColor = look.Outer.Lerp(look.Core, 0.25f).Lerp(hot, heat * 0.7f);
            ribbonColor.A = 0.35f + 0.55f * Mathf.Min(th, 1f) + 0.35f * boost;
            UpdateRibbon(nz, rig.Model.ToGlobal(nz.Pos), ribbonColor, time);
        }

        rig.Jets[0].Emitting = side > 0.2f;
        rig.Jets[1].Emitting = side < -0.2f;
        rig.Jets[2].Emitting = rig.Jets[3].Emitting = rev > 0.2f;

        rig.Light.LightColor = look.Outer.Lerp(hot, heat * 0.7f);
        rig.Light.LightEnergy = (0.25f + 1.2f * th + 2.2f * boost) * (1f - 0.4f * heat * Mathf.Abs(Mathf.Sin((float)time * 29f)));
    }

    /// <summary>The colour a ship's engines burn, or null before its first update.</summary>
    public static Color? EngineColor(EngineRig rig) => rig?.Look?.Outer;

    static void SetPlumeParams(MeshInstance3D mi, Color c, float power, float heat, float boost, float flicker)
    {
        mi.SetInstanceShaderParameter("color", c);
        mi.SetInstanceShaderParameter("power", power);
        mi.SetInstanceShaderParameter("heat", heat);
        mi.SetInstanceShaderParameter("boost", boost);
        mi.SetInstanceShaderParameter("flicker", flicker);
    }

    const double RibbonLife = 2.2;          // seconds a ribbon point lasts
    const double RibbonStep = 1.0 / 30.0;   // seconds between ribbon samples
    const float RibbonJump = 30f;           // a jump this far between samples (warp, respawn) breaks the ribbon

    static ShaderMaterial _ribbonMat;
    static ShaderMaterial RibbonMat => _ribbonMat ??= new ShaderMaterial { Shader = RibbonShader };

    /// <summary>
    /// A long coloured ribbon tracing the nozzle's path through space: bright and wide at the ship, thinning and fading
    /// behind it, and curving with every turn. Rebuilt each frame from recent samples, flat on the play plane.
    /// </summary>
    static void UpdateRibbon(EngineRig.Nozzle nz, Vector3 head, Color c, double time)
    {
        var pts = nz.Points;
        if (pts.Count > 0 && pts[0].p.DistanceTo(head) > RibbonJump) pts.Clear();
        if (time - nz.LastSample >= RibbonStep)
        {
            pts.Insert(0, (head, time, c));
            nz.LastSample = time;
        }
        while (pts.Count > 0 && time - pts[^1].t > RibbonLife) pts.RemoveAt(pts.Count - 1);

        var m = nz.RibbonMesh;
        m.ClearSurfaces();
        nz.Ribbon.GlobalTransform = Transform3D.Identity;
        if (pts.Count < 2) return;

        float width = nz.R * 2.8f;
        int n = pts.Count + 1;
        Vector3 P(int i) => i == 0 ? head : pts[i - 1].p;
        var lastPerp = Vector3.Forward;
        m.SurfaceBegin(Mesh.PrimitiveType.TriangleStrip);
        for (int i = 0; i < n; i++)
        {
            var dir = P(Mathf.Max(i - 1, 0)) - P(Mathf.Min(i + 1, n - 1));
            dir.Y = 0;
            var perp = dir.LengthSquared() > 1e-6f ? new Vector3(-dir.Z, 0, dir.X).Normalized() : lastPerp;
            lastPerp = perp;
            double t = i == 0 ? time : pts[i - 1].t;
            var col = i == 0 ? c : pts[i - 1].c;
            float age = Mathf.Clamp((float)((time - t) / RibbonLife), 0f, 1f);
            float w = width * (1f - 0.65f * age) * 0.5f;
            col.A *= Mathf.Pow(1f - age, 1.6f);
            var p = P(i);
            p.Y = head.Y - 0.05f;
            m.SurfaceSetColor(col); m.SurfaceSetUV(new Vector2(age, 0)); m.SurfaceAddVertex(p + perp * w);
            m.SurfaceSetColor(col); m.SurfaceSetUV(new Vector2(age, 1)); m.SurfaceAddVertex(p - perp * w);
        }
        m.SurfaceEnd();
    }
}
