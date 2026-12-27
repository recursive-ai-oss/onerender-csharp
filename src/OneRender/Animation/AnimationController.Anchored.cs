using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Animation;

// Transitions of values that only layout knows: what anchor() and anchor-size() resolve to, and what a position option sets (CSS Anchor
// Positioning 1 §3.2 and §6.5, "style & layout interleaving"). The style change leaves these properties alone, and they are compared after
// layout with what they came to at the change before.
internal sealed partial class AnimationController
{
    private bool _skipSlots, _onlySlots;

    /// <summary>The page's record of what layout resolved; null where nothing is kept between layouts.</summary>
    internal AnchoredValues? Anchored { get; set; }

    private static bool Interleaved(in ComputedValues v) => v.AnchorData is { } a && (a.Exprs is not null || a.Fallbacks is { Length: > 0 });

    // Whether the slot properties of this element are left for after layout.
    private bool KeepForLayout(StyledTree tree, int node, in ComputedValues before, bool hasBefore, in ComputedValues after, bool configured)
    {
        if (Anchored is not { } anchored)
        {
            return false;
        }

        int generation = tree.GenerationOf(node);
        if (anchored.Find(node, generation) is not null)
        {
            return true;
        }

        // The first time the element uses an anchor or an option: the values from before the change are the ones it starts from.
        return configured && hasBefore && !before.Display.IsNone && Interleaved(in after) && anchored.Of(node, generation, in before, out _) is not null;
    }

    /// <summary>
    /// After a layout: starts, retargets or cancels the transitions of the values it resolved. True when an element's row was written, so
    /// that <see cref="ChangedNodes"/> have to be laid out again.
    /// </summary>
    internal bool SettleAnchored(StyledTree tree, double now)
    {
        if (Anchored is not { } anchored || anchored.Entries.Count == 0)
        {
            return false;
        }

        now = EffectTiming.ClampTime(now);
        _tree = tree;
        _changedCount = 0;
        for (int i = anchored.Entries.Count - 1; i >= 0; i--)
        {
            AnchoredValues.Entry entry = anchored.Entries[i];
            int node = entry.Node;
            if (node >= tree.Count || tree.GenerationOf(node) != entry.Generation)
            {
                anchored.RemoveAt(i);
                continue;
            }

            _effects.TryGetValue(KeyOf(tree, node), out ElementEffects? e);
            bool hasRow = e is { HasRow: true };
            ref readonly ComputedValues cascaded = ref hasRow ? ref e!.Base : ref tree.Styles[tree.StyleOf(node)];
            bool live = Interleaved(in cascaded);
            bool changed = false;
            for (int s = 0; s < AnchoredValues.Slots; s++)
            {
                Length target = live && (entry.Set & (1 << s)) != 0 ? entry.Resolved[s] : AnchoredValues.Get(in cascaded, (AnchorSlot)s);
                changed |= target != entry.Shown[s];
            }

            if (!changed)
            {
                if (!live && (e is null || e.Transitions.Count == 0))
                {
                    anchored.RemoveAt(i);
                }

                continue;
            }

            SettleEntry(tree, entry, e, in cascaded, live, now);
        }

        SortEvents();
        return _changedCount > 0;
    }

    // Apart from the loop: an entry that did not change must not pay for clearing the computed values below.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void SettleEntry(StyledTree tree, AnchoredValues.Entry entry, ElementEffects? e, in ComputedValues cascaded, bool live, double now)
    {
        ComputedValues before = cascaded, after = cascaded;
        if (cascaded.AnchorData is { Exprs: not null } data)
        {
            AnchorStyle plain = data.Clone();
            plain.Exprs = null;
            before.AnchorData = after.AnchorData = plain;
        }

        for (int s = 0; s < AnchoredValues.Slots; s++)
        {
            Length target = live && (entry.Set & (1 << s)) != 0 ? entry.Resolved[s] : AnchoredValues.Get(in cascaded, (AnchorSlot)s);
            AnchoredValues.Put(ref before, (AnchorSlot)s, entry.Shown[s]);
            AnchoredValues.Put(ref after, (AnchorSlot)s, target);
            entry.Shown[s] = target;
        }

        bool configured = HasTransitionsConfigured(in cascaded);
        if (e is null)
        {
            if (!configured || _effects.Count >= MaxAnimatedElements)
            {
                return;
            }

            e = new ElementEffects { Key = KeyOf(tree, entry.Node), Base = cascaded, Cascaded = cascaded, Stamp = _stamp, NodeIndex = entry.Node };
            _effects[e.Key] = e;
        }

        bool hadRow = e.HasRow && _sameTable;
        long order = _order;
        int count = e.Transitions.Count;
        _onlySlots = true;
        UpdateTransitions(tree, e, entry.Node, null, in before, true, in after, configured, now);
        _onlySlots = false;
        if (order != _order || count != e.Transitions.Count)
        {
            EffectsMayChange();
            FinishRecalc(tree, e, entry.Node, hadRow, now);
        }
        else if (e.IsEmpty)
        {
            _effects.Remove(e.Key);
        }
    }

    private static PropertyId PropertyOf(AnchorSlot slot) => slot switch
    {
        AnchorSlot.Top => PropertyId.Top,
        AnchorSlot.Right => PropertyId.Right,
        AnchorSlot.Bottom => PropertyId.Bottom,
        AnchorSlot.Left => PropertyId.Left,
        AnchorSlot.Width => PropertyId.Width,
        AnchorSlot.Height => PropertyId.Height,
        AnchorSlot.MinWidth => PropertyId.MinWidth,
        AnchorSlot.MinHeight => PropertyId.MinHeight,
        AnchorSlot.MaxWidth => PropertyId.MaxWidth,
        AnchorSlot.MaxHeight => PropertyId.MaxHeight,
        AnchorSlot.MarginTop => PropertyId.MarginTop,
        AnchorSlot.MarginRight => PropertyId.MarginRight,
        AnchorSlot.MarginBottom => PropertyId.MarginBottom,
        _ => PropertyId.MarginLeft,
    };

    // A running transition's value stands above the anchor function and above a position option (CSS Cascade 5 §6.1: the transition origin
    // is the highest), so the row says which properties layout has to take from it.
    private static void HoldSlots(ElementEffects e, ref ComputedValues row, double now)
    {
        if (row.AnchorData is not { } data)
        {
            return;
        }

        int held = 0;
        for (int i = 0; i < e.Transitions.Count; i++)
        {
            if (e.Transitions[i].CustomName is null && AnchorStyle.SlotOf(e.Transitions[i].Property) is { } slot)
            {
                held |= 1 << (int)slot;
            }
        }

        // An animation's value stands above an option too (§6.5.1); one written with an anchor function is left to be resolved.
        for (int s = 0; e.Animations.Count > 0 && data.Fallbacks is not null && s < AnchoredValues.Slots; s++)
        {
            if (data.ExprOf((AnchorSlot)s) is null && AnimationHolds(e, PropertyOf((AnchorSlot)s), now))
            {
                held |= 1 << s;
            }
        }

        if (held == data.Held)
        {
            return;
        }

        if (!ReferenceEquals(e.HeldFrom, data) || e.HeldStyle is not { } made || made.Held != held)
        {
            made = data.Clone();
            made.Held = (ushort)held;
            (e.HeldFrom, e.HeldStyle) = (data, made);
        }

        row.AnchorData = made;
    }
}
