using System.Numerics;
using RecursiveAI.OneHtml.Css;
using ClipPathKind = OneRender.Style.ClipPathKind;
using System.Text;
using OneRender.Painting;
using OneRender.Style;

namespace OneRender.Animation;

internal static partial class PropertyAnimator
{
    // ---------------------------------------------------------------------------------------------------------------- transforms

    private static TransformSpec TransformOf(in ComputedValues v, PropertyId id) => id switch
    {
        PropertyId.Transform => v.Transform,
        PropertyId.Translate => v.Translate,
        PropertyId.Rotate => v.Rotate,
        _ => v.Scale,
    };

    private static void SetTransform(ref ComputedValues v, PropertyId id, TransformSpec s)
    {
        switch (id)
        {
            case PropertyId.Transform: v.Transform = s; break;
            case PropertyId.Translate: v.Translate = s; break;
            case PropertyId.Rotate: v.Rotate = s; break;
            default: v.Scale = s; break;
        }
    }

    private static int SlotOf(PropertyId id) => id switch { PropertyId.Transform => 0, PropertyId.Translate => 1, PropertyId.Rotate => 2, _ => 3 };

    /// <summary>
    /// Interpolates two transform lists (CSS Transforms 1 §9, Transforms 2 §"Interpolation of transform functions"): function by function
    /// when the lists match (a shorter list is padded with identity functions), otherwise through matrix decomposition.
    /// </summary>
    internal static TransformSpec InterpolateTransform(PropertyId id, TransformSpec a, TransformSpec b, double t, in InterpolationContext ctx, InterpolationScratch? scratch)
    {
        if (a.IsNone && b.IsNone)
        {
            return a;
        }

        TransformFunction[] fa = a.Functions, fb = b.Functions;
        int n = Math.Max(fa.Length, fb.Length);
        // The functions that pair up from the start interpolate one by one (CSS Transforms 1 section 10); from the first pair that does not,
        // what is left of each list becomes one matrix.
        int paired = 0;
        while (paired < n && (paired >= fa.Length || paired >= fb.Length || Compatible(fa[paired], fb[paired])))
        {
            paired++;
        }

        int slot = SlotOf(id);
        TransformSpec? work = scratch?.Working[slot];
        if (paired < n && id == PropertyId.Rotate)
        {
            // CSS Transforms 2 section 12: rotations about different axes interpolate as quaternions, and stay a rotation.
            if (work is not { Functions.Length: 1 } || work.Functions[0].Kind != TransformKind.Rotate)
            {
                work = new TransformSpec([new TransformFunction { Kind = TransformKind.Rotate }], string.Empty);
                if (scratch is not null)
                {
                    scratch.Working[slot] = work;
                }
            }

            SlerpRotations(work.Functions[0], fa[0], fb[0], t);
            work.Touch();
            return work;
        }

        // A matrix that cannot be decomposed leaves the two lists as discrete values (CSS Transforms 1 section 11).
        if (!TransformsInterpolable(a, b, in ctx))
        {
            return t < 0.5 ? a : b;
        }

        if (paired < n)
        {
            Span<double> ma = stackalloc double[16];
            Span<double> mb = stackalloc double[16];
            Span<double> mr = stackalloc double[16];
            TransformMath.Load(Product(fa, paired, in ctx), ma);
            TransformMath.Load(Product(fb, paired, in ctx), mb);
            if (!TransformMath.InterpolateMatrices(ma, mb, t, mr))
            {
                return t < 0.5 ? a : b;
            }

            bool kept = work is not null && work.Functions.Length == paired + 1 && work.Functions[paired].Kind == TransformKind.Matrix;
            for (int i = 0; i < paired && kept; i++)
            {
                kept = work!.Functions[i].Kind == fa[i].Kind;
            }

            if (!kept)
            {
                var fresh = new TransformFunction[paired + 1];
                for (int i = 0; i < paired; i++)
                {
                    fresh[i] = new TransformFunction { Kind = fa[i].Kind };
                }

                fresh[paired] = new TransformFunction { Kind = TransformKind.Matrix };
                work = new TransformSpec(fresh, string.Empty);
                if (scratch is not null)
                {
                    scratch.Working[slot] = work;
                }
            }

            for (int i = 0; i < paired; i++)
            {
                LerpFunction(work!.Functions[i], fa[i], fb[i], t, in ctx);
            }

            work!.Functions[paired].M = TransformMath.Store(mr);
            work.Touch();
            return work;
        }

        bool reusable = work is not null && work.Functions.Length == n;
        if (reusable)
        {
            for (int i = 0; i < n && reusable; i++)
            {
                reusable = work!.Functions[i].Kind == KindOfPair(i < fa.Length ? fa[i] : null, i < fb.Length ? fb[i] : null);
            }
        }

        if (!reusable)
        {
            var fresh = new TransformFunction[n];
            for (int i = 0; i < n; i++)
            {
                fresh[i] = new TransformFunction { Kind = KindOfPair(i < fa.Length ? fa[i] : null, i < fb.Length ? fb[i] : null) };
            }

            work = new TransformSpec(fresh, string.Empty);
            if (scratch is not null)
            {
                scratch.Working[slot] = work;
            }
        }

        for (int i = 0; i < n; i++)
        {
            TransformFunction? x = i < fa.Length ? fa[i] : null;
            TransformFunction? y = i < fb.Length ? fb[i] : null;
            LerpFunction(work!.Functions[i], x, y, t, in ctx);
        }

        work!.Touch();
        return work;
    }

