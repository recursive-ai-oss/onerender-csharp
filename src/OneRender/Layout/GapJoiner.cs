using OneRender.Style;

namespace OneRender.Layout;

/// <summary>The per-gap lists the segment algorithm of CSS Gaps 1 §3.1 works on, reused between containers.</summary>
internal sealed class GapJoiner
{
    public int N;
    public double[] A0 = new double[16];
    public double[] A1 = new double[16];
    public bool[] StartJunction = new bool[16];
    public bool[] EndJunction = new bool[16];
    public double[] StartCross = new double[16];
    public double[] EndCross = new double[16];
    public double[] StartCrossRule = new double[16];
    public double[] EndCrossRule = new double[16];
    public bool[] Discontiguous = new bool[16];
    public bool[] Visible = new bool[16];

    // Whether the junction after segment i is flanked by spanning items (§3.1.3).
    public bool[] FlankedAfter = new bool[16];

    public byte[] Occ = new byte[16];
    public byte[] SpanGap = new byte[16];
    public byte[] Block = new byte[16];
    public int[] Live = new int[16];
    public int[] Ord = new int[16];
    public int[] LiveB = new int[16];
    public int[] OrdB = new int[16];

    public void Reset() => N = 0;

    public void Add(double a0, double a1, bool startJ, bool endJ, double startCross, double endCross, double startRule, double endRule)
    {
        if (N == A0.Length)
        {
            int n = N * 2;
            Array.Resize(ref A0, n);
            Array.Resize(ref A1, n);
            Array.Resize(ref StartJunction, n);
            Array.Resize(ref EndJunction, n);
            Array.Resize(ref StartCross, n);
            Array.Resize(ref EndCross, n);
            Array.Resize(ref StartCrossRule, n);
            Array.Resize(ref EndCrossRule, n);
            Array.Resize(ref Discontiguous, n);
            Array.Resize(ref Visible, n);
            Array.Resize(ref FlankedAfter, n);
        }

        A0[N] = a0;
        A1[N] = a1;
        StartJunction[N] = startJ;
        EndJunction[N] = endJ;
        StartCross[N] = startCross;
        EndCross[N] = endCross;
        StartCrossRule[N] = startRule;
        EndCrossRule[N] = endRule;
        Discontiguous[N] = false;
        Visible[N] = true;
        FlankedAfter[N] = false;
        N++;
    }

        private static double Resolve(in RuleInset inset, double crossW, double crossRule, bool junction)
        {
            if (inset.OverlapJoin)
            {
                return junction ? -(crossW + crossRule) / 2 : 0;
            }

            return inset.Px + (inset.Percent / 100 * crossW);
        }

        /// <summary>
        /// Joins the gap segments added since <c>Reset</c> into gap decoration segments by the break rule (CSS Gaps 1 §3.1.3), keeps the visible
        /// runs, applies the insets (§3.3) and appends the records. Coordinates are along the gap; <paramref name="flip"/> mirrors them inside <paramref name="flipBase"/> for right-to-left rows.
        /// </summary>
        public void Emit(FragmentTree tree, int axis, int gapIndex, int gapCount, double cross, RuleBreakKind brk, in RuleInsets ins, bool flip, double flipBase, double gapSize = 0, bool mergeOverlaps = false)
        {
            GapJoiner g = this;
            int n = g.N;
            GapRuleRecord pending = default;
            bool havePending = false;
            if (n == 0)
            {
                return;
            }

            int i = 0;
            while (i < n)
            {
                int first, last;
                if (brk == RuleBreakKind.None)
                {
                    first = 0;
                    last = n - 1;
                    i = n;
                }
                else
                {
                    while (i < n && g.Discontiguous[i])
                    {
                        i++;
                    }

                    if (i >= n)
                    {
                        break;
                    }

                    first = last = i++;
                    while (i < n && !g.Discontiguous[i])
                    {
                        if (brk == RuleBreakKind.Intersection && !g.FlankedAfter[last])
                        {
                            break;
                        }

                        last = i++;
                    }
                }

                // Visible runs inside the decoration segment: an unpainted gap segment leaves a hole.
                int k = first;
                while (k <= last)
                {
                    while (k <= last && !g.Visible[k])
                    {
                        k++;
                    }

                    if (k > last)
                    {
                        break;
                    }

                    int s = k;
                    while (k <= last && g.Visible[k])
                    {
                        k++;
                    }

                    int e = k - 1;
                    RuleInset startInset = g.StartJunction[s] ? ins.JunctionStart : ins.CapStart;
                    RuleInset endInset = g.EndJunction[e] ? ins.JunctionEnd : ins.CapEnd;
                    double start = g.A0[s] + Resolve(in startInset, g.StartCross[s], g.StartCrossRule[s], g.StartJunction[s]);
                    double end = g.A1[e] - Resolve(in endInset, g.EndCross[e], g.EndCrossRule[e], g.EndJunction[e]);
                    if (!(end > start))
                    {
                        continue;
                    }

                    double p0 = start, p1 = end;
                    if (flip)
                    {
                        (p0, p1) = (flipBase - end, flipBase - start);
                    }

                    var rec = new GapRuleRecord
                    {
                        Axis = (byte)axis,
                        Gap = gapIndex,
                        Count = gapCount,
                        Cross = (float)cross,
                        Size = (float)gapSize,
                        Start = (float)p0,
                        End = (float)p1,
                    };
                    // In flex lines and multi-column rows the segments that overlap (overlap-join extends both into the junction) are one decoration, so a translucent colour is painted once.
                    if (mergeOverlaps && havePending && rec.Start < pending.End - 1e-3f && pending.Start < rec.End - 1e-3f)
                    {
                        pending.Start = Math.Min(pending.Start, rec.Start);
                        pending.End = Math.Max(pending.End, rec.End);
                        continue;
                    }

                    if (havePending)
                    {
                        tree.AddGapRule(in pending);
                    }

                    pending = rec;
                    havePending = true;
                }
            }

            if (havePending)
            {
                tree.AddGapRule(in pending);
            }
        }
}
