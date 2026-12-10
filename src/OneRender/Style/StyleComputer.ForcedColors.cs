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
        if (!In(system, _r.Color))
        {
            _r.Color = SystemColors.CanvasText(dark, palette);
        }

        ColorValue text = _r.Color;
        if (!In(system, _r.BackgroundColor) && !_r.BackgroundColor.IsCurrentColor)
        {
            string bg = Is(text, "ButtonText", dark, palette) ? "ButtonFace"
                : Is(text, "FieldText", dark, palette) ? "Field"
                : Is(text, "HighlightText", dark, palette) ? "Highlight"
                : "Canvas";
            SystemColors.TryResolve(bg, dark, palette, out ColorValue c);
            _r.BackgroundColor = new ColorValue(c.R, c.G, c.B, _r.BackgroundColor.A);
        }

        _r.BorderTopColor = Forced(system, _r.BorderTopColor, text);
        _r.BorderRightColor = Forced(system, _r.BorderRightColor, text);
        _r.BorderBottomColor = Forced(system, _r.BorderBottomColor, text);
        _r.BorderLeftColor = Forced(system, _r.BorderLeftColor, text);
        _r.OutlineColor = Forced(system, _r.OutlineColor, text);
        _r.TextDecorationColor = Forced(system, _r.TextDecorationColor, text);
        _r.ColumnRuleColor = Forced(system, _r.ColumnRuleColor, text);
        if (!_r.CaretColorAuto)
        {
            _r.CaretColor = Forced(system, _r.CaretColor, text);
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

    private static ColorValue Forced(ColorValue[] system, ColorValue c, ColorValue text) => c.IsCurrentColor || In(system, c) ? c : text;
}
