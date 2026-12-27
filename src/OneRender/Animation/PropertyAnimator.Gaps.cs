using OneRender.Style;

namespace OneRender.Animation;

internal static partial class PropertyAnimator
{
    // The longest list an interpolation may expand to, the bound a parsed list has.
    private const int MaxRuleLength = 2048;

    // CSS Gaps 1 §4.7: rule widths and colors interpolate as repeatable lists after their integer repeaters are expanded. With an auto repeater
    // on both sides the leading, repeated and trailing values are paired separately; the ends must be equally long, else the pair is discrete.
    private static bool RuleListsInterpolable<T>(RuleList<T> a, RuleList<T> b)
    {
        if (a.HasAuto != b.HasAuto)
        {
            return false;
        }

        if (a.HasAuto)
        {
            return a.Lead.Length == b.Lead.Length && a.Trail.Length == b.Trail.Length && CommonLength(a.Auto.Length, b.Auto.Length) <= MaxRuleLength;
        }

        return CommonLength(a.Lead.Length, b.Lead.Length) <= MaxRuleLength;
    }

    private static T[] LerpItems<T>(T[] a, T[] b, Func<T, T, T> lerp)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return [];
        }

        var result = new T[CommonLength(a.Length, b.Length)];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = lerp(a[i % a.Length], b[i % b.Length]);
        }

        return result;
    }

    private static RuleList<T> LerpRules<T>(RuleList<T> a, RuleList<T> b, Func<T, T, T> lerp) =>
        new(LerpItems(a.Lead, b.Lead, lerp), LerpItems(a.Auto, b.Auto, lerp), LerpItems(a.Trail, b.Trail, lerp));

    // A width is snapped as a border width, as the specified one is.
    private static double LerpRuleWidth(double a, double b, double t)
    {
        double w = Lerp(a, b, t);
        // Easing curves reach their progress only approximately, so a whole pixel reached from just below still counts.
        return w <= 0 ? 0 : w < 1 ? 1 : Math.Floor(w + 0.001);
    }

    private static void InterpolateRuleWidths(PropertyId id, in ComputedValues from, in ComputedValues to, double t, ref ComputedValues result)
    {
        if (id == PropertyId.ColumnRuleWidth)
        {
            result.ColumnRules = result.ColumnRules.WithWidths(LerpRules(from.ColumnRules.Widths, to.ColumnRules.Widths, (a, b) => LerpRuleWidth(a, b, t)));
        }
        else
        {
            result.RowRules = result.RowRules.WithWidths(LerpRules(from.RowRules.Widths, to.RowRules.Widths, (a, b) => LerpRuleWidth(a, b, t)));
        }
    }

    private static void InterpolateRuleColors(PropertyId id, in ComputedValues from, in ComputedValues to, double t, ref ComputedValues result, ColorValue current)
    {
        ColorValue Mix(ColorValue a, ColorValue b) => a.IsCurrentColor && b.IsCurrentColor
            ? a
            : LerpColor(a.IsCurrentColor ? current : a, b.IsCurrentColor ? current : b, t);

        if (id == PropertyId.ColumnRuleColor)
        {
            result.ColumnRules = result.ColumnRules.WithColors(LerpRules(from.ColumnRules.Colors, to.ColumnRules.Colors, Mix));
        }
        else
        {
            result.RowRules = result.RowRules.WithColors(LerpRules(from.RowRules.Colors, to.RowRules.Colors, Mix));
        }
    }

    private static RuleInset GetRuleInset(in ComputedValues v, PropertyId id)
    {
        RuleInsets i = id <= PropertyId.ColumnRuleInsetJunctionEnd ? v.ColumnRuleInsets : v.RowRuleInsets;
        return id switch
        {
            PropertyId.ColumnRuleInsetCapStart or PropertyId.RowRuleInsetCapStart => i.CapStart,
            PropertyId.ColumnRuleInsetCapEnd or PropertyId.RowRuleInsetCapEnd => i.CapEnd,
            PropertyId.ColumnRuleInsetJunctionStart or PropertyId.RowRuleInsetJunctionStart => i.JunctionStart,
            _ => i.JunctionEnd,
        };
    }

    private static void SetRuleInset(ref ComputedValues v, PropertyId id, RuleInset value)
    {
        bool column = id <= PropertyId.ColumnRuleInsetJunctionEnd;
        RuleInsets i = column ? v.ColumnRuleInsets : v.RowRuleInsets;
        i = id switch
        {
            PropertyId.ColumnRuleInsetCapStart or PropertyId.RowRuleInsetCapStart => i with { CapStart = value },
            PropertyId.ColumnRuleInsetCapEnd or PropertyId.RowRuleInsetCapEnd => i with { CapEnd = value },
            PropertyId.ColumnRuleInsetJunctionStart or PropertyId.RowRuleInsetJunctionStart => i with { JunctionStart = value },
            _ => i with { JunctionEnd = value },
        };
        if (column)
        {
            v.ColumnRuleInsets = i;
        }
        else
        {
            v.RowRuleInsets = i;
        }
    }
}
