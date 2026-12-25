using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Animation;

internal sealed partial class AnimationController
{
    /// <summary>Most descendants one animated element drags along.</summary>
    public const int MaxFollowers = 4096;

    // Inherited properties (CSS Cascade 4 §7.1): when an element's color, say, is animated, the text inside it and the descendants that
    // inherit it must show the animated value too. The styles of those descendants were computed from the cascaded parent, so each gets
    // a private row of its own and receives the animated value of every inherited property the effects touch, in place, at each tick.
    // A descendant that sets a property itself keeps its value of that property, for itself and what is below it, and takes the others; one
    // with effects of its own takes none. Properties
    // whose descendants depend on the value through relative units (font-size and em) are copied as computed values, which text
    // follows exactly; em lengths of element descendants are not recomputed.
    private void BuildFollowers(StyledTree tree, ElementEffects e, int node)
    {
        e.FollowedNode = node;
        e.FollowerNodes = [];
        e.FollowerMasks = [];
        e.FollowerRows = [];
        e.FollowerOriginals = [];
        PropertyId[] touched = e.Touched;
        CollectCustomNames(e);
        int inheritedCount = 0;
        for (int i = 0; i < touched.Length; i++)
        {
            if (Properties.IsInherited(touched[i]))
            {
                inheritedCount++;
            }
        }

        if (inheritedCount == 0 && !e.CustomDriven)
        {
            e.Inherited = [];
            return;
        }

        var inherited = new PropertyId[inheritedCount];
        int k = 0;
        for (int i = 0; i < touched.Length; i++)
        {
            if (Properties.IsInherited(touched[i]))
            {
                inherited[k++] = touched[i];
            }
        }

        e.Inherited = inherited;
        StyleTable table = tree.Styles;
        var nodes = new List<int>();
        var rows = new List<StyleId>();
        var originals = new List<StyleId>();
        var masks = new List<ulong>();

        // What each ancestor on the way down takes: a child takes no more than its parent does.
        ulong all = inheritedCount >= 64 ? ulong.MaxValue : (1UL << inheritedCount) - 1;
        var path = new Stack<(int Node, ulong Mask)>();
        path.Push((node, all));

        // Preorder over the subtree without recursion; `next` skips the subtree below a node that does not follow.
        int d = tree.FirstChildOf(node);
        while (d >= 0 && nodes.Count < MaxFollowers)
        {
            int parent = tree.ParentOf(d);
            while (path.Peek().Node != parent)
            {
                path.Pop();
            }

            bool follows = FollowsParent(tree, table, d, e, inherited, path.Peek().Mask, out ulong mask) && (!e.CustomDriven || (mask == all && FollowsCustom(tree, d, e)));
            StyleId original = tree.StyleOf(d);

            // What the node declares itself it does not take. Below an animated custom property the walk goes on as if it did: the element
            // is resolved again from its own declarations there, which also keeps them.
            ulong takes = follows && inherited.Length != 0 ? mask & ~DeclaredOwn(tree, d, inherited) : mask;
            follows &= inherited.Length == 0 || takes != 0 || e.CustomDriven;
            if (follows && !e.CustomDriven && table.IsPrivateRow(original))
            {
                // It already has a row of its own, for what it animates itself or what another ancestor gives it: the inherited
                // values are written there, whichever effect made it.
                // Written in place, so nothing records what it was.
                _mustRebuild |= _preserveRows;
                nodes.Add(d);
                rows.Add(default);
                originals.Add(default);
                masks.Add(takes);
            }
            else if (follows && AllocateRow(table, in table[original], out StyleId row))
            {
                Follow(tree, d, row);
                nodes.Add(d);
                rows.Add(row);
                originals.Add(original);
                masks.Add(takes);
            }
            else
            {
                follows = false;
            }

            int child = follows ? tree.FirstChildOf(d) : -1;
            if (child >= 0)
            {
                path.Push((d, e.CustomDriven ? mask : takes));
                d = child;
                continue;
            }

            while (d >= 0 && d != node)
            {
                int sibling = tree.NextSiblingOf(d);
                if (sibling >= 0)
                {
                    d = sibling;
                    break;
                }

                d = tree.ParentOf(d);
                if (d == node)
                {
                    d = -1;
                }
            }

            if (d == node)
            {
                break;
            }
        }

        e.FollowerNodes = nodes.ToArray();
        e.FollowerMasks = masks.ToArray();
        e.FollowerRows = rows.ToArray();
        e.FollowerOriginals = originals.ToArray();
    }

