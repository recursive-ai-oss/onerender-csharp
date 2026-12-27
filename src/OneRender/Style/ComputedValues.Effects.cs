using OneRender.Painting;

namespace OneRender.Style;

// Computed values of transforms, filters, masking and compositing (Transforms 1 and 2, Filter Effects 1 and 2, Masking 1, Compositing 1).
public partial struct ComputedValues
{
    /// <summary>True when any of the transform properties does something (the element has a transform, Transforms 1 §2).</summary>
    internal readonly bool HasTransform => !Transform.IsNone || !Translate.IsNone || !Rotate.IsNone || !Scale.IsNone || HasOffsetPath || AnimatesTransform;

    /// <summary>True when <c>offset-path</c> is not <c>none</c>: the element has an offset transform (Motion Path 1 §2.1).</summary>
    internal readonly bool HasOffsetPath => OffsetPath.Kind != OffsetPathKind.None;

    /// <summary>True when the element has a transform, a perspective or <c>transform-style: preserve-3d</c>: it then is a stacking context and the containing block of fixed and absolute boxes (Transforms 1 §2, Transforms 2 §10).</summary>
    internal readonly bool CreatesTransformContext => HasTransform || Perspective > 0 || TransformStyle == TransformStyleKind.Preserve3D;

    /// <summary>
    /// True when <c>transform-style: preserve-3d</c> takes effect: the used value is <c>flat</c> when the element clips or scrolls its
    /// overflow, or has opacity, a filter, a clip-path, a mask, a blend mode or isolation (Transforms 2 §7.1). <c>overflow: clip</c>
    /// flattens too, though the section leaves it out: planes are painted beside their ancestors and would escape the clip.
    /// </summary>
    internal readonly bool UsesPreserve3D =>
        TransformStyle == TransformStyleKind.Preserve3D && OverflowX == OverflowKind.Visible && OverflowY == OverflowKind.Visible
        && Opacity >= 1.0 && Filter.IsNone && BackdropFilter.IsNone && ClipPath.Kind == ClipPathKind.None && !Mask.HasImages
        && MixBlendMode == BlendMode.Normal && !Isolate;

    /// <summary>True when the element paints as a stacking context because of opacity, transforms, filters, masking or compositing (Compositing 1 §3, Transforms 1 §2, Filter Effects 1 §3, Masking 1 §5 and §6).</summary>
    /// <summary>True when the box clips everything painted inside it, out-of-flow descendants included: paint containment
    /// (Containment 2 section 3.3), a clip path or mask (Masking 1 sections 5 and 6), or the clip property (Masking 1 appendix A).</summary>
    internal readonly bool ClipsDescendantPaint =>
        HasPaintContainment || ClipPath.Kind != ClipPathKind.None || Mask.HasImages || (ClipRect is not null && Position is PositionKind.Absolute or PositionKind.Fixed);

    /// <summary>True when what overflows the box's block end is never seen, so it asks for no fragmentainers of its own.</summary>
    internal readonly bool ClipsBlockOverflow => OverflowY != OverflowKind.Visible || ClipsDescendantPaint;

    internal readonly bool CreatesEffectContext =>
        Opacity < 1.0 || AnimatesOpacity || CreatesTransformContext || !Filter.IsNone || !BackdropFilter.IsNone
        || ClipPath.Kind != ClipPathKind.None || Mask.HasImages || MixBlendMode != BlendMode.Normal || Isolate || WillChangeEffects || WillChangePosition || HasHostScope;

    /// <summary>
    /// True when a filter, a backdrop filter or a will-change naming a property that does so makes the element the containing block of its
    /// absolute and fixed descendants (Filter Effects 1 §5 and Filter Effects 2 §2), as do layout and paint containment (CSS Containment 2
    /// §3.2 and §3.3); the root element is excepted by the caller.
    /// </summary>
    internal readonly bool CreatesFilterContainingBlock => !Filter.IsNone || !BackdropFilter.IsNone || WillChangeContainingBlock || HasLayoutOrPaintContainment;

    /// <summary>As <see cref="CreatesFilterContainingBlock"/> for a non-atomic inline box: transforms and perspective do not apply to it, so a will-change naming them does not form a containing block there.</summary>
    internal readonly bool CreatesFilterContainingBlockOnInline => !Filter.IsNone || !BackdropFilter.IsNone || WillChangeFilterContainingBlock || HasLayoutOrPaintContainment;

