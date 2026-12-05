using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

// CSS Viewport 1 §4 (the zoom property). The used value of every length is pre-multiplied by the element's effective zoom, the product of
// its own zoom and its ancestors'. The computed values this engine keeps are those scaled values: layout and paint read them as they
// are, and the computed-style serializer divides the zoom out again (CSS Viewport 1 §4.1). While a style is being computed, lengths
// are resolved against the unzoomed font and viewport and scaled once, in Px(); a length that is inherited is rescaled by the zoom the
// element adds to its parent's.
internal sealed partial class StyleComputer
{
    // The effective zoom is kept in this range so an extreme zoom cannot overflow layout units or collapse every length to nothing.
    internal const double MinEffectiveZoom = 1.0 / 1024;
    internal const double MaxEffectiveZoom = 1024;

    // zoom: normal | <number [0,inf]> | <percentage [0,inf]>. A zero (also 0%) is treated as 1, a web-compatibility quirk the specification
    // records. The computed value is the number, a percentage divided by 100.
    private static bool ParseZoom(ComponentValueList v, out double zoom)
    {
        zoom = 1;
        if (SinglePart(v, out ComponentValue only) && IsIdent(only))
        {
            return only.Raw.Equals("normal", StringComparison.OrdinalIgnoreCase);
        }

        if (!TypedProperties.TryParseZoom(v, out double z))
        {
            return false;
        }

        zoom = double.IsFinite(z) && z > 0 ? z : 1;
        return true;
    }

    /// <summary>Reads the element's own zoom, then derives its effective zoom and the rescaling of inherited lengths.</summary>
    private void ApplyZoom(bool hasParent)
    {
        double own = 1;
        ValueOrigin origin = _source.Get(PropertyId.Zoom, out ComponentValueList value);
        switch (origin)
        {
            case ValueOrigin.Specified:
                if (!ParseZoom(value, out own))
                {
                    own = 1;
                }

                break;
            case ValueOrigin.Inherit:
                own = hasParent ? _parent.Ext.OwnZoom : 1;
                break;
        }

        double parentZoom = hasParent ? _parent.Zoom : 1;
        double effective = Math.Clamp(parentZoom * own, MinEffectiveZoom, MaxEffectiveZoom);
        _zoom = effective;
        _zoomRatio = effective / parentZoom;
        _r.Ext.OwnZoom = own;
        _r.Ext.EffZoom = effective;
        if (!hasParent)
        {
            _r.FontSize *= effective;
        }
        else if (_zoomRatio != 1)
        {
            ScaleInherited(ref _r, _zoomRatio);
        }

        if (effective != 1)
        {
            // The initial "medium" widths of an outline and of gap rules are lengths too: a style given without a width gets them.
            _r.OutlineWidth *= effective;
            _r.ColumnRules = _r.ColumnRules.WithWidths(ScaledWidths(_r.ColumnRules.Widths, effective));
            _r.RowRules = _r.RowRules.WithWidths(ScaledWidths(_r.RowRules.Widths, effective));
        }
    }

    private static RuleList<double> ScaledWidths(RuleList<double> w, double f) => new(ScaledArray(w.Lead, f), ScaledArray(w.Auto, f), ScaledArray(w.Trail, f));

    private static double[] ScaledArray(double[] a, double f)
    {
        var r = new double[a.Length];
        for (int i = 0; i < r.Length; i++)
        {
            r[i] = a[i] * f;
        }

        return r;
    }

    // The inherited properties that carry a length. What a child inherits is the parent's computed (unzoomed) length, which its own zoom
    // then scales: the parent's scaled length times the ratio of the two effective zooms.
    private static void ScaleInherited(ref ComputedValues r, double f)
    {
        r.FontSize *= f;
        r.LineHeight = r.LineHeight.Scaled(f);
        r.TextIndent = r.TextIndent.Scaled(f);
        r.LetterSpacing = r.LetterSpacing.Scaled(f);
        r.WordSpacing = r.WordSpacing.Scaled(f);
        r.TabSize = r.TabSize.Scaled(f);
        r.TextUnderlineOffset = r.TextUnderlineOffset.Scaled(f);
        r.BorderSpacingH *= f;
        r.BorderSpacingV *= f;
        r.TextShadow = r.TextShadow.Scaled(f);
    }

