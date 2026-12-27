using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Animation;

/// <summary>How much of the pipeline a tick of the controller changed, in increasing cost.</summary>
internal enum MotionLevel : byte
{
    /// <summary>Nothing visible changed.</summary>
    None,

    /// <summary>Only transform or opacity changed: the display list can be patched in place.</summary>
    Compositor,

    /// <summary>A paint-only property changed (a color, a shadow, a filter): repaint, no relayout.</summary>
    Paint,

    /// <summary>A property that affects layout changed: relayout and repaint.</summary>
    Layout,
}

/// <summary>
/// CSS Transitions 1 and CSS Animations 1 for one document, driven by a time the host passes in (milliseconds on any monotonic
/// clock the host chooses; the engine never reads a clock). After a style recalculation, <see cref="Recalc"/> starts, retargets and
/// cancels transitions and animations against the fresh cascade; <see cref="Tick(double)"/> then moves them to a new time, writing the animated
/// values into rows of the style table that belong to the animated elements.
/// </summary>
/// <remarks>
/// <para>Composite order (CSS Cascade 5 §4.? and CSS Animations 1 §3): an element's style is its cascaded style, overridden by its running
/// transitions, overridden by its running animations; among animations the later one in <c>animation-name</c> wins.</para>
/// <para>Ticking allocates nothing once the animations are set up, for properties whose interpolation does not build new objects (numbers,
/// colors, lengths in one unit, transforms of matching function lists). Setup, events and the less common value types allocate.</para>
/// </remarks>
internal sealed partial class AnimationController : IStyleHolder
{
    /// <summary>Most elements animated at once; more are left unanimated.</summary>
    public const int MaxAnimatedElements = 100_000;

    /// <summary>Most transitions one element runs at once.</summary>
    public const int MaxTransitionsPerElement = 256;

    /// <summary>Most animations one element runs at once.</summary>
    public const int MaxAnimationsPerElement = 64;

    /// <summary>Most events queued between two dispatches; further ones are dropped.</summary>
    public const int MaxPendingEvents = 65_536;

    private readonly Dictionary<int, ElementEffects> _effects = new();
    private readonly List<ElementEffects> _active = [];
    private readonly List<ElementEffects> _pendingRemoval = [];
    private PendingMotionEvent[] _events = new PendingMotionEvent[32];
    private int _eventCount;
    private int _stamp;
    private int _order;
    private int[] _changedNodes = new int[64];
    private int _changedCount;
    private int[] _compositorNodes = new int[64];
    private int _compositorCount;
    private StyledTree? _tree;

    /// <summary>The last layout's border boxes; transform lists that fall back to matrices resolve their percentages against them (CSS Transforms 1 section 6).</summary>
    internal IReferenceBoxes? ReferenceBoxes { get; set; }
    private StyleTable? _table;
    private StyleTable? _registeredWith;

    /// <summary>Allocates a private row, first making sure the table's sweeps see the rows this controller holds.</summary>
    private int _followStamp;

    private readonly List<ElementEffects> _changedEffects = [];
    private bool _changedBesideEffects;

    // The elements whose values the last tick changed, and whether it changed anything else (a finished or replaced animation, script).
    internal List<ElementEffects> ChangedEffects => _changedEffects;

    internal bool ChangedBesideEffects => _changedBesideEffects;

    // The elements with an effect that still changes over time.
    internal List<ElementEffects> LiveEffects => _active;

    private bool _movedBoxes;

    // Whether the last tick may have moved a box or what cuts it: layout, a transform or a clip path, not paint or opacity alone.
    internal bool MovedBoxes => _movedBoxes || _changedBesideEffects;

    // Asked before the element is sampled, while a transition that ends in this tick still names its property.
    private static bool MayMoveBoxes(ElementEffects e)
    {
        if (e.CustomDriven || e.CustomNames.Length > 0 || e.CustomNow is { Count: > 0 })
        {
            return true;
        }

        foreach (PropertyId id in e.Touched)
        {
            if (id == PropertyId.ClipPath || (LevelOf(id) != MotionLevel.Paint && id != PropertyId.Opacity))
            {
                return true;
            }
        }

        return false;
    }

    // The token of the page build in progress; none outside one, so an update of a shown page is not stopped half way.
    internal CancellationToken Cancellation { get; set; }

    private bool AllocateRow(StyleTable table, in ComputedValues values, out StyleId row)
    {
        if (!ReferenceEquals(_registeredWith, table))
        {
            table.AddHolder(this);
            _registeredWith = table;
        }

        return table.TryAllocatePrivate(in values, out row);
    }

    /// <inheritdoc />
    void IStyleHolder.MarkStyles(StyleTable table)
    {
        foreach (KeyValuePair<int, ElementEffects> kv in _effects)
        {
            ElementEffects e = kv.Value;
            if (e.HasRow)
            {
                table.Mark(e.Row.Index);
            }

            foreach (StyleId row in e.FollowerRows)
            {
                table.Mark(row.Index);
            }

            foreach (StyleId original in e.FollowerOriginals)
            {
                table.Mark(original.Index);
            }
        }
    }
    private bool _sameTable;
    private readonly List<ElementEffects> _refollow = [], _orphans = [], _feed = [];
    private readonly int[] _propStamp = new int[Properties.Count];
    private int _propStampValue;

    private StyleSource _styles;

    // The level of changes made outside a tick (script operations); the next tick reports it with its own.
    private MotionLevel _opsLevel;

