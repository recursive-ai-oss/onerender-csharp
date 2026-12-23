using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    /// <summary>How often the cascade was given new container sizes after the page was made (the builds' own passes not counted).</summary>
    internal int ContainerRestyleCount { get; private set; }

    // Builds the page again from `styles`. A build that found other container sizes than those styles hold moved the cascade on, and later
    // restyles start from the cascade the new page shows.
    private HtmlPage Rebuilt(HtmlPage old, DocumentStyles styles, CancellationToken ct)
    {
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
        // CSS Multicol 2: the column scroll markers are as many as the columns the layout made; when that changed, the page is built again with the
        // new count (the build counts the columns itself until they agree).
        if (_page.HasColumnMarkerHosts && _page.SyncColumnMarkers())
        {
            HtmlPage previous = _page;
            _page = Rebuilt(previous, CurrentView(), ct);
            _page.Scroll.Remap(previous.Styled, _page.Styled);
            _hits = NewHitTester(_page);
            _queries = new LayoutQueries(_page, _hits, this);
            _controlsVersion = -1;
        }

        int depth = -1;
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
            if (!DisableInPlaceRestyle && _page.CanRestyleInPlace && _page.TryRestyle(new StyleSource(styles), ChangedWithContainers(styles), false, ct, _motionNow))
            {
                _hits.Rebuild();
                continue;
            }

            HtmlPage before = _page;
            _page = Rebuilt(before, styles, ct);
            _page.Scroll.Remap(before.Styled, _page.Styled);
            _hits = NewHitTester(_page);
            _queries = new LayoutQueries(_page, _hits, this);
            return;
        }
    }

    // The elements the new cascade changed, plus the containers that were resized: a container's own style is the cascade's, but what its
    // descendants read from it (the size cq units resolve against) is not.
    private int[] ChangedWithContainers(DocumentStyles styles)
    {
        var all = new List<int>(styles.ChangedElements);
        all.AddRange(_page.ChangedContainers);
        return [.. all];
    }
}

