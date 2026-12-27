using OneRender.Interaction;
using OneRender.Style;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Animation;

internal static partial class PropertyAnimator
{
    /// <summary>
    /// Combines one property's effect value with the value underneath it (Web Animations 1 §5.4.4, §5.4.5): <c>replace</c> takes the
    /// effect value; <c>add</c> and <c>accumulate</c> sum numbers, lengths of one unit (a mix becomes a <c>calc()</c>), colors
    /// (premultiplied), append transform, shadow and filter lists (accumulate sums their items), and sum component by component. A property whose type has no addition takes the effect value, as replace does.
    /// </summary>
    /// <param name="table">The style table.</param>
    /// <param name="id">The property.</param>
    /// <param name="underlying">The values underneath: the row as the effects of lower composite order left it.</param>
    /// <param name="effect">The values the keyframe declares.</param>
    /// <param name="op">The composite operation.</param>
    /// <param name="result">Receives the property's combined value; other properties are left alone.</param>
    internal static void Combine(StyleTable table, PropertyId id, in ComputedValues underlying, in ComputedValues effect, AnimationComposite op, ref ComputedValues result)
    {
        if (op == AnimationComposite.Replace)
        {
            table.CopyProperty(id, ref result, in effect);
            return;
        }

        s_zoom = underlying.Zoom;

        switch (Kinds[(int)id])
        {
            case Kind.Number:
            case Kind.Integer:
                SetNumber(ref result, id, GetNumber(in underlying, id) + GetNumber(in effect, id));
                return;
            case Kind.Px:
            {
                // perspective: none is a keyword, which nothing can be added to (Web Animations 1 section 5.4.2).
                if (id == PropertyId.Perspective && (underlying.Perspective <= 0 || effect.Perspective <= 0))
                {
                    table.CopyProperty(id, ref result, in effect);
                    return;
                }

                double v = GetPx(in underlying, id) + GetPx(in effect, id);
                SetPx(ref result, id, PxNonNegative(id) ? Math.Max(0, v) : v);
                return;
            }

            case Kind.Length:
            {
                Length a = GetLength(in underlying, id), b = GetLength(in effect, id);
                if (!LengthLike(a, true) || !LengthLike(b, true))
                {
                    break;
                }

                SetLength(ref result, id, AddLengths(a.Kind == LengthKind.Normal ? Length.Zero : a, b.Kind == LengthKind.Normal ? Length.Zero : b, NonNegative(id)));
                if (id == PropertyId.FlexBasis)
                {
                    result.FlexBasisContent = false;
                }

                return;
            }

            case Kind.Components:
                if (!ComponentsInterpolable(id, in underlying, in effect))
                {
                    break;
                }

                CombineComponents(id, in underlying, in effect, 0, true, ref result);
                return;

            case Kind.Radius:
            {
                CornerRadius a = GetRadius(in underlying, id), b = GetRadius(in effect, id);
                if (!LengthLike(a.Horizontal, false) || !LengthLike(a.Vertical, false) || !LengthLike(b.Horizontal, false) || !LengthLike(b.Vertical, false))
                {
                    break;
                }

                SetRadius(ref result, id, new CornerRadius(AddLengths(a.Horizontal, b.Horizontal, true), AddLengths(a.Vertical, b.Vertical, true)));
                return;
            }

            case Kind.Position:
            {
                if (!CanInterpolate(id, in underlying, in effect))
                {
                    break;
                }

                PositionSpec a = GetPosition(in underlying, id), b = GetPosition(in effect, id);
                SetPosition(ref result, id, new PositionSpec(
                    new PositionAxis(AddLengths(a.X.Offset, b.X.Offset, false), a.X.FromEnd),
                    new PositionAxis(AddLengths(a.Y.Offset, b.Y.Offset, false), a.Y.FromEnd)));
                if (id == PropertyId.TransformOrigin)
                {
                    result.TransformOriginZ = underlying.TransformOriginZ + effect.TransformOriginZ;
                }

                return;
            }

            case Kind.Layered:
                if (!LayeredInterpolable(id, in underlying, in effect))
                {
                    break;
                }

                AddLayered(id, in underlying, in effect, ref result);
                return;

            case Kind.Shadow:
            {
                bool box = id == PropertyId.BoxShadow;
                ShadowList a = box ? underlying.BoxShadow : underlying.TextShadow, b = box ? effect.BoxShadow : effect.TextShadow;
                ShadowList sum = op == AnimationComposite.Accumulate && ShadowsInterpolable(a, b)
                    ? AccumulateShadows(a, b, underlying.Color)
                    : a.Items.Length + b.Items.Length <= MaxListLength ? new ShadowList([.. a.Items, .. b.Items]) : b;
                if (box)
                {
                    result.BoxShadow = sum;
                }
                else
                {
                    result.TextShadow = sum;
                }

                return;
            }

            case Kind.Filter:
            {
                bool own = id == PropertyId.Filter;
                FilterSpec sum = CombineFilters(own ? underlying.Filter : underlying.BackdropFilter, own ? effect.Filter : effect.BackdropFilter, op == AnimationComposite.Accumulate);
                if (own)
                {
                    result.Filter = sum;
                }
                else
                {
                    result.BackdropFilter = sum;
                }

                return;
            }

            case Kind.VerticalAlign:
            {
                if (!CanInterpolate(id, in underlying, in effect))
                {
                    break;
                }

                VerticalOffset(in underlying, out Length a);
                VerticalOffset(in effect, out Length b);
                result.VerticalAlign = VerticalAlignKind.Length;
                result.VerticalAlignOffset = AddLengths(a, b, false);
                return;
            }

            case Kind.Color:
            {
                ColorValue a = GetColor(in underlying, id), b = GetColor(in effect, id);
                a = a.Resolve(underlying.Color);
                b = b.Resolve(underlying.Color);
                SetColor(ref result, id, AddColors(a, b));
                return;
            }

            case Kind.ClipPath:
                if (!ClipPathsAddable(underlying.ClipPath, effect.ClipPath))
                {
                    break;
                }

                result.ClipPath = MixClipPaths(underlying.ClipPath, effect.ClipPath, 0, add: true);
                return;

            case Kind.Transform:
            {
                TransformSpec a = TransformOf(in underlying, id), b = TransformOf(in effect, id);
                if (a.IsNone)
                {
                    SetTransform(ref result, id, b);
                    return;
                }

                if (b.IsNone)
                {
                    SetTransform(ref result, id, a);
                    return;
                }

                if (id != PropertyId.Transform)
                {
                    TransformFunction one = CombineOne(a.Functions[0], b.Functions[0], op == AnimationComposite.Accumulate);
                    SetTransform(ref result, id, new TransformSpec([one], a.Text + " " + b.Text));
                    return;
                }

                if (op == AnimationComposite.Accumulate && AccumulateTransforms(a, b) is { } accumulated)
                {
                    SetTransform(ref result, id, accumulated);
                    return;
                }

                if (a.Functions.Length + b.Functions.Length <= TransformSpec.MaxFunctions)
                {
                    var all = new TransformFunction[a.Functions.Length + b.Functions.Length];
                    a.Functions.CopyTo(all, 0);
                    b.Functions.CopyTo(all, a.Functions.Length);
                    SetTransform(ref result, id, new TransformSpec(all, a.Text + " " + b.Text));
                    return;
                }

                break;
            }
        }

        table.CopyProperty(id, ref result, in effect);
    }