    /// <summary>
    /// Scales the length fields of one property by <paramref name="f"/>: an initial value (a medium border, a 16px font) by the element's
    /// zoom, or a value copied from the parent by the zoom the element adds. Properties whose values are lists or shapes are not
    /// covered: only a builder-declared <c>inherit</c> or <c>initial</c> reaches them, and those carry no length that is not zero.
    /// </summary>
    private static void ScaleProperty(PropertyId id, ref ComputedValues d, double f)
    {
        switch (id)
        {
            case PropertyId.FontSize: d.FontSize *= f; break;
            case PropertyId.Top: d.Top = d.Top.Scaled(f); break;
            case PropertyId.Right: d.Right = d.Right.Scaled(f); break;
            case PropertyId.Bottom: d.Bottom = d.Bottom.Scaled(f); break;
            case PropertyId.Left: d.Left = d.Left.Scaled(f); break;
            case PropertyId.Width: d.Width = d.Width.Scaled(f); break;
            case PropertyId.Height: d.Height = d.Height.Scaled(f); break;
            case PropertyId.MinWidth: d.MinWidth = d.MinWidth.Scaled(f); break;
            case PropertyId.MinHeight: d.MinHeight = d.MinHeight.Scaled(f); break;
            case PropertyId.MaxWidth: d.MaxWidth = d.MaxWidth.Scaled(f); break;
            case PropertyId.MaxHeight: d.MaxHeight = d.MaxHeight.Scaled(f); break;
            case PropertyId.MarginTop: d.MarginTop = d.MarginTop.Scaled(f); break;
            case PropertyId.MarginRight: d.MarginRight = d.MarginRight.Scaled(f); break;
            case PropertyId.MarginBottom: d.MarginBottom = d.MarginBottom.Scaled(f); break;
            case PropertyId.MarginLeft: d.MarginLeft = d.MarginLeft.Scaled(f); break;
            case PropertyId.PaddingTop: d.PaddingTop = d.PaddingTop.Scaled(f); break;
            case PropertyId.PaddingRight: d.PaddingRight = d.PaddingRight.Scaled(f); break;
            case PropertyId.PaddingBottom: d.PaddingBottom = d.PaddingBottom.Scaled(f); break;
            case PropertyId.PaddingLeft: d.PaddingLeft = d.PaddingLeft.Scaled(f); break;
            case PropertyId.BorderTopLeftRadius: d.BorderTopLeftRadius = d.BorderTopLeftRadius.Scaled(f); break;
            case PropertyId.BorderTopRightRadius: d.BorderTopRightRadius = d.BorderTopRightRadius.Scaled(f); break;
            case PropertyId.BorderBottomRightRadius: d.BorderBottomRightRadius = d.BorderBottomRightRadius.Scaled(f); break;
            case PropertyId.BorderBottomLeftRadius: d.BorderBottomLeftRadius = d.BorderBottomLeftRadius.Scaled(f); break;
            case PropertyId.LineHeight: d.LineHeight = d.LineHeight.Scaled(f); break;
            case PropertyId.TextIndent: d.TextIndent = d.TextIndent.Scaled(f); break;
            case PropertyId.LetterSpacing: d.LetterSpacing = d.LetterSpacing.Scaled(f); break;
            case PropertyId.WordSpacing: d.WordSpacing = d.WordSpacing.Scaled(f); break;
            case PropertyId.TabSize: d.TabSize = d.TabSize.Scaled(f); break;
            case PropertyId.TextUnderlineOffset: d.TextUnderlineOffset = d.TextUnderlineOffset.Scaled(f); break;
            case PropertyId.TextShadow: d.TextShadow = d.TextShadow.Scaled(f); break;
            case PropertyId.BoxShadow: d.BoxShadow = d.BoxShadow.Scaled(f); break;
            case PropertyId.RowGap: d.RowGap = d.RowGap.Scaled(f); break;
            case PropertyId.ColumnGap: d.ColumnGap = d.ColumnGap.Scaled(f); break;
            case PropertyId.ColumnWidth: d.ColumnWidth = d.ColumnWidth.Scaled(f); break;
            case PropertyId.ColumnHeight: d.ColumnHeight = d.ColumnHeight.Scaled(f); break;
            case PropertyId.FlexBasis: d.FlexBasis = d.FlexBasis.Scaled(f); break;
            case PropertyId.OverflowClipMargin: d.OverflowClipMarginPx *= f; break;
            case PropertyId.Perspective: d.Perspective *= f; break;
            case PropertyId.OutlineWidth: d.OutlineWidth *= f; break;
            case PropertyId.ColumnRuleWidth: d.ColumnRules = d.ColumnRules.WithWidths(ScaledWidths(d.ColumnRules.Widths, f)); break;
            case PropertyId.RowRuleWidth: d.RowRules = d.RowRules.WithWidths(ScaledWidths(d.RowRules.Widths, f)); break;
            case PropertyId.OutlineOffset: d.OutlineOffset *= f; break;
            case PropertyId.BorderSpacing: d.BorderSpacingH *= f; d.BorderSpacingV *= f; break;
        }
    }
}
