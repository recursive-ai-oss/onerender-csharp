using OneRender.Style;

namespace OneRender.Animation;

// Properties whose computed value is a fixed number of numbers or lengths, animated "by computed value" (CSS Values 4 section 3):
// each component interpolates and adds on its own, and a pair whose components are not of one type is discrete.
internal static partial class PropertyAnimator
{
    [System.Runtime.CompilerServices.InlineArray(4)]
    private struct Components
    {
        private Length _first;
    }

    // Reads the components of a value. shape holds what must be equal in both values for them to combine (a keyword beside the numbers).
    // False when the value is a keyword that does not interpolate.
    private static bool TryGetComponents(in ComputedValues v, PropertyId id, Span<Length> c, out int count, out int shape)
    {
        shape = 0;
        count = 0;
        switch (id)
        {
            case PropertyId.BorderSpacing:
                c[0] = Length.FromPx(v.BorderSpacingH);
                c[1] = Length.FromPx(v.BorderSpacingV);
                count = 2;
                return true;
            case PropertyId.BorderImageSlice:
                v.BorderImage.Slice.CopyTo(c);
                shape = v.BorderImage.Fill ? 1 : 0;
                count = 4;
                return true;
            case PropertyId.BorderImageWidth:
                v.BorderImage.Width.CopyTo(c);
                count = 4;
                return true;
            case PropertyId.BorderImageOutset:
                v.BorderImage.Outset.CopyTo(c);
                count = 4;
                return true;
            case PropertyId.ShapeMargin:
                c[0] = v.Ext.ShapeMargin;
                count = 1;
                return true;
            case PropertyId.ShapeImageThreshold:
                c[0] = new Length(LengthKind.Number, v.Ext.ShapeImageThreshold);
                count = 1;
                return true;
            case PropertyId.Clip:
                if (v.ClipRect is not { } clip)
                {
                    return false;
                }

                c[0] = clip.Top;
                c[1] = clip.Right;
                c[2] = clip.Bottom;
                c[3] = clip.Left;
                count = 4;
                return true;
            case PropertyId.ContainIntrinsicWidth:
            case PropertyId.ContainIntrinsicHeight:
            {
                bool width = id == PropertyId.ContainIntrinsicWidth;
                double size = width ? v.ContainIntrinsicWidth : v.ContainIntrinsicHeight;
                shape = v.ContainIntrinsicAuto & (width ? 1 : 2);
                c[0] = Length.FromPx(size);
                count = 1;
                return !double.IsNaN(size);
            }

            case PropertyId.ObjectViewBox:
            {
                ViewBoxSpec box = v.ObjectViewBox;
                if (box.Kind == ViewBoxKind.None)
                {
                    return false;
                }

                c[0] = box.A;
                c[1] = box.B;
                c[2] = box.C;
                c[3] = box.D;
                shape = (int)box.Kind;
                count = 4;
                return true;
            }

            case PropertyId.FontStyle:
                c[0] = new Length(LengthKind.Number, v.FontStyle == FontStyleKind.Oblique ? v.ObliqueAngle : 0);
                count = 1;
                return v.FontStyle != FontStyleKind.Italic;
            default:
                return false;
        }
    }

    private static void SetComponents(ref ComputedValues v, PropertyId id, ReadOnlySpan<Length> c, int shape)
    {
        switch (id)
        {
            case PropertyId.BorderSpacing:
                v.BorderSpacingH = c[0].Value;
                v.BorderSpacingV = c[1].Value;
                break;
            case PropertyId.BorderImageSlice:
                v.BorderImage = v.BorderImage.With(slice: c.ToArray(), fill: shape != 0);
                break;
            case PropertyId.BorderImageWidth:
                v.BorderImage = v.BorderImage.With(width: c.ToArray());
                break;
            case PropertyId.BorderImageOutset:
                v.BorderImage = v.BorderImage.With(outset: c.ToArray());
                break;
            case PropertyId.ShapeMargin:
                v.Ext.ShapeMargin = c[0];
                break;
            case PropertyId.ShapeImageThreshold:
                v.Ext.ShapeImageThreshold = Math.Min(c[0].Value, 1);
                break;
            case PropertyId.Clip:
                v.ClipRect = new ClipRectSpec(c[0], c[1], c[2], c[3]);
                break;
            case PropertyId.ContainIntrinsicWidth:
                v.ContainIntrinsicWidth = c[0].Value;
                v.ContainIntrinsicAuto = (byte)((v.ContainIntrinsicAuto & ~1) | shape);
                break;
            case PropertyId.ContainIntrinsicHeight:
                v.ContainIntrinsicHeight = c[0].Value;
                v.ContainIntrinsicAuto = (byte)((v.ContainIntrinsicAuto & ~2) | shape);
                break;
            case PropertyId.ObjectViewBox:
                v.ObjectViewBox = new ViewBoxSpec((ViewBoxKind)shape, c[0], c[1], c[2], c[3]);
                break;
            case PropertyId.FontStyle:
                // CSS Fonts 4 section 2.4: oblique 0deg is normal.
                v.FontStyle = c[0].Value == 0 ? FontStyleKind.Normal : FontStyleKind.Oblique;
                v.ObliqueAngle = c[0].Value == 0 ? 14 : c[0].Value;
                break;
        }
    }

    // The value ranges of the components: every one is non-negative except the clip rectangle's edges and a slant.
    private static bool ComponentsNonNegative(PropertyId id) => id is not (PropertyId.Clip or PropertyId.ObjectViewBox or PropertyId.FontStyle);

    // Two components combine when both are numbers, both lengths or percentages, or both `auto`.
    private static bool ComponentsMatch(Length a, Length b) =>
        a.Kind == LengthKind.Number ? b.Kind == LengthKind.Number : a.Kind == LengthKind.Auto ? b.Kind == LengthKind.Auto : LengthLike(a, false) && LengthLike(b, false);

    private static bool ComponentsInterpolable(PropertyId id, in ComputedValues a, in ComputedValues b)
    {
        Components xStore = default;
        Span<Length> x = xStore;
        Components yStore = default;
        Span<Length> y = yStore;
        if (!TryGetComponents(in a, id, x, out int n, out int sa) || !TryGetComponents(in b, id, y, out _, out int sb) || sa != sb)
        {
            return false;
        }

        for (int i = 0; i < n; i++)
        {
            if (!ComponentsMatch(x[i], y[i]))
            {
                return false;
            }
        }

        return true;
    }

    // Interpolates two values that ComponentsInterpolable accepted, or adds them when add is set.
    private static void CombineComponents(PropertyId id, in ComputedValues a, in ComputedValues b, double t, bool add, ref ComputedValues result)
    {
        Components xStore = default;
        Span<Length> x = xStore;
        Components yStore = default;
        Span<Length> y = yStore;
        TryGetComponents(in a, id, x, out int n, out int shape);
        TryGetComponents(in b, id, y, out _, out _);
        bool nonNegative = ComponentsNonNegative(id);
        for (int i = 0; i < n; i++)
        {
            if (x[i].Kind == LengthKind.Number)
            {
                double value = add ? x[i].Value + y[i].Value : Lerp(x[i].Value, y[i].Value, t);
                x[i] = new Length(LengthKind.Number, nonNegative ? Math.Max(0, value) : value);
            }
            else if (x[i].Kind != LengthKind.Auto)
            {
                x[i] = add ? AddLengths(x[i], y[i], nonNegative) : LerpLength(x[i], y[i], t, nonNegative);
            }
        }

        SetComponents(ref result, id, x[..n], shape);
    }
}