    // CSS Transforms 2 section 12: lists whose functions pair up accumulate function by function, the values of each pair added (scales
    // about their identity 1). Lists that don't pair up are appended, as add does: matrix accumulation is not implemented.
    private static TransformSpec? AccumulateTransforms(TransformSpec a, TransformSpec b)
    {
        int shorter = Math.Min(a.Functions.Length, b.Functions.Length);
        for (int i = 0; i < shorter; i++)
        {
            if (!Compatible(a.Functions[i], b.Functions[i]) || a.Functions[i].Kind == TransformKind.Matrix)
            {
                return null;
            }
        }

        var sum = new TransformFunction[Math.Max(a.Functions.Length, b.Functions.Length)];
        for (int i = 0; i < sum.Length; i++)
        {
            if (i >= shorter)
            {
                sum[i] = i < a.Functions.Length ? a.Functions[i] : b.Functions[i];
                continue;
            }

            sum[i] = CombineOne(a.Functions[i], b.Functions[i], true);
        }

        return new TransformSpec(sum, a.Text + " " + b.Text);
    }

    // One function of each side as a single one. CSS Transforms 2 section 12: add multiplies scales, accumulate adds them about their
    // identity 1; translations, angles and skews are summed either way, and rotations about different axes are composed.
    private static TransformFunction CombineOne(TransformFunction x, TransformFunction y, bool accumulate)
    {
        var f = new TransformFunction { Kind = x.Kind };
        switch (x.Kind)
        {
            case TransformKind.Translate:
                f.X = AddLengths(x.X, y.X, false);
                f.Y = AddLengths(x.Y, y.Y, false);
                f.Z = x.Z + y.Z;
                break;
            case TransformKind.Scale:
                f.A = accumulate ? x.A + y.A - 1 : x.A * y.A;
                f.B = accumulate ? x.B + y.B - 1 : x.B * y.B;
                f.C = accumulate ? x.C + y.C - 1 : x.C * y.C;
                break;
            case TransformKind.Skew:
                f.A = x.A + y.A;
                f.B = x.B + y.B;
                f.C = x.C;
                break;
            case TransformKind.Rotate:
                if (x.Angle == 0 || y.Angle == 0 || SameAxis(x, y))
                {
                    TransformFunction axis = x.Angle != 0 ? x : y;
                    f.A = axis.A;
                    f.B = axis.B;
                    f.C = axis.C;
                    f.Angle = x.Angle + y.Angle;
                }
                else
                {
                    ComposeRotations(f, x, y);
                }

                break;
            default:
                // perspective(d) has -1/d in its matrix, so adding two sums the inverses.
                double inverse = (x.Z > 0 ? 1 / x.Z : 0) + (y.Z > 0 ? 1 / y.Z : 0);
                f.Z = inverse > 0 ? 1 / inverse : 0;
                break;
        }

        return f;
    }

