using Godot;

namespace ExpandedFrontier.View;

/// <summary>Short-lived particle and light effects. CPU particles so they work on every renderer.</summary>
public static class Effects
{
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

    static CpuParticles3D Burst(Node parent, Vector3 pos, int amount, float lifetime, float speedMin, float speedMax,
                                float size, Gradient ramp, float spread = 180f)
    {
        var p = new CpuParticles3D
        {
            Amount = Mathf.Max(1, amount), Lifetime = lifetime, OneShot = true, Explosiveness = 1f,
            Direction = Vector3.Up, Spread = spread, Gravity = Vector3.Zero,
            InitialVelocityMin = speedMin, InitialVelocityMax = speedMax,
            DampingMin = speedMin * 0.6f, DampingMax = speedMax * 0.8f,
            ScaleAmountMin = size * 0.6f, ScaleAmountMax = size * 1.4f,
            ColorRamp = ramp,
            Mesh = new QuadMesh { Size = Vector2.One, Material = Assets.ParticleMaterial() },
            LocalCoords = false,
        };
        var curve = new Curve();
        curve.AddPoint(new Vector2(0, 1)); curve.AddPoint(new Vector2(1, 0.15f));
        p.ScaleAmountCurve = curve;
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
        var mi = new MeshInstance3D { Mesh = new SphereMesh { Radius = 1, Height = 2, RadialSegments = 12, Rings = 6 }, MaterialOverride = mat };
        parent.AddChild(mi);
        mi.GlobalPosition = pos;
        mi.Scale = Vector3.One * from;
        var tw = mi.CreateTween().SetParallel();
        tw.TweenProperty(mi, "scale", Vector3.One * to, time).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        tw.TweenProperty(mat, "albedo_color", new Color(c, 0), time);
        tw.Chain().TweenCallback(Callable.From(mi.QueueFree));
    }

    static void FreeLater(Node n, float seconds)
    {
        var t = n.GetTree().CreateTimer(seconds);
        t.Timeout += () => { if (GodotObject.IsInstanceValid(n)) n.QueueFree(); };
    }

    public static void Explosion(Node parent, Vector3 pos, float size)
    {
        float s = Mathf.Max(1.5f, size);
        Burst(parent, pos, (int)(30 * s), 1.1f, 4 * s, 14 * s, 1.6f * s,
            Ramp((0, new Color(1, 1, 0.8f, 1)), (0.25f, new Color(1, 0.6f, 0.15f, 0.9f)), (1, new Color(0.3f, 0.05f, 0, 0))));
        Burst(parent, pos, (int)(12 * s), 1.6f, 10 * s, 22 * s, 0.35f * s,
            Ramp((0, new Color(1, 0.9f, 0.6f, 1)), (1, new Color(0.5f, 0.3f, 0.2f, 0))));
        Sphere(parent, pos, new Color(1, 0.7f, 0.3f, 0.8f), s * 0.5f, s * 3.2f, 0.45f);
        Flash(parent, pos, new Color(1, 0.6f, 0.25f), 8, 40 * s, 0.6f);
    }

    public static void Hit(Node parent, Vector3 pos, bool shield)
    {
        if (shield)
        {
            Burst(parent, pos, 8, 0.35f, 3, 8, 0.7f, Ramp((0, new Color(0.5f, 0.85f, 1, 1)), (1, new Color(0.2f, 0.4f, 1, 0))));
            Sphere(parent, pos, new Color(0.35f, 0.7f, 1f, 0.5f), 0.3f, 1.6f, 0.25f);
        }
        else
            Burst(parent, pos, 10, 0.45f, 5, 14, 0.45f, Ramp((0, new Color(1, 0.9f, 0.5f, 1)), (1, new Color(1, 0.3f, 0, 0))));
    }

    public static void Warp(Node parent, Vector3 pos, float size)
    {
        Sphere(parent, pos, new Color(0.6f, 0.85f, 1f, 0.9f), size * 0.5f, size * 4f, 0.5f);
        Burst(parent, pos, 24, 0.6f, 6, 20, 0.6f, Ramp((0, new Color(0.8f, 0.95f, 1, 1)), (1, new Color(0.3f, 0.5f, 1, 0))));
        Flash(parent, pos, new Color(0.6f, 0.85f, 1f), 6, 50, 0.5f);
    }

    public static void Dock(Node parent, Vector3 pos)
    {
        Sphere(parent, pos, new Color(0.4f, 1f, 0.8f, 0.6f), 1f, 4f, 0.4f);
    }

    /// <summary>Engine exhaust trail parented to a ship.</summary>
    public static CpuParticles3D EngineTrail(Color c, float radius)
    {
        var p = new CpuParticles3D
        {
            Amount = 26, Lifetime = 0.45f, LocalCoords = false, Emitting = true,
            Direction = Vector3.Left, Spread = 6, Gravity = Vector3.Zero,
            InitialVelocityMin = 2, InitialVelocityMax = 4,
            ScaleAmountMin = radius * 0.45f, ScaleAmountMax = radius * 0.6f,
            ColorRamp = Ramp((0, new Color(c.Lerp(Colors.White, 0.25f), 0.55f)), (1, new Color(c, 0))),
            Mesh = new QuadMesh { Size = Vector2.One, Material = Assets.ParticleMaterial() },
        };
        var curve = new Curve();
        curve.AddPoint(new Vector2(0, 1)); curve.AddPoint(new Vector2(1, 0.1f));
        p.ScaleAmountCurve = curve;
        return p;
    }
}
