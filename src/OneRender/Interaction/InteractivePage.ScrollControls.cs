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

    // What the cascade knows now (for tests): the number of disabled buttons and the elements that are current scroll targets.
    internal (int DisabledButtons, int[] CurrentTargets) ScrollControlState => (_appliedDisabled.Length, _appliedCurrent);

    /// <summary>
    /// Brings <c>:disabled</c> on scroll buttons and <c>:target-current</c> on scroll markers up to date with the scroll positions. A page with
    /// no scroll buttons or markers does nothing. Called before each paint; a hosts that reads styles without painting may call it too.
    /// </summary>
    /// <param name="cancellationToken">Cancels the restyle that follows a change.</param>
    internal void UpdateScrollControls(CancellationToken cancellationToken = default)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            StyledTree st = _page.Styled;
            if (st.ScrollParts.Count == 0 && _appliedDisabled.Length == 0 && _appliedCurrent.Length == 0)
            {
                return;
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
                        }

                        break;
                    }
                }
            }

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

            if (keys.AsSpan().SequenceEqual(_appliedDisabled) && targets.AsSpan().SequenceEqual(_appliedCurrent))
            {
                return;
            }

            _appliedDisabled = keys;
            _appliedCurrent = targets;
            LiveDocumentStyles live = EnsureLive();
            live.SetDisabledScrollButtons(buttons);
            live.ApplyState(RecursiveAI.OneHtml.Css.ElementStateChange.TargetCurrentSet(targetNodes));
            _viewStale = true;
            // The generated boxes beside their elements are not restyled in place, so the page is built again with the new state.
            ShowStyles(new StyleSource(live), [], false, false, -1, null, cancellationToken, rebuild: true);
        }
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
        PseudoElementKind dir = PhysicalDirection(owner, kind);
        return dir switch
        {
            PseudoElementKind.ScrollButtonUp => !(y > r.MinY + ScrollEdgeTolerance),
            PseudoElementKind.ScrollButtonDown => !(y < r.MaxY - ScrollEdgeTolerance),
            PseudoElementKind.ScrollButtonLeft => !(x > r.MinX + ScrollEdgeTolerance),
            PseudoElementKind.ScrollButtonRight => !(x < r.MaxX - ScrollEdgeTolerance),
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

    // CSS Overflow 5 section 3.3.1: the group's current marker is the one of the first scroll target that shows in the scrollport. It follows
    // the axis the container scrolls on (the block axis when both).
    private int CurrentTarget(StyledTree st, int group, Node scroller)
    {
        Rect port;
        bool vertical = true;
        bool horizontal = false;
        if (ScrollTarget(scroller, out bool viewport, out int fragment))
        {
            BoxScrollState(viewport, fragment, out _, out _, out ScrollRange r);
            vertical = r.MaxY > r.MinY || r.MaxX <= r.MinX;
            horizontal = r.MaxX > r.MinX && !vertical;
            port = viewport ? _queries.ViewportRect() : _queries.ScrollportOf(fragment);
        }
        else
        {
            return -1;
        }

        for (int m = st.FirstChildOf(group); m >= 0; m = st.NextSiblingOf(m))
        {
            int src = st.PartOwnerOf(m);
            if (src < 0 || (StyledNodeKind)st.KindOf(m) != StyledNodeKind.ScrollMarker)
            {
                continue;
            }

            Rect t = _queries.GetBoundingClientRect(_page.Document.GetNode(src));
            bool shows = horizontal
                ? t.X < port.X + port.Width && t.X + t.Width > port.X
                : vertical && t.Y < port.Y + port.Height && t.Y + t.Height > port.Y;
            if (shows)
            {
                return src;
            }
        }

        return -1;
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
    private bool ActivateScrollPart(int part)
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
                // The marker's element is a scroll target of the container whose group holds the marker; only that container moves.
                return ScrollIntoView(owner, new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start, Inline = ScrollLogicalPosition.Start, Container = ScrollIntoViewContainer.Nearest });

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
}
