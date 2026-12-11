using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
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
            _page = previous.Rebuild(CurrentView(), ct, _motionNow);
            _page.Scroll.Remap(previous.Styled, _page.Styled);
            _hits = NewHitTester(_page);
            _queries = new LayoutQueries(_page, _hits, this);
            _controlsVersion = -1;
        }

        for (int pass = 0; pass < HtmlPage.MaxContainerPasses && _page.MayHaveContainers && _page.MeasureContainers(); pass++)
        {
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
            _page = before.Rebuild(styles, ct, _motionNow);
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

