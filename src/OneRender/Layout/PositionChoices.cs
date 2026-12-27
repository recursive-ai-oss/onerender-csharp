using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

/// <summary>What of a box's base style a change to which makes it forget its last successful position option (CSS Anchor Positioning 1 §6.5.1).</summary>
internal readonly record struct FallbackSensitive(
    PositionKind Position, int ContainingNode, AnchorStyle Anchor, AlignKind Align, AlignKind Justify,
    Length Top, Length Right, Length Bottom, Length Left,
    Length MarginTop, Length MarginRight, Length MarginBottom, Length MarginLeft,
    Length Width, Length Height, Length MinWidth, Length MinHeight, Length MaxWidth, Length MaxHeight)
{
    public static FallbackSensitive Of(in ComputedValues v, AnchorStyle an, int containingNode) => new(
        v.Position, containingNode, an, v.AlignSelf, v.JustifySelf, v.Top, v.Right, v.Bottom, v.Left,
        v.MarginTop, v.MarginRight, v.MarginBottom, v.MarginLeft, v.Width, v.Height, v.MinWidth, v.MinHeight, v.MaxWidth, v.MaxHeight);
}

/// <summary>
/// The position option each box with fallbacks uses, and the one it used when the last frame was shown: its last successful position option,
/// which is tried first and kept when nothing fits (CSS Anchor Positioning 1 §6.5.1). A page keeps this from layout to layout.
/// </summary>
internal sealed class PositionChoices
{
    private const int MaxEntries = 4096;

    internal sealed class Choice
    {
        public int Used;
        public FallbackSensitive UsedStyle;
        public PositionTryRules? UsedRules;
        public bool Recorded;
        public int Last;
        public FallbackSensitive LastStyle;
        public PositionTryRules? LastRules;
    }

    private readonly Dictionary<(int Node, int Generation), Choice> _choices = new();
    private readonly List<(int Node, int Generation)> _gone = new();

    /// <summary>The record of a box, made when there is none; null when the page already keeps as many as it may.</summary>
    public Choice? Of(int node, int generation)
    {
        if (!_choices.TryGetValue((node, generation), out Choice? c) && _choices.Count < MaxEntries)
        {
            _choices.Add((node, generation), c = new Choice { Used = -1 });
        }

        return c;
    }

    /// <summary>A frame is shown: what each box uses becomes its last successful option. A box that is no longer generated forgets.</summary>
    public void Record(BoxTree boxes)
    {
        if (_choices.Count == 0)
        {
            return;
        }

        foreach (KeyValuePair<(int Node, int Generation), Choice> pair in _choices)
        {
            (int node, int generation) = pair.Key;
            if (boxes.Styled.GenerationOf(node) != generation || boxes.PrincipalBox(boxes.Styled.Make(node)).IsNull)
            {
                _gone.Add(pair.Key);
                continue;
            }

            Choice c = pair.Value;
            c.Recorded = true;
            c.Last = c.Used;
            c.LastStyle = c.UsedStyle;
            c.LastRules = c.UsedRules;
        }

        foreach ((int Node, int Generation) key in _gone)
        {
            _choices.Remove(key);
        }

        _gone.Clear();
    }
}
