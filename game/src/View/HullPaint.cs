using System.Collections.Generic;
using ExpandedFrontier.Sim;
using Godot;

namespace ExpandedFrontier.View;

/// <summary>
/// "Detailed low-poly" surfaces (GDD §14.3): one shader paints panel seams, plate tones, grime, chipped paint,
/// hazard stripes and stencilled registry numbers onto the script-generated models, in model space (no textures to author).
/// </summary>
public static class HullPaint
{
    /// <summary>A paint scheme: two plate tones, an accent, how worn it is and how big its panels are.</summary>
    public sealed record Livery(Color Paint, Color Paint2, Color Accent, float Wear, float Panel = 1.0f, bool Hazard = false, string Prefix = null);

    // Faction design language (GDD §14.3).
    public static readonly Livery Player = new(new Color(0.6f, 0.59f, 0.53f), new Color(0.47f, 0.47f, 0.43f), new Color(0.16f, 0.5f, 0.7f), 0.45f, Prefix: "EF-");
    public static readonly Livery Trader = new(new Color(0.36f, 0.39f, 0.23f), new Color(0.6f, 0.54f, 0.38f), new Color(0.95f, 0.68f, 0.1f), 0.65f, Hazard: true, Prefix: "TR-");
    public static readonly Livery Patrol = new(new Color(0.86f, 0.87f, 0.87f), new Color(0.72f, 0.74f, 0.76f), new Color(0.95f, 0.4f, 0.1f), 0.18f, Prefix: "PV-");
    // Bounty hunters: independent gunmetal-blue hulls with yellow accents, kept in better repair than pirates.
    public static readonly Livery Hunter = new(new Color(0.24f, 0.29f, 0.34f), new Color(0.33f, 0.36f, 0.38f), new Color(0.95f, 0.8f, 0.15f), 0.5f, Prefix: "BH-");
    public static readonly Livery Pirate = new(new Color(0.15f, 0.16f, 0.17f), new Color(0.3f, 0.2f, 0.14f), new Color(0.72f, 0.09f, 0.07f), 0.9f);
    public static readonly Livery Station = new(new Color(0.7f, 0.71f, 0.72f), new Color(0.63f, 0.65f, 0.68f), Colors.White, 0.3f, Panel: 2.2f);
    public static readonly Livery Den = new(new Color(0.2f, 0.19f, 0.18f), new Color(0.33f, 0.22f, 0.15f), Colors.White, 0.95f, Panel: 2.0f);
    public static readonly Livery Gate = new(new Color(0.5f, 0.51f, 0.53f), new Color(0.38f, 0.39f, 0.42f), Colors.White, 0.4f, Panel: 2.4f, Hazard: true);

    public static Livery For(Faction f, bool self) => f switch
    {
        Faction.Player => Player,
        Faction.Trader => Trader,
        Faction.Pirate => Pirate,
        Faction.Hunter => Hunter,
        _ => Patrol,
    };

    // Where a hull's registry is stencilled: a rectangle on a top deck in model space (x along the hull, z across it),
    // plus the lowest deck height that may carry it. Small fighters carry none.
    static readonly Dictionary<string, (Vector4 rect, float minY)> Registry = new()
    {
        ["mule"] = (new Vector4(0.25f, -1.25f, 1.3f, 0.36f), 0.5f),
        ["lancer"] = (new Vector4(-1.7f, 1.12f, 1.75f, 0.36f), 0.05f),
        ["corsair"] = (new Vector4(-2.25f, -0.2f, 2.3f, 0.4f), 0.9f),
    };