    // The matrix of the functions from index first on, in the order TransformSpec.ToMatrix multiplies them.
    private static System.Numerics.Matrix4x4 Product(TransformFunction[] functions, int first, in InterpolationContext ctx)
    {
        System.Numerics.Matrix4x4 product = System.Numerics.Matrix4x4.Identity;
        for (int i = first; i < functions.Length; i++)
        {
            product = functions[i].ToMatrix(ctx.ReferenceWidth, ctx.ReferenceHeight) * product;
        }

        return product;
    }

    // Whether every matrix that interpolating the two lists needs can be decomposed, that is, has an inverse.
    private static bool TransformsInterpolable(TransformSpec a, TransformSpec b, in InterpolationContext ctx)
    {
        TransformFunction[] fa = a.Functions, fb = b.Functions;
        int n = Math.Max(fa.Length, fb.Length);
        for (int i = 0; i < n; i++)
        {
            TransformFunction? x = i < fa.Length ? fa[i] : null, y = i < fb.Length ? fb[i] : null;
            if (x is not null && y is not null && !Compatible(x, y))
            {
                return TransformMath.Invertible(Product(fa, i, in ctx)) && TransformMath.Invertible(Product(fb, i, in ctx));
            }

            if ((x?.Kind == TransformKind.Matrix && !TransformMath.Invertible(x.M)) || (y?.Kind == TransformKind.Matrix && !TransformMath.Invertible(y.M)))
            {
                return false;
            }
        }

        return true;
    }

    private static TransformKind KindOfPair(TransformFunction? a, TransformFunction? b) => (a ?? b)!.Kind;

    // CSS Transforms 1 §9: functions of the same primitive type interpolate directly; others make the lists fall back to matrices.
    private static bool Compatible(TransformFunction a, TransformFunction b)
    {
        if (a.Kind != b.Kind)
        {
            return false;
        }

        switch (a.Kind)
        {
            case TransformKind.Rotate:
                if (a.Angle == 0 || b.Angle == 0)
                {
                    return true;
                }

                return SameAxis(a, b);
            case TransformKind.Skew:
                // Transforms 2 §10: skew(), skewX() and skewY() share no primitive, so only the same function pairs up.
                return a.C == b.C;
            default:
                return true;
        }
    }

    private static bool SameAxis(TransformFunction a, TransformFunction b)
    {
        double la = Math.Sqrt((a.A * a.A) + (a.B * a.B) + (a.C * a.C));
        double lb = Math.Sqrt((b.A * b.A) + (b.B * b.B) + (b.C * b.C));
        if (la == 0 || lb == 0)
        {
            return true;
        }

        return Math.Abs((a.A / la) - (b.A / lb)) < 1e-9 && Math.Abs((a.B / la) - (b.B / lb)) < 1e-9 && Math.Abs((a.C / la) - (b.C / lb)) < 1e-9;
    }

