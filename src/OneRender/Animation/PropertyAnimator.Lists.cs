using OneRender.Style;

namespace OneRender.Animation;

// Interpolation of the list-valued and structured properties: background and mask position and size, aspect-ratio, grid track lists.
internal static partial class PropertyAnimator
{
    /// <summary>The most entries a repeatable list grows to when two lists of different lengths are interpolated (the least common multiple).</summary>
    private const int MaxListLength = 64;

    private static PositionAxis[] AxesOf(in ComputedValues v, PropertyId id) => id switch
    {
        PropertyId.BackgroundPositionX => v.Background.PositionsX,
        PropertyId.BackgroundPositionY => v.Background.PositionsY,
        _ => v.Mask.PositionsX,
    };

    private static BackgroundSizeSpec[] SizesOf(in ComputedValues v, PropertyId id) => id == PropertyId.BackgroundSize ? v.Background.Sizes : v.Mask.Sizes;

    private static int CommonLength(int a, int b)
    {
        int x = a, y = b;
        while (y != 0)
        {
            (x, y) = (y, x % y);
        }

        return a / x * b;
    }

    private static bool AxesInterpolable(PositionAxis[] a, PositionAxis[] b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }

        int n = CommonLength(a.Length, b.Length);
        if (n > MaxListLength)
        {
            return false;
        }

        for (int i = 0; i < n; i++)
        {
            PositionAxis x = a[i % a.Length], y = b[i % b.Length];
            if (x.FromEnd != y.FromEnd || !LengthLike(x.Offset, false) || !LengthLike(y.Offset, false))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SizesInterpolable(BackgroundSizeSpec[] a, BackgroundSizeSpec[] b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }

        int n = CommonLength(a.Length, b.Length);
        if (n > MaxListLength)
        {
            return false;
        }

        for (int i = 0; i < n; i++)
        {
            BackgroundSizeSpec x = a[i % a.Length], y = b[i % b.Length];
            if (x.Kind != BackgroundSizeKind.Explicit || y.Kind != BackgroundSizeKind.Explicit
                || !SizeSideInterpolable(x.Width, y.Width) || !SizeSideInterpolable(x.Height, y.Height))
            {
                return false;
            }
        }

        return true;
    }

    // `auto` against `auto` stays auto; any other pair needs two lengths (CSS Backgrounds 3: background-size is a repeatable list of
    // length-percentage or auto pairs, interpolated per item).
    private static bool SizeSideInterpolable(Length a, Length b) => (a.Kind == LengthKind.Auto && b.Kind == LengthKind.Auto) || (LengthLike(a, false) && LengthLike(b, false));

    private static Length LerpSizeSide(Length a, Length b, double t) => a.Kind == LengthKind.Auto ? a : LerpLength(a, b, t, true);

    private static PositionAxis[] LerpAxes(PositionAxis[] a, PositionAxis[] b, double t)
    {
        int n = CommonLength(a.Length, b.Length);
        var r = new PositionAxis[n];
        for (int i = 0; i < n; i++)
        {
            PositionAxis x = a[i % a.Length], y = b[i % b.Length];
            r[i] = new PositionAxis(LerpLength(x.Offset, y.Offset, t, false), x.FromEnd);
        }

        return r;
    }

    private static BackgroundSizeSpec[] LerpSizes(BackgroundSizeSpec[] a, BackgroundSizeSpec[] b, double t)
    {
        int n = CommonLength(a.Length, b.Length);
        var r = new BackgroundSizeSpec[n];
        for (int i = 0; i < n; i++)
        {
            BackgroundSizeSpec x = a[i % a.Length], y = b[i % b.Length];
            r[i] = new BackgroundSizeSpec(BackgroundSizeKind.Explicit, LerpSizeSide(x.Width, y.Width, t), LerpSizeSide(x.Height, y.Height, t));
        }

        return r;
    }

