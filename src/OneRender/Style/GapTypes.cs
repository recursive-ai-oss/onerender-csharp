namespace OneRender.Style;

/// <summary>
/// A comma-separated list of gap decoration values (CSS Gaps 1 §4.5): the values before an <c>auto</c> repeater, the repeater's own
/// values, and the values after it. A list without an <c>auto</c> repeater keeps everything in <see cref="Lead"/> and repeats as a whole.
/// Integer <c>repeat()</c> notations are expanded when the list is parsed.
/// </summary>
internal sealed class RuleList<T>
{
    public RuleList(T[] lead, T[] auto, T[] trail, RuleRun[]? runs = null)
    {
        Runs = runs;
        Lead = lead;
        Auto = auto;
        Trail = trail;
    }

    /// <summary>The values before the auto repeater, or the whole list when there is none.</summary>
    public T[] Lead { get; }

    /// <summary>The values inside the <c>repeat(auto, …)</c>; empty when the list has none.</summary>
    public T[] Auto { get; }

    /// <summary>The values after the auto repeater.</summary>
    public T[] Trail { get; }

    /// <summary>
    /// The <c>repeat()</c> notations of the list as written, over <see cref="Lead"/>, <see cref="Auto"/> and <see cref="Trail"/> taken in that
    /// order; the computed value keeps them. Null when the list has no integer repeater.
    /// </summary>
    public RuleRun[]? Runs { get; }

    public bool HasAuto => Auto.Length > 0;

    /// <summary>The first value, the one a plain multi-column rule uses.</summary>
    public T First => Lead.Length > 0 ? Lead[0] : Auto[0];

    /// <summary>
    /// The value of gap <paramref name="index"/> among <paramref name="count"/> gaps (CSS Gaps 1 §4.6): the leading values go to the first
    /// gaps, the trailing values to the last ones that remain, and the rest take the auto repeater's values in turn. Without an auto repeater
    /// the list repeats from its start.
    /// </summary>
    public T Get(int index, int count)
    {
        if (!HasAuto)
        {
            return Lead[index % Lead.Length];
        }

        if (index < Lead.Length)
        {
            return Lead[index];
        }

        int trailStart = Math.Max(Lead.Length, count - Trail.Length);
        if (index >= trailStart)
        {
            return Trail[Math.Min(index - trailStart, Trail.Length - 1)];
        }

        return Auto[(index - Lead.Length) % Auto.Length];
    }

    public bool ContentEquals(RuleList<T> other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Same(Lead, other.Lead) && Same(Auto, other.Auto) && Same(Trail, other.Trail) && Runs.AsSpan().SequenceEqual(other.Runs);
    }

