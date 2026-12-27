using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Animation;

internal sealed partial class AnimationController
{
    /// <summary>Most descendants one animated element drags along.</summary>
    public const int MaxFollowers = 4096;

    // Inherited properties (CSS Cascade 4 §7.1): when an element's color, say, is animated, the text inside it and the descendants that
    // inherit it must show the animated value too (CSS Cascade 5: a child inherits its parent's computed value, which holds the animations).
    // Each of those descendants gets a private row of its own and receives the value in place, at each tick. A descendant that sets a
    // property itself keeps its value of that property, for itself and what is below it, and takes the others. A descendant with effects of
    // its own has a row already: the value goes into it and into what its effects start from, and it hands it on to its own descendants, so
    // every node follows one element, the nearest one above it with effects. A property that does not inherit goes to the children that say
    // `inherit`. The elements are therefore followed from the outermost one inwards. A row's original style is kept as the one the node has
    // without any animation above it, whatever the values were when it was last styled, so that it can go back to it.
    private void BuildFollowers(StyledTree tree, ElementEffects e, int node)
    {
        e.FollowerNodes = [];
        e.FollowerMasks = [];
        e.FollowerRows = [];
        e.FollowerOriginals = [];
        e.FollowerResolved = [];
        e.PassesUninherited = false;
        CollectCustomNames(e);
        StyleTable table = tree.Styles;
        var list = new List<PropertyId>();
        ulong animated = 0;
        foreach (PropertyId id in e.Touched)
        {
            if (Properties.IsInherited(id) || AnyChildInherits(tree, node, id))
            {
                if (list.Count < 64 && DrivenByAnimation(e, id))
                {
                    animated |= 1UL << list.Count;
                }

                list.Add(id);
            }
        }

        foreach (PropertyId id in e.Fed)
        {
            if (!list.Contains(id))
            {
                if (list.Count < 64 && e.FedAnimated.Contains(id))
                {
                    animated |= 1UL << list.Count;
                }

                list.Add(id);
            }
        }

        PropertyId[] inherited = list.ToArray();
        e.Inherited = inherited;
        if (inherited.Length == 0 && !e.CustomDriven)
        {
            return;
        }

        var nodes = new List<int>();
        var rows = new List<StyleId>();
        var originals = new List<StyleId>();
        var masks = new List<ulong>();
        var resolved = new List<bool>();

        // What each ancestor on the way down takes (a child takes no more than its parent does), and the style it has without animation.
        ulong all = inherited.Length >= 64 ? ulong.MaxValue : (1UL << inherited.Length) - 1;
        var path = new Stack<(int Node, ulong Mask, StyleId Plain, bool Resolves)>();
        path.Push((node, all, default, e.CustomDriven));

        // Preorder over the subtree without recursion; `next` skips the subtree below a node that does not follow.
        int d = tree.FirstChildOf(node);
        while (d >= 0 && nodes.Count < MaxFollowers)
        {
            int parent = tree.ParentOf(d);
            while (path.Peek().Node != parent)
            {
                path.Pop();
            }

            ElementEffects? own = OwnRowOf(tree, d);
            StyleId original = tree.StyleOf(d);
            ComputedValues shown = own is null ? table[original] : own.Base;
            ComputedValues plain = parent == node ? e.Cascaded : table[path.Peek().Plain];
            ulong mask = 0;
            bool follows = FollowsParent(tree, table, d, e, in shown, in plain, path.Peek().Mask, animated, out mask);

            // Below an animated custom property, elements and their text are also resolved again from their own declarations. An effect on
            // one leaves generated boxes alone, and an element with effects of its own resolves its own.
            byte kind = tree.KindOf(d);
            bool resolves = path.Peek().Resolves && own is null
                && kind is (byte)StyledNodeKind.Element or (byte)StyledNodeKind.Text or (byte)StyledNodeKind.Marker
                && follows && mask == all && FollowsCustom(tree, d, e);

            // What the node declares itself it does not take. Below an animated custom property the walk goes on as if it did: the element
            // is resolved again from its own declarations there, which also keeps them.
            ulong takes = follows ? mask & ~DeclaredOwn(tree, d, inherited) : 0;
            follows &= takes != 0 || resolves;
            bool descend = follows && own is null;
            if (follows)
            {
                for (int i = 0; i < inherited.Length; i++)
                {
                    if (Takes(takes, i))
                    {
                        e.PassesUninherited |= !Properties.IsInherited(inherited[i]);
                        if (!PropertyAnimator.ValuesEqual(table, inherited[i], in shown, in plain))
                        {
                            table.CopyProperty(inherited[i], ref shown, in plain);
                        }
                    }
                }

                if (own is not null)
                {
                    Feed(table, e, own, inherited, takes, animated, in shown);
                    nodes.Add(d);
                    rows.Add(default);
                    originals.Add(default);
                    masks.Add(takes);
                    resolved.Add(false);
                }
                else
                {
                    original = table.Derive(original, in shown);
                    if (AllocateRow(table, in table[original], out StyleId row))
                    {
                        Follow(tree, d, row);
                        nodes.Add(d);
                        rows.Add(row);
                        originals.Add(original);
                        masks.Add(takes);
                        resolved.Add(resolves);
                    }
                    else
                    {
                        descend = false;
                    }
                }
            }

            int child = descend ? tree.FirstChildOf(d) : -1;
            if (child >= 0)
            {
                path.Push((d, resolves ? mask : takes, original, resolves));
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
        e.FollowerResolved = resolved.ToArray();
    }

    // A node's effects, when its style is the row they write.
    private ElementEffects? OwnRowOf(StyledTree tree, int node) =>
        IsAnimatable(tree.KindOf(node)) && _effects.TryGetValue(KeyOf(tree, node), out ElementEffects? e) && e.HasRow && tree.StyleOf(node).Equals(e.Row) ? e : null;

    private static bool Takes(ulong mask, int i) => i >= 64 || (mask & (1UL << i)) != 0;

    private static bool DrivenByAnimation(ElementEffects e, PropertyId id)
    {
        foreach (AnimationInstance a in e.Animations)
        {
            foreach (PropertyTrack track in a.Tracks)
            {
                if (track.Property == id)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Hands an element with effects of its own what it inherits from the one above: what its effects start from, and its row where they do
    // not write the property themselves. `plain` is its style without the animation above, which it goes back to.
    private void Feed(StyleTable table, ElementEffects e, ElementEffects own, PropertyId[] inherited, ulong takes, ulong animated, in ComputedValues plain)
    {
        own.Cascaded = plain;
        own.Base = plain;
        own.Fed.Clear();
        own.FedAnimated.Clear();
        for (int i = 0; i < inherited.Length; i++)
        {
            if (Takes(takes, i))
            {
                own.Fed.Add(inherited[i]);
                if (i < 64 && (animated & (1UL << i)) != 0)
                {
                    own.FedAnimated.Add(inherited[i]);
                }

                WriteFed(table, own, inherited[i], in table[e.Row]);
            }
        }
    }

    private void WriteFed(StyleTable table, ElementEffects own, PropertyId id, in ComputedValues source)
    {
        table.CopyProperty(id, ref own.Base, in source);
        if (Array.IndexOf(own.Touched, id) < 0 && !PropertyAnimator.ValuesEqual(table, id, in table[own.Row], in source))
        {
            // Written in place, so nothing records what it was.
            _mustRebuild |= _preserveRows;
            table.CopyProperty(id, ref table.MutableRow(own.Row), in source);
        }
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
    // or from the ancestor's cascaded ones; one restyled with effects of its own starts from them again. The walk below each such ancestor
    // is made again and given what the ancestor shows now, which for a filled animation that has ended is the only time the descendant
    // gets it.
    internal void RefollowChanged(StyledTree tree)
    {
        if (_effects.Count == 0)
        {
            _orphans.Clear();
            return;
        }

        _followStamp++;
        bool any = false;
        for (int k = 0, pending = tree.PendingCount; k < pending; k++)
        {
            any |= MarkOutermost(tree, tree.PendingNode(k));
        }

        Refollow(tree, any);
    }

    // Outside a change set being recalculated (elements built again after it): the old rows are still named by boxes.
    internal void RefollowRebuilt(StyledTree tree)
    {
        _preserveRows = true;
        RefollowChanged(tree);
        _preserveRows = false;
    }

    // Marks the outermost element with effects at or above a node: everything from it downwards is followed again.
    private bool MarkOutermost(StyledTree tree, int node)
    {
        ElementEffects? top = null;
        for (int n = node; n >= 0 && !tree.IsFreeSlot(n); n = tree.ParentOf(n))
        {
            if (IsAnimatable(tree.KindOf(n)) && _effects.TryGetValue(KeyOf(tree, n), out ElementEffects? e) && e.HasRow)
            {
                top = e;
            }
        }

        if (top is null)
        {
            return false;
        }

        top.FollowStamp = _followStamp;
        return true;
    }

    // Follows again every element with effects at or below a marked one (all of them for a new tree), outermost first.
    private void Refollow(StyledTree tree, bool any, bool all = false)
    {
        foreach (ElementEffects orphan in _orphans)
        {
            any |= orphan.HasRow && MarkOutermost(tree, orphan.NodeIndex);
        }

        _orphans.Clear();
        if (!any && !all)
        {
            return;
        }

        _refollow.Clear();
        foreach (KeyValuePair<int, ElementEffects> kv in _effects)
        {
            ElementEffects e = kv.Value;
            int node = e.NodeIndex;
            if (!e.HasRow || node >= tree.Count || tree.IsFreeSlot(node) || !IsAnimatable(tree.KindOf(node)) || KeyOf(tree, node) != e.Key)
            {
                continue;
            }

            bool under = all;
            int depth = 0;
            for (int n = node; n >= 0; n = tree.ParentOf(n))
            {
                depth++;
                under |= IsAnimatable(tree.KindOf(n)) && _effects.TryGetValue(KeyOf(tree, n), out ElementEffects? a) && a.FollowStamp == _followStamp;
            }

            if (under)
            {
                e.Depth = depth;
                _refollow.Add(e);
            }
        }

        _refollow.Sort(static (a, b) => a.Depth != b.Depth ? a.Depth.CompareTo(b.Depth) : a.NodeIndex.CompareTo(b.NodeIndex));
        for (int i = _refollow.Count - 1; i >= 0; i--)
        {
            RestoreFollowers(tree, _refollow[i]);
        }

        _orphans.Clear();
        foreach (ElementEffects e in _refollow)
        {
            BuildFollowers(tree, e, e.NodeIndex);
            PropagateToFollowers(tree, tree.Styles, e);
            ResolveCustomFollowers(tree, e);
        }

        _refollow.Clear();
    }

    // Puts the descendants that followed an animated inherited value back on the styles they had, then frees their private rows. A
    // descendant whose style was replaced since (by a restyle) keeps the newer one.
    private void RestoreFollowers(StyledTree tree, ElementEffects e)
    {
        StyleTable table = tree.Styles;
        for (int i = 0; i < e.FollowerNodes.Length; i++)
        {
            int node = e.FollowerNodes[i];
            if (node >= tree.Count || tree.IsFreeSlot(node))
            {
                continue;
            }

            if (e.FollowerRows[i].Equals(default(StyleId)))
            {
                if (OwnRowOf(tree, node) is { } own)
                {
                    own.Base = own.Cascaded;
                    foreach (PropertyId id in own.Fed)
                    {
                        WriteFed(table, own, id, in own.Cascaded);
                    }

                    own.Fed.Clear();
                    own.FedAnimated.Clear();
                    if (own.FollowerNodes.Length != 0)
                    {
                        _orphans.Add(own);
                    }
                }
            }
            else if (tree.StyleOf(node).Equals(e.FollowerRows[i]))
            {
                Follow(tree, node, e.FollowerOriginals[i]);
            }

            if (!e.FollowerRows[i].Equals(default(StyleId)))
            {
                MoveSharing(tree, node, e.FollowerRows[i], e.FollowerOriginals[i]);
            }
        }

        ReleaseFollowerRows(table, e);
        e.Inherited = [];
    }

    // Text takes its parent's style id (CSS Display 3 section 3: a text run has no styles of its own), so text that was restyled or put in
    // while its parent held a private row names that row too. It must leave the row before the row is given up: the slot goes to another
    // style, and the text would show that one.
    private void MoveSharing(StyledTree tree, int parent, StyleId row, StyleId to)
    {
        for (int c = tree.FirstChildOf(parent); c >= 0; c = tree.NextSiblingOf(c))
        {
            if (tree.StyleOf(c).Equals(row))
            {
                Follow(tree, c, to);
            }
        }
    }

    // The custom properties a running effect of the element drives (CSS Properties and Values 1 section 5, CSS Animations 1 section 3), by name.
    private void CollectCustomNames(ElementEffects e)
    {
        var names = new List<string>();
        foreach (TransitionInstance t in e.Transitions)
        {
            if (t.CustomName is not null && t.CustomName.StartsWith("--", StringComparison.Ordinal) && !names.Contains(t.CustomName))
            {
                names.Add(t.CustomName);
            }
        }

        foreach (AnimationInstance a in e.Animations)
        {
            foreach (CustomTrack track in a.CustomTracks)
            {
                if (track.Name.StartsWith("--", StringComparison.Ordinal) && !names.Contains(track.Name))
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

        // Text declares nothing, and neither does a marker no ::marker rule matched: they show what their parent shows and have no custom
        // properties of their own to compare. A placeholder is text with a rule of its own.
        byte kind = tree.KindOf(d);
        if ((kind == (byte)StyledNodeKind.Text && !tree.IsPlaceholderNode(parent, d, tree.StyleOf(parent)))
            || (kind == (byte)StyledNodeKind.Marker && tree.ComputedSourceOf(d) is null))
        {
            return true;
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

    // Which of the properties the followed element hands down a node inherits from its parent: those where it showed the parent's value,
    // with the animation (`e.Row`) or without (`plain`).
    private static bool FollowsParent(StyledTree tree, StyleTable table, int d, ElementEffects e, in ComputedValues v, in ComputedValues plain, ulong parentMask, ulong animated, out ulong mask)
    {
        mask = 0;
        byte kind = tree.KindOf(d);
        // Every styled child inherits from its parent: elements and text, but also ::before, ::after, ::marker (CSS Pseudo-Elements 4
        // section 3, CSS Lists 3 section 3.1) and the parts the engine makes for a control.
        PropertyId[] inherited = e.Inherited;
        bool transitions = IsAnimatable(kind) && HasTransitionsConfigured(in v);
        ulong taken = parentMask;
        for (int i = 0; i < inherited.Length; i++)
        {
            PropertyId id = inherited[i];
            // A transition of the node's own eases a change that a transition above made (both started from the same change of style).
            // An animation's values are inherited as they are. visibility shows as soon as either end is visible, so it is taken at once.
            bool takes = !(transitions && id != PropertyId.Visibility && !(i < 64 && (animated & (1UL << i)) != 0) && TransitionListed(in v, id))
                && (Properties.IsInherited(id) || DeclaresInherit(tree, d, id))
                && (PropertyAnimator.ValuesEqual(table, id, in v, in plain) || PropertyAnimator.ValuesEqual(table, id, in v, in table[e.Row]));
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

    private static bool DeclaresInherit(StyledTree tree, int node, PropertyId id) =>
        tree.ComputedSourceOf(node)?.GetSpecified(Properties.NameOf(id)) is { Kind: SpecifiedKind.CssWide, Keyword: CssWideKeyword.Inherit };

    private static bool AnyChildInherits(StyledTree tree, int node, PropertyId id)
    {
        for (int c = tree.FirstChildOf(node); c >= 0; c = tree.NextSiblingOf(c))
        {
            if (DeclaresInherit(tree, c, id))
            {
                return true;
            }
        }

        return false;
    }

    // The before-change and after-change styles of an element both hold what it inherits from animated ancestors now (CSS Transitions 2
    // section 3: animations are brought up to the current time in both), so an ancestor's animation starts no transition here.
    private void InheritAnimated(StyledTree tree, int node, ref ComputedValues after, ref ComputedValues before, bool hasBefore)
    {
        StyleTable table = tree.Styles;
        bool transitions = HasTransitionsConfigured(in after);
        _propStampValue++;
        for (int a = tree.ParentOf(node), steps = 1; a >= 0; a = tree.ParentOf(a), steps++)
        {
            if (!IsAnimatable(tree.KindOf(a)) || !_effects.TryGetValue(KeyOf(tree, a), out ElementEffects? e) || !e.HasRow)
            {
                continue;
            }

            foreach (PropertyId id in e.Touched)
            {
                if (_propStamp[(int)id] == _propStampValue)
                {
                    continue;
                }

                _propStamp[(int)id] = _propStampValue;
                bool reaches = true;
                for (int n = node, k = 0; reaches && k < steps; n = tree.ParentOf(n), k++)
                {
                    reaches = Properties.IsInherited(id)
                        ? DeclaredOwn(tree, n, new ReadOnlySpan<PropertyId>(in id)) == 0
                        : DeclaresInherit(tree, n, id);
                }

                bool animation = DrivenByAnimation(e, id);
                if (!reaches || (!animation && transitions && id != PropertyId.Visibility && TransitionListed(in after, id)))
                {
                    continue;
                }

                table.CopyProperty(id, ref after, in table[e.Row]);
                if (animation && hasBefore)
                {
                    table.CopyProperty(id, ref before, in table[e.Row]);
                }
            }
        }
    }

    // The properties of `inherited`, as bits, that the node has a declared value of its own for. Inheritance only gives a value to what the
    // cascade left without one (CSS Cascade 4 §7), so this is asked of the cascade: a declared value may well equal the parent's.
    private static ulong DeclaredOwn(StyledTree tree, int d, ReadOnlySpan<PropertyId> inherited)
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
    private void PropagateToFollowers(StyledTree tree, StyleTable table, ElementEffects e)
    {
        _feed.Clear();
        WriteFollowers(tree, table, e);

        // An element with effects that follows hands the values on to its own followers; it need not be running to tick them itself.
        for (int i = 0; i < _feed.Count; i++)
        {
            WriteFollowers(tree, table, _feed[i]);
        }
    }

    private void WriteFollowers(StyledTree tree, StyleTable table, ElementEffects e)
    {
        int[] rows = e.FollowerNodes;
        if (rows.Length == 0)
        {
            return;
        }

        ref readonly ComputedValues source = ref table[e.Row];
        PropertyId[] inherited = e.Inherited;
        for (int f = 0; f < rows.Length; f++)
        {
            int node = rows[f];
            if (node >= tree.Count)
            {
                continue;
            }

            ulong mask = e.FollowerMasks[f];
            if (e.FollowerRows[f].Equals(default(StyleId)))
            {
                if (OwnRowOf(tree, node) is { } own)
                {
                    for (int i = 0; i < inherited.Length; i++)
                    {
                        if (Takes(mask, i))
                        {
                            WriteFed(table, own, inherited[i], in source);
                        }
                    }

                    if (own.FollowerNodes.Length != 0)
                    {
                        _feed.Add(own);
                    }
                }

                continue;
            }

            StyleId row = tree.StyleOf(node);
            if (!table.IsPrivateRow(row))
            {
                continue;
            }

            ref ComputedValues target = ref table.MutableRow(row);
            for (int i = 0; i < inherited.Length; i++)
            {
                if (Takes(mask, i))
                {
                    table.CopyProperty(inherited[i], ref target, in source);
                }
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
