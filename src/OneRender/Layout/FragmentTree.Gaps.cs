using OneRender.Style;

namespace OneRender.Layout;

/// <summary>
/// One gap decoration segment of a container, as layout resolved it (CSS Gaps 1 §3.1): where along its gap it runs and the gap's
/// number, which selects its width, style and color from the container's lists (§4.6). Positions are relative to the container's
/// border box, in CSS px.
/// </summary>
internal struct GapRuleRecord
{
    /// <summary>0 for a column gap, 1 for a row gap: which of the container's rule lists the segment takes its look from.</summary>
    public byte Axis;

    /// <summary>
    /// False when a column gap is a vertical decoration and a row gap a horizontal one. True when the container's writing mode turned
    /// the frame its gaps were laid out in, so a column gap is horizontal on the page and a row gap vertical.
    /// </summary>
    public bool Turned;

    /// <summary>The gap's index among the gaps its values are assigned to, and how many there are.</summary>
    public int Gap;

    public int Count;

    /// <summary>The center line of the gap across its axis, and the extent of the segment along the gap.</summary>
    public float Cross;

    /// <summary>The width of the gap the segment lies in, across its axis: a break can cut the gap off (Break 3 §5.1).</summary>
    public float Size;

    public float Start;
    public float End;
}

public sealed partial class FragmentTree
{
    private const int MaxGapRules = 1 << 20;

    private int[] _grFirst = [];
    private int[] _grCount = [];
    private GapRuleRecord[] _gr = new GapRuleRecord[16];
    private int _grTotal;
    private int _grOpen = -1;

    private void ClearGapRules()
    {
        if (_grTotal > 0)
        {
            Array.Clear(_grCount);
            _grTotal = 0;
        }

        _grOpen = -1;
    }

    // A fragment index is reused after Truncate; records of the old occupant must not be painted for the new one.
    private void DropGapRules(int fragment)
    {
        if (_grTotal > 0 && fragment < _grCount.Length)
        {
            _grCount[fragment] = 0;
        }
    }

    internal bool HasGapRules => _grTotal > 0;

    /// <summary>
    /// Turns the decoration records of <paramref name="fragment"/>, laid out in a flow frame (Writing Modes 4 §7.1) on a border box of
    /// <paramref name="w"/> by <paramref name="h"/> in that frame, into page axes, the way <see cref="MapRect"/> turns a rectangle.
    /// </summary>
    internal void MapGapRules(int fragment, double w, double h, FlowFrame frame)
    {
        if (frame == FlowFrame.HorizontalTb || fragment >= _grCount.Length)
        {
            return;
        }

        int first = _grFirst[fragment], count = _grCount[fragment];
        for (int i = 0; i < count; i++)
        {
            ref GapRuleRecord r = ref _gr[first + i];
            if (r.Turned)
            {
                continue;
            }

            // A frame column gap is the line x = Cross over y in [Start, End]; a frame row gap is y = Cross over x in [Start, End].
            double cross = r.Cross, a = r.Start, b = r.End;
            bool col = r.Axis == 0;
            switch (frame)
            {
                case FlowFrame.VerticalRl:
                    // page x = h - frame y, page y = frame x
                    r.Cross = (float)(col ? cross : h - cross);
                    (r.Start, r.End) = col ? ((float)(h - b), (float)(h - a)) : ((float)a, (float)b);
                    break;
                case FlowFrame.VerticalLr:
                    // page x = frame y, page y = frame x
                    r.Cross = (float)cross;
                    (r.Start, r.End) = ((float)a, (float)b);
                    break;
                default:
                    // sideways-lr: page x = frame y, page y = w - frame x
                    r.Cross = (float)(col ? w - cross : cross);
                    (r.Start, r.End) = col ? ((float)a, (float)b) : ((float)(w - b), (float)(w - a));
                    break;
            }

            r.Turned = true;
        }
    }

    /// <summary>Starts the decoration records of <paramref name="fragment"/>, replacing any it had. Records follow with <see cref="AddGapRule"/>.</summary>
    internal void BeginGapRules(int fragment)
    {
        if (fragment >= _grFirst.Length)
        {
            int old = _grFirst.Length;
            int size = Math.Max(fragment + 1, Math.Max(64, old * 2));
            Array.Resize(ref _grFirst, size);
            Array.Resize(ref _grCount, size);
        }

        _grFirst[fragment] = _grTotal;
        _grCount[fragment] = 0;
        _grOpen = fragment;
    }

    /// <summary>Appends one record to the fragment opened by <see cref="BeginGapRules"/>; false once the bound is reached.</summary>
    internal bool AddGapRule(in GapRuleRecord rule)
    {
        if (_grOpen < 0 || _grTotal >= MaxGapRules)
        {
            return false;
        }

        if (_grTotal == _gr.Length)
        {
            Array.Resize(ref _gr, _grTotal * 2);
        }

        _gr[_grTotal++] = rule;
        _grCount[_grOpen]++;
        return true;
    }

    internal void EndGapRules() => _grOpen = -1;

    /// <summary>The decoration records of a fragment: a start index into <see cref="GapRuleAt"/> and a count (zero for most fragments).</summary>
    internal int GapRulesOf(int fragment, out int first)
    {
        if (_grTotal > 0 && fragment < _grCount.Length)
        {
            first = _grFirst[fragment];
            return _grCount[fragment];
        }

        first = 0;
        return 0;
    }

    internal ref readonly GapRuleRecord GapRuleAt(int index) => ref _gr[index];

    /// <summary>The record at <paramref name="index"/> for in-place edits while a flex container is unfolded across fragmentainers.</summary>
    internal ref GapRuleRecord GapRuleEdit(int index) => ref _gr[index];

    private void CopyGapRules(FragmentTree source, int s0, int d0, int n)
    {
        if (source._grTotal == 0)
        {
            return;
        }

        for (int k = 0; k < n; k++)
        {
            int cnt = source.GapRulesOf(s0 + k, out int first);
            if (cnt == 0)
            {
                continue;
            }

            BeginGapRules(d0 + k);
            for (int j = 0; j < cnt; j++)
            {
                AddGapRule(in source._gr[first + j]);
            }

            EndGapRules();
        }
    }
}
