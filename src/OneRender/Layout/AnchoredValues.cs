using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

/// <summary>
/// What the properties that can hold an anchor function, or that a position option can set, came to in layout. An anchor function resolves
/// at computed-value time (CSS Anchor Positioning 1 §3.2) and a chosen option changes computed values (§6.5), so a transition compares these
/// and not the declared values. A page keeps this from layout to layout.
/// </summary>
internal sealed class AnchoredValues
{
    public const int Slots = (int)AnchorSlot.MarginLeft + 1;
    private const int MaxEntries = 4096;

    internal sealed class Entry
    {
        public int Node;
        public int Generation;

        // By slot: what layout resolved, for the bits set in Set; the other slots have their cascaded value.
        public readonly Length[] Resolved = new Length[Slots];
        public int Set;

        // The values as of the last style change event: what a transition of the next one starts from.
        public readonly Length[] Shown = new Length[Slots];
    }

    private readonly Dictionary<int, Entry> _byNode = new();
    private readonly List<Entry> _entries = new();

    public IReadOnlyList<Entry> Entries => _entries;

    public Entry? Find(int node, int generation) => _byNode.TryGetValue(node, out Entry? e) && e.Generation == generation ? e : null;

    /// <summary>The entry of a node, made with what <paramref name="values"/> says as shown when there is none; null when the page keeps as many as it may.</summary>
    public Entry? Of(int node, int generation, in ComputedValues values, out bool made)
    {
        made = false;
        if (_byNode.TryGetValue(node, out Entry? e))
        {
            if (e.Generation == generation)
            {
                return e;
            }
        }
        else
        {
            if (_entries.Count >= MaxEntries)
            {
                return null;
            }

            _byNode.Add(node, e = new Entry { Node = node });
            _entries.Add(e);
        }

        made = true;
        e.Generation = generation;
        e.Set = 0;
        for (int s = 0; s < Slots; s++)
        {
            e.Shown[s] = Get(in values, (AnchorSlot)s);
        }

        return e;
    }

    public void RemoveAt(int index)
    {
        _byNode.Remove(_entries[index].Node);
        _entries.RemoveAt(index);
    }

    /// <summary>A box that is no longer generated has no style from before the next change (CSS Transitions 1 §3).</summary>
    public void Prune(BoxTree boxes)
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            Entry e = _entries[i];
            if (boxes.Styled.GenerationOf(e.Node) != e.Generation || boxes.PrincipalBox(boxes.Styled.Make(e.Node)).IsNull)
            {
                RemoveAt(i);
            }
        }
    }

    public static Length Get(in ComputedValues v, AnchorSlot slot) => slot switch
    {
        AnchorSlot.Top => v.Top,
        AnchorSlot.Right => v.Right,
        AnchorSlot.Bottom => v.Bottom,
        AnchorSlot.Left => v.Left,
        AnchorSlot.Width => v.Width,
        AnchorSlot.Height => v.Height,
        AnchorSlot.MinWidth => v.MinWidth,
        AnchorSlot.MinHeight => v.MinHeight,
        AnchorSlot.MaxWidth => v.MaxWidth,
        AnchorSlot.MaxHeight => v.MaxHeight,
        AnchorSlot.MarginTop => v.MarginTop,
        AnchorSlot.MarginRight => v.MarginRight,
        AnchorSlot.MarginBottom => v.MarginBottom,
        _ => v.MarginLeft,
    };

    public static void Put(ref ComputedValues v, AnchorSlot slot, Length value)
    {
        switch (slot)
        {
            case AnchorSlot.Top: v.Top = value; break;
            case AnchorSlot.Right: v.Right = value; break;
            case AnchorSlot.Bottom: v.Bottom = value; break;
            case AnchorSlot.Left: v.Left = value; break;
            case AnchorSlot.Width: v.Width = value; break;
            case AnchorSlot.Height: v.Height = value; break;
            case AnchorSlot.MinWidth: v.MinWidth = value; break;
            case AnchorSlot.MinHeight: v.MinHeight = value; break;
            case AnchorSlot.MaxWidth: v.MaxWidth = value; break;
            case AnchorSlot.MaxHeight: v.MaxHeight = value; break;
            case AnchorSlot.MarginTop: v.MarginTop = value; break;
            case AnchorSlot.MarginRight: v.MarginRight = value; break;
            case AnchorSlot.MarginBottom: v.MarginBottom = value; break;
            default: v.MarginLeft = value; break;
        }
    }
}
