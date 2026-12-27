using System.Linq;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

// Scroll buttons and scroll markers (CSS Overflow 5 section 3): which buttons are disabled and which marker is current depend on where the
// scroll containers are scrolled to, so the page reads them after layout and scrolling, tells the cascade (:disabled, :target-current), and
// builds the page again when something changed. Activation (a click or Enter/Space) scrolls a page in the button's direction, or brings a
// marker's element into view.
public sealed partial class InteractivePage
{
    // What the cascade was last told: the disabled buttons as (element index * 64 + kind) and the current targets as element indices, sorted.
    private long[] _appliedDisabled = [];
    private int[] _appliedCurrent = [];

    private const double ScrollEdgeTolerance = 0.5;

    // The scroll state's version when the buttons and markers were last brought up to date.
    private int _controlsVersion = -1;

    // What the cascade knows now (for tests): the number of disabled buttons and the elements that are current scroll targets.
    internal (int DisabledButtons, int[] CurrentTargets) ScrollControlState => (_appliedDisabled.Length, _appliedCurrent);

    private InputOutcome _controlsOutcome;

    // A commit renumbers the nodes. The cascade keeps its states on the nodes themselves, so what it was told is renumbered to match, or a
    // state that should be taken away again would not be noticed.
    private void RemapScrollControls(int[] oldToNew)
    {
        int New(long index) => index >= 0 && index < oldToNew.Length ? oldToNew[index] : -1;
        if (_appliedCurrent.Length > 0)
        {
            _appliedCurrent = [.. _appliedCurrent.Select(i => New(i)).Where(i => i >= 0).Order()];
        }

        if (_appliedDisabled.Length > 0)
        {
            _appliedDisabled = [.. _appliedDisabled.Where(k => New(k / 64) >= 0).Select(k => ((long)New(k / 64) * 64) + (k % 64)).Order()];
        }

        if (_focusPartKey >= 0)
        {
            long part = _focusPartKey & ((1L << 40) - 1);
            int now = New(part / 64);
            _focusPartKey = now < 0 ? -1 : (((long)now * 64) + (part % 64)) | (_focusPartKey & ~((1L << 40) - 1));
            _ringAppliedKey = _focusPartKey;
        }
    }

    /// <summary>
    /// After an input or a scroll call: when a scroll position moved and the page has scroll buttons or markers, brings their states up to date
    /// now, so the host sees them in the same call as the scroll. What it did is kept for <see cref="TakeControlsOutcome"/>.
    /// </summary>
    private void SyncScrollControls(CancellationToken cancellationToken = default)
    {
        if (_page.Styled.ScrollParts.Count > 0 && ApplyPartFocusRing(cancellationToken))
        {
            _controlsOutcome |= InputOutcome.Relaid;
        }

        if (_page.Scroll.Version == _controlsVersion)
        {
            return;
        }

        if (_page.Styled.ScrollParts.Count > 0 || _appliedDisabled.Length > 0 || _appliedCurrent.Length > 0 || TargetGroupAnchors().Length > 0)
        {
            FlushPending();
            if (UpdateScrollControls(cancellationToken))
            {
                _controlsOutcome |= InputOutcome.Relaid;
            }
        }

        _controlsVersion = _page.Scroll.Version;
    }

    // The page's generation when the states were last brought up to date by a flush.
    private int _controlsGeneration = -1;

    // A page that is shown without having been scrolled or given input still has a current marker and disabled buttons, so a flush that built or
    // restyled the page, or that follows a scroll, brings them up to date too.
    private InputOutcome SyncScrollControlsAtFlush(CancellationToken cancellationToken)
    {
        if (_generation == _controlsGeneration && _page.Scroll.Version == _controlsVersion)
        {
            return InputOutcome.None;
        }

        bool changed = UpdateScrollControls(cancellationToken);
        _controlsGeneration = _generation;
        _controlsVersion = _page.Scroll.Version;
        return changed ? InputOutcome.Relaid : InputOutcome.None;
    }

    // What the parts' update did since the last input call returned: Relaid when they were restyled.
    private InputOutcome TakeControlsOutcome()
    {
        InputOutcome o = _controlsOutcome;
        _controlsOutcome = InputOutcome.None;
        return o;
    }