    private void Follow(StyledTree tree, int node, StyleId style)
    {
        if (_preserveRows)
        {
            tree.ReplaceStyleRecorded(node, style);
        }
        else
        {
            tree.ReplaceStyle(node, style);
        }
    }

    // A descendant that was put into the tree or restyled by itself took its inherited values from what its animated ancestor showed then,
    // or from the ancestor's cascaded ones. The walk below each such ancestor is made again and given what the ancestor shows now, which
    // for a filled animation that has ended is the only time the descendant gets it.
    internal void RefollowChanged(StyledTree tree)
    {
        if (_effects.Count == 0)
        {
            return;
        }

        _followStamp++;
        for (int k = 0, pending = tree.PendingCount; k < pending; k++)
        {
            for (int n = tree.PendingNode(k); n >= 0; n = tree.ParentOf(n))
            {
                if (!IsAnimatable(tree.KindOf(n)) || !_effects.TryGetValue(KeyOf(tree, n), out ElementEffects? e)
                    || e.FollowStamp == _followStamp || !e.HasRow || (e.Inherited.Length == 0 && !e.CustomDriven) || e.FollowedNode != n)
                {
                    continue;
                }

                e.FollowStamp = _followStamp;
                RestoreFollowers(tree, e);
                BuildFollowers(tree, e, n);
                PropagateToFollowers(tree, tree.Styles, e);
                ResolveCustomFollowers(tree, e);
            }
        }
    }

    // Puts the descendants that followed an animated inherited value back on the styles they had, then frees their private rows. A
    // descendant whose style was replaced since (by a restyle) keeps the newer one.
    private void RestoreFollowers(StyledTree tree, ElementEffects e)
    {
        StyleTable table = tree.Styles;
        for (int i = 0; i < e.FollowerNodes.Length; i++)
        {
            int node = e.FollowerNodes[i];
            if (node < tree.Count && tree.StyleOf(node).Equals(e.FollowerRows[i]))
            {
                Follow(tree, node, e.FollowerOriginals[i]);
            }
        }

        ReleaseFollowerRows(table, e);
        e.Inherited = [];
    }

    // The custom properties a running effect of the element drives (CSS Properties and Values 1 section 5, CSS Animations 1 section 3), by name.
    private void CollectCustomNames(ElementEffects e)
    {
        var names = new List<string>();
        foreach (TransitionInstance t in e.Transitions)
        {
            if (t.CustomName is not null && !names.Contains(t.CustomName))
            {
                names.Add(t.CustomName);
            }
        }

        foreach (AnimationInstance a in e.Animations)
        {
            foreach (CustomTrack track in a.CustomTracks)
            {
                if (!names.Contains(track.Name))
                {
                    names.Add(track.Name);
                }
            }
        }

        e.CustomNames = names.ToArray();
        e.CustomDriven = names.Count > 0;
        _customDriven |= e.CustomDriven;
    }

