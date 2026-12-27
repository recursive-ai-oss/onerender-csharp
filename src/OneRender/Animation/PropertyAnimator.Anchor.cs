using OneRender.Style;

namespace OneRender.Animation;

// Lengths written with anchor() or anchor-size() have no value until layout has placed the anchor, so they are interpolated as expressions:
// the animated value is (1 - p) of one side plus p of the other, and layout evaluates both against the anchors of the moment
// (CSS Anchor Positioning 1 §3.2 and §5.1; CSS Values 4 "Interpolation").
internal static partial class PropertyAnimator
{
    // A transition that is interrupted again and again nests one interpolation inside the next; past this depth the change is discrete.
    private const int MaxAnchorDepth = 32;

    private static AnchorExpr? AnchorExprOf(in ComputedValues v, PropertyId id) =>
        v.AnchorData is { Exprs: not null } a && AnchorStyle.SlotOf(id) is { } slot ? a.ExprOf(slot) : null;

    private static bool SameAnchorExpr(in ComputedValues a, in ComputedValues b, PropertyId id)
    {
        AnchorExpr? x = AnchorExprOf(in a, id), y = AnchorExprOf(in b, id);
        return ReferenceEquals(x, y) || (x is not null && y is not null && string.Equals(x.ToCss(), y.ToCss(), StringComparison.Ordinal));
    }

    private static bool AnchorSideInterpolable(AnchorExpr? e, Length l)
    {
        if (e is null)
        {
            return l.Kind is LengthKind.Px or LengthKind.Percent;
        }

        int nodes = 0;
        return Fits(e, 0, ref nodes);

        static bool Fits(AnchorExpr e, int depth, ref int nodes)
        {
            if (depth > MaxAnchorDepth || ++nodes > AnchorExpr.MaxNodes / 2)
            {
                return false;
            }

            foreach (AnchorExpr arg in e.Args)
            {
                if (!Fits(arg, depth + 1, ref nodes))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private static void InterpolateAnchorExpr(PropertyId id, in ComputedValues from, in ComputedValues to, double progress, ref ComputedValues result)
    {
        AnchorSlot slot = AnchorStyle.SlotOf(id)!.Value;
        AnchorExpr? x = AnchorExprOf(in from, id), y = AnchorExprOf(in to, id);
        AnchorExpr mixed = progress == 0 && x is not null ? x
            : progress == 1 && y is not null ? y
            : Node(AnchorExpr.K.Add,
                Node(AnchorExpr.K.Mul, AnchorExpr.Leaf(AnchorExpr.K.Number, 1 - progress), x ?? LengthExpr(GetLength(in from, id))),
                Node(AnchorExpr.K.Mul, AnchorExpr.Leaf(AnchorExpr.K.Number, progress), y ?? LengthExpr(GetLength(in to, id))));

        // The length itself stays what a value with an anchor function computes to: the initial one.
        ComputedValues carrier = x is not null ? from : to;
        SetLength(ref result, id, GetLength(in carrier, id));
        AnchorStyle style = (result.AnchorData ?? AnchorStyle.Default).Clone();
        style.SetExpr(slot, mixed);
        result.AnchorData = style;
    }

    private static AnchorExpr Node(AnchorExpr.K kind, AnchorExpr left, AnchorExpr right) => new() { Kind = kind, Args = [left, right] };

    private static AnchorExpr LengthExpr(Length l) => AnchorExpr.Leaf(l.Kind == LengthKind.Percent ? AnchorExpr.K.Percent : AnchorExpr.K.Px, l.Value);
}
