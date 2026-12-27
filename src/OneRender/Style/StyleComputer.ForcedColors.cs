using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

internal sealed partial class StyleComputer
{
    // CSS Color Adjust 1 §3.1 (forced colors mode, forced-color-adjust: auto): a color that is not a system color is replaced by one, and the
    // properties that would undo the host's palette compute to none or auto. Text takes CanvasText (or the control colors the user agent
    // style sheet already gave an element), a background the opposite system color of the text color with the author's own alpha, and borders,
    // outlines, carets, decorations and column rules the text color. currentcolor stays currentcolor, which then follows the forced text color.
    // forced-color-adjust: none leaves the element's own colors alone; preserve-parent-color does the same except that the text color stays the
    // parent's (already forced) color, so text stays readable on the forced background (§3.1). The property inherits, so a subtree opts out at once.
    // color-scheme still computes to `light dark` (the caller does it) because the scheme is the host's, not an author color.
    private void ApplyForcedColors(bool hasParent)
    {
        switch ((ForcedColorAdjustKind)_r.Ext.ForcedColorAdjust)
        {
            case ForcedColorAdjustKind.None:
                return;
            case ForcedColorAdjustKind.PreserveParentColor:
                if (hasParent)
                {
                    _r.Color = _parent.Color;
                }

                return;
        }

        bool dark = _r.DarkScheme;
        SystemColorPalette? palette = _env.Palette;
        ColorValue[] system = SystemColors.All(dark, palette);
        if (!Kept(system, PropertyId.Color, _r.Color))
        {
            _r.Color = SystemColors.CanvasText(dark, palette);
        }

        ColorValue text = _r.Color;
        if (!Kept(system, PropertyId.BackgroundColor, _r.BackgroundColor) && !_r.BackgroundColor.IsCurrentColor)
        {
            string bg = Is(text, "ButtonText", dark, palette) ? "ButtonFace"
                : Is(text, "FieldText", dark, palette) ? "Field"
                : Is(text, "HighlightText", dark, palette) ? "Highlight"
                : "Canvas";
            SystemColors.TryResolve(bg, dark, palette, out ColorValue c);
            _r.BackgroundColor = new ColorValue(c.R, c.G, c.B, _r.BackgroundColor.A);
        }

        _r.BorderTopColor = Forced(system, PropertyId.BorderTopColor, _r.BorderTopColor, text);
        _r.BorderRightColor = Forced(system, PropertyId.BorderRightColor, _r.BorderRightColor, text);
        _r.BorderBottomColor = Forced(system, PropertyId.BorderBottomColor, _r.BorderBottomColor, text);
        _r.BorderLeftColor = Forced(system, PropertyId.BorderLeftColor, _r.BorderLeftColor, text);
        _r.OutlineColor = Forced(system, PropertyId.OutlineColor, _r.OutlineColor, text);
        _r.TextDecorationColor = Forced(system, PropertyId.TextDecorationColor, _r.TextDecorationColor, text);
        _r.Ext.EmphasisColor = Forced(system, PropertyId.TextEmphasisColor, _r.Ext.EmphasisColor, text);
        _r.ColumnRules = _r.ColumnRules.WithColors(new RuleList<ColorValue>([Forced(system, PropertyId.ColumnRuleColor, _r.ColumnRuleColor, text)], [], []));
        if (!_r.CaretColorAuto)
        {
            _r.CaretColor = Forced(system, PropertyId.CaretColor, _r.CaretColor, text);
        }

        _r.ScrollbarColorAuto = true;
        _r.AccentColorAuto = true;
        _r.BoxShadow = ShadowList.None;
        _r.TextShadow = ShadowList.None;
        _r.ColorScheme = ColorSchemes.Light | ColorSchemes.Dark;

        // background-image computes to none unless the value contains a url(): gradients go, pictures stay.
        BackgroundSpec bgSpec = _r.Background;
        ImageSpec[] images = bgSpec.Images;
        ImageSpec[]? replaced = null;
        for (int i = 0; i < images.Length; i++)
        {
            if (images[i].Kind is not (ImageSourceKind.None or ImageSourceKind.Url))
            {
                replaced ??= (ImageSpec[])images.Clone();
                replaced[i] = ImageSpec.None;
            }
        }

        if (replaced is not null)
        {
            _r.Background = new BackgroundSpec(replaced, bgSpec.Repeats, bgSpec.PositionsX, bgSpec.PositionsY, bgSpec.Sizes, bgSpec.Origins, bgSpec.Clips, bgSpec.Attachments);
        }
    }

    private static bool In(ColorValue[] system, ColorValue c)
    {
        foreach (ColorValue s in system)
        {
            if (s.Equals(c))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Is(ColorValue c, string name, bool dark, SystemColorPalette? palette) =>
        SystemColors.TryResolve(name, dark, palette, out ColorValue s) && s.Equals(c);

    // A color survives forced colors when it is currentcolor (which then follows the forced text color), or when the winning declaration wrote a system
    // color keyword (§3.1: the author's own system colors are the host's palette already, whatever property they are on and however important). A
    // color the cascade passed on (inherit, initial, unset, nothing declared) is already forced where it came from, so it is kept when it is one of the
    // palette's. Anything else the author or the style sheet wrote as an ordinary value is replaced, even when it happens to equal a palette color.
    // A source that cannot say how a value was written (the builder front end) is judged by the computed value alone.
    private bool Kept(ColorValue[] system, PropertyId id, ColorValue c)
    {
        if (c.IsCurrentColor)
        {
            return true;
        }

        SpecifiedKind kind = _source.GetSpecified(id).Kind;
        return kind == SpecifiedKind.SystemColor || (kind != SpecifiedKind.Value && In(system, c));
    }

    private ColorValue Forced(ColorValue[] system, PropertyId id, ColorValue c, ColorValue text) => Kept(system, id, c) ? c : text;
}
