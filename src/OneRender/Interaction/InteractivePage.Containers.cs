using OneRender.Layout;
using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    /// <summary>
    /// How many times the page was built again as a whole after it was made: by a flush (see <see cref="MutationRebuildCount"/>), by a state,
    /// control, media, container, viewport or environment change.
    /// </summary>
    public int PageRebuildCount { get; private set; }

    /// <summary>Why the page was last built again as a whole, or null while it never was. Unlike <see cref="LastMutationRebuildReason"/> it is kept by later changes taken in place. The text is for diagnostics and may change.</summary>
    public string? LastPageRebuildReason { get; private set; }

    /// <summary>How often the cascade was given new container sizes after the page was made (the builds' own passes not counted).</summary>
    internal int ContainerRestyleCount { get; private set; }

    // Builds the page again from `styles`. A build that found other container sizes than those styles hold moved the cascade on, and later
    // restyles start from the cascade the new page shows.
    private HtmlPage Rebuilt(HtmlPage old, DocumentStyles styles, string reason, CancellationToken ct)
    {
        PageRebuildCount++;
        LastPageRebuildReason = reason;
        HtmlPage next = old.Rebuild(styles, ct, _motionNow);
        if (next.ContainerStyles is { } sized)
        {
            _view = sized;
            _live = null;
            _viewStale = false;
        }

        return next;
    }

    // CSS Conditional 5 section 5: after a relayout the page measures its query containers; when one changed size (or came or went) the cascade
    // is given the new sizes and restyles what the queries reach, which can resize containers again, so this repeats a few times. A page with no
    // container, or whose containers kept their size, does a scan of its container list and nothing else (no allocation).
    private void SettleContainers(CancellationToken ct)
    {
        // Elements that got a box again take back the scroll positions they had.
        _page.Scroll.Unpark(_page.Styled);

        // CSS Multicol 2: the column scroll markers are as many as the columns the layout made; when that changed, the page is built again with the
        // new count (the build counts the columns itself until they agree).
        if (_page.HasColumnMarkerHosts && _page.SyncColumnMarkers())
        {
            HtmlPage previous = _page;
            _page = Rebuilt(previous, CurrentView(), "column scroll markers", ct);
            _hits = NewHitTester(_page);
            _queries = new LayoutQueries(_page, _hits, this);
            _controlsVersion = -1;
        }

        int depth = -1;
        try
        {
            TakeContainerSizes(ref depth, ct);
        }
        finally
        {
            _page.Motion?.ForgetBeforeContainers();
        }

        SettleAnchored(ct);
    }

    // An anchor function and a position option give computed values that only layout knows: their transitions start now, and what they
    // hold is laid out again. A transition can move an anchor of another box, so this repeats a few times.
    private void SettleAnchored(CancellationToken ct)
    {
        AnchoredValues anchored = _page.Scroll.Anchored;
        if (anchored.Entries.Count == 0)
        {
            return;
        }

        anchored.Prune(_page.Boxes);
        if (_page.Motion is not { } motion)
        {
            return;
        }

        for (int pass = 0; pass < 3 && motion.SettleAnchored(_page.Styled, _motionNow); pass++)
        {
            RelayoutAnimated(motion, ct);
        }
    }

    private void TakeContainerSizes(ref int depth, CancellationToken ct)
    {
        for (int pass = 0; _page.MayHaveContainers; pass++)
        {
            // What counts is what the cascade was given, not what was measured last: a container new to the styled tree can measure like the one
            // before it, and containers numbered anew can be the ones the cascade already has. The live cascade was made from `_view`, so `_view`
            // holds its container sizes even while it is otherwise behind.
            _page.MeasureContainers();
            if (_page.ContainersMatch(_view.Context.ContainerSizes) || !_page.MaySettleContainers(pass, _view.Context.ContainerSizes, ref depth))
            {
                break;
            }

            _page.AddUnmatchedContainers(_view.Context.ContainerSizes);
            ContainerRestyleCount++;
            DocumentStyles view = CurrentView();
            DocumentStyles styles = view.WithContext(view.Context.WithContainerSizes(_page.RememberedContainerSizes()), ct);
            _view = styles;
            _live = null;
            _viewStale = false;
            if (_page.Motion is { } motion)
            {
                motion.ContainerPass = true;
            }

            BoxTree boxes = _page.Boxes;
            boxes.HoldScrollbars = pass >= HtmlPage.ScrollbarHoldPass;
            bool inPlace = !DisableInPlaceRestyle && _page.CanRestyleInPlace && _page.TryRestyleForContainers(styles, firstLoad: false, _motionNow, ct);
            boxes.HoldScrollbars = false;
            if (inPlace)
            {
                _hits.Invalidate();
                continue;
            }

            HtmlPage before = _page;
            _page = Rebuilt(before, styles, "container sizes", ct);
            _hits = NewHitTester(_page);
            _queries = new LayoutQueries(_page, _hits, this);
            return;
        }
    }
}