    /// <summary>Paints a ship model. Engine glow keeps the faction colour so ships still read at a glance.</summary>
    public static void Ship(Node3D model, string hullModel, Faction faction, bool self, int shipId, Color glow)
    {
        var l = For(faction, self);
        float seed = shipId * 7.31f % 97f;
        var hull = Make(l, 0, seed);
        if (l.Prefix != null && Registry.TryGetValue(hullModel, out var reg))
        {
            string text = l.Prefix + (100 + shipId * 37 % 900);
            hull.SetShaderParameter("reg_rect", reg.rect);
            hull.SetShaderParameter("reg_min_y", reg.minY);
            hull.SetShaderParameter("reg", Encode(text));
            hull.SetShaderParameter("reg_len", text.Length);
            hull.SetShaderParameter("stencil_col", l.Paint.Luminance > 0.45f ? new Color(0.07f, 0.07f, 0.08f) : new Color(0.86f, 0.83f, 0.72f));
        }
        Assets.Recolor(model, new()
        {
            ["Hull"] = hull,
            ["Accent"] = Make(l, l.Hazard ? 2 : 1, seed),
            ["Dark"] = Dark(l.Wear),
            ["Glow"] = Assets.Glow(glow.Lerp(Colors.White, 0.35f), 3f),
        });
    }

    /// <summary>Paints a station, den or gate; the accent carries security or faction colour.</summary>
    public static void Structure(Node3D model, Livery l, Color accent)
    {
        var a = Make(l with { Accent = accent }, l.Hazard ? 2 : 1, 3.7f);
        Assets.Recolor(model, new() { ["Hull"] = Make(l, 0, 1.3f), ["Accent"] = a, ["Dark"] = Dark(l.Wear), ["Rock"] = Rock });
    }

    static readonly Dictionary<float, StandardMaterial3D> DarkMats = new();
    static StandardMaterial3D Dark(float wear)
    {
        if (DarkMats.TryGetValue(wear, out var m)) return m;
        m = new StandardMaterial3D { AlbedoColor = new Color(0.09f, 0.1f, 0.11f), Metallic = 0.6f, Roughness = 0.45f + wear * 0.3f };
        DarkMats[wear] = m;
        return m;
    }

    static ShaderMaterial Make(Livery l, int style, float seed)
    {
        var m = new ShaderMaterial { Shader = HullShader };
        m.SetShaderParameter("paint", l.Paint);
        m.SetShaderParameter("paint2", l.Paint2);
        m.SetShaderParameter("accent", l.Accent);
        m.SetShaderParameter("wear", l.Wear);
        m.SetShaderParameter("panel", l.Panel);
        m.SetShaderParameter("style", style);
        m.SetShaderParameter("seed", seed);
        m.SetShaderParameter("glyphs", Glyphs);
        return m;
    }

    static ShaderMaterial _rock;
    /// <summary>Cold grey-brown rock with mottling and darker crevices.</summary>
    public static ShaderMaterial Rock => _rock ??= new ShaderMaterial { Shader = new Shader { Code = Noise + @"
void vertex() { P = VERTEX; }
void fragment() {
    float n = fbm(P * 3.5);
    float d = fbm(P * 12.0 + 3.0);
    vec3 col = mix(vec3(0.07, 0.065, 0.06), vec3(0.2, 0.185, 0.165), n);
    col *= 0.6 + 0.6 * d;
    col = mix(col, vec3(0.26, 0.27, 0.29), smoothstep(0.66, 0.74, fbm(P * 5.0 + 9.0)) * 0.6);
    ALBEDO = col;
    ROUGHNESS = 0.95;
}" } };

    // ------------------------------------------------------------------ Shader

    const string Noise = @"
shader_type spatial;
varying vec3 P;
varying vec3 N;
float hash(vec3 p) { p = fract(p * 0.3183099 + 0.1); p *= 17.0; return fract(p.x * p.y * p.z * (p.x + p.y + p.z)); }
float noise(vec3 x) {
    vec3 i = floor(x); vec3 f = fract(x); f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(hash(i), hash(i + vec3(1,0,0)), f.x), mix(hash(i + vec3(0,1,0)), hash(i + vec3(1,1,0)), f.x), f.y),
               mix(mix(hash(i + vec3(0,0,1)), hash(i + vec3(1,0,1)), f.x), mix(hash(i + vec3(0,1,1)), hash(i + vec3(1,1,1)), f.x), f.y), f.z);
}
float fbm(vec3 p) { float v = 0.0; float a = 0.5; for (int i = 0; i < 4; i++) { v += a * noise(p); p *= 2.07; a *= 0.5; } return v; }
";

