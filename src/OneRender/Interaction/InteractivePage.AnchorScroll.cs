using System.Threading;
using OneRender.Layout;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    private int _anchorScrollSeen;

    // CSS Anchor Positioning 1 §3.5: painting follows the default anchor's scrolling by translating the box, but the position area, the
    // fallback choice and position-visibility depend on where the anchor shows too, so a box whose anchor has moved is laid out again at
    // the next flush. Nothing is done unless a scroll position changed and a box follows an anchor.
    internal InputOutcome SyncAnchorScroll(CancellationToken ct = default)
    {
        HtmlPage page = _page;
        ScrollState scroll = page.Scroll;
        if (scroll.Version == _anchorScrollSeen || _flushing || _disposed)
        {
            return InputOutcome.None;
        }

        _anchorScrollSeen = scroll.Version;
        FragmentTree tree = page.Fragments;
        if (page.Updater is not { } updater || !tree.AnyScrollShift)
        {
            return InputOutcome.None;
        }

        bool moved = false;
        ViewportOverflow.Resolve(page.Boxes, out _, out _, out int vpSource);
        for (int f = 0; f < tree.Count; f++)
        {
            int box = tree.ScrollShiftBoxOf(f);
            int anchor = box < 0 || (FragmentKind)tree.KindOf(f) != FragmentKind.Box ? -1 : tree.FirstFragmentOfBox(box);
            if (anchor < 0)
            {
                continue;
            }

            Style.PositionKind position = page.Boxes.Make(tree.BoxOf(f)).Values.Position;
            int containing = AnchorScroll.ContainingBlockOf(tree, f, position);
            AnchorScroll.Of(tree, scroll, anchor, containing, position == Style.PositionKind.Fixed && containing < 0, vpSource, _options.ViewportWidth, _options.ViewportHeight, out double x, out double y);
            (double usedX, double usedY) = tree.ScrollShiftUsedOf(f);
            if (x != usedX || y != usedY)
            {
                page.Boxes.MarkDirty(tree.BoxOf(f));
                moved = true;
            }
        }

        if (!moved)
        {
            return InputOutcome.None;
        }

        updater.LayoutAll(ct);
        _hits.RebuildAfterSplice();
        _generation++;
        return InputOutcome.Relaid;
    }
}