    // CSS Variables 1 section 2.2: a custom property inherits (unless it is registered with inherits: false), so a descendant sees the animated
    // value while it declares no value of its own for the name, which shows as the same value as its parent's.
    private bool FollowsCustom(StyledTree tree, int d, ElementEffects e)
    {
        int parent = tree.ParentOf(d);
        if (parent < 0)
        {
            return false;
        }

        IReadOnlyDictionary<string, string>? own = tree.CustomOf(d), up = tree.CustomOf(parent);
        foreach (string name in e.CustomNames)
        {
            if (Registry().TryGetValue(name, out CustomRegistration reg) && !reg.Inherits)
            {
                return false;
            }

            string? a = null, b = null;
            bool hasA = own is not null && own.TryGetValue(name, out a);
            bool hasB = up is not null && up.TryGetValue(name, out b);
            if (hasA != hasB || !string.Equals(a, b, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private bool FollowsParent(StyledTree tree, StyleTable table, int d, ElementEffects e, PropertyId[] inherited, ulong parentMask, out ulong mask)
    {
        mask = 0;
        byte kind = tree.KindOf(d);
        // Every styled child inherits from its parent: elements and text, but also ::before, ::after, ::marker (CSS Pseudo-Elements 4
        // section 3, CSS Lists 3 section 3.1) and the parts the engine makes for a control.
        // A custom property is resolved again only for elements (ApplyCustomFollowers), so an effect on one leaves generated boxes alone.
        if (e.CustomDriven && kind != (byte)StyledNodeKind.Element && kind != (byte)StyledNodeKind.Text && kind != (byte)StyledNodeKind.Marker)
        {
            return false;
        }

        ref readonly ComputedValues v = ref table[tree.StyleOf(d)];
        // A descendant with animations, or with a running transition, writes its own row. One that only declares transitions still inherits,
        // except for a property a transition of its own would ease; visibility shows as soon as either end is visible, so it is taken at once.
        if (IsAnimatable(kind) && (v.HasAnimations || (_effects.TryGetValue(KeyOf(tree, d), out ElementEffects? own) && (!own.HasRow || e.CustomDriven || Touches(own, inherited)))))
        {
            return false;
        }

        bool transitions = IsAnimatable(kind) && HasTransitionsConfigured(in v);
        ulong taken = parentMask;
        for (int i = 0; i < inherited.Length; i++)
        {
            PropertyId id = inherited[i];
            bool takes = !(transitions && id != PropertyId.Visibility && TransitionListed(in v, id))
                && (PropertyAnimator.ValuesEqual(table, id, in v, in e.Base) || PropertyAnimator.ValuesEqual(table, id, in v, in table[e.Row]));
            if (!takes)
            {
                // The mask holds 64 properties; past that a descendant takes all or nothing.
                if (i >= 64)
                {
                    return false;
                }

                taken &= ~(1UL << i);
            }
        }

        mask = taken;
        return inherited.Length == 0 || taken != 0;
    }

    // The properties of `inherited`, as bits, that the node has a declared value of its own for. Inheritance only gives a value to what the
    // cascade left without one (CSS Cascade 4 §7), so this is asked of the cascade: a declared value may well equal the parent's.
    private static ulong DeclaredOwn(StyledTree tree, int d, PropertyId[] inherited)
    {
        ComputedStyle? style = tree.ComputedSourceOf(d);
        ulong own = 0;
        for (int i = 0; i < inherited.Length; i++)
        {
            if (style is null ? tree.BuilderDeclares(d, inherited[i]) : Declares(style, inherited[i]))
            {
                // The mask holds 64 properties; past that a descendant takes all or nothing.
                own |= i < 64 ? 1UL << i : ulong.MaxValue;
            }
        }

        return own;
    }

    private static bool Declares(ComputedStyle style, PropertyId id)
    {
        // `inherit` and `unset` hand over the parent's value, and `revert` does unless a lower origin declares one, which then differs from
        // the parent's and is kept for that reason.
        string name = Properties.NameOf(id);
        SpecifiedValue specified = style.GetSpecified(name);
        if (specified.Kind == SpecifiedKind.None || (specified.Kind == SpecifiedKind.CssWide && specified.Keyword != CssWideKeyword.Initial)
            || style.GetValue(name) is not { } value)
        {
            return false;
        }

        return id switch
        {
            // CSS Color 4 §4.5: for `color` itself, currentcolor means inherit.
            PropertyId.Color => !value.Text.Trim().Equals("currentcolor", StringComparison.OrdinalIgnoreCase),
            // A font size in em or percent is a share of the parent's and moves with it.
            PropertyId.FontSize => !IsShareOfParent(value.Text.AsSpan().Trim()),
            _ => true,
        };
    }

    private static bool IsShareOfParent(ReadOnlySpan<char> size) =>
        size.EndsWith("%") || (size.EndsWith("em", StringComparison.OrdinalIgnoreCase) && !size.EndsWith("rem", StringComparison.OrdinalIgnoreCase));

    private static bool Touches(ElementEffects e, PropertyId[] properties)
    {
        foreach (PropertyId id in properties)
        {
            if (Array.IndexOf(e.Touched, id) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    // Copies the animated inherited values into the followers' rows. Allocation free.
    private static void PropagateToFollowers(StyledTree tree, StyleTable table, ElementEffects e)
    {
        int[] rows = e.Inherited.Length == 0 ? [] : e.FollowerNodes;
        if (rows.Length == 0)
        {
            return;
        }

        ref readonly ComputedValues source = ref table[e.Row];
        PropertyId[] inherited = e.Inherited;
        for (int f = 0; f < rows.Length; f++)
        {
            int node = rows[f];
            StyleId row;
            if (node >= tree.Count || !table.IsPrivateRow(row = tree.StyleOf(node)))
            {
                continue;
            }

            ref ComputedValues target = ref table.MutableRow(row);
            ulong mask = e.FollowerMasks[f];
            for (int i = 0; i < inherited.Length; i++)
            {
                if (i < 64 && (mask & (1UL << i)) == 0)
                {
                    continue;
                }

                table.CopyProperty(inherited[i], ref target, in source);
            }
        }
    }

    // The cascaded values of a node whose row holds animated ones: an element with effects, or a follower of one.
    internal bool TryGetCascaded(StyledTree tree, int node, out ComputedValues cascaded)
    {
        if (_effects.Count != 0)
        {
            if (_effects.TryGetValue(KeyOf(tree, node), out ElementEffects? own) && own.HasRow)
            {
                cascaded = own.Base;
                return true;
            }

            for (int a = tree.ParentOf(node); a >= 0; a = tree.ParentOf(a))
            {
                if (_effects.TryGetValue(KeyOf(tree, a), out ElementEffects? e) && Array.IndexOf(e.FollowerNodes, node) is int f and >= 0
                    && e.FollowerRows[f].Equals(tree.StyleOf(node)))
                {
                    cascaded = tree.Styles[e.FollowerOriginals[f]];
                    return true;
                }
            }
        }

        cascaded = default;
        return false;
    }

    /// <summary>
    /// True when an effect currently writes <paramref name="id"/> into the style of the element: a transition, a CSS animation or a script animation
    /// on that property, or, for an inherited property, on an ancestor whose value this node follows. A query; it allocates nothing.
    /// </summary>
    /// <param name="tree">The styled tree.</param>
    /// <param name="node">The styled node index.</param>
    /// <param name="id">The property.</param>
    internal bool AffectsProperty(StyledTree tree, int node, PropertyId id)
    {
        if (_effects.Count == 0)
        {
            return false;
        }

        if (_effects.TryGetValue(KeyOf(tree, node), out ElementEffects? own) && Array.IndexOf(own.Touched, id) >= 0)
        {
            return true;
        }

        if (!Properties.IsInherited(id))
        {
            return false;
        }

        foreach (KeyValuePair<int, ElementEffects> kv in _effects)
        {
            ElementEffects e = kv.Value;
            if (e.FollowerNodes.Length != 0 && Array.IndexOf(e.Inherited, id) is int i and >= 0 && Array.IndexOf(e.FollowerNodes, node) is int f and >= 0
                && (i >= 64 || (e.FollowerMasks[f] & (1UL << i)) != 0))
            {
                return true;
            }
        }

        return false;
    }
}
