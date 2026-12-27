using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// CSS Scroll Snap 2 §3.1: a scroll container starts scrolled to the first box, in tree order, that has `scroll-initial-target: nearest`
// and has that container as its nearest one. It goes on following that box, which may arrive or move later, until something else
// (the user, a script, a fragment) gives the container a position.
public sealed partial class InteractivePage
{
    private void ApplyInitialScrollTargets()
    {
        if (!_page.Styled.Styles.HasScrollInitialTarget)
        {
            return;
        }

        FragmentTree tree = _page.Fragments;
        var done = new HashSet<int>();
        for (int i = tree.Count > 0 ? 0 : -1; i >= 0; i = NextInSubtree(i, 0))
        {
            Fragment f = tree.Make(i);
            if (f.Box.IsNull || !f.Box.Values.ScrollInitialTarget || f.Box.Node.IsNull || f.Box.Node.SourceIndex < 0 || tree.FragmentOf(f.Box).Index != i)
            {
                continue;
            }

            int s = _hits.ContainingOf(i);
            while (s >= 0 && !_hits.IsScrollContainer(s))
            {
                s = _hits.ContainingOf(s);
            }

            // The first target of a container is its target, whether or not the container has to move for it.
            if (!done.Add(s))
            {
                continue;
            }

            if (s < 0 ? !_page.Scroll.ViewportTakesInitialTarget : !_page.Scroll.TakesInitialTarget(tree.Make(s).Box))
            {
                continue;
            }

            ScrollToInitialTarget(i, s);
        }
    }

    private void ScrollToInitialTarget(int fragment, int scroller)
    {
        Box box = _page.Fragments.Make(fragment).Box;
        Node element = _page.Document.GetNode(box.Node.SourceIndex);
        ref readonly ComputedValues v = ref ScrollMarginsOf(element, fragment);
        Rect r = ScrollRectOf(element);
        var target = new Rect(r.X - v.ScrollMarginLeft, r.Y - v.ScrollMarginTop, r.Width + v.ScrollMarginLeft + v.ScrollMarginRight, r.Height + v.ScrollMarginTop + v.ScrollMarginBottom);
        // The start edge on both axes, as browsers have it, unless the box says where it snaps.
        ScrollLogicalPosition block = FromAlign(v.ScrollSnapAlignBlock, ScrollLogicalPosition.Start);
        ScrollLogicalPosition inline = FromAlign(v.ScrollSnapAlignInline, ScrollLogicalPosition.Start);
        var options = new ScrollIntoViewOptions { Behavior = ScrollBehavior.Instant, Block = block, Inline = inline };
        AlignInBox(scroller < 0, scroller, ref target, block, inline, in options, false, false);
        if (scroller < 0)
        {
            _page.Scroll.MarkViewportInitial();
        }
        else
        {
            _page.Scroll.MarkInitial(_page.Fragments.Make(scroller).Box);
        }
    }
}
