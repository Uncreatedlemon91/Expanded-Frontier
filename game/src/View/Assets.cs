using System.Collections.Generic;
using ExpandedFrontier.Sim;
using Godot;

namespace ExpandedFrontier.View;

/// <summary>Loads Blender-made models and shares materials. Sim coordinates (x, y) map to Godot (x, 0, y).</summary>
public static class Assets
{
    static readonly Dictionary<string, PackedScene> Scenes = new();
    static readonly Dictionary<string, Material> Mats = new();

    public static readonly Color PlayerSelf = new(0.25f, 0.85f, 1f);
    public static readonly Color PlayerOther = new(0.35f, 1f, 0.5f);
    public static readonly Color Trader = new(1f, 0.75f, 0.25f);
    public static readonly Color Pirate = new(1f, 0.25f, 0.2f);
    public static readonly Color Patrol = new(0.55f, 0.65f, 1f);

    public static Color FactionColor(Faction f, bool self) => f switch
    {
        Faction.Player => self ? PlayerSelf : PlayerOther,
        Faction.Trader => Trader,
        Faction.Pirate => Pirate,
        _ => Patrol,
    };

    public static Color SecurityColor(Security s) => s switch
    {
        Security.Core => new Color(0.4f, 0.8f, 1f),
        Security.Border => new Color(1f, 0.8f, 0.35f),
        _ => new Color(1f, 0.35f, 0.3f),
    };

    public static Vector3 To3(System.Numerics.Vector2 v, float y = 0) => new(v.X, y, v.Y);
    public static System.Numerics.Vector2 To2(Vector3 v) => new(v.X, v.Z);
    public static Color Rgb(uint c) => new(((c >> 16) & 255) / 255f, ((c >> 8) & 255) / 255f, (c & 255) / 255f);

    public static Node3D Model(string name)
    {
        if (!Scenes.TryGetValue(name, out var scene))
        {
            scene = GD.Load<PackedScene>($"res://assets/models/{name}.glb");
            Scenes[name] = scene;
        }
        return scene.Instantiate<Node3D>();
    }

    /// <summary>Replaces materials by name: "Accent" becomes the faction colour, others as given.</summary>
    public static void Recolor(Node node, Dictionary<string, Material> byName)
    {
        if (node is MeshInstance3D mi && mi.Mesh != null)
        {
            for (int i = 0; i < mi.Mesh.GetSurfaceCount(); i++)
            {
                var mat = mi.Mesh.SurfaceGetMaterial(i);
                if (mat != null && byName.TryGetValue(mat.ResourceName, out var repl)) mi.SetSurfaceOverrideMaterial(i, repl);
            }
        }
        foreach (var c in node.GetChildren()) Recolor(c, byName);
    }

    public static Node3D ShipModel(string model, Color accent)
    {
        var m = Model(model);
        var map = new Dictionary<string, Material>
        {
            ["Accent"] = Solid(accent, 0.25f),
            ["Glow"] = Glow(accent.Lerp(Colors.White, 0.35f), 3f),
        };
        Recolor(m, map);
        return m;
    }

    public static StandardMaterial3D Solid(Color c, float emission = 0f, float roughness = 0.5f)
    {
        string key = $"solid{c.ToHtml()}{emission}{roughness}";
        if (Mats.TryGetValue(key, out var m)) return (StandardMaterial3D)m;
        var s = new StandardMaterial3D { AlbedoColor = c, Roughness = roughness, Metallic = 0.3f };
        if (emission > 0) { s.EmissionEnabled = true; s.Emission = c; s.EmissionEnergyMultiplier = emission; }
        Mats[key] = s;
        return s;
    }

    public static StandardMaterial3D Glow(Color c, float energy = 2f)
    {
        string key = $"glow{c.ToHtml()}{energy}";
        if (Mats.TryGetValue(key, out var m)) return (StandardMaterial3D)m;
        var s = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = c * energy,
        };
        Mats[key] = s;
        return s;
    }

    /// <summary>Additive, unshaded, vertex-coloured billboard material for particles.</summary>
    public static StandardMaterial3D ParticleMaterial()
    {
        if (Mats.TryGetValue("particle", out var m)) return (StandardMaterial3D)m;
        var s = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            BillboardKeepScale = true,
            NoDepthTest = false,
        };
        Mats["particle"] = s;
        return s;
    }

    public static Color WeaponColor(byte kind)
    {
        if (kind >= Defs.Modules.Length) return Colors.White;
        var m = Defs.Modules[kind];
        return m.Id switch
        {
            "pulse_laser" => new Color(0.3f, 0.9f, 1f),
            "heavy_laser" => new Color(0.5f, 0.6f, 1f),
            "beam_turret" => new Color(0.6f, 0.95f, 1f),
            "autocannon" or "point_turret" => new Color(1f, 0.85f, 0.4f),
            "railgun" => new Color(0.85f, 1f, 0.9f),
            "missile_rack" => new Color(1f, 0.5f, 0.2f),
            _ => Colors.White,
        };
    }
}