    // Repeatable lists add item by item, each list repeated to the length of the other (CSS Values 4 section 3.1).
    private static void AddLayered(PropertyId id, in ComputedValues under, in ComputedValues effect, ref ComputedValues result)
    {
        static PositionAxis[] Axes(PositionAxis[] a, PositionAxis[] b)
        {
            var r = new PositionAxis[CommonLength(a.Length, b.Length)];
            for (int i = 0; i < r.Length; i++)
            {
                r[i] = new PositionAxis(AddLengths(a[i % a.Length].Offset, b[i % b.Length].Offset, false), a[i % a.Length].FromEnd);
            }

            return r;
        }

        static BackgroundSizeSpec[] Sizes(BackgroundSizeSpec[] a, BackgroundSizeSpec[] b)
        {
            var r = new BackgroundSizeSpec[CommonLength(a.Length, b.Length)];
            for (int i = 0; i < r.Length; i++)
            {
                BackgroundSizeSpec x = a[i % a.Length], y = b[i % b.Length];
                r[i] = new BackgroundSizeSpec(BackgroundSizeKind.Explicit,
                    x.Width.Kind == LengthKind.Auto ? x.Width : AddLengths(x.Width, y.Width, true),
                    x.Height.Kind == LengthKind.Auto ? x.Height : AddLengths(x.Height, y.Height, true));
            }

            return r;
        }

        switch (id)
        {
            case PropertyId.BackgroundPositionX:
                result.Background = result.Background.With(positionsX: Axes(under.Background.PositionsX, effect.Background.PositionsX));
                break;
            case PropertyId.BackgroundPositionY:
                result.Background = result.Background.With(positionsY: Axes(under.Background.PositionsY, effect.Background.PositionsY));
                break;
            case PropertyId.BackgroundSize:
                result.Background = result.Background.With(sizes: Sizes(under.Background.Sizes, effect.Background.Sizes));
                break;
            case PropertyId.MaskPosition:
            {
                MaskSpec m = result.Mask.Copy();
                m.PositionsX = Axes(under.Mask.PositionsX, effect.Mask.PositionsX);
                m.PositionsY = Axes(under.Mask.PositionsY, effect.Mask.PositionsY);
                result.Mask = m;
                break;
            }

            default:
            {
                MaskSpec m = result.Mask.Copy();
                m.Sizes = Sizes(under.Mask.Sizes, effect.Mask.Sizes);
                result.Mask = m;
                break;
            }
        }
    }

    private static bool LayeredInterpolable(PropertyId id, in ComputedValues a, in ComputedValues b) => id switch
    {
        PropertyId.BackgroundSize or PropertyId.MaskSize => SizesInterpolable(SizesOf(in a, id), SizesOf(in b, id)),
        PropertyId.MaskPosition => AxesInterpolable(a.Mask.PositionsX, b.Mask.PositionsX) && AxesInterpolable(a.Mask.PositionsY, b.Mask.PositionsY),
        _ => AxesInterpolable(AxesOf(in a, id), AxesOf(in b, id)),
    };

    private static void InterpolateLayered(PropertyId id, in ComputedValues from, in ComputedValues to, double t, ref ComputedValues result)
    {
        switch (id)
        {
            case PropertyId.BackgroundPositionX:
                result.Background = result.Background.With(positionsX: LerpAxes(from.Background.PositionsX, to.Background.PositionsX, t));
                break;
            case PropertyId.BackgroundPositionY:
                result.Background = result.Background.With(positionsY: LerpAxes(from.Background.PositionsY, to.Background.PositionsY, t));
                break;
            case PropertyId.BackgroundSize:
                result.Background = result.Background.With(sizes: LerpSizes(from.Background.Sizes, to.Background.Sizes, t));
                break;
            case PropertyId.MaskPosition:
            {
                MaskSpec m = result.Mask.Copy();
                m.PositionsX = LerpAxes(from.Mask.PositionsX, to.Mask.PositionsX, t);
                m.PositionsY = LerpAxes(from.Mask.PositionsY, to.Mask.PositionsY, t);
                result.Mask = m;
                break;
            }

            default:
            {
                MaskSpec m = result.Mask.Copy();
                m.Sizes = LerpSizes(from.Mask.Sizes, to.Mask.Sizes, t);
                result.Mask = m;
                break;
            }
        }
    }

    // CSS Sizing 4 §5.1 aspect-ratio animation type: "by computed value type", the ratios interpolated geometrically (CSS Values 4 §"Interpolation
    // of ratios": the logarithm of the ratio is interpolated), and only when neither value is `auto` or degenerate.
    private static bool AspectRatioInterpolable(in ComputedValues a, in ComputedValues b) =>
        !a.AspectRatioAuto && !b.AspectRatioAuto && a.AspectRatioWidth > 0 && a.AspectRatioHeight > 0 && b.AspectRatioWidth > 0 && b.AspectRatioHeight > 0;