    private static bool Same(T[] a, T[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        var cmp = EqualityComparer<T>.Default;
        for (int i = 0; i < a.Length; i++)
        {
            if (!cmp.Equals(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    public int ContentHash()
    {
        var h = new HashCode();
        foreach (T t in Lead)
        {
            h.Add(t);
        }

        h.Add(-1);
        foreach (T t in Auto)
        {
            h.Add(t);
        }

        h.Add(-2);
        foreach (T t in Trail)
        {
            h.Add(t);
        }

        return h.ToHashCode();
    }
}

/// <summary>
/// One entry of a written list: <paramref name="Count"/> values, plain (<paramref name="Times"/> 0), the body of <c>repeat(Times, …)</c>, or
/// the body of <c>repeat(auto, …)</c> (<see cref="Auto"/>).
/// </summary>
internal readonly record struct RuleRun(int Times, int Count)
{
    public const int Auto = -1;
}


/// <summary>The decoration values of one axis (<c>column-rule-*</c> or <c>row-rule-*</c>): width, style and color lists.</summary>
internal sealed class GapRuleSet
{
    /// <summary>Medium, none, currentcolor: the initial value.</summary>
    public static readonly GapRuleSet Default = new(
        new RuleList<double>([3], [], []),
        new RuleList<BorderStyleKind>([BorderStyleKind.None], [], []),
        new RuleList<ColorValue>([ColorValue.CurrentColor], [], []));

    public GapRuleSet(RuleList<double> widths, RuleList<BorderStyleKind> styles, RuleList<ColorValue> colors)
    {
        Widths = widths;
        Styles = styles;
        Colors = colors;
    }

    /// <summary>Widths in px, snapped as border widths.</summary>
    public RuleList<double> Widths { get; }

    public RuleList<BorderStyleKind> Styles { get; }

    public RuleList<ColorValue> Colors { get; }

    /// <summary>The painted width of gap <paramref name="index"/> of <paramref name="count"/>: zero when its style is none or hidden.</summary>
    public double WidthOf(int index, int count)
    {
        BorderStyleKind st = Styles.Get(index, count);
        return st is BorderStyleKind.None or BorderStyleKind.Hidden ? 0 : Math.Max(0, Widths.Get(index, count));
    }

    /// <summary>The width value of gap <paramref name="index"/> whatever its style: the crossing width an inset resolves against uses it (Chrome keeps <c>medium</c> when the style is none).</summary>
    public double ValueWidthOf(int index, int count) => Math.Max(0, Widths.Get(index, count));

    public GapRuleSet WithWidths(RuleList<double> w) => new(w, Styles, Colors);

    public GapRuleSet WithStyles(RuleList<BorderStyleKind> s) => new(Widths, s, Colors);

    public GapRuleSet WithColors(RuleList<ColorValue> c) => new(Widths, Styles, c);

    /// <summary>True when no gap can paint: every style is none or hidden.</summary>
    public bool NeverPaints
    {
        get
        {
            foreach (BorderStyleKind s in Styles.Lead)
            {
                if (s is not (BorderStyleKind.None or BorderStyleKind.Hidden))
                {
                    return false;
                }
            }

            foreach (BorderStyleKind s in Styles.Auto)
            {
                if (s is not (BorderStyleKind.None or BorderStyleKind.Hidden))
                {
                    return false;
                }
            }

            foreach (BorderStyleKind s in Styles.Trail)
            {
                if (s is not (BorderStyleKind.None or BorderStyleKind.Hidden))
                {
                    return false;
                }
            }

            return true;
        }
    }

    public bool ContentEquals(GapRuleSet o) =>
        ReferenceEquals(this, o) || (Widths.ContentEquals(o.Widths) && Styles.ContentEquals(o.Styles) && Colors.ContentEquals(o.Colors));

    public int ContentHash() => HashCode.Combine(Widths.ContentHash(), Styles.ContentHash(), Colors.ContentHash());
}

/// <summary>How gap decoration segments join (CSS Gaps 1 §3.2).</summary>
internal enum RuleBreakKind : byte
{
    Normal,
    None,
    Intersection,
}

/// <summary>Which gap segments paint (CSS Gaps 1 §3.4).</summary>
internal enum RuleVisibilityKind : byte
{
    Normal,
    All,
    Around,
    Between,
}

/// <summary>
/// An <c>&lt;inset-value&gt;</c>: a length in px plus a percentage of the crossing gap (both at once only from <c>calc()</c>), or
/// <c>overlap-join</c>. <paramref name="HasPercent"/> keeps a zero percentage written as one.
/// </summary>
internal readonly record struct RuleInset(double Px, double Percent, bool OverlapJoin, bool HasPercent = false);

/// <summary>The four inset values of one axis.</summary>
internal readonly record struct RuleInsets(RuleInset CapStart, RuleInset CapEnd, RuleInset JunctionStart, RuleInset JunctionEnd);

/// <summary>Which of grid lanes' directions a container has (the <c>grid-lanes-direction</c> keyword).</summary>
internal enum LanesAxis : byte
{
    /// <summary><c>normal</c>: columns unless only the rows are templated.</summary>
    Normal,
    Row,
    Column,
}