    /// <summary>
    /// As <see cref="CreatesEffectContext"/> for a non-atomic inline box, to which transforms and perspective do not apply (CSS Transforms 1 section 2):
    /// only opacity, filters, masks, clipping, blending, isolation and a will-change naming one of them make a stacking context there.
    /// </summary>
    internal readonly bool CreatesEffectContextOnInline =>
        Opacity < 1.0 || AnimatesOpacity || !Filter.IsNone || !BackdropFilter.IsNone
        || ClipPath.Kind != ClipPathKind.None || Mask.HasImages || MixBlendMode != BlendMode.Normal || Isolate || WillChangeGroup;

    private static void InitEffects(ref ComputedValues v)
    {
        v.Transform = TransformSpec.None;
        v.Translate = TransformSpec.None;
        v.Rotate = TransformSpec.None;
        v.Scale = TransformSpec.None;
        v.TransformOrigin = PositionSpec.Center;
        v.TransformBox = TransformBoxKind.ViewBox;
        v.OffsetPath = OffsetPathSpec.None;
        v.OffsetDistance = Length.Zero;
        v.OffsetRotate = OffsetRotateSpec.Initial;
        v.OffsetPosition = OffsetPositionSpec.Normal;
        v.OffsetAnchor = OffsetAnchorSpec.Auto;
        v.PerspectiveOrigin = PositionSpec.Center;
        v.Filter = FilterSpec.None;
        v.BackdropFilter = FilterSpec.None;
        v.ClipPath = ClipPathSpec.None;
        v.Mask = MaskSpec.None;
        v.BackgroundBlendModes = [BlendMode.Normal];
    }

    private static bool EffectsEqual(in ComputedValues a, in ComputedValues b) =>
        a.Transform.Equals(b.Transform) &&
        a.Translate.Equals(b.Translate) &&
        a.Rotate.Equals(b.Rotate) &&
        a.Scale.Equals(b.Scale) &&
        a.TransformOrigin.Equals(b.TransformOrigin) &&
        a.TransformOriginZ.Equals(b.TransformOriginZ) &&
        a.TransformBox == b.TransformBox &&
        a.OffsetPath.Equals(b.OffsetPath) &&
        a.OffsetDistance.Equals(b.OffsetDistance) &&
        a.OffsetRotate.Equals(b.OffsetRotate) &&
        a.OffsetPosition.Equals(b.OffsetPosition) &&
        a.OffsetAnchor.Equals(b.OffsetAnchor) &&
        a.Perspective.Equals(b.Perspective) &&
        a.PerspectiveOrigin.Equals(b.PerspectiveOrigin) &&
        a.TransformStyle == b.TransformStyle &&
        Equals(a.AnchorData, b.AnchorData) &&
        a.BackfaceHidden == b.BackfaceHidden &&
        a.Filter.Equals(b.Filter) &&
        a.BackdropFilter.Equals(b.BackdropFilter) &&
        a.ClipPath.Equals(b.ClipPath) &&
        Equals(a.ClipRect, b.ClipRect) &&
        a.Mask.Equals(b.Mask) &&
        a.MixBlendMode == b.MixBlendMode &&
        a.Isolate == b.Isolate &&
        string.Equals(a.WillChange, b.WillChange, StringComparison.Ordinal) &&
        a.WillChangeContainingBlock == b.WillChangeContainingBlock &&
        a.WillChangeEffects == b.WillChangeEffects &&
        a.ImageOrientationNone == b.ImageOrientationNone &&
        Equals(a.FontVariationSettings, b.FontVariationSettings) &&
        a.FontOpticalSizingNone == b.FontOpticalSizingNone &&
        a.BackgroundBlendModes.AsSpan().SequenceEqual(b.BackgroundBlendModes);

    private static void EffectsHash(ref HashCode h, in ComputedValues v)
    {
        h.Add(v.Transform);
        h.Add(v.Translate);
        h.Add(v.Rotate);
        h.Add(v.Scale);
        h.Add(v.OffsetPath);
        h.Add(v.OffsetDistance);
        h.Add(v.Perspective);
        h.Add(v.AnchorData);
        h.Add(v.Filter);
        h.Add(v.BackdropFilter);
        h.Add(v.ClipPath);
        h.Add(v.ClipRect);
        h.Add(v.MixBlendMode);
        h.Add(v.Isolate);
        h.Add(v.WillChange);
        h.Add(v.ImageOrientationNone);
        h.Add(v.FontVariationSettings);
        h.Add(v.FontOpticalSizingNone);
    }
}