    static Shader _hull;
    static Shader HullShader => _hull ??= new Shader { Code = Noise + $@"
uniform vec3 paint : source_color;
uniform vec3 paint2 : source_color;
uniform vec3 accent : source_color;
uniform vec3 stencil_col : source_color = vec3(0.07);
uniform float wear = 0.5;
uniform float panel = 0.55;
uniform int style = 0;          // 0 hull plates, 1 accent paint, 2 hazard stripes
uniform float seed = 0.0;
uniform sampler2D glyphs : filter_linear, repeat_disable;
uniform vec4 reg_rect = vec4(0.0);
uniform float reg_min_y = 0.0;
uniform int reg[10];
uniform int reg_len = 0;
const float GLYPHS = {GlyphSet.Length}.0;

void vertex() {{ P = VERTEX; N = NORMAL; }}

void fragment() {{
    vec3 an = abs(N);
    vec2 uv; float axis;
    if (an.y >= an.x && an.y >= an.z) {{ uv = P.xz; axis = 1.0; }}
    else if (an.x >= an.z) {{ uv = P.zy; axis = 2.0; }}
    else {{ uv = P.xy; axis = 3.0; }}

    // Plates: rectangular, rows offset like brickwork, seams a fixed width in world units.
    vec2 g = uv / vec2(panel, panel * 0.62);
    float row = floor(g.y);
    g.x += hash(vec3(row, axis, seed)) * 0.9;
    vec2 cell = floor(g); vec2 f = fract(g);
    float h0 = hash(vec3(cell, axis + seed + 5.0));
    // Some neighbouring plates share a seamless run, which breaks up the brickwork look.
    float vx = h0 < 0.45 ? 1.0 : min(f.x, 1.0 - f.x) * panel;
    float dist = min(vx, min(f.y, 1.0 - f.y) * panel * 0.62);
    // Fine detail fades out once it is smaller than a pixel or two, so small ships read cleanly at gameplay zoom.
    float fw = length(fwidth(P));
    float detail = 1.0 - smoothstep(0.025, 0.07, fw);
    float aa = fwidth(dist) + 0.004;
    float seam = (1.0 - smoothstep(0.02, 0.02 + aa, dist)) * detail;
    float h = hash(vec3(cell, axis + seed));

    vec3 base = paint;
    if (style == 0) base = mix(paint, paint2, step(0.8, h)) * (0.96 + 0.06 * hash(vec3(cell + 3.1, axis)));
    else if (style == 1) base = accent * (0.95 + 0.08 * h);
    else {{
        float s = step(0.5, fract((P.x + P.z + P.y) * 1.6));
        base = mix(vec3(0.05, 0.05, 0.05), accent, s);
    }}

    // Grime collects low and in seams; paint chips show bare metal at the plate edges.
    float gn = fbm(P * 1.4 + seed);
    float grime = wear * smoothstep(0.42, 0.85, gn) + wear * 0.35 * clamp(-N.y, 0.0, 1.0);
    float chipsN = noise(P * 14.0 + seed);
    float edge = 1.0 - smoothstep(0.0, 0.06, dist);
    float chips = smoothstep(0.8 - wear * 0.25 - edge * 0.25, 0.86 - wear * 0.25 - edge * 0.25, chipsN) * wear * detail;

    vec3 col = base;
    col = mix(col, col * vec3(0.42, 0.38, 0.31), grime * 0.75);
    col *= 1.0 - seam * 0.35;

    // Stencilled registry on the top deck, worn like the paint around it.
    if (reg_len > 0 && N.y > 0.6 && P.y > reg_min_y) {{
        vec2 l = vec2((P.x - reg_rect.x) / reg_rect.z, (P.z - reg_rect.y) / reg_rect.w);
        if (l.x >= 0.0 && l.x < 1.0 && l.y >= 0.0 && l.y < 1.0) {{
            float fi = l.x * float(reg_len);
            int i = clamp(int(fi), 0, 9);
            float a = texture(glyphs, vec2((float(reg[i]) + fract(fi)) / GLYPHS, l.y)).r;
            col = mix(col, stencil_col, a * (1.0 - 0.55 * smoothstep(0.5, 0.8, gn) * wear));
        }}
    }}

    col = mix(col, vec3(0.55, 0.56, 0.58), chips * 0.7);
    ALBEDO = col;
    METALLIC = mix(0.25, 0.85, chips);
    ROUGHNESS = clamp(0.5 + grime * 0.35 + seam * 0.2 - chips * 0.25, 0.15, 1.0);
}}" };

    // ------------------------------------------------------------------ Stencil font (5x7, built in code)

    const string GlyphSet = "0123456789-ACEFPRTVX";
    static readonly string[] GlyphRows =
    {
        " ### |#   #|#  ##|# # #|##  #|#   #| ### ",
        "  #  | ##  |  #  |  #  |  #  |  #  | ### ",
        " ### |#   #|    #|   # |  #  | #   |#####",
        "#### |    #|    #| ### |    #|    #|#### ",
        "   # |  ## | # # |#  # |#####|   # |   # ",
        "#####|#    |#### |    #|    #|#   #| ### ",
        " ### |#    |#    |#### |#   #|#   #| ### ",
        "#####|    #|   # |  #  | #   | #   | #   ",
        " ### |#   #|#   #| ### |#   #|#   #| ### ",
        " ### |#   #|#   #| ####|    #|    #| ### ",
        "     |     |     |#####|     |     |     ",
        " ### |#   #|#   #|#####|#   #|#   #|#   #",
        " ### |#   #|#    |#    |#    |#   #| ### ",
        "#####|#    |#    |#### |#    |#    |#####",
        "#####|#    |#    |#### |#    |#    |#    ",
        "#### |#   #|#   #|#### |#    |#    |#    ",
        "#### |#   #|#   #|#### |# #  |#  # |#   #",
        "#####|  #  |  #  |  #  |  #  |  #  |  #  ",
        "#   #|#   #|#   #|#   #|#   #| # # |  #  ",
        "#   #|#   #| # # |  #  | # # |#   #|#   #",
    };

    static int[] Encode(string text)
    {
        var codes = new int[10];
        for (int i = 0; i < codes.Length; i++)
            codes[i] = i < text.Length ? Mathf.Max(0, GlyphSet.IndexOf(text[i])) : 0;
        return codes;
    }

    static ImageTexture _glyphs;
    /// <summary>One row of glyph cells (7x9 px each incl. padding), scaled up so linear filtering gives clean edges.</summary>
    static ImageTexture Glyphs
    {
        get
        {
            if (_glyphs != null) return _glyphs;
            const int cw = 7, ch = 9, up = 6;
            var img = Image.CreateEmpty(cw * GlyphSet.Length * up, ch * up, false, Image.Format.L8);
            for (int gi = 0; gi < GlyphSet.Length; gi++)
            {
                var rows = GlyphRows[gi].Split('|');
                for (int r = 0; r < 7; r++)
                    for (int c = 0; c < 5; c++)
                    {
                        if (rows[r][c] != '#') continue;
                        int x0 = (gi * cw + 1 + c) * up, y0 = (1 + r) * up;
                        img.FillRect(new Rect2I(x0, y0, up, up), Colors.White);
                    }
            }
            _glyphs = ImageTexture.CreateFromImage(img);
            return _glyphs;
        }
    }
}
