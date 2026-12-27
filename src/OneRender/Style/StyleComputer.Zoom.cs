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

    // The mask list a property of the mask shorthand family copied from the parent: only that property's part is rescaled.
    private static MaskSpec ScaledMask(MaskSpec m, double f, int part)
    {
        MaskSpec c = m.Copy();
        switch (part)
        {
            case 0: c.Images = BackgroundSpec.MapAll(m.Images, f, static (i, k) => i.Scaled(k)); break;
            case 1:
                c.PositionsX = BackgroundSpec.MapAll(m.PositionsX, f, static (a, k) => a.Scaled(k));
                c.PositionsY = BackgroundSpec.MapAll(m.PositionsY, f, static (a, k) => a.Scaled(k));
                break;
            default: c.Sizes = BackgroundSpec.MapAll(m.Sizes, f, static (z, k) => z.Scaled(k)); break;
        }

        return c;
    }

    private static RuleInset Scaled(RuleInset i, double f) => i with { Px = i.Px * f };

    private static RuleList<double> ScaledWidths(RuleList<double> w, double f) => new(ScaledArray(w.Lead, f), ScaledArray(w.Auto, f), ScaledArray(w.Trail, f), w.Runs);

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
            case PropertyId.PerspectiveOrigin: d.PerspectiveOrigin = d.PerspectiveOrigin.Scaled(f); break;
            case PropertyId.TransformOrigin: d.TransformOrigin = d.TransformOrigin.Scaled(f); d.TransformOriginZ *= f; break;
            case PropertyId.Transform: d.Transform = d.Transform.Scaled(f); break;
            case PropertyId.Translate: d.Translate = d.Translate.Scaled(f); break;
            case PropertyId.Filter: d.Filter = d.Filter.Scaled(f); break;
            case PropertyId.BackdropFilter: d.BackdropFilter = d.BackdropFilter.Scaled(f); break;
            case PropertyId.ClipPath: d.ClipPath = d.ClipPath.Scaled(f); break;
            case PropertyId.Clip: d.ClipRect = d.ClipRect?.Scaled(f); break;
            case PropertyId.OffsetPath: d.OffsetPath = d.OffsetPath.Scaled(f); break;
            case PropertyId.OffsetDistance: d.OffsetDistance = d.OffsetDistance.Scaled(f); break;
            case PropertyId.OffsetPosition: d.OffsetPosition = new OffsetPositionSpec(d.OffsetPosition.Kind, d.OffsetPosition.Position.Scaled(f)); break;
            case PropertyId.OffsetAnchor: d.OffsetAnchor = new OffsetAnchorSpec(d.OffsetAnchor.IsAuto, d.OffsetAnchor.Position.Scaled(f)); break;
            case PropertyId.ObjectPosition: d.ObjectPosition = d.ObjectPosition.Scaled(f); break;
            case PropertyId.ObjectViewBox: d.ObjectViewBox = d.ObjectViewBox.Scaled(f); break;
            case PropertyId.VerticalAlign:
            case PropertyId.BaselineShift: d.VerticalAlignOffset = d.VerticalAlignOffset.Scaled(f); break;
            case PropertyId.BackgroundImage: d.Background = d.Background.With(images: BackgroundSpec.MapAll(d.Background.Images, f, static (i, k) => i.Scaled(k))); break;
            case PropertyId.BackgroundPositionX: d.Background = d.Background.With(positionsX: BackgroundSpec.MapAll(d.Background.PositionsX, f, static (a, k) => a.Scaled(k))); break;
            case PropertyId.BackgroundPositionY: d.Background = d.Background.With(positionsY: BackgroundSpec.MapAll(d.Background.PositionsY, f, static (a, k) => a.Scaled(k))); break;
            case PropertyId.BackgroundSize: d.Background = d.Background.With(sizes: BackgroundSpec.MapAll(d.Background.Sizes, f, static (z, k) => z.Scaled(k))); break;
            case PropertyId.BorderImageSource: d.BorderImage = d.BorderImage.With(source: d.BorderImage.Source.Scaled(f)); break;
            case PropertyId.BorderImageWidth: d.BorderImage = d.BorderImage.With(width: ClipPathSpec.ScaleAll(d.BorderImage.Width, f)); break;
            case PropertyId.BorderImageOutset: d.BorderImage = d.BorderImage.With(outset: ClipPathSpec.ScaleAll(d.BorderImage.Outset, f)); break;
            case PropertyId.MaskImage: d.Mask = ScaledMask(d.Mask, f, 0); break;
            case PropertyId.MaskPosition: d.Mask = ScaledMask(d.Mask, f, 1); break;
            case PropertyId.MaskSize: d.Mask = ScaledMask(d.Mask, f, 2); break;
            case PropertyId.ListStyleImage: d.ListStyleImage = d.ListStyleImage.Scaled(f); break;
            case PropertyId.ScrollMarginTop: d.ScrollMarginTop *= f; break;
            case PropertyId.ScrollMarginRight: d.ScrollMarginRight *= f; break;
            case PropertyId.ScrollMarginBottom: d.ScrollMarginBottom *= f; break;
            case PropertyId.ScrollMarginLeft: d.ScrollMarginLeft *= f; break;
            case PropertyId.ScrollPaddingTop: d.ScrollPaddingTop = d.ScrollPaddingTop.Scaled(f); break;
            case PropertyId.ScrollPaddingRight: d.ScrollPaddingRight = d.ScrollPaddingRight.Scaled(f); break;
            case PropertyId.ScrollPaddingBottom: d.ScrollPaddingBottom = d.ScrollPaddingBottom.Scaled(f); break;
            case PropertyId.ScrollPaddingLeft: d.ScrollPaddingLeft = d.ScrollPaddingLeft.Scaled(f); break;
            case PropertyId.ContainIntrinsicWidth: d.ContainIntrinsicWidth *= f; break;
            case PropertyId.ContainIntrinsicHeight: d.ContainIntrinsicHeight *= f; break;
            case PropertyId.TextDecorationThickness: d.TextDecorationThickness = d.TextDecorationThickness.Scaled(f); break;
            case PropertyId.TextDecorationInset: d.Ext.InsetStart = d.Ext.InsetStart.Scaled(f); d.Ext.InsetEnd = d.Ext.InsetEnd.Scaled(f); break;
            case PropertyId.ShapeOutside: d.Ext.ShapeOutline = d.Ext.ShapeOutline?.Scaled(f); d.Ext.ShapeImage = d.Ext.ShapeImage?.Scaled(f); break;
            case PropertyId.ShapeMargin: d.Ext.ShapeMargin = d.Ext.ShapeMargin.Scaled(f); break;
            case PropertyId.BorderShape: d.Ext.BorderShapeOuter = d.Ext.BorderShapeOuter?.Scaled(f); d.Ext.BorderShapeInner = d.Ext.BorderShapeInner?.Scaled(f); break;
            case PropertyId.BlockStepSize: d.Ext.BlockStepSize *= f; break;
            case PropertyId.GridTemplateColumns: d.GridTemplateColumns = d.GridTemplateColumns.Scaled(f); break;
            case PropertyId.GridTemplateRows: d.GridTemplateRows = d.GridTemplateRows.Scaled(f); break;
            case PropertyId.GridAutoColumns: d.GridAutoColumns = GridTrackSize.ScaledAll(d.GridAutoColumns, f); break;
            case PropertyId.GridAutoRows: d.GridAutoRows = GridTrackSize.ScaledAll(d.GridAutoRows, f); break;
            case PropertyId.OutlineWidth: d.OutlineWidth *= f; break;
            case PropertyId.ColumnRuleWidth: d.ColumnRules = d.ColumnRules.WithWidths(ScaledWidths(d.ColumnRules.Widths, f)); break;
            case PropertyId.RowRuleWidth: d.RowRules = d.RowRules.WithWidths(ScaledWidths(d.RowRules.Widths, f)); break;
            case PropertyId.ColumnRuleInsetCapStart: d.ColumnRuleInsets = d.ColumnRuleInsets with { CapStart = Scaled(d.ColumnRuleInsets.CapStart, f) }; break;
            case PropertyId.ColumnRuleInsetCapEnd: d.ColumnRuleInsets = d.ColumnRuleInsets with { CapEnd = Scaled(d.ColumnRuleInsets.CapEnd, f) }; break;
            case PropertyId.ColumnRuleInsetJunctionStart: d.ColumnRuleInsets = d.ColumnRuleInsets with { JunctionStart = Scaled(d.ColumnRuleInsets.JunctionStart, f) }; break;
            case PropertyId.ColumnRuleInsetJunctionEnd: d.ColumnRuleInsets = d.ColumnRuleInsets with { JunctionEnd = Scaled(d.ColumnRuleInsets.JunctionEnd, f) }; break;
            case PropertyId.RowRuleInsetCapStart: d.RowRuleInsets = d.RowRuleInsets with { CapStart = Scaled(d.RowRuleInsets.CapStart, f) }; break;
            case PropertyId.RowRuleInsetCapEnd: d.RowRuleInsets = d.RowRuleInsets with { CapEnd = Scaled(d.RowRuleInsets.CapEnd, f) }; break;
            case PropertyId.RowRuleInsetJunctionStart: d.RowRuleInsets = d.RowRuleInsets with { JunctionStart = Scaled(d.RowRuleInsets.JunctionStart, f) }; break;
            case PropertyId.RowRuleInsetJunctionEnd: d.RowRuleInsets = d.RowRuleInsets with { JunctionEnd = Scaled(d.RowRuleInsets.JunctionEnd, f) }; break;
            case PropertyId.OutlineOffset: d.OutlineOffset *= f; break;
            case PropertyId.BorderSpacing: d.BorderSpacingH *= f; d.BorderSpacingV *= f; break;
        }
    }
}
