namespace OneRender.Layout;

/// <summary>
/// One gap decoration segment of a container, as layout resolved it (CSS Gaps 1 §3.1): where along its gap it runs and the gap's
/// number, which selects its width, style and color from the container's lists (§4.6). Positions are relative to the container's
/// border box, in CSS px.
/// </summary>
internal struct GapRuleRecord
{
    /// <summary>0 for a column gap (a vertical decoration), 1 for a row gap.</summary>
    public byte Axis;

    /// <summary>The gap's index among the gaps its values are assigned to, and how many there are.</summary>
    public int Gap;

    public int Count;

    /// <summary>The center line of the gap across its axis, and the extent of the segment along the gap.</summary>
    public float Cross;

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