    private static void InterpolateAspectRatio(in ComputedValues from, in ComputedValues to, double t, ref ComputedValues result)
    {
        result.AspectRatioAuto = false;
        if (t <= 0)
        {
            result.AspectRatioWidth = from.AspectRatioWidth;
            result.AspectRatioHeight = from.AspectRatioHeight;
            return;
        }

        if (t >= 1)
        {
            result.AspectRatioWidth = to.AspectRatioWidth;
            result.AspectRatioHeight = to.AspectRatioHeight;
            return;
        }

        double ra = from.AspectRatioWidth / from.AspectRatioHeight, rb = to.AspectRatioWidth / to.AspectRatioHeight;
        result.AspectRatioWidth = Math.Exp(Lerp(Math.Log(ra), Math.Log(rb), t));
        result.AspectRatioHeight = 1;
    }

    private static GridTrackList GridOf(in ComputedValues v, PropertyId id) => id == PropertyId.GridTemplateColumns ? v.GridTemplateColumns : v.GridTemplateRows;

    // CSS Grid 2 §7.2.5 / §11.? animation type "if the list lengths match, by computed value type; otherwise discrete": same number of
    // tracks and repeats, equal line names, and tracks whose sides are lengths (or equal keywords, or flexible factors) match one by one.
    private static bool GridInterpolable(GridTrackList a, GridTrackList b)
    {
        if (a.IsSubgrid || b.IsSubgrid || a.IsEmpty || b.IsEmpty || a.AutoFit != b.AutoFit || a.HasAutoRepeat != b.HasAutoRepeat)
        {
            return false;
        }

        return TracksMatch(a.Head, b.Head) && TracksMatch(a.Auto, b.Auto) && TracksMatch(a.Tail, b.Tail)
            && NamesEqual(a.HeadNames, b.HeadNames) && NamesEqual(a.AutoNames, b.AutoNames) && NamesEqual(a.TailNames, b.TailNames);
    }

    private static bool NamesEqual(string[]?[] a, string[]?[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            string[]? x = a[i], y = b[i];
            int lx = x?.Length ?? 0, ly = y?.Length ?? 0;
            if (lx != ly)
            {
                return false;
            }

            for (int k = 0; k < lx; k++)
            {
                if (!string.Equals(x![k], y![k], StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool TracksMatch(GridTrackSize[] a, GridTrackSize[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (!BreadthMatches(a[i].Min, b[i].Min) || !BreadthMatches(a[i].Max, b[i].Max))
            {
                return false;
            }
        }

        return true;
    }

    private static bool BreadthMatches(GridBreadth a, GridBreadth b)
    {
        if (a.Kind != b.Kind)
        {
            return false;
        }

        return a.Kind switch
        {
            GridBreadthKind.Length or GridBreadthKind.FitContent => LengthLike(a.Length, false) && LengthLike(b.Length, false),
            _ => true,
        };
    }

    private static GridBreadth LerpBreadth(GridBreadth a, GridBreadth b, double t) => a.Kind switch
    {
        GridBreadthKind.Length => new GridBreadth(GridBreadthKind.Length, LerpLength(a.Length, b.Length, t, true), 0),
        GridBreadthKind.FitContent => new GridBreadth(GridBreadthKind.FitContent, LerpLength(a.Length, b.Length, t, true), 0),
        GridBreadthKind.Flex => new GridBreadth(GridBreadthKind.Flex, default, Math.Max(0, Lerp(a.Flex, b.Flex, t))),
        _ => a,
    };

    private static GridTrackSize[] LerpTracks(GridTrackSize[] a, GridTrackSize[] b, double t)
    {
        var r = new GridTrackSize[a.Length];
        for (int i = 0; i < a.Length; i++)
        {
            r[i] = new GridTrackSize(LerpBreadth(a[i].Min, b[i].Min, t), LerpBreadth(a[i].Max, b[i].Max, t));
        }

        return r;
    }

    private static GridTrackList LerpGrid(GridTrackList a, GridTrackList b, double t) =>
        new(false, LerpTracks(a.Head, b.Head, t), a.HeadNames, LerpTracks(a.Auto, b.Auto, t), a.AutoNames, a.AutoFit, LerpTracks(a.Tail, b.Tail, t), a.TailNames, a.HasAutoRepeat);
}
