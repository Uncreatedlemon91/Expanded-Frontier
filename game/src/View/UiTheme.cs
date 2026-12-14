using Godot;

namespace ExpandedFrontier.View;

/// <summary>Thin-line military UI (GDD §14.3): dark translucent cut-corner panels, hairline cyan accents, monospace numbers.</summary>
public static class UiTheme
{
    public static readonly Color Bg = new(0.035f, 0.05f, 0.08f, 0.9f);
    public static readonly Color BgSolid = new(0.03f, 0.04f, 0.065f, 0.97f);
    public static readonly Color Accent = new(0.3f, 0.75f, 1f);
    public static readonly Color Text = new(0.86f, 0.9f, 0.96f);
    public static readonly Color Dim = new(0.55f, 0.62f, 0.72f);
    public static readonly Color Good = new(0.4f, 0.95f, 0.55f);
    public static readonly Color Bad = new(1f, 0.4f, 0.35f);
    public static readonly Color Warn = new(1f, 0.8f, 0.3f);

    /// <summary>IFF colours for the HUD: cyan for us and other captains, amber for neutrals, red for hostiles.</summary>
    public static readonly Color Friendly = new(0.3f, 0.85f, 1f);
    public static readonly Color Neutral = new(1f, 0.72f, 0.25f);
    public static readonly Color Hostile = new(1f, 0.3f, 0.25f);

    static Font _mono, _monoBold;
    public static Font Mono => _mono ??= GD.Load<FontFile>("res://assets/fonts/JetBrainsMono-Regular.ttf");
    public static Font MonoBold => _monoBold ??= GD.Load<FontFile>("res://assets/fonts/JetBrainsMono-Bold.ttf");

    /// <summary>A panel with chamfered (cut) corners: a corner radius drawn with a single segment.</summary>
    public static StyleBoxFlat Box(Color bg, Color border, int borderWidth = 1, int radius = 7, int pad = 10)
    {
        var s = new StyleBoxFlat { BgColor = bg, BorderColor = border, CornerDetail = 1, AntiAliasing = true };
        s.SetBorderWidthAll(borderWidth);
        s.SetCornerRadiusAll(radius);
        s.SetContentMarginAll(pad);
        return s;
    }

    public static Theme Build()
    {
        var t = new Theme { DefaultFontSize = 16 };
        t.SetStylebox("panel", "Panel", Box(Bg, new Color(Accent, 0.35f)));
        t.SetStylebox("panel", "PanelContainer", Box(Bg, new Color(Accent, 0.35f)));

        t.SetStylebox("normal", "Button", Box(new Color(0.08f, 0.12f, 0.18f, 0.95f), new Color(Accent, 0.35f), pad: 8));
        t.SetStylebox("hover", "Button", Box(new Color(0.12f, 0.2f, 0.3f, 0.95f), new Color(Accent, 0.8f), pad: 8));
        t.SetStylebox("pressed", "Button", Box(new Color(0.18f, 0.35f, 0.5f, 0.95f), Accent, pad: 8));
        t.SetStylebox("focus", "Button", Box(new Color(0, 0, 0, 0), Accent, 2, pad: 8));
        t.SetStylebox("disabled", "Button", Box(new Color(0.06f, 0.07f, 0.09f, 0.8f), new Color(0.3f, 0.3f, 0.35f, 0.4f), pad: 8));
        t.SetColor("font_color", "Button", Text);
        t.SetColor("font_hover_color", "Button", Colors.White);
        t.SetColor("font_disabled_color", "Button", new Color(0.45f, 0.48f, 0.52f));

        t.SetStylebox("normal", "LineEdit", Box(new Color(0.02f, 0.03f, 0.05f, 0.95f), new Color(Accent, 0.4f), pad: 8));
        t.SetStylebox("focus", "LineEdit", Box(new Color(0, 0, 0, 0), Accent, 2, pad: 8));
        t.SetColor("font_color", "LineEdit", Text);

        t.SetColor("font_color", "Label", Text);

        t.SetStylebox("panel", "TabContainer", Box(BgSolid, new Color(Accent, 0.3f), pad: 12));
        t.SetStylebox("tab_selected", "TabContainer", Box(new Color(0.12f, 0.22f, 0.32f, 1f), Accent, pad: 10));
        t.SetStylebox("tab_unselected", "TabContainer", Box(new Color(0.05f, 0.07f, 0.1f, 1f), new Color(Accent, 0.25f), pad: 10));
        t.SetStylebox("tab_hovered", "TabContainer", Box(new Color(0.09f, 0.15f, 0.22f, 1f), new Color(Accent, 0.6f), pad: 10));
        t.SetColor("font_selected_color", "TabContainer", Colors.White);
        t.SetColor("font_unselected_color", "TabContainer", Dim);

        t.SetStylebox("panel", "ItemList", Box(new Color(0.02f, 0.03f, 0.05f, 0.9f), new Color(Accent, 0.25f)));
        return t;
    }

    /// <summary>Anchor a control to a point of its parent (0..1) and place it with absolute offsets from there.</summary>
    public static T Anchor<T>(T c, float ax, float ay, float x, float y, float w, float h) where T : Control
    {
        c.AnchorLeft = ax; c.AnchorRight = ax; c.AnchorTop = ay; c.AnchorBottom = ay;
        c.OffsetLeft = x; c.OffsetTop = y; c.OffsetRight = x + w; c.OffsetBottom = y + h;
        return c;
    }

    /// <summary>Stretch a control over its whole parent, inset by a margin.</summary>
    public static T Fill<T>(T c, float left = 0, float top = 0, float right = 0, float bottom = 0) where T : Control
    {
        c.AnchorLeft = 0; c.AnchorTop = 0; c.AnchorRight = 1; c.AnchorBottom = 1;
        c.OffsetLeft = left; c.OffsetTop = top; c.OffsetRight = -right; c.OffsetBottom = -bottom;
        return c;
    }

    public static Label Label(string text, int size = 16, Color? color = null, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var l = new Label { Text = text, HorizontalAlignment = align };
        l.AddThemeFontSizeOverride("font_size", size);
        if (color != null) l.AddThemeColorOverride("font_color", color.Value);
        return l;
    }

    public static Button Button(string text, System.Action onPress, int minWidth = 0)
    {
        var b = new Button { Text = text, CustomMinimumSize = new Vector2(minWidth, 0) };
        b.Pressed += () => { AudioManager.Instance?.PlayUi("ui_click", -10); onPress(); };
        b.MouseEntered += () => AudioManager.Instance?.PlayUi("ui_hover", -22);
        return b;
    }
}