    // Keyframes one animation keeps; OneHtml merges blocks of the same offset, so only a hostile rule gets near this.
    private const int MaxKeyframes = 1024;

    /// <summary>
    /// The keyframe blocks the page's CSS animations hold at once, counted for each element that runs them: every element computes its
    /// own values for every block, so one long rule on many elements would take gigabytes.
    /// </summary>
    public const int MaxKeyframeBlocksHeld = 200_000;

    private int _keyframeBlocks;

    internal int KeyframeBlockLimit { get; init; } = MaxKeyframeBlocksHeld;

    private DiagnosticBag? _keyframeBlocksReported;

    /// <summary>Elements that currently have a transition or animation (including finished ones holding a fill).</summary>
    public int ElementCount => _effects.Count;

    /// <summary>The number of animations and transitions that still change over time.</summary>
    public int LiveElementCount => _active.Count;

    /// <summary>True when a queued event is for a node of <paramref name="document"/>.</summary>
    public bool HasEventsFor(Document document)
    {
        for (int i = 0; i < _eventCount; i++)
        {
            if (!_events[i].Target.IsNull && ReferenceEquals(_events[i].Target.Document, document))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The events queued since the last <see cref="PendingEvents"/>, in dispatch order.</summary>
    public ReadOnlySpan<PendingMotionEvent> PendingEvents => new(_events, 0, _eventCount);

    /// <summary>Forgets the queued events (call after dispatching them).</summary>
    public void ClearEvents() => _eventCount = 0;

    /// <summary>The node indexes of the styled tree whose styles the last <see cref="Tick(double)"/> or <see cref="Recalc"/> changed.</summary>
    public ReadOnlySpan<int> ChangedNodes => new(_changedNodes, 0, _changedCount);

    /// <summary>
    /// After a <see cref="Tick(double)"/> that also changed paint or layout properties: the nodes whose only change was transform or opacity.
    /// They are not in <see cref="ChangedNodes"/> then, because the display list patches them without painting or laying out again. Empty
    /// after a tick that changed nothing else (those nodes are <see cref="ChangedNodes"/> itself).
    /// </summary>
    public ReadOnlySpan<int> CompositorNodes => new(_compositorNodes, 0, _compositorCount);

    /// <summary>The earliest time, in the host's units, at which a live element next needs a tick; the host may sleep until then. NaN when nothing is live.</summary>
    public bool HasLiveEffects => _active.Count > 0;

    // ------------------------------------------------------------------------------------------------------------ identity change

    /// <summary>
    /// After the document was replaced by a snapshot with other node indices (a mutable document): effects follow their elements to
    /// the new indices, and those of elements that are gone, and queued events for them, are dropped.
    /// </summary>
    internal void RemapKeys(ReadOnlySpan<int> oldToNew, Document old)
    {
        EffectsMayChange();
        if (_effects.Count > 0)
        {
            var all = new ElementEffects[_effects.Count];
            _effects.Values.CopyTo(all, 0);
            _effects.Clear();
            foreach (ElementEffects e in all)
            {
                int n = AnimationKeys.Remap(e.Key, oldToNew);
                if (n == -1 && e.Key != -1)
                {
                    // CSS Animations 1 section 3, CSS Transitions 1 section 3: what runs on a removed element is cancelled.
                    CancelAll(e, Clock);
                    foreach (AnimationInstance a in e.Animations)
                    {
                        _keyframeBlocks -= a.KeyframeBlocks;
                    }

                    _active.Remove(e);
                    _pendingRemoval.Remove(e);
                    continue;
                }

                e.Key = n;
                _effects[n] = e;
            }
        }

        RemapScripts(oldToNew);
        int w = 0;
        for (int i = 0; i < _eventCount; i++)
        {
            PendingMotionEvent ev = _events[i];
            if (ev.Target.IsNull && (ev.Key >= 0 || AnimationKeys.IsPseudo(ev.Key)))
            {
                int n = AnimationKeys.Remap(ev.Key, oldToNew);
                if (n == -1)
                {
                    // The element is gone: the event still goes to it, found where it was.
                    ev.Target = old.GetNode(AnimationKeys.IsPseudo(ev.Key) ? AnimationKeys.ElementOf(ev.Key) : ev.Key);
                }
                else
                {
                    ev.Key = n;
                }
            }

            _events[w++] = ev;
        }

        _eventCount = w;
    }

    // ------------------------------------------------------------------------------------------------------------ identity

    // An element is identified across rebuilds by the index of its source node, or, for a builder tree, by its position.
    // Whether a change of an element's custom properties alone can matter to transitions and animations: keyframes read them through
    // var(), and a transition of one starts from its old value. A transition of standard properties only reads neither.
    internal bool MayReadCustom(StyledTree tree, int node)
    {
        ref readonly ComputedValues v = ref tree.Styles[tree.StyleOf(node)];
        if (v.HasAnimations)
        {
            return true;
        }

        if (HasTransitionsConfigured(in v))
        {
            foreach (TransitionTarget t in v.TransitionProperty)
            {
                // `all` takes in a custom property only when it is registered (CSS Properties and Values 1 section 2).
                if ((t.Kind == TransitionTargetKind.All && (_styles.IsNull || Registry().Count > 0))
                    || (t.Kind == TransitionTargetKind.Unknown && t.Name.StartsWith("--", StringComparison.Ordinal)))
                {
                    return true;
                }
            }
        }

        // An animated custom property is followed by the descendants that share it, which a change here can add to.
        return _customDriven && _effects.Count > 0;
    }

    // Set once any effect has followers through a custom property.
    private bool _customDriven;

    // Whether effects run on the node or its filled ones still hold.
    internal bool Animates(StyledTree tree, int node) => _effects.ContainsKey(KeyOf(tree, node));

    private static int KeyOf(StyledTree tree, int i)
    {
        byte kind = tree.KindOf(i);
        if (kind is (byte)StyledNodeKind.Before or (byte)StyledNodeKind.After)
        {
            int parent = tree.ParentOf(i);
            int ps = parent >= 0 ? tree.SourceIndexOf(parent) : -1;
            if (ps >= 0)
            {
                return AnimationKeys.PseudoKey(ps, kind == (byte)StyledNodeKind.After);
            }
        }

        int s = tree.SourceIndexOf(i);
        return s >= 0 ? s : -2 - i;
    }

    private static bool IsAnimatable(byte kind) => kind is (byte)StyledNodeKind.Element or (byte)StyledNodeKind.Before or (byte)StyledNodeKind.After or StyledTree.SvgMotionKind;

    // Whether showing or hiding this element takes more than building it again where it stands: a transition of display (CSS Transitions 2
    // section 3) holds or starts its box, or a CSS animation on it or under it is to start where it is shown. Only a restyle of the whole
    // page against the tree it showed before brings those up to date. What runs under an element that is hidden is only cancelled (see
    // HidingOnlyCancels).
    internal bool NeedsRebuildToToggle(StyledTree tree, int node)
    {
        if (TransitionsDisplay(in tree.Styles[tree.OldStyleOf(node)]) || TransitionsDisplay(in tree.Styles[tree.StyleOf(node)]))
        {
            return true;
        }

        return tree.Styles[tree.StyleOf(node)].Display.IsNone ? !HidingOnlyCancels(tree, node) : MovesUnder(tree, node);
    }

    // Whether hiding an element only has to cancel what runs at and under it. An animation, or a transition of a custom property, on the
    // element itself may be what decides whether it is shown (CSS Animations 1 section 3, display in keyframes). One under it cannot:
    // it only reaches its own element and what that holds, which is no longer rendered. An animation made by script stays with its
    // element, to show again, so it takes the whole page; so does a custom property's transition anywhere.
    internal bool HidingOnlyCancels(StyledTree tree, int node)
    {
        for (int i = node; i >= 0;)
        {
            if (IsAnimatable(tree.KindOf(i)))
            {
                if (i == node && tree.Styles[tree.StyleOf(i)].HasAnimations)
                {
                    return false;
                }

                if (_effects.TryGetValue(KeyOf(tree, i), out ElementEffects? e))
                {
                    foreach (AnimationInstance a in e.Animations)
                    {
                        if (i == node || a.IsScript)
                        {
                            return false;
                        }
                    }

                    foreach (TransitionInstance t in e.Transitions)
                    {
                        if (t.CustomName is not null)
                        {
                            return false;
                        }
                    }
                }
            }

            int next = tree.FirstChildOf(i);
            while (next < 0 && i != node)
            {
                next = tree.NextSiblingOf(i);
                i = tree.ParentOf(i);
            }

            i = next;
        }

        return true;
    }

    // Cancels what runs on an element that stops being rendered and on everything under it (CSS Animations 1 section 3, CSS Transitions 1
    // section 3), before its nodes are removed. Boxes still name the rows, so they are retired, not freed.
    internal void CancelUnder(StyledTree tree, int node, double now)
    {
        EffectsMayChange();
        if (_effects.Count == 0)
        {
            return;
        }

        _preserveRows = true;
        for (int i = node; i >= 0;)
        {
            if (IsAnimatable(tree.KindOf(i)) && _effects.TryGetValue(KeyOf(tree, i), out ElementEffects? e))
            {
                CancelAll(e, now);
                if (e.HasRow && _sameTable)
                {
                    ReleaseRows(tree.Styles, e);
                }

                e.HasRow = false;
                _effects.Remove(e.Key);
                _active.Remove(e);
            }

            int next = tree.FirstChildOf(i);
            while (next < 0 && i != node)
            {
                next = tree.NextSiblingOf(i);
                i = tree.ParentOf(i);
            }

            i = next;
        }

        _preserveRows = false;
        SortEvents();
    }

    // Whether the element or something under it has a CSS animation, or a transition or animation running: an element built again where
    // it stands would not have them.
    internal bool MovesUnder(StyledTree tree, int node)
    {
        for (int i = node; i >= 0;)
        {
            if (IsAnimatable(tree.KindOf(i)) && (tree.Styles[tree.StyleOf(i)].HasAnimations
                || (_effects.TryGetValue(KeyOf(tree, i), out ElementEffects? e) && (e.Transitions.Count > 0 || e.Animations.Count > 0))))
            {
                return true;
            }

            int next = tree.FirstChildOf(i);
            while (next < 0 && i != node)
            {
                next = tree.NextSiblingOf(i);
                i = tree.ParentOf(i);
            }

            i = next;
        }

        return false;
    }

    private static bool TransitionsDisplay(in ComputedValues v)
    {
        TransitionTarget[] props = v.TransitionProperty;
        for (int i = 0; i < props.Length; i++)
        {
            if ((props[i].Kind == TransitionTargetKind.All || (props[i].Kind == TransitionTargetKind.Property && props[i].Property == PropertyId.Display))
                && Pick(v.TransitionBehavior, i) && Pick(v.TransitionDuration, i) + Pick(v.TransitionDelay, i) > 0)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool HasTransitionsConfigured(in ComputedValues v)
    {
        TransitionTarget[] props = v.TransitionProperty;
        if (props.Length == 0 || (props.Length == 1 && props[0].Kind == TransitionTargetKind.None))
        {
            return false;
        }

        double[] dur = v.TransitionDuration, del = v.TransitionDelay;
        for (int i = 0; i < dur.Length; i++)
        {
            if (dur[i] > 0)
            {
                return true;
            }
        }

        for (int i = 0; i < del.Length; i++)
        {
            if (del[i] > 0)
            {
                return true;
            }
        }

        return false;
    }

    // ------------------------------------------------------------------------------------------------------------ recalc

    /// <summary>
    /// Brings the running transitions and animations in line with a freshly styled tree: starts transitions where a transitionable property
    /// changed between the previous tree and this one (CSS Transitions 1 §3), starts, updates and cancels animations to match
    /// <c>animation-name</c> and friends, and gives every animated element a style row holding its animated values at <paramref name="now"/>.
    /// Call it after the front end built <paramref name="tree"/> and before the box tree is built from it.
    /// </summary>
    /// <param name="tree">The styled tree just built (its styles are the cascade without animation).</param>
    /// <param name="previous">The tree the page showed before, or null for the first style. Its styles are the before-change style.</param>
    /// <param name="now">The host's time in ms.</param>
    /// <param name="styles">The cascade the tree was built from; important declarations in it keep their properties out of animations. May be null.</param>
    public void Recalc(StyledTree tree, StyledTree? previous, double now, StyleSource styles = default)
    {
        EffectsMayChange();
        _styles = styles;
        ArgumentNullException.ThrowIfNull(tree);
        tree.CustomMotion = this;
        now = EffectTiming.ClampTime(now);
        AdvanceClock(now);
        _tree = tree;
        StyleTable table = tree.Styles;
        bool sameTable = ReferenceEquals(_table, table);
        _sameTable = sameTable;
        _table = table;
        _stamp++;
        _changedCount = 0;
        for (int i = 0; i < tree.Count; i++)
        {
            // Every node: one element with long keyframes takes milliseconds.
            Cancellation.ThrowIfCancellationRequested();
            RecalcNode(tree, i, previous, false, default, now);
        }

        // The walk above has looked at every node of a drawing that can move.
        SvgSeen(tree);

        // Elements of the previous generation that are gone from the tree: their effects are cancelled.
        _pendingRemoval.Clear();
        foreach (KeyValuePair<int, ElementEffects> kv in _effects)
        {
            if (kv.Value.Stamp != _stamp)
            {
                _pendingRemoval.Add(kv.Value);
            }
        }

        foreach (ElementEffects gone in _pendingRemoval)
        {
            CancelAll(gone, now);
            _effects.Remove(gone.Key);
            _active.Remove(gone);
        }

        _pendingRemoval.Clear();
        _followStamp++;
        _orphans.Clear();
        Refollow(tree, false, all: true);
        if (ScriptAnimationCount > 0)
        {
            AttachMissingScripts();
        }

        // The boxes are generated after this, from the rows as they are now.
        _structureStale = false;
        SortEvents();
    }

    /// <summary>
    /// Recalculation for just the elements a restyle in place changed: the same as <see cref="Recalc"/> for those nodes, with each node's
    /// before-change style taken from the styled tree's record of what it was before the change set. The changed nodes are listed in
    /// <see cref="ChangedNodes"/>.
    /// </summary>
    /// <param name="tree">The styled tree, restyled but not yet cleared of its pending changes.</param>
    /// <param name="now">The host's time in ms.</param>
    /// <param name="styles">The cascade the tree was restyled from; may be null.</param>
    /// <returns>True when the boxes must be generated again, because a row the boxes may read was rewritten without the tree recording a
    /// change of the node that holds it. Otherwise every node whose values may differ is pending with its old row intact.</returns>
    public bool RecalcPending(StyledTree tree, double now, StyleSource styles = default)
    {
        EffectsMayChange();
        ArgumentNullException.ThrowIfNull(tree);
        tree.CustomMotion = this;
        _styles = styles;
        now = EffectTiming.ClampTime(now);
        AdvanceClock(now);
        _tree = tree;
        _sameTable = true;
        _table = tree.Styles;
        _stamp++;
        _changedCount = 0;
        ReleaseRetiredRows();
        _retiredTable = tree.Styles;
        _preserveRows = true;
        _mustRebuild = TakeStructureStale();
        int count = tree.PendingCount;
        for (int k = 0; k < count; k++)
        {
            if ((tree.PendingKinds(k) & NodeChanges.Added) != 0)
            {
                int added = tree.PendingNode(k);
                if (!WalkedWithParent(tree, added))
                {
                    StartAdded(tree, added, now, false);
                }

                continue;
            }

            if ((tree.PendingKinds(k) & NodeChanges.Style) == 0)
            {
                continue;
            }

            int node = tree.PendingNode(k);
            if (!IsAnimatable(tree.KindOf(node)))
            {
                continue;
            }

            int key = KeyOf(tree, node);
            _effects.TryGetValue(key, out ElementEffects? already);
            if (already is not null && already.Stamp == _stamp)
            {
                // The change log can name a node twice; its effects were already brought up to date in this call.
                continue;
            }

            RecalcNode(tree, node, null, true, tree.OldStyleOf(node), now);
        }

        RecountSiblings(tree, now);
        RecalcContextBound(tree, now);
        RecalcSvg(tree, now, true);
        RefollowChanged(tree);
        _preserveRows = false;
        SortEvents();
        return _mustRebuild;
    }

    // A keyframe's `inherit` is no declaration of the element's, so a change of the parent's value does not restyle the element itself:
    // the elements with such keyframes below a restyled node are looked at here.
    private void RecalcContextBound(StyledTree tree, double now)
    {
        _pendingRemoval.Clear();
        foreach (KeyValuePair<int, ElementEffects> kv in _effects)
        {
            ElementEffects e = kv.Value;
            if (e.Stamp == _stamp)
            {
                continue;
            }

            foreach (AnimationInstance a in e.Animations)
            {
                if (a.ContextBound)
                {
                    _pendingRemoval.Add(e);
                    break;
                }
            }
        }

        foreach (ElementEffects e in _pendingRemoval)
        {
            int node = e.NodeIndex;
            if (node < tree.Count && !tree.IsFreeSlot(node) && KeyOf(tree, node) == e.Key && tree.ParentOf(node) is >= 0 and int parent
                && (tree.KindsOf(parent) & NodeChanges.Style) != 0)
            {
                RecalcNode(tree, node, null, true, tree.StyleOf(node), now);
            }
        }

        _pendingRemoval.Clear();
    }

    // While a change set is recalculated, the boxes still name the rows the page showed. Rewriting one would hide what changed (a box that
    // grew, a display that came or went), so the new values go into a new row and the old one is kept until the next recalculation or frame.
    private readonly List<StyleId> _retiredRows = [];
    private bool _preserveRows, _mustRebuild;

    private StyleTable? _retiredTable;

    private void ReleaseRetiredRows()
    {
        foreach (StyleId row in _retiredRows)
        {
            _retiredTable!.ReleasePrivate(row);
        }

        _retiredRows.Clear();
    }

    private void Release(StyleTable table, StyleId row)
    {
        if (_preserveRows)
        {
            _retiredRows.Add(row);
        }
        else
        {
            table.ReleasePrivate(row);
        }
    }

    // Elements built again after the change set was recalculated (a display that came or went) show the cascade until given their effects.
    internal void RecalcRebuilt(StyledTree tree, int root)
    {
        EffectsMayChange();
        if (_tree == tree)
        {
            _preserveRows = true;
            StartAdded(tree, root, Clock, true);
            RecalcSvg(tree, Clock, true);
            _followStamp++;
            Refollow(tree, MarkOutermost(tree, root));
            _preserveRows = false;
            SortEvents();
        }
    }

    // Every node of an inserted subtree is pending as added, and the walk of the one above covers it: walking below each of them as well
    // looks at a node once for every level above it. The parent is walked only while it is still in the tree.
    private static bool WalkedWithParent(StyledTree tree, int node)
    {
        int up = tree.ParentOf(node);
        return up >= 0 && (tree.KindsOf(up) & NodeChanges.Added) != 0 && (up == 0 || tree.ParentOf(up) >= 0);
    }

    // What a change added starts its animations as at a build; it has no earlier style, so no transitions (CSS Transitions 2 section 3).
    private void StartAdded(StyledTree tree, int root, double now, bool madeAgain)
    {
        if (tree.IsFreeSlot(root) || (root != 0 && tree.ParentOf(root) < 0))
        {
            return;
        }

        for (int node = root; node >= 0;)
        {
            if (IsAnimatable(tree.KindOf(node)) && (!_effects.TryGetValue(KeyOf(tree, node), out ElementEffects? e) || madeAgain || e.Stamp != _stamp))
            {
                RecalcNode(tree, node, null, false, default, now);
            }

            int next = tree.FirstChildOf(node);
            while (next < 0 && node != root)
            {
                next = tree.NextSiblingOf(node);
                if (next < 0)
                {
                    node = tree.ParentOf(node);
                }
            }

            node = next;
        }
    }

    /// <summary>Set while the styles that follow a change of style sheets are taken: a running animation takes its frames from the rules again.</summary>
    internal bool KeyframesMayHaveChanged { get; set; }

    // Elements whose style stayed but whose @keyframes rules did not: those RecalcPending has not just looked at are looked at again.
    internal bool Revisit(StyledTree tree, List<int> nodes, double now)
    {
        EffectsMayChange();
        bool touched = false, follow = false;
        _followStamp++;
        KeyframesMayHaveChanged = true;
        foreach (int node in nodes)
        {
            int key = KeyOf(tree, node);
            if (!IsAnimatable(tree.KindOf(node)) || (_effects.TryGetValue(key, out ElementEffects? already) && already.Stamp == _stamp))
            {
                continue;
            }

            bool had = already is not null;
            RecalcNode(tree, node, null, true, tree.StyleOf(node), now);
            touched |= had || _effects.ContainsKey(key);
            follow |= MarkOutermost(tree, node);
        }

        KeyframesMayHaveChanged = false;
        Refollow(tree, follow);

        SortEvents();
        return touched;
    }

    // One element of Recalc. `previous` is the tree the page showed before (a full rebuild); otherwise, when `useOld` is set, `oldStyle`
    // is the node's style before the change (a restyle in place).
    private void RecalcNode(StyledTree tree, int i, StyledTree? previous, bool useOld, StyleId oldStyle, double now)
    {
        if (!IsAnimatable(tree.KindOf(i)))
        {
            return;
        }

        int key = KeyOf(tree, i);
        _effects.TryGetValue(key, out ElementEffects? e);
        BeforeChange? kept = null;
        if (ContainerPass)
        {
            if (_beforeContainers.TryGetValue(key, out BeforeChange was))
            {
                // What the element was before the change that the container sizes answer to, not what it was in between.
                kept = was;
                (previous, useOld) = (null, false);
                if (e is not null)
                {
                    DropTransitionsSince(e, was.Order, now);
                }
            }
        }
        else if (tree.Styles.HasContainers)
        {
            KeepBeforeChange(tree, i, key, e, previous, useOld, oldStyle);
        }

        // A node looked at again without a restyle still shows its row; its cascaded style is the one kept.
        bool shownRow = e is { HasRow: true } && _sameTable && tree.StyleOf(i).Equals(e.Row);
        ref readonly ComputedValues after = ref shownRow ? ref e!.Cascaded : ref tree.Styles[tree.StyleOf(i)];
        bool wantsTransitions = HasTransitionsConfigured(in after);
        bool wantsAnimations = after.HasAnimations;
        if (e is null && !wantsAnimations && (!wantsTransitions || (kept is null && NothingCanTransition(tree, i, previous, useOld, oldStyle, in after))))
        {
            return;
        }

        if (e is null)
        {
            if (_effects.Count >= MaxAnimatedElements)
            {
                return;
            }

            e = new ElementEffects { Key = key };
            _effects[key] = e;
        }

        RecalcEffects(tree, i, e, previous, useOld, oldStyle, kept, shownRow, wantsTransitions, now);
    }

    // Apart from RecalcNode: a method clears its large value locals on entry, and most elements a change names or adds have no effect to
    // bring up to date, so they must not pay for two computed styles.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RecalcEffects(StyledTree tree, int i, ElementEffects e, StyledTree? previous, bool useOld, StyleId oldStyle, BeforeChange? kept, bool shownRow, bool wantsTransitions, double now)
    {
        ref readonly ComputedValues after = ref shownRow ? ref e.Cascaded : ref tree.Styles[tree.StyleOf(i)];
        e.Stamp = _stamp;
        e.NodeIndex = i;
        e.Svg = tree.HasSvgMotion && tree.SvgStateOf(i) is not null;
        bool hadRow = e.HasRow && _sameTable;
        ComputedValues baseValues = after;
        e.Cascaded = baseValues;
        e.Fed.Clear();
        e.FedAnimated.Clear();

        ComputedValues before = default;
        bool hasBefore = false;
        IReadOnlyDictionary<string, string>? beforeCustom = null;
        if (kept is { Table: { } keptTable } was)
        {
            before = was.Shown is { } shown ? shown.Value : keptTable[was.Style];
            beforeCustom = was.Custom;
            hasBefore = true;
        }
        else if (previous is not null)
        {
            int prevNode = MapNode(tree, previous, i);
            if (prevNode >= 0)
            {
                before = previous.Styles[previous.StyleOf(prevNode)];
                beforeCustom = previous.CustomOf(prevNode);
                hasBefore = true;
            }
        }
        else if (useOld)
        {
            before = tree.Styles[oldStyle];
            beforeCustom = tree.OldCustomOf(i);
            hasBefore = true;
        }

        InheritAnimated(tree, i, ref baseValues, ref before, hasBefore);
        e.Base = baseValues;
        if (after.Display.IsNone)
        {
            // CSS Transitions 2 §3.1 / CSS Display 4 §2.7: an element with display: none runs no animations and no transitions, except
            // a transition of display itself, which keeps the element shown until it ends.
            CancelAllExceptDisplayTransition(e, now);
            if (hasBefore && wantsTransitions)
            {
                _onlyDisplay = true;
                UpdateTransitions(tree, e, i, beforeCustom, in before, true, in baseValues, wantsTransitions, now);
                _onlyDisplay = false;
            }

            FinishRecalc(tree, e, i, hadRow, now);
            return;
        }
        // CSS Variables 1 section 3: var() in a keyframe is resolved against the element's computed values, so a running animation follows them.
        // A page built again may have new rules, which nothing on the element shows.
        bool keyframesMayDiffer = KeyframesMayHaveChanged || previous is not null || (hasBefore && (before.FontSize != baseValues.FontSize || before.Zoom != baseValues.Zoom || !ReferenceEquals(beforeCustom, tree.CustomOf(i))));
        UpdateAnimations(tree, e, i, in baseValues, now, keyframesMayDiffer);
        foreach (AnimationInstance script in e.Animations)
        {
            // Script keyframes are computed values too: font-relative units and var() follow the element (Web Animations 1 section 5.3.3),
            // container units the query container (CSS Conditional 5 section 5).
            if (script.ScriptFrames.Length > 0 && (keyframesMayDiffer || script.ContextBound || script.ContainerW != baseValues.ContainerW || script.ContainerH != baseValues.ContainerH))
            {
                ResolveScriptTracks(tree, e, i, script);
            }
        }

        _skipSlots = KeepForLayout(tree, i, in before, hasBefore, in baseValues, wantsTransitions);
        UpdateTransitions(tree, e, i, beforeCustom, in before, hasBefore, in baseValues, wantsTransitions, now);
        _skipSlots = false;
        FinishRecalc(tree, e, i, hadRow, now);
    }

    // For an element with no effects yet and no animations: true when the style change starts no transition, so that it costs no more than a
    // comparison (a restyle names many elements whose values stayed, and "transition: all" covers every property).
    private static bool NothingCanTransition(StyledTree tree, int i, StyledTree? previous, bool useOld, StyleId oldStyle, in ComputedValues after)
    {
        // By reference: an added node has no before-change style, and must not pay for clearing a place to copy one into.
        int prevNode = previous is null ? -1 : MapNode(tree, previous, i);
        if (prevNode < 0 && (previous is not null || !useOld))
        {
            return true;
        }

        IReadOnlyDictionary<string, string>? beforeCustom = prevNode >= 0 ? previous!.CustomOf(prevNode) : tree.OldCustomOf(i);
        ref readonly ComputedValues before = ref prevNode >= 0 ? ref previous!.Styles[previous.StyleOf(prevNode)] : ref tree.Styles[oldStyle];

        // CSS Transitions 1 section 3: with no box before there is no before-change style, and equal styles give equal values.
        return before.Display.IsNone || (ReferenceEquals(beforeCustom, tree.CustomOf(i)) && ComputedValues.ValueEquals(in before, in after));
    }

    private void FinishRecalc(StyledTree tree, ElementEffects e, int node, bool hadRow, double now)
    {
        if (e.IsEmpty)
        {
            if (e.Svg && tree.SvgStateOf(node) is { } gone)
            {
                tree.SetSvgAnimated(gone, null, default, false);
            }

            // Nothing left to animate: the element shows its cascaded style. Rows of a table that is still in use go back for reuse; the
            // restyle that led here already gave the element and its followers their cascaded styles.
            if (e.HasRow && _sameTable)
            {
                RestoreFollowers(tree, e);
                StyleId shown = tree.StyleOf(node);
                MoveSharing(tree, node, e.Row, shown.Equals(e.Row) ? tree.Styles.Derive(e.Row, in e.Cascaded) : shown);
                ReleaseRows(tree.Styles, e);
            }

            e.HasRow = false;
            _active.Remove(e);
            _effects.Remove(e.Key);
            return;
        }

        StyleTable table = tree.Styles;
        if (!hadRow)
        {
            if (!AllocateRow(table, in e.Base, out StyleId row))
            {
                tree.Diagnostics.Add(DiagnosticKind.LimitExceeded, "style table full; element left unanimated");
                CancelAll(e, now);
                _effects.Remove(e.Key);
                return;
            }

            e.Row = row;
            e.HasRow = true;
            ForgetFollowers(e); // rows of a table that is gone
        }
        else
        {
            RestoreFollowers(tree, e);

            if (_preserveRows && AllocateRow(table, in e.Base, out StyleId fresh))
            {
                MoveSharing(tree, node, e.Row, fresh);
                Release(table, e.Row);
                e.Row = fresh;
            }
            else
            {
                // The row keeps what the last tick wrote; the cascaded values of the properties no effect touches may have changed.
                _mustRebuild |= _preserveRows;
                table.MutableRow(e.Row) = e.Base;
            }
        }

        // The row and the followers hold cascaded values again (of a new table after a rebuild), so the next sample resolves them even when
        // the running custom values are the ones it saw last.
        e.CustomApplied = false;
        RebuildTouched(e);
        tree.ReplaceStyle(node, e.Row);
        if (!_active.Contains(e))
        {
            _active.Add(e);
        }

        SampleElement(e, now, true);
        if (e.Svg && tree.SvgStateOf(node) is { } drawn)
        {
            SampleSvg(e, drawn);
            node = drawn.Owner;
        }

        AddChanged(node);
    }

    private void ReleaseFollowerRows(StyleTable table, ElementEffects e)
    {
        foreach (StyleId row in e.FollowerRows)
        {
            Release(table, row);
        }

        ForgetFollowers(e);
    }

    private static void ForgetFollowers(ElementEffects e)
    {
        e.FollowerRows = [];
        e.FollowerNodes = [];
        e.FollowerMasks = [];
        e.FollowerOriginals = [];
        e.FollowerResolved = [];
    }

    private void ReleaseRows(StyleTable table, ElementEffects e)
    {
        ReleaseFollowerRows(table, e);
        Release(table, e.Row);
    }

    private void AddChanged(int node)
    {
        if (_changedCount == _changedNodes.Length)
        {
            Array.Resize(ref _changedNodes, _changedNodes.Length * 2);
        }

        _changedNodes[_changedCount++] = node;
    }

    // ------------------------------------------------------------------------------------------------------------ tick

    /// <summary>
    /// Moves every live transition and animation to <paramref name="now"/>, updates the animated style rows in place and queues events.
    /// </summary>
    /// <returns>The most expensive kind of change made; <see cref="ChangedNodes"/> lists the elements.</returns>
    public MotionLevel Tick(double now) => Tick(now, true);

    /// <summary>
    /// Moves every live transition and animation to <paramref name="now"/>. A <paramref name="frame"/> is a step of the page's frame
    /// loop: tasks that waited for the first frame run and finished states update first (Web Animations 1 §4.4.18). Without it the
    /// animations are only sampled again, which is how a change made by script shows at once.
    /// </summary>
    public MotionLevel Tick(double now, bool frame)
    {
        now = EffectTiming.ClampTime(now);
        AdvanceClock(now);
        ReleaseRetiredRows();

        if (frame)
        {
            _changedCount = 0;
            _compositorCount = 0;
        }

        _changedEffects.Clear();
        _movedBoxes = false;
        MotionLevel level = frame ? RunFrameStep() : MotionLevel.None;
        _changedBesideEffects = level != MotionLevel.None || _opsLevel != MotionLevel.None;
        for (int a = _active.Count - 1; a >= 0; a--)
        {
            ElementEffects e = _active[a];
            bool mayMove = MayMoveBoxes(e);
            MotionLevel l = SampleElement(e, now, false);
            int node = e.NodeIndex;
            if (e.Svg && _tree!.SvgStateOf(node) is { } state)
            {
                // What shows in a drawing is its markup, made again and patched into the svg's item; an element inside has no box.
                node = state.Owner;
                if (state.Node != node)
                {
                    l = MotionLevel.None;
                    mayMove = false;
                }

                if (SampleSvg(e, state) && l < MotionLevel.Compositor)
                {
                    l = MotionLevel.Compositor;
                }
            }

            _movedBoxes |= l == MotionLevel.Layout || (l != MotionLevel.None && mayMove);
            if (l == MotionLevel.Compositor && e.PassesUninherited)
            {
                // A child that inherits opacity or a transform is not the layer that is patched.
                l = MotionLevel.Paint;
            }

            if (l != MotionLevel.None)
            {
                _changedEffects.Add(e);
            }

            if (l == MotionLevel.Compositor)
            {
                if (_compositorCount == _compositorNodes.Length)
                {
                    Array.Resize(ref _compositorNodes, _compositorCount * 2);
                }

                _compositorNodes[_compositorCount++] = node;
                if (level < MotionLevel.Compositor)
                {
                    level = MotionLevel.Compositor;
                }
            }
            else if (l != MotionLevel.None)
            {
                AddChanged(node);
                if (l >= MotionLevel.Paint)
                {
                    // Descendants that follow an animated inherited value changed with it and take part in repaint and relayout.
                    int[] followers = e.FollowerNodes;
                    for (int f = 0; f < followers.Length; f++)
                    {
                        AddChanged(followers[f]);
                    }

                    foreach (ElementEffects fed in _feed)
                    {
                        foreach (int follower in fed.FollowerNodes)
                        {
                            AddChanged(follower);
                        }
                    }
                }

                if (l > level)
                {
                    level = l;
                }
            }

            if (!IsLive(e))
            {
                _active.RemoveAt(a);
            }
        }

        if (level > MotionLevel.Compositor && _tree is { SvgDirty.Count: > 0 } drawn)
        {
            // The page is painted again, so the drawings that moved are among what changed.
            foreach (int owner in drawn.SvgDirty)
            {
                AddChanged(owner);
            }
        }

        if (_opsLevel > level)
        {
            // Script attached or detached an animation (or the frame step did): those elements changed in more than transform and opacity.
            level = _opsLevel;
        }

        _opsLevel = MotionLevel.None;

        if (level == MotionLevel.Compositor)
        {
            // Only transform and opacity moved: they are the changed nodes.
            (_changedNodes, _compositorNodes) = (_compositorNodes, _changedNodes);
            _changedCount = _compositorCount;
            _compositorCount = 0;
        }

        SortEvents();
        if (frame)
        {
            _notesAtFrame = _noteSequence;
        }

        return level;
    }

    private static bool IsLive(ElementEffects e)
    {
        if (e.Transitions.Count > 0)
        {
            return true;
        }

        foreach (AnimationInstance a in e.Animations)
        {
            if (a.Progressing)
            {
                return true;
            }
        }

        return false;
    }

    // ------------------------------------------------------------------------------------------------------------ events

    private void Emit(MotionEventKind kind, int key, string name, double elapsedMs, double scheduled, int order)
    {
        if (_eventCount >= MaxPendingEvents)
        {
            return;
        }

        if (_eventCount == _events.Length)
        {
            Array.Resize(ref _events, _events.Length * 2);
        }

        _events[_eventCount++] = new PendingMotionEvent { Kind = kind, Key = key, Name = name, ElapsedSeconds = elapsedMs / 1000, ScheduledTime = scheduled, Order = order };
    }

    // Events are dispatched in the order of the time they were scheduled for, ties by the composite order of the effect, then kind and
    // element, so the order is total and does not depend on the sort algorithm (CSS Animations 1 §4.2, CSS Transitions 1 §6). The sort
    // is O(n log n) in place; a hostile page can queue tens of thousands of events in one frame.
    private static readonly Comparison<PendingMotionEvent> EventOrder = CompareEvents;

    private void SortEvents()
    {
        if (_eventCount > 1)
        {
            new Span<PendingMotionEvent>(_events, 0, _eventCount).Sort(EventOrder);
        }
    }

    private static int CompareEvents(PendingMotionEvent a, PendingMotionEvent b)
    {
        int c = a.ScheduledTime.CompareTo(b.ScheduledTime);
        if (c != 0)
        {
            return c;
        }

        c = a.Order.CompareTo(b.Order);
        if (c != 0)
        {
            return c;
        }

        c = ((int)a.Kind).CompareTo((int)b.Kind);
        return c != 0 ? c : a.Key.CompareTo(b.Key);
    }
}