    /// <summary>
    /// Brings <c>:disabled</c> on scroll buttons and <c>:target-current</c> on scroll markers up to date with the scroll positions. A page with
    /// no scroll buttons or markers does nothing. Called before each paint; a hosts that reads styles without painting may call it too.
    /// </summary>
    /// <returns>True when a state changed and the parts were restyled.</returns>
    /// <param name="cancellationToken">Cancels the restyle that follows a change.</param>
    internal bool UpdateScrollControls(CancellationToken cancellationToken = default)
    {
        bool changed = ApplyPartFocusRing(cancellationToken);
        for (int pass = 0; pass < 3; pass++)
        {
            StyledTree st = _page.Styled;
            (Node Anchor, Node Target)[] groupLinks = TargetGroupAnchors();
            if (st.ScrollParts.Count == 0 && _appliedDisabled.Length == 0 && _appliedCurrent.Length == 0 && groupLinks.Length == 0)
            {
                return changed;
            }

            var disabled = new List<(long Key, Node Element, PseudoElementKind Kind)>();
            var current = new List<int>();
            foreach ((int part, int ownerSource) in st.ScrollParts)
            {
                if (part >= st.Count || st.IsFreeSlot(part) || ownerSource < 0)
                {
                    continue;
                }

                Node owner = _page.Document.GetNode(ownerSource);
                switch ((StyledNodeKind)st.KindOf(part))
                {
                    case StyledNodeKind.ScrollButton:
                    case StyledNodeKind.ScrollButtonSibling:
                    {
                        PseudoElementKind kind = st.PseudoOf(part);
                        if (ButtonIsDisabled(owner, kind))
                        {
                            disabled.Add(((long)ownerSource * 64 + (int)kind, owner, kind));
                        }

                        break;
                    }

                    case StyledNodeKind.ScrollMarkerGroup:
                    {
                        int target = CurrentTarget(st, part, owner);
                        if (target >= 0)
                        {
                            current.Add(target);
                            MoveFocusToCurrentMarker(part, target);
                        }

                        break;
                    }
                }
            }

            List<int> links = CurrentGroupAnchors();
            MirrorCurrentLinks(links);
            current.AddRange(links);
            disabled.Sort(static (a, b) => a.Key.CompareTo(b.Key));
            current.Sort();
            long[] keys = new long[disabled.Count];
            var buttons = new (Node, PseudoElementKind)[disabled.Count];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i] = disabled[i].Key;
                buttons[i] = (InSnapshot(disabled[i].Element), disabled[i].Kind);
            }

            int[] targets = [.. current];
            var targetNodes = new Node[targets.Length];
            for (int i = 0; i < targets.Length; i++)
            {
                targetNodes[i] = InSnapshot(_page.Document.GetNode(targets[i]));
            }

            (int Owner, int Column)[] columns = CurrentColumns();
            (int Owner, int Column)[] oldColumns = ColumnsAsBuilt();
            if (keys.AsSpan().SequenceEqual(_appliedDisabled) && targets.AsSpan().SequenceEqual(_appliedCurrent) && columns.AsSpan().SequenceEqual(oldColumns))
            {
                return changed;
            }

            changed = true;

            long[] oldKeys = _appliedDisabled;
            int[] oldTargets = _appliedCurrent;
            _appliedDisabled = keys;
            _appliedCurrent = targets;
            ColumnMarkerState columnState = _page.Scroll.Columns;
            columnState.Current.Clear();
            foreach ((int owner, int column) in columns)
            {
                columnState.Current[owner] = column;
            }

            LiveDocumentStyles live = EnsureLive();
            var changedParts = new List<int>();
            bool sameContent = true;
            CollectChangedParts(st, oldKeys, keys, oldTargets, targets, oldColumns, columns, changedParts);
            // A link of a scroll-target-group is an ordinary element: its own styled node is restyled when it gains or loses :target-current.
            var flippedLinks = new HashSet<int>(oldTargets);
            flippedLinks.SymmetricExceptWith(targets);
            var linkNodes = new List<int>();
            foreach (int flipped in flippedLinks)
            {
                // Also a link that has just left its group (its href or the group's property is gone).
                Node anchor = _page.Document.GetNode(flipped);
                if (anchor.IsElement && (anchor.TagName.Equals("a", StringComparison.OrdinalIgnoreCase) || anchor.TagName.Equals("area", StringComparison.OrdinalIgnoreCase))
                    && st.FindBySource(flipped) is { IsNull: false } link)
                {
                    linkNodes.Add(link.Index);
                }
            }
            var before = new StyleSource(live);
            string[] oldContent = new string[changedParts.Count];
            for (int i = 0; i < oldContent.Length; i++)
            {
                oldContent[i] = ContentOf(before, st, changedParts[i]);
            }

