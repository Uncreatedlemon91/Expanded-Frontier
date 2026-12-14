using System.Collections.Generic;
using Godot;

namespace ExpandedFrontier.View;

/// <summary>
/// Weapon and combat effects (GDD §14.3): tracers and beam bolts, muzzle flashes, sparks and debris, shield ripples,
/// layered explosions with lingering smoke, missile smoke and engine plumes. CPU particles so they work on every renderer.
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
            ScaleAmountCurve = scale ?? Curve(1, 0.15f),
        };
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

    static Shader _tracer, _plume, _shield, _ring;

    /// <summary>A streak along local X (mesh spans -0.5..0.5): bright white-hot head fading to a coloured tail.</summary>
    static Shader TracerShader => _tracer ??= new Shader { Code = @"
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;
uniform vec3 color : source_color;
uniform float energy = 3.0;
instance uniform float fade = 1.0;
varying float u;
varying float r;
void vertex() { u = VERTEX.x + 0.5; r = length(VERTEX.yz) * 2.0; }
void fragment() {
    float a = pow(clamp(u, 0.0, 1.0), 1.6) * fade;
    vec3 c = mix(color, vec3(1.0), pow(clamp(u, 0.0, 1.0), 6.0) * 0.8);
    ALBEDO = c * energy * a;
}" };

    /// <summary>Engine plume: a cone whose wide end sits on the nozzle, fading to the tip; brightness per instance.</summary>
    static Shader PlumeShader => _plume ??= new Shader { Code = @"
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;
instance uniform vec3 color : source_color = vec3(0.5, 0.8, 1.0);
instance uniform float power = 1.0;
varying float t;
void vertex() { t = 0.5 - VERTEX.y; }
void fragment() {
    float k = 1.0 - clamp(t, 0.0, 1.0);   // pow() of a negative is NaN, which bloom smears into white discs
    float a = pow(k, 1.8) * power;
    float core = pow(abs(dot(NORMAL, VIEW)), 2.0);
    vec3 c = mix(color, vec3(1.0), pow(k, 10.0) * 0.5);
    ALBEDO = c * a * (0.15 + 0.55 * core);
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

    /// <summary>How each weapon's shot looks: colour, streak length (units) and thickness.</summary>
    public sealed record Look(Color Color, float Length, float Width, float Energy = 3f);

    public static Look ProjectileLook(string moduleId) => moduleId switch
    {
        "pulse_laser" => new(new Color(0.25f, 0.8f, 1f), 6f, 0.22f, 3.5f),
        "heavy_laser" => new(new Color(0.4f, 0.5f, 1f), 9f, 0.42f, 4f),
        "beam_turret" => new(new Color(0.55f, 0.95f, 1f), 7f, 0.18f, 3.5f),
        "autocannon" => new(new Color(1f, 0.68f, 0.28f), 7f, 0.12f, 3f),
        "point_turret" => new(new Color(1f, 0.78f, 0.38f), 5f, 0.1f, 3f),
        "railgun" => new(new Color(0.75f, 1f, 0.9f), 16f, 0.16f, 4.5f),
        "missile_rack" => new(new Color(1f, 0.55f, 0.2f), 1.2f, 0.3f, 3f),
        _ => new(Colors.White, 4f, 0.15f),
    };

    static readonly Dictionary<string, ShaderMaterial> TracerMats = new();
    static readonly BoxMesh UnitBox = new() { Size = Vector3.One };

    /// <summary>A tracer streak. Its head sits at the node origin; GameView stretches it along the flight path.</summary>
    public static Node3D Tracer(string moduleId)
    {
        var look = ProjectileLook(moduleId);
        if (!TracerMats.TryGetValue(moduleId, out var mat))
        {
            mat = new ShaderMaterial { Shader = TracerShader };
            mat.SetShaderParameter("color", look.Color);
            mat.SetShaderParameter("energy", look.Energy);
            TracerMats[moduleId] = mat;
        }
        var root = new Node3D();
        var streak = new MeshInstance3D { Mesh = UnitBox, MaterialOverride = mat, Name = "Streak", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        root.AddChild(streak);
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

    /// <summary>Stretches a tracer so its tail trails the head by up to its full length, never behind the muzzle.</summary>
    public static void SetTracer(Node3D tracer, string moduleId, float travelled)
    {
        var look = ProjectileLook(moduleId);
        float len = Mathf.Clamp(travelled, 0.3f, look.Length);
        var streak = tracer.GetNode<MeshInstance3D>("Streak");
        streak.Scale = new Vector3(len, look.Width, look.Width);
        streak.Position = new Vector3(-len / 2, 0, 0);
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

    /// <summary>A railgun slug leaves a faint ion trail along its whole path that fades out.</summary>
    public static void IonTrail(Node parent, Vector3 from, Vector3 to)
    {
        var d = to - from;
        float len = d.Length();
        if (len < 1f) return;
        var mi = new MeshInstance3D { Mesh = UnitBox, MaterialOverride = TracerMats.GetValueOrDefault("railgun"), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        if (mi.MaterialOverride == null) return;
        parent.AddChild(mi);
        mi.GlobalPosition = (from + to) / 2;
        mi.Rotation = new Vector3(0, -Mathf.Atan2(d.Z, d.X), 0);
        mi.Scale = new Vector3(len, 0.08f, 0.08f);
        mi.SetInstanceShaderParameter("fade", 0.5f);
        var tw = mi.CreateTween();
        tw.TweenMethod(Callable.From<float>(f => mi.SetInstanceShaderParameter("fade", f)), 0.5f, 0f, 0.6f);
        tw.TweenCallback(Callable.From(mi.QueueFree));
    }

    public static void MuzzleFlash(Node parent, Vector3 pos, Vector3 dir, Color c)
    {
        var p = Burst(parent, pos, 5, 0.12f, 6, 16, 0.5f,
            Ramp((0, new Color(1, 1, 1, 1)), (0.4f, new Color(c, 0.8f)), (1, new Color(c, 0))), new QuadMesh { Size = Vector2.One, Material = Glow }, 25f);
        p.Direction = dir;
        Glint(parent, pos, new Color(c.Lerp(Colors.White, 0.4f), 0.8f), 0.4f, 0.9f, 0.09f);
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

    public static void Explosion(Node parent, Vector3 pos, float size)
    {
        float s = Mathf.Max(1.5f, size);
        Glint(parent, pos, new Color(1, 0.92f, 0.8f, 1f), s * 0.6f, s * 2.4f, 0.25f);                            // white-hot core
        Burst(parent, pos, (int)(22 * s), 0.9f, 3 * s, 10 * s, 1.5f * s,                                          // fireball
            Ramp((0, new Color(1, 0.95f, 0.75f, 1)), (0.2f, new Color(1, 0.55f, 0.12f, 0.9f)), (0.6f, new Color(0.6f, 0.15f, 0.02f, 0.5f)), (1, new Color(0.2f, 0.03f, 0, 0))),
            new QuadMesh { Size = Vector2.One, Material = Glow }, 180f, Curve(0.6f, 1.2f));
        Sparks(parent, pos, (int)(14 * s), 12 * s, 30 * s, 0.9f, new Color(1f, 0.6f, 0.2f));
        Debris(parent, pos, (int)(4 * s), 3 * s, 10 * s, 3.0f, 0.5f + s * 0.15f);
        SmokePuff(parent, pos, (int)(10 * s), 3.2f, 3 * s, 1.6f * s, 0.6f);                                     // lingering smoke
        Shockwave(parent, pos, s * 9f, new Color(1f, 0.7f, 0.45f), 0.55f);
        Flash(parent, pos, new Color(1, 0.6f, 0.25f), 10, 45 * s, 0.7f);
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

    /// <summary>A plume on one nozzle: base on the nozzle, pointing aft (-X). Brightness and length are set per frame.</summary>
    public static MeshInstance3D Plume(Color c, float radius)
    {
        var mi = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 1f, BottomRadius = 0.25f, Height = 1f, RadialSegments = 10, Rings = 1, CapTop = false, CapBottom = false },
            MaterialOverride = new ShaderMaterial { Shader = PlumeShader }, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            RotationDegrees = new Vector3(0, 0, -90),
        };
        mi.SetInstanceShaderParameter("color", c.Lerp(Colors.White, 0.3f));
        mi.SetMeta("r", radius);
        return mi;
    }

    /// <summary>Sizes a plume for the current thrust (0..1.5, above 1 while boosting).</summary>
    public static void SetPlume(MeshInstance3D plume, Vector3 nozzle, float thrust)
    {
        float r = (float)plume.GetMeta("r");
        float len = r * (1.5f + 7f * thrust);
        plume.Scale = new Vector3(r * 0.95f, len, r * 0.95f);
        plume.Position = nozzle + new Vector3(-len / 2, 0, 0);
        plume.SetInstanceShaderParameter("power", 0.1f + 0.9f * Mathf.Clamp(thrust, 0f, 1.5f));
    }

    /// <summary>Faint exhaust wake left in space behind a ship.</summary>
    public static CpuParticles3D EngineTrail(Color c, float radius)
    {
        return new CpuParticles3D
        {
            Amount = 20, Lifetime = 0.5f, LocalCoords = false, Emitting = true,
            Direction = Vector3.Left, Spread = 4, Gravity = Vector3.Zero,
            InitialVelocityMin = 1, InitialVelocityMax = 2,
            ScaleAmountMin = radius * 0.3f, ScaleAmountMax = radius * 0.4f,
            ColorRamp = Ramp((0, new Color(c.Lerp(Colors.White, 0.2f), 0.25f)), (1, new Color(c, 0))),
            Mesh = new QuadMesh { Size = Vector2.One, Material = Glow },
            ScaleAmountCurve = Curve(1, 0.2f),
        };
    }
}
