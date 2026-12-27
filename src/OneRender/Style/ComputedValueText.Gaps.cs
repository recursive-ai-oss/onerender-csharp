using System.Text;

namespace OneRender.Style;

internal static partial class ComputedValueText
{
    private static readonly string[] RuleBreaks = ["normal", "none", "intersection"];
    private static readonly string[] RuleVisibilities = ["normal", "all", "around", "between"];

    // The longhands of CSS Gaps 1. Lists keep their repeat() notations (§4.5); a color is its used color, currentcolor included.
    private static string? GapText(PropertyId id, in ComputedValues v)
    {
        ColorValue color = v.Color;
        return id switch
        {
            PropertyId.ColumnRuleWidth => ListText(v.ColumnRules.Widths, color, static (w, _) => CssText.Px(w)),
            PropertyId.RowRuleWidth => ListText(v.RowRules.Widths, color, static (w, _) => CssText.Px(w)),
            PropertyId.ColumnRuleStyle => ListText(v.ColumnRules.Styles, color, static (s, _) => BorderStyles[(int)s]),
            PropertyId.RowRuleStyle => ListText(v.RowRules.Styles, color, static (s, _) => BorderStyles[(int)s]),
            PropertyId.ColumnRuleColor => ListText(v.ColumnRules.Colors, color, static (c, current) => (c.IsCurrentColor ? current : c).ToCss()),
            PropertyId.RowRuleColor => ListText(v.RowRules.Colors, color, static (c, current) => (c.IsCurrentColor ? current : c).ToCss()),
            PropertyId.ColumnRuleBreak => RuleBreaks[(int)v.ColumnRuleBreak],
            PropertyId.RowRuleBreak => RuleBreaks[(int)v.RowRuleBreak],
            PropertyId.ColumnRuleVisibilityItems => RuleVisibilities[(int)v.ColumnRuleVisibility],
            PropertyId.RowRuleVisibilityItems => RuleVisibilities[(int)v.RowRuleVisibility],
            PropertyId.RuleOverlap => v.RuleColumnOverRow ? "column-over-row" : "row-over-column",
            PropertyId.ColumnRuleInsetCapStart => InsetText(v.ColumnRuleInsets.CapStart),
            PropertyId.ColumnRuleInsetCapEnd => InsetText(v.ColumnRuleInsets.CapEnd),
            PropertyId.ColumnRuleInsetJunctionStart => InsetText(v.ColumnRuleInsets.JunctionStart),
            PropertyId.ColumnRuleInsetJunctionEnd => InsetText(v.ColumnRuleInsets.JunctionEnd),
            PropertyId.RowRuleInsetCapStart => InsetText(v.RowRuleInsets.CapStart),
            PropertyId.RowRuleInsetCapEnd => InsetText(v.RowRuleInsets.CapEnd),
            PropertyId.RowRuleInsetJunctionStart => InsetText(v.RowRuleInsets.JunctionStart),
            PropertyId.RowRuleInsetJunctionEnd => InsetText(v.RowRuleInsets.JunctionEnd),
            _ => null,
        };
    }

    private static string ListText<T>(RuleList<T> list, ColorValue current, Func<T, ColorValue, string> item)
    {
        var sb = new StringBuilder();
        int at = 0;
        T At(int i) => i < list.Lead.Length ? list.Lead[i]
            : i < list.Lead.Length + list.Auto.Length ? list.Auto[i - list.Lead.Length]
            : list.Trail[i - list.Lead.Length - list.Auto.Length];

        void Items(int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(item(At(at + i), current));
            }
        }

        void Entry(int times, int count, bool auto)
        {
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }

            if (auto)
            {
                sb.Append("repeat(auto, ");
            }
            else if (times > 0)
            {
                sb.Append("repeat(").Append(CssText.Number(times)).Append(", ");
            }

            Items(count);
            if (auto || times > 0)
            {
                sb.Append(')');
            }

            at += count * Math.Max(1, times);
        }

        if (list.Runs is { } runs)
        {
            foreach (RuleRun run in runs)
            {
                Entry(Math.Max(0, run.Times), run.Count, run.Times == RuleRun.Auto);
            }
        }
        else
        {
            for (int i = list.Lead.Length; i > 0; i--)
            {
                Entry(0, 1, false);
            }

            if (list.HasAuto)
            {
                Entry(0, list.Auto.Length, true);
            }

            for (int i = list.Trail.Length; i > 0; i--)
            {
                Entry(0, 1, false);
            }
        }

        return sb.ToString();
    }

    private static string InsetText(RuleInset i)
    {
        if (i.OverlapJoin)
        {
            return "overlap-join";
        }

        if (!i.HasPercent || (i.Percent == 0 && i.Px != 0))
        {
            return CssText.Px(i.Px);
        }

        string percent = CssText.Number(i.Percent) + "%";
        return i.Px == 0 ? percent : "calc(" + percent + (i.Px < 0 ? " - " : " + ") + CssText.Px(Math.Abs(i.Px)) + ")";
    }
}