            live.SetDisabledScrollButtons(buttons);
            live.ApplyState(RecursiveAI.OneHtml.Css.ElementStateChange.TargetCurrentSet(targetNodes));
            _viewStale = true;
            var after = new StyleSource(live);
            for (int i = 0; i < oldContent.Length && sameContent; i++)
            {
                sameContent = string.Equals(oldContent[i], ContentOf(after, st, changedParts[i]), StringComparison.Ordinal);
            }

            // A column marker's content may differ between the current column and the others, which the pseudo-class does not show to ContentOf.
            for (int i = 0; i < changedParts.Count && sameContent; i++)
            {
                if (st.ColumnIndexOf(changedParts[i]) >= 0)
                {
                    Node host = _page.Document.GetNode(st.PartOwnerOf(changedParts[i]));
                    sameContent = string.Equals(ContentOfStyle(after.GetColumnMarkerStyle(host, true)), ContentOfStyle(after.GetColumnMarkerStyle(host, false)), StringComparison.Ordinal);
                }
            }

            // Only the parts whose state changed are restyled, unless a part's generated content or display depends on the state (then the boxes
            // differ and the page is built again).
            if (sameContent && !DisableInPlaceRestyle && _page.CanRestyleInPlace && _page.TryRestyleScrollParts(after, [.. changedParts, .. linkNodes], _motionNow, cancellationToken))
            {
                _hits.Invalidate();
                SettleContainers(cancellationToken);
                _generation++;
            }
            else
            {
                ShowStyles(new StyleSource(live), [], false, false, -1, null, cancellationToken, rebuild: true);
            }
        }

        return changed;
    }

    // The styled nodes of the parts whose :disabled or :target-current state differs between two readings.
    private static void CollectChangedParts(StyledTree st, long[] oldKeys, long[] newKeys, int[] oldTargets, int[] newTargets, (int Owner, int Column)[] oldColumns, (int Owner, int Column)[] newColumns, List<int> parts)
    {
        var flipped = new HashSet<long>(oldKeys);
        flipped.SymmetricExceptWith(newKeys);
        var flippedTargets = new HashSet<int>(oldTargets);
        flippedTargets.SymmetricExceptWith(newTargets);
        var flippedColumns = new HashSet<(int, int)>(oldColumns);
        flippedColumns.SymmetricExceptWith(newColumns);
        foreach ((int part, int owner) in st.ScrollParts)
        {
            if (part >= st.Count || st.IsFreeSlot(part))
            {
                continue;
            }

            switch ((StyledNodeKind)st.KindOf(part))
            {
                case StyledNodeKind.ScrollButton:
                case StyledNodeKind.ScrollButtonSibling:
                    if (flipped.Contains((long)owner * 64 + (int)st.PseudoOf(part)))
                    {
                        parts.Add(part);
                    }

                    break;
                case StyledNodeKind.ScrollMarker:
                    if (st.ColumnIndexOf(part) is var column and >= 0)
                    {
                        if (flippedColumns.Contains((owner, column)))
                        {
                            parts.Add(part);
                        }
                    }
                    else if (flippedTargets.Contains(owner))
                    {
                        parts.Add(part);
                    }

                    break;
            }
        }
    }

    // A comparable form of what a part's pseudo-element generates, so a state that changes its content or removes it is noticed.
    private static string ContentOf(StyleSource styles, StyledTree st, int part)
    {
        int owner = st.PartOwnerOf(part);
        ComputedStyle? ps = owner < 0 ? null : styles.GetPseudoStyle(styles.Document.GetNode(owner), st.PseudoOf(part));
        return ContentOfStyle(ps);
    }

    private static string ContentOfStyle(ComputedStyle? ps)
    {
        if (ps is null)
        {
            return "\0none";
        }

        ContentValue? c = ps.Content;
        if (c is null || c.IsNone || c.IsNormal)
        {
            return "\0none";
        }

        var sb = new System.Text.StringBuilder();
        foreach (ContentItem item in c.Items)
        {
            sb.Append((int)item.Kind).Append(':').Append(item.Text).Append('\u0001').Append(item.Fallback).Append('\u0002');
        }

        sb.Append(ps.Display);
        return sb.ToString();
    }

    // CSS Overflow 5 section 3.4: a button is disabled when its container cannot scroll the way it points (an element that is not a scroll
    // container cannot scroll at all).
    private bool ButtonIsDisabled(Node owner, PseudoElementKind kind)
    {
        if (!ScrollTarget(owner, out bool viewport, out int fragment))
        {
            return true;
        }

        BoxScrollState(viewport, fragment, out double x, out double y, out ScrollRange r);
        // CSS Overflow 5 section 3.2: a button is disabled when the box cannot scroll further its way. Under mandatory snapping it rests only
        // on snap positions, so the outermost of those are the ends, not the edges of the scrollable overflow.
        double minX = r.MinX, minY = r.MinY, maxX = r.MaxX, maxY = r.MaxY, slack = ScrollEdgeTolerance;
        if (ScrollBoxValues(viewport, fragment).ScrollSnapStrictness == ScrollSnapStrictness.Mandatory)
        {
            SnapDestination(viewport, fragment, in r, true, true, ref minX, ref minY);
            SnapDestination(viewport, fragment, in r, true, true, ref maxX, ref maxY);
            slack = 1; // a scroll position is a whole pixel, a snap position need not be
        }

        PseudoElementKind dir = PhysicalDirection(owner, kind);
        return dir switch
        {
            PseudoElementKind.ScrollButtonUp => !(y > minY + slack),
            PseudoElementKind.ScrollButtonDown => !(y < maxY - slack),
            PseudoElementKind.ScrollButtonLeft => !(x > minX + slack),
            PseudoElementKind.ScrollButtonRight => !(x < maxX - slack),
            _ => true,
        };
    }

    // The direction on the screen a button points: a logical name follows the container's writing mode and direction.
    private PseudoElementKind PhysicalDirection(Node owner, PseudoElementKind kind)
    {
        int slot = kind switch
        {
            PseudoElementKind.ScrollButtonBlockStart => 0,
            PseudoElementKind.ScrollButtonInlineStart => 1,
            PseudoElementKind.ScrollButtonInlineEnd => 2,
            PseudoElementKind.ScrollButtonBlockEnd => 3,
            _ => -1,
        };
        if (slot < 0)
        {
            return kind;
        }

        StyledNode s = _page.Styled.FindBySource(owner.Index);
        if (s.IsNull)
        {
            return kind;
        }

        ComputedValues v = s.Values;
        return HtmlFrontEnd.PhysicalButton(in v, slot);
    }

    // The element of the group's current marker, or -1 (CSS Overflow 5 section 3.1.8).
    private int CurrentTarget(StyledTree st, int group, Node scroller)
    {
        var targets = new List<Node>();
        for (int m = st.FirstChildOf(group); m >= 0; m = st.NextSiblingOf(m))
        {
            int src = st.PartOwnerOf(m);
            if (src >= 0 && (StyledNodeKind)st.KindOf(m) == StyledNodeKind.ScrollMarker && st.ColumnIndexOf(m) < 0)
            {
                targets.Add(_page.Document.GetNode(src));
            }
        }

        int at = CurrentTargetOf(scroller, targets);
        return at < 0 ? -1 : targets[at].Index;
    }

    // The scroll part at a point (the index of its styled node), or -1.
    internal int ScrollPartAt(double x, double y)
    {
        if (_page.Styled.ScrollParts.Count == 0 || !_hits.HitTest(x, y, out HitResult hit))
        {
            return -1;
        }

        for (StyledNode n = hit.Fragment.Box.Node; !n.IsNull; n = n.Parent)
        {
            if (_page.Styled.PartOwnerOf(n.Index) >= 0)
            {
                return n.Index;
            }

            if (n.Kind == StyledNodeKind.Element)
            {
                break;
            }
        }

        return -1;
    }

    /// <summary>
    /// The default action of a scroll button or marker: a button scrolls its container one page toward where it points, a marker brings its
    /// element to the start of the container.
    /// </summary>
    private bool ActivateScrollPart(int part, bool byArrowKey = false)
    {
        StyledTree st = _page.Styled;
        int ownerSource = st.PartOwnerOf(part);
        if (ownerSource < 0)
        {
            return false;
        }

        Node owner = _page.Document.GetNode(ownerSource);
        switch ((StyledNodeKind)st.KindOf(part))
        {
            case StyledNodeKind.ScrollMarker:
            {
                long key = PartKey(part);
                int groupOwner = st.PartOwnerOf(st.ParentOf(part));
                Node container = groupOwner >= 0 ? _page.Document.GetNode(groupOwner) : owner;
                bool tabs = IsTabsMode(container);
                if (st.ColumnIndexOf(part) is var column and >= 0)
                {
                    bool scrolled = ActivateColumnMarker(owner, column);
                    MarkerActivated(key, container, owner, tabs, byArrowKey);
                    return scrolled;
                }

                // The marker's element is a scroll target of the container whose group holds the marker; only that container moves, and the
                // marker stays the current one while it stays there (CSS Overflow 5 section 2.1).
                // An element that says where it snaps is aligned that way, as in the reference browser; otherwise at the start.
                StyledNode target = st.FindBySource(ownerSource);
                ScrollLogicalPosition block = ScrollLogicalPosition.Start, inline = ScrollLogicalPosition.Start;
                if (!target.IsNull)
                {
                    ComputedValues tv = target.Values;
                    block = FromAlign(tv.ScrollSnapAlignBlock, ScrollLogicalPosition.Start);
                    inline = FromAlign(tv.ScrollSnapAlignInline, ScrollLogicalPosition.Start);
                }

                bool moved = ScrollIntoView(owner, new ScrollIntoViewOptions { Block = block, Inline = inline, Container = ScrollIntoViewContainer.Nearest });
                if (groupOwner >= 0)
                {
                    SetCurrentScrollTarget(Renode(container), Renode(owner).Index, -1);
                }

                MarkerActivated(key, container, owner, tabs, byArrowKey);
                return moved;
            }

            case StyledNodeKind.ScrollButton:
            case StyledNodeKind.ScrollButtonSibling:
            {
                PseudoElementKind kind = st.PseudoOf(part);
                if (ButtonIsDisabled(owner, kind) || !ScrollTarget(owner, out bool viewport, out int fragment))
                {
                    return false;
                }

                // One page is the scrollport less an overlap, the same step as a page key; whole pixels, as the scrollport is.
                Rect port = viewport ? _queries.ViewportRect() : _queries.ScrollportOf(fragment);
                double dx = Math.Floor(port.Width * _io.PageScrollFraction), dy = Math.Floor(port.Height * _io.PageScrollFraction);
                ScrollToOptions o = PhysicalDirection(owner, kind) switch
                {
                    PseudoElementKind.ScrollButtonUp => new ScrollToOptions { Top = -dy },
                    PseudoElementKind.ScrollButtonDown => new ScrollToOptions { Top = dy },
                    PseudoElementKind.ScrollButtonLeft => new ScrollToOptions { Left = -dx },
                    _ => new ScrollToOptions { Left = dx },
                };
                return viewport ? ScrollViewportBy(in o) : ScrollBy(owner, in o);
            }

            default:
                return false;
        }
    }

    // ------------------------------------------------------------------ keyboard focus

    // The scroll part that has keyboard focus, as (element index * 64 + pseudo kind) of the element the part was made for, or -1. The focused
    // element is then the scroll container the part belongs to. A key names the part and not a styled node, since the tree is built again when
    // the state changes.
    private long _focusPartKey = -1;
    private long _ringAppliedKey = -1;

    private long _focusPart
    {
        get => _focusPartKey;
        set => _focusPartKey = value;
    }

    // A page built again starts without the ring; the focused button is restyled to have it.
    private void CarryPartFocusRing()
    {
        StyledTree st = _page.Styled;
        st.FocusedPartKey = _focusPartKey;
        _ringAppliedKey = _focusPartKey;
        if (_focusPartKey < 0 || st.ScrollParts.Count == 0)
        {
            return;
        }

        var nodes = new List<int>();
        foreach ((int part, int _) in st.ScrollParts)
        {
            if (part < st.Count && !st.IsFreeSlot(part) && st.KindOf(part) != (byte)StyledNodeKind.ScrollMarkerGroup && PartKey(part) == _focusPartKey)
            {
                nodes.Add(part);
            }
        }

        if (nodes.Count > 0 && _page.CanRestyleInPlace && _page.TryRestyleScrollParts(new StyleSource(EnsureLive()), [.. nodes], _motionNow, CancellationToken.None))
        {
            _hits.Invalidate();
        }
    }

    // Brings the focus ring of a focused scroll button up to date: the part that lost focus and the one that gained it are restyled in place.
    private bool ApplyPartFocusRing(CancellationToken cancellationToken)
    {
        long want = _focusPartKey;
        if (want == _ringAppliedKey)
        {
            return false;
        }

        StyledTree st = _page.Styled;
        long old = _ringAppliedKey;
        _ringAppliedKey = want;
        st.FocusedPartKey = want;
        var nodes = new List<int>();
        foreach ((int part, int _) in st.ScrollParts)
        {
            if (part < st.Count && !st.IsFreeSlot(part) && st.KindOf(part) != (byte)StyledNodeKind.ScrollMarkerGroup && (PartKey(part) == old || PartKey(part) == want))
            {
                nodes.Add(part);
            }
        }

        if (nodes.Count == 0)
        {
            return false;
        }

        if (DisableInPlaceRestyle || !_page.CanRestyleInPlace || !_page.TryRestyleScrollParts(new StyleSource(EnsureLive()), [.. nodes], _motionNow, cancellationToken))
        {
            ShowStyles(new StyleSource(EnsureLive()), [], false, false, -1, null, cancellationToken, rebuild: true);
        }
        else
        {
            _hits.Invalidate();
            _generation++;
        }

        _viewStale = true;
        return true;
    }

    /// <summary>Whether a scroll button or marker has keyboard focus (its container is then <see cref="FocusedElement"/>).</summary>
    internal bool ScrollPartFocused => _focusPart >= 0;

    private const long SelfStop = -1;

    private long PartKey(int node)
    {
        StyledTree st = _page.Styled;
        return ((long)st.PartOwnerOf(node) * 64) + (int)st.PseudoOf(node) + ((long)(st.ColumnIndexOf(node) + 1) << 40);
    }

    // The stops of one scroll container in order: its markers, its enabled buttons, then the container itself (SelfStop). Chrome orders them so
    // whether the group is before or after the container.
    private List<long> ScrollStops(Node scroller)
    {
        StyledTree st = _page.Styled;
        var stops = new List<long>();
        if (st.ScrollParts.Count == 0 || !st.HasScrollPartHost(scroller.Index))
        {
            return stops;
        }

        var before = new List<long>();
        var after = new List<long>();
        var buttons = new List<(int Node, long Key)>();
        foreach ((int part, int ownerSource) in st.ScrollParts)
        {
            if (ownerSource != scroller.Index || part >= st.Count || st.IsFreeSlot(part))
            {
                continue;
            }

            switch ((StyledNodeKind)st.KindOf(part))
            {
                case StyledNodeKind.ScrollButton:
                case StyledNodeKind.ScrollButtonSibling:
                    // A disabled button is not a stop (HTML: a disabled control is not focusable).
                    if (!ButtonIsDisabled(scroller, st.PseudoOf(part)))
                    {
                        buttons.Add((part, PartKey(part)));
                    }

                    break;
                case StyledNodeKind.ScrollMarkerGroup:
                {
                    StyledNode sn = st.FindBySource(scroller.Index);
                    List<long> into = !sn.IsNull && (sn.Values.Ext.ScrollMarkerGroup & 3) == 1 ? before : after;
                    if (IsTabsMode(scroller))
                    {
                        // CSS Overflow 5 section 3.1.6: in tabs mode the group is one tab stop, the current marker or else the first.
                        if (TabStopMarker(part) is var stop and >= 0)
                        {
                            into.Add(PartKey(stop));
                        }

                        break;
                    }

                    for (int m = st.FirstChildOf(part); m >= 0; m = st.NextSiblingOf(m))
                    {
                        if ((StyledNodeKind)st.KindOf(m) == StyledNodeKind.ScrollMarker)
                        {
                            into.Add(PartKey(m));
                        }
                    }

                    break;
                }
            }
        }

        buttons.Sort(static (a, b) => a.Node.CompareTo(b.Node));
        // Chrome's order, wherever the group sits: the markers, then the enabled buttons, then the container itself.
        stops.AddRange(before);
        stops.AddRange(after);
        foreach ((int _, long key) in buttons)
        {
            stops.Add(key);
        }

        stops.Add(SelfStop);
        return stops;
    }

    // Tab and Shift+Tab inside a scroll container that has parts: the next stop of its container, if there is one in that direction.
    private bool TryScrollPartTab(bool forward, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (_focused.IsNull || _page.Styled.ScrollParts.Count == 0)
        {
            return false;
        }

        List<long> stops = ScrollStops(_focused);
        if (stops.Count < 2)
        {
            return false;
        }

        int at = stops.IndexOf(_focusPart);
        if (at < 0 && FocusedPartNode() is var focused and >= 0 && (StyledNodeKind)_page.Styled.KindOf(focused) == StyledNodeKind.ScrollMarker)
        {
            // A marker an arrow key reached has not become the group's stop yet: Tab leaves from where the group stands.
            at = stops.IndexOf(PartKey(TabStopMarker(_page.Styled.ParentOf(focused))));
        }
        int next = at + (forward ? 1 : -1);
        if (at < 0 || next < 0 || next >= stops.Count)
        {
            return false;
        }

        _focusPart = stops[next];
        NoteFocusedMarker();
        _focusVisible = true;
        MarkDirty();
        outcome = InputOutcome.FocusChanged;
        return true;
    }

    // Focus has just arrived at a scroll container by Tab: it lands on its first stop going forward, its last going back.
    private void EnterScrollParts(Node target, bool forward)
    {
        if (target.IsNull)
        {
            return;
        }

        List<long> stops = ScrollStops(target);
        if (stops.Count > 1)
        {
            _focusPart = forward ? stops[0] : stops[^1];
            NoteFocusedMarker();
        }
    }

    // Chrome makes a marker whose element has keyboard focus the current one, until the container is scrolled (probed on Chrome 155 for the markers
    // of elements; the markers of columns keep following the scroll position).
    private void NoteFocusedMarker()
    {
        if (FocusedPartNode() is var part and >= 0 && (StyledNodeKind)_page.Styled.KindOf(part) == StyledNodeKind.ScrollMarker && _page.Styled.ColumnIndexOf(part) < 0)
        {
            StyledTree st = _page.Styled;
            int container = st.PartOwnerOf(st.ParentOf(part));
            if (container >= 0)
            {
                SetCurrentScrollTarget(_page.Document.GetNode(container), st.PartOwnerOf(part), -1);
            }
        }
    }

    // The part with focus as the styled node it is now, or -1.
    private int FocusedPartNode()
    {
        if (_focusPart < 0)
        {
            return -1;
        }

        StyledTree st = _page.Styled;
        foreach ((int part, int _) in st.ScrollParts)
        {
            if (part < st.Count && !st.IsFreeSlot(part) && PartKey(part) == _focusPart && st.KindOf(part) != (byte)StyledNodeKind.ScrollMarkerGroup)
            {
                return part;
            }
        }

        return -1;
    }

    // Enter, or Space on release, on a focused scroll part.
    private bool TryScrollPartKey(in KeyInput input, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (_focusPart < 0 || (input.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0)
        {
            return false;
        }

        if (input.Down && TryMarkerArrow(input.Key, out outcome))
        {
            return true;
        }

        bool enter = input.Key == "Enter" && input.Down;
        bool space = input.Key == " ";
        if (!enter && !space)
        {
            return false;
        }

        if ((enter || (space && !input.Down)) && FocusedPartNode() is var part and >= 0 && ActivateScrollPart(part))
        {
            outcome = InputOutcome.Scrolled;
        }

        return true;
    }
}

