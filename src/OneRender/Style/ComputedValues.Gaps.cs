namespace OneRender.Style;

public partial struct ComputedValues
{
    /// <summary>True for <c>display: grid-lanes</c> and <c>inline-grid-lanes</c>.</summary>
    public readonly bool IsGridLanes => Display.Inside == InnerDisplay.GridLanes;

    private static void InitGaps(ref ComputedValues v)
    {
        v.ColumnRules = GapRuleSet.Default;
        v.RowRules = GapRuleSet.Default;
        v.FlowTolerance = Length.Normal;
    }

    internal static bool GapsEqual(in ComputedValues a, in ComputedValues b) =>
        a.ColumnRules.ContentEquals(b.ColumnRules) && a.RowRules.ContentEquals(b.RowRules) &&
        a.ColumnRuleBreak == b.ColumnRuleBreak && a.RowRuleBreak == b.RowRuleBreak &&
        a.ColumnRuleVisibility == b.ColumnRuleVisibility && a.RowRuleVisibility == b.RowRuleVisibility &&
        a.ColumnRuleInsets.Equals(b.ColumnRuleInsets) && a.RowRuleInsets.Equals(b.RowRuleInsets) &&
        a.RuleColumnOverRow == b.RuleColumnOverRow && a.FlowTolerance.Equals(b.FlowTolerance) &&
        a.FlowToleranceInfinite == b.FlowToleranceInfinite && a.GridLanesAxis == b.GridLanesAxis &&
        a.GridLanesFillReverse == b.GridLanesFillReverse && a.GridLanesTrackReverse == b.GridLanesTrackReverse &&
        a.GridLanesDense == b.GridLanesDense;

    internal static void GapsHash(ref HashCode h, in ComputedValues v)
    {
        h.Add(v.ColumnRules.ContentHash());
        h.Add(v.RowRules.ContentHash());
        h.Add(v.ColumnRuleBreak);
        h.Add(v.RowRuleBreak);
        h.Add(v.ColumnRuleVisibility);
        h.Add(v.RowRuleVisibility);
        h.Add(v.ColumnRuleInsets);
        h.Add(v.RowRuleInsets);
        h.Add(v.RuleColumnOverRow);
        h.Add(v.FlowTolerance);
        h.Add(v.FlowToleranceInfinite);
        h.Add(v.GridLanesAxis);
        h.Add(v.GridLanesFillReverse);
        h.Add(v.GridLanesTrackReverse);
        h.Add(v.GridLanesDense);
    }
}