    private static void LerpFunction(TransformFunction r, TransformFunction? a, TransformFunction? b, double t, in InterpolationContext ctx)
    {
        switch (r.Kind)
        {
            case TransformKind.Translate:
            {
                Length ax = a?.X ?? Length.Zero, ay = a?.Y ?? Length.Zero, bx = b?.X ?? Length.Zero, by = b?.Y ?? Length.Zero;
                r.X = LerpLength(ax, bx, t, false);
                r.Y = LerpLength(ay, by, t, false);
                r.Z = Lerp(a?.Z ?? 0, b?.Z ?? 0, t);
                break;
            }

            case TransformKind.Scale:
                r.A = Lerp(a?.A ?? 1, b?.A ?? 1, t);
                r.B = Lerp(a?.B ?? 1, b?.B ?? 1, t);
                r.C = Lerp(a?.C ?? 1, b?.C ?? 1, t);
                break;
            case TransformKind.Rotate:
            {
                // The axis comes from whichever side has a non-zero angle (an identity rotation takes the other's axis).
                TransformFunction axis = a is not null && a.Angle != 0 ? a : b ?? a!;
                // The axis of an interpolated rotation is a unit vector, as the slerp of two axes gives it.
                double length = Math.Sqrt((axis.A * axis.A) + (axis.B * axis.B) + (axis.C * axis.C));
                double unit = length > 0 ? 1 / length : 0;
                r.A = axis.A * unit;
                r.B = axis.B * unit;
                r.C = axis.C * unit;
                r.Angle = Lerp(a?.Angle ?? 0, b?.Angle ?? 0, t);
                break;
            }

            case TransformKind.Skew:
                r.A = Lerp(a?.A ?? 0, b?.A ?? 0, t);
                r.B = Lerp(a?.B ?? 0, b?.B ?? 0, t);
                r.C = (a ?? b)!.C;
                break;
            case TransformKind.Perspective:
            {
                // Transforms 2 §9: perspective interpolates as the inverse of its length, so `none` (infinite) is 0.
                double ia = a is { Z: > 0 } ? 1 / a.Z : 0;
                double ib = b is { Z: > 0 } ? 1 / b.Z : 0;
                double inv = Lerp(ia, ib, t);
                // §12.2: a length under 1px is taken as 1px, an extrapolated one too.
                r.Z = inv > 0 ? Math.Max(1, 1 / inv) : 0;
                break;
            }

            default:
            {
                Span<double> ma = stackalloc double[16];
                Span<double> mb = stackalloc double[16];
                Span<double> mr = stackalloc double[16];
                TransformMath.Load(a?.M ?? Matrix4x4.Identity, ma);
                TransformMath.Load(b?.M ?? Matrix4x4.Identity, mb);
                r.M = TransformMath.InterpolateMatrices(ma, mb, t, mr) ? TransformMath.Store(mr) : t < 0.5 ? a?.M ?? Matrix4x4.Identity : b?.M ?? Matrix4x4.Identity;
                break;
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- rotations

    // The unit quaternion (x, y, z, w) of a rotation.
    private static (double X, double Y, double Z, double W) Quaternion(TransformFunction f)
    {
        double length = Math.Sqrt((f.A * f.A) + (f.B * f.B) + (f.C * f.C));
        double s = length > 0 ? Math.Sin(f.Angle / 2) / length : 0;
        return (f.A * s, f.B * s, f.C * s, length > 0 ? Math.Cos(f.Angle / 2) : 1);
    }

    private static void SetRotation(TransformFunction f, (double X, double Y, double Z, double W) q)
    {
        double length = Math.Sqrt((q.X * q.X) + (q.Y * q.Y) + (q.Z * q.Z));
        double angle = 2 * Math.Atan2(length, q.W);
        bool still = length < 1e-9;
        f.A = still ? 0 : q.X / length;
        f.B = still ? 0 : q.Y / length;
        f.C = still ? 1 : q.Z / length;
        f.Angle = still ? 0 : angle;
    }

    // The rotation of first applied around second, as the list [first second] would compose them.
    private static void ComposeRotations(TransformFunction result, TransformFunction first, TransformFunction second)
    {
        (double ax, double ay, double az, double aw) = Quaternion(first);
        (double bx, double by, double bz, double bw) = Quaternion(second);
        SetRotation(result, (
            (aw * bx) + (ax * bw) + (ay * bz) - (az * by),
            (aw * by) - (ax * bz) + (ay * bw) + (az * bx),
            (aw * bz) + (ax * by) - (ay * bx) + (az * bw),
            (aw * bw) - (ax * bx) - (ay * by) - (az * bz)));
    }

    private static void SlerpRotations(TransformFunction result, TransformFunction from, TransformFunction to, double t)
    {
        (double X, double Y, double Z, double W) a = Quaternion(from), b = Quaternion(to);
        double dot = Math.Clamp((a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z) + (a.W * b.W), -1, 1);
        double theta = Math.Acos(dot), sin = Math.Sin(theta);

        // Equal or opposite quaternions leave no arc to follow: the first stands until halfway.
        double wa = sin > 1e-9 ? Math.Sin((1 - t) * theta) / sin : t < 0.5 ? 1 : 0;
        double wb = sin > 1e-9 ? Math.Sin(t * theta) / sin : 1 - wa;
        SetRotation(result, ((a.X * wa) + (b.X * wb), (a.Y * wa) + (b.Y * wb), (a.Z * wa) + (b.Z * wb), (a.W * wa) + (b.W * wb)));
    }

    // ---------------------------------------------------------------------------------------------------------------- shadows

    private static bool ShadowsInterpolable(ShadowList a, ShadowList b)
    {
        int n = Math.Min(a.Items.Length, b.Items.Length);
        for (int i = 0; i < n; i++)
        {
            if (a.Items[i].Inset != b.Items[i].Inset)
            {
                return false;
            }
        }

        return true;
    }

    // CSS Backgrounds 3 §7.2 (box-shadow) and Text Decoration 3 (text-shadow): lists of different length are padded with
    // transparent shadows of zero offset and blur; each shadow's color is interpolated premultiplied and its lengths linearly.
    private static ShadowList LerpShadows(ShadowList a, ShadowList b, double t, ColorValue current)
    {
        int n = Math.Max(a.Items.Length, b.Items.Length);
        if (n == 0)
        {
            return a;
        }

        var items = new ShadowSpec[n];
        for (int i = 0; i < n; i++)
        {
            ShadowSpec x = i < a.Items.Length ? a.Items[i] : new ShadowSpec(new ColorValue(0, 0, 0, 0), 0, 0, 0, 0, b.Items[i].Inset);
            ShadowSpec y = i < b.Items.Length ? b.Items[i] : new ShadowSpec(new ColorValue(0, 0, 0, 0), 0, 0, 0, 0, a.Items[i].Inset);
            ColorValue cx = x.Color.Resolve(current);
            ColorValue cy = y.Color.Resolve(current);
            items[i] = new ShadowSpec(
                x.Color.IsCurrentColor && y.Color.IsCurrentColor ? x.Color : LerpColor(cx, cy, t),
                Lerp(x.OffsetX, y.OffsetX, t),
                Lerp(x.OffsetY, y.OffsetY, t),
                Math.Max(0, Lerp(x.Blur, y.Blur, t)),
                Lerp(x.Spread, y.Spread, t),
                x.Inset);
        }

        return new ShadowList(items);
    }

    // CSS Values 4 section 3.3: accumulation sums shadow by shadow, the shorter list padded with transparent shadows.
    private static ShadowList AccumulateShadows(ShadowList a, ShadowList b, ColorValue current)
    {
        var items = new ShadowSpec[Math.Max(a.Items.Length, b.Items.Length)];
        for (int i = 0; i < items.Length; i++)
        {
            if (i >= a.Items.Length || i >= b.Items.Length)
            {
                items[i] = i < a.Items.Length ? a.Items[i] : b.Items[i];
                continue;
            }

            ShadowSpec x = a.Items[i], y = b.Items[i];
            items[i] = new ShadowSpec(AddColors(x.Color.Resolve(current), y.Color.Resolve(current)), x.OffsetX + y.OffsetX, x.OffsetY + y.OffsetY,
                x.Blur + y.Blur, x.Spread + y.Spread, x.Inset);
        }

        return new ShadowList(items);
    }

    // Filter Effects 1 section "Addition" and "Accumulation": add appends the lists; accumulate sums function by function around each
    // function's identity when the lists agree, and replaces otherwise.
    private static FilterSpec CombineFilters(FilterSpec a, FilterSpec b, bool accumulate)
    {
        if (a.IsNone)
        {
            return b;
        }

        if (b.IsNone)
        {
            return a;
        }

        if (!accumulate)
        {
            return a.Functions.Length + b.Functions.Length <= FilterSpec.MaxFunctions
                ? new FilterSpec([.. a.Functions, .. b.Functions], a.Text + " " + b.Text)
                : b;
        }

        if (!FiltersInterpolable(a, b))
        {
            return b;
        }

        var fns = new FilterFunction[Math.Max(a.Functions.Length, b.Functions.Length)];
        var sb = new StringBuilder();
        for (int i = 0; i < fns.Length; i++)
        {
            FilterKind kind = i < a.Functions.Length ? a.Functions[i].Kind : b.Functions[i].Kind;
            FilterFunction x = i < a.Functions.Length ? a.Functions[i] : Identity(kind);
            FilterFunction y = i < b.Functions.Length ? b.Functions[i] : Identity(kind);
            double amount = x.Amount + y.Amount - NeutralAmount(kind);
            amount = kind switch
            {
                FilterKind.Grayscale or FilterKind.Invert or FilterKind.Opacity or FilterKind.Sepia => Math.Clamp(amount, 0, 1),
                FilterKind.HueRotate => amount,
                _ => Math.Max(0, amount),
            };
            fns[i] = new FilterFunction(kind, amount, x.OffsetX + y.OffsetX, x.OffsetY + y.OffsetY, x.Color, null);
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(FilterText(fns[i]));
        }

        return new FilterSpec(fns, sb.ToString());
    }

    // ---------------------------------------------------------------------------------------------------------------- filters

    private static double NeutralAmount(FilterKind k) => k switch
    {
        FilterKind.Brightness or FilterKind.Contrast or FilterKind.Opacity or FilterKind.Saturate => 1,
        _ => 0,
    };

    private static bool FiltersInterpolable(FilterSpec a, FilterSpec b)
    {
        int n = Math.Min(a.Functions.Length, b.Functions.Length);
        for (int i = 0; i < n; i++)
        {
            if (a.Functions[i].Kind != b.Functions[i].Kind || a.Functions[i].Kind == FilterKind.Url)
            {
                return false;
            }
        }

        // The tail of the longer list is paired with identity functions, which url() has none of.
        FilterFunction[] longer = a.Functions.Length >= b.Functions.Length ? a.Functions : b.Functions;
        for (int i = n; i < longer.Length; i++)
        {
            if (longer[i].Kind == FilterKind.Url)
            {
                return false;
            }
        }

        return true;
    }

    // Filter Effects 1 §"Interpolation": function by function with identity padding; amounts keep their ranges.
    private static FilterSpec LerpFilters(FilterSpec a, FilterSpec b, double t, ColorValue current)
    {
        int n = Math.Max(a.Functions.Length, b.Functions.Length);
        if (n == 0)
        {
            return a;
        }

        var fns = new FilterFunction[n];
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            FilterKind kind = i < a.Functions.Length ? a.Functions[i].Kind : b.Functions[i].Kind;
            FilterFunction x = i < a.Functions.Length ? a.Functions[i] : Identity(kind);
            FilterFunction y = i < b.Functions.Length ? b.Functions[i] : Identity(kind);
            double amount = Lerp(x.Amount, y.Amount, t);
            amount = kind switch
            {
                FilterKind.Grayscale or FilterKind.Invert or FilterKind.Opacity or FilterKind.Sepia => Math.Clamp(amount, 0, 1),
                FilterKind.HueRotate => amount,
                _ => Math.Max(0, amount),
            };
            ColorValue color = kind == FilterKind.DropShadow ? LerpColor(x.Color.Resolve(current), y.Color.Resolve(current), t) : x.Color;
            fns[i] = new FilterFunction(kind, amount, Lerp(x.OffsetX, y.OffsetX, t), Lerp(x.OffsetY, y.OffsetY, t), color, null);
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(FilterText(fns[i]));
        }

        return new FilterSpec(fns, sb.ToString());
    }

    private static FilterFunction Identity(FilterKind k) => new(k, NeutralAmount(k), 0, 0, new ColorValue(0, 0, 0, 0), null);

    private static readonly string[] FilterNames = ["blur", "brightness", "contrast", "grayscale", "hue-rotate", "invert", "opacity", "saturate", "sepia", "drop-shadow", "url"];

    // The same canonical text the filter parser writes, so an interpolated value and a parsed one compare equal.
    private static string FilterText(FilterFunction f) => f.Kind switch
    {
        FilterKind.Blur => "blur(" + CssText.Px(f.Amount) + ")",
        FilterKind.HueRotate => "hue-rotate(" + CssText.Number(f.Amount * 180 / Math.PI) + "deg)",
        FilterKind.DropShadow => "drop-shadow(" + f.Color.ToCss() + " " + CssText.Px(f.OffsetX) + " " + CssText.Px(f.OffsetY) + " " + CssText.Px(f.Amount) + ")",
        FilterKind.Url => f.UrlText,
        _ => FilterNames[(int)f.Kind] + "(" + CssText.Number(f.Amount) + ")",
    };

    // ---------------------------------------------------------------------------------------------------------------- clip-path

    // CSS Shapes 1 §"Interpolation of basic shapes": the same shape function with the same number of values and the same reference box.
    private static bool ClipPathsInterpolable(ClipPathSpec a, ClipPathSpec b)
    {
        a = AsInset(a);
        b = AsInset(b);
        AsOneFunction(ref a, ref b);
        if (a.Kind != ClipPathKind.Shape || b.Kind != ClipPathKind.Shape || a.Shape != b.Shape || a.Box != b.Box)
        {
            return false;
        }

        switch (a.Shape)
        {
            case ShapeKind.Inset:
                return (a.Radii.Length == b.Radii.Length || a.Radii.Length == 0 || b.Radii.Length == 0) && AllLengths(a.Lengths) && AllLengths(b.Lengths) && AllLengths(a.Radii) && AllLengths(b.Radii);
            case ShapeKind.Circle:
            case ShapeKind.Ellipse:
                return a.RadiusKeyX == 0 && a.RadiusKeyY == 0 && b.RadiusKeyX == 0 && b.RadiusKeyY == 0 && AllLengths(a.Lengths) && AllLengths(b.Lengths)
                    && a.Center.X.FromEnd == b.Center.X.FromEnd && a.Center.Y.FromEnd == b.Center.Y.FromEnd;
            case ShapeKind.Polygon:
                return a.Points.Length == b.Points.Length && a.EvenOdd == b.EvenOdd && AllLengths(a.Points) && AllLengths(b.Points);
            case ShapeKind.Path:
                return a.EvenOdd == b.EvenOdd && a.PathZoom == b.PathZoom && PathsHaveSameStructure(a.PathData, b.PathData);
            case ShapeKind.ShapeFunction:
                return a.EvenOdd == b.EvenOdd && a.From.X.FromEnd == b.From.X.FromEnd && a.From.Y.FromEnd == b.From.Y.FromEnd && CommandsMatch(a.Commands, b.Commands);
            default:
                return false;
        }
    }

    private static ClipPathSpec Rounded(ClipPathSpec s)
    {
        if (s.Radii.Length != 0)
        {
            return s;
        }

        var square = new Length[8];
        Array.Fill(square, Length.Zero);
        return new ClipPathSpec(ClipPathKind.Shape, s.Text) { Shape = s.Shape, Box = s.Box, Lengths = s.Lengths, Radii = square };
    }

    // CSS Shapes 2 path(): two paths interpolate when they have the same commands in the same order.
    private static bool PathsHaveSameStructure(string? a, string? b) => a is not null && b is not null && PathInterpolation.Matches(a, b);

    private static bool AllLengths(Length[] items)
    {
        foreach (Length l in items)
        {
            if (!LengthLike(l, false))
            {
                return false;
            }
        }

        return true;
    }

    private static Length[] LerpAll(Length[] a, Length[] b, double t, bool nonNegative)
    {
        var r = new Length[a.Length];
        for (int i = 0; i < r.Length; i++)
        {
            r[i] = LerpLength(a[i], b[i], t, nonNegative);
        }

        return r;
    }

    // A path() beside a shape() takes the form of a shape() with the same commands.
    private static void AsOneFunction(ref ClipPathSpec a, ref ClipPathSpec b)
    {
        if (a.Shape == ShapeKind.Path && b.Shape == ShapeKind.ShapeFunction)
        {
            a = AsShapeFunction(a, b);
        }
        else if (b.Shape == ShapeKind.Path && a.Shape == ShapeKind.ShapeFunction)
        {
            b = AsShapeFunction(b, a);
        }
    }

    private static ClipPathSpec AsShapeFunction(ClipPathSpec path, ClipPathSpec other)
    {
        if (path.Kind != ClipPathKind.Shape || path.PathData is null || PathInterpolation.ToShape(path.PathData, path.PathZoom, ClipPathSpec.MaxPoints, out PositionSpec from) is not { } commands)
        {
            return path;
        }

        return new ClipPathSpec(ClipPathKind.Shape, path.Text) { Shape = ShapeKind.ShapeFunction, Box = path.Box, From = from, Commands = commands, EvenOdd = path.EvenOdd };
    }

    // CSS Shapes 1 §4: rect() and xywh() interpolate as the inset() they are equivalent to.
    private static ClipPathSpec AsInset(ClipPathSpec s)
    {
        if (s.Kind != ClipPathKind.Shape || s.Shape is not (ShapeKind.Rect or ShapeKind.Xywh) || s.Lengths.Length != 4)
        {
            return s;
        }

        Length[] l = s.Lengths;
        Length[] insets = s.Shape == ShapeKind.Xywh
            ? [l[1], FromFarEdge(l[0], l[2]), FromFarEdge(l[1], l[3]), l[0]]
            : [l[0].IsAuto ? Length.Zero : l[0], l[1].IsAuto ? Length.Zero : FromFarEdge(l[1], Length.Zero), l[2].IsAuto ? Length.Zero : FromFarEdge(l[2], Length.Zero), l[3].IsAuto ? Length.Zero : l[3]];
        return new ClipPathSpec(ClipPathKind.Shape, ShapeText.Inset(insets, s.Radii)) { Shape = ShapeKind.Inset, Box = s.Box, Lengths = insets, Radii = s.Radii };
    }

    // 100% - a - b.
    private static Length FromFarEdge(Length a, Length b)
    {
        bool zero = b.Kind == LengthKind.Px && b.Value == 0;
        if (a.Kind == LengthKind.Percent && (zero || b.Kind == LengthKind.Percent))
        {
            return Length.FromPercent(100 - a.Value - (zero ? 0 : b.Value));
        }

        string text = "calc(100% - " + UnzoomedCss(a) + (zero ? string.Empty : " - " + UnzoomedCss(b)) + ")";
        return CssQuantity.TryParse(CssTree.ParseComponentValueList(text).Values, QuantityKinds.LengthPercentage, out CssQuantity q)
            ? new Length(LengthKind.Calc, 0, new CalcValue(q, LengthContext.Default, AnimZoom))
            : Length.Zero;
    }

    private static ClipPathSpec LerpClipPaths(ClipPathSpec a, ClipPathSpec b, double t) => MixClipPaths(a, b, t, add: false);

    // Web Animations 1 "add" and "accumulate": the values of two shapes that could be interpolated are summed, one by one. Two path()s are not summed.
    private static bool ClipPathsAddable(ClipPathSpec a, ClipPathSpec b) =>
        ClipPathsInterpolable(a, b) && a.Shape is not (ShapeKind.Path or ShapeKind.ShapeFunction);

    private static ClipPathSpec MixClipPaths(ClipPathSpec a, ClipPathSpec b, double t, bool add)
    {
        a = AsInset(a);
        b = AsInset(b);
        AsOneFunction(ref a, ref b);
        if (a.Shape == ShapeKind.Inset && a.Radii.Length != b.Radii.Length)
        {
            (a, b) = (Rounded(a), Rounded(b));
        }

        var sb = new StringBuilder();
        switch (a.Shape)
        {
            case ShapeKind.Path:
            {
                // The data stays in the units it was written in; the shape keeps the zoom that scales it when it is drawn.
                string d = PathInterpolation.Mix(a.PathData!, b.PathData!, t);
                string boxText = a.Box == GeometryBox.BorderBox ? string.Empty : " " + OffsetPathSpec.CoordBoxName(a.Box);
                return new ClipPathSpec(ClipPathKind.Shape, "path(" + (a.EvenOdd ? "evenodd, " : string.Empty) + "\"" + d + "\")" + boxText) { Shape = ShapeKind.Path, Box = a.Box, PathData = d, PathZoom = a.PathZoom, EvenOdd = a.EvenOdd };
            }

            case ShapeKind.Inset:
            {
                Length[] l = MixAll(a.Lengths, b.Lengths, t, false, add);
                for (int i = 0; i < l.Length; i++)
                {
                    // CSS Values 4 §10.12: a percentage with no length beside it serializes as the percentage.
                    if (l[i].Kind == LengthKind.Calc && ShapeText.TryParts(l[i], out double percent, out double px) && px == 0 && percent != 0)
                    {
                        l[i] = Length.FromPercent(percent);
                    }
                }

                Length[] r = MixAll(a.Radii, b.Radii, t, true, add);
                return new ClipPathSpec(ClipPathKind.Shape, ShapeText.Inset(l, r)) { Shape = ShapeKind.Inset, Box = a.Box, Lengths = l, Radii = r };
            }

            case ShapeKind.Circle:
            case ShapeKind.Ellipse:
            {
                Length[] radii = MixAll(a.Lengths, b.Lengths, t, true, add);
                var center = new PositionSpec(
                    new PositionAxis(MixOne(a.Center.X.Offset, b.Center.X.Offset, t, false, add), a.Center.X.FromEnd),
                    new PositionAxis(MixOne(a.Center.Y.Offset, b.Center.Y.Offset, t, false, add), a.Center.Y.FromEnd));
                for (int k = 0; k < radii.Length; k++)
                {
                    sb.Append(k > 0 ? " " : string.Empty).Append(radii[k].ToCss());
                }

                bool given = a.CenterGiven || b.CenterGiven;
                return new ClipPathSpec(ClipPathKind.Shape, ShapeText.Round(a.Shape == ShapeKind.Circle, sb.ToString(), center, given)) { Shape = a.Shape, Box = a.Box, Lengths = radii, Center = center, CenterGiven = given };
            }

            case ShapeKind.ShapeFunction:
            {
                var from = new PositionSpec(
                    new PositionAxis(LerpLength(a.From.X.Offset, b.From.X.Offset, t, false), a.From.X.FromEnd),
                    new PositionAxis(LerpLength(a.From.Y.Offset, b.From.Y.Offset, t, false), a.From.Y.FromEnd));
                ShapeCommand[] commands = LerpCommands(a.Commands, b.Commands, t);
                string box = a.Box == GeometryBox.BorderBox ? string.Empty : " " + OffsetPathSpec.CoordBoxName(a.Box);
                return new ClipPathSpec(ClipPathKind.Shape, ShapeText.Function(a.EvenOdd, from, commands) + box) { Shape = ShapeKind.ShapeFunction, Box = a.Box, From = from, Commands = commands, EvenOdd = a.EvenOdd };
            }

            default:
            {
                Length[] pts = MixAll(a.Points, b.Points, t, false, add);
                sb.Append("polygon(").Append(a.EvenOdd ? "evenodd, " : string.Empty);
                for (int k = 0; k < pts.Length / 2; k++)
                {
                    sb.Append(k > 0 ? ", " : string.Empty).Append(pts[k * 2].ToCss()).Append(' ').Append(pts[(k * 2) + 1].ToCss());
                }

                sb.Append(')');
                return new ClipPathSpec(ClipPathKind.Shape, sb.ToString()) { Shape = ShapeKind.Polygon, Box = a.Box, Points = pts, EvenOdd = a.EvenOdd };
            }
        }
    }

    private static Length MixOne(Length a, Length b, double t, bool nonNegative, bool add) => add ? AddLengths(a, b, nonNegative) : LerpLength(a, b, t, nonNegative);

    private static Length[] MixAll(Length[] a, Length[] b, double t, bool nonNegative, bool add)
    {
        var r = new Length[a.Length];
        for (int i = 0; i < r.Length; i++)
        {
            r[i] = MixOne(a[i], b[i], t, nonNegative, add);
        }

        return r;
    }

    // CSS Shapes 2 "Interpolating the shape() Function": the same command keywords and by/to in the same order, with as many control points.
    private static bool CommandsMatch(ShapeCommand[] a, ShapeCommand[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            ShapeCommand x = a[i], y = b[i];
            if (x.Op != y.Op || x.By != y.By || x.HasC2 != y.HasC2 || x.Ends != y.Ends || x.C1From != y.C1From || x.C2From != y.C2From)
            {
                return false;
            }
        }

        return true;
    }

    private static ShapeCommand[] LerpCommands(ShapeCommand[] a, ShapeCommand[] b, double t)
    {
        var r = new ShapeCommand[a.Length];
        for (int i = 0; i < r.Length; i++)
        {
            ShapeCommand x = a[i], y = b[i];
            r[i] = new ShapeCommand
            {
                Op = x.Op,
                By = x.By,
                HasC2 = x.HasC2,

                // Arc sweep and size that differ are cw and large all the way between the ends.
                Clockwise = t <= 0 ? x.Clockwise : t >= 1 ? y.Clockwise : x.Clockwise || y.Clockwise,
                Large = t <= 0 ? x.Large : t >= 1 ? y.Large : x.Large || y.Large,
                X = LerpLength(x.X, y.X, t, false),
                Y = LerpLength(x.Y, y.Y, t, false),
                C1X = LerpLength(x.C1X, y.C1X, t, false),
                C1Y = LerpLength(x.C1Y, y.C1Y, t, false),
                C2X = LerpLength(x.C2X, y.C2X, t, false),
                C2Y = LerpLength(x.C2Y, y.C2Y, t, false),
                RadiusX = LerpLength(x.RadiusX, y.RadiusX, t, true),
                RadiusY = LerpLength(x.RadiusY, y.RadiusY, t, true),
                RotateDegrees = Lerp(x.RotateDegrees, y.RotateDegrees, t),
                Ends = x.Ends,
                C1From = x.C1From,
                C2From = x.C2From,
                RadiusPair = x.RadiusPair || y.RadiusPair,
            };
        }

        return r;
    }
}