    private static Length AddLengths(Length a, Length b, bool nonNegative)
    {
        if (a.Kind == LengthKind.Px && b.Kind == LengthKind.Px)
        {
            double v = a.Value + b.Value;
            return Length.FromPx(nonNegative ? Math.Max(0, v) : v);
        }

        if (a.Kind == LengthKind.Percent && b.Kind == LengthKind.Percent)
        {
            double v = a.Value + b.Value;
            return Length.FromPercent(nonNegative ? Math.Max(0, v) : v);
        }

        if (a.Kind == LengthKind.Number && b.Kind == LengthKind.Number)
        {
            return new Length(LengthKind.Number, a.Value + b.Value);
        }

        string text = "calc(" + UnzoomedCss(a) + " + " + UnzoomedCss(b) + ")";
        if (CssQuantity.TryParse(CssTree.ParseComponentValueList(text).Values, QuantityKinds.LengthPercentage, out CssQuantity q))
        {
            return new Length(LengthKind.Calc, 0, new CalcValue(q, LengthContext.Default, AnimZoom));
        }

        return b;
    }

    // CSS Color 4 §12.3 addition of premultiplied colors, clamped to the gamut.
    private static ColorValue AddColors(ColorValue a, ColorValue b)
    {
        double alpha = Math.Clamp((double)a.A + b.A, 0, 1);
        if (alpha <= 0)
        {
            return new ColorValue(0, 0, 0, 0);
        }

        return new ColorValue(
            Chan(((a.R * a.A) + (b.R * b.A)) / alpha),
            Chan(((a.G * a.A) + (b.G * b.A)) / alpha),
            Chan(((a.B * a.A) + (b.B * b.A)) / alpha),
            (float)alpha);
    }
}
