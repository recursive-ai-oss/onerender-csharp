using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Interaction;

public sealed partial class LayoutQueries
{
    // CSS Sizing 4 §5.2.1: when a frame is run, each element with contain-intrinsic-size: auto that is not skipping its contents
    // records the content box it has; one without auto forgets. A box under size containment that does not skip records the size the
    // containment gives it, as WPT css-sizing auto-007 asks (csswg-drafts issue 7807).
    internal void RememberSizes(RememberedSizes sizes)
    {
        for (int i = 0; i < _boxes.Count; i++)
        {
            Box box = _boxes.Make(i);
            ref readonly ComputedValues v = ref box.Values;
            int remembers = v.RemembersSize;
            if (remembers == 0 && sizes.Count == 0)
            {
                continue;
            }

            StyledNode node = box.Node;
            if (node.IsNull || box.IsAnonymous || _boxes.PrincipalBox(node).Index != i)
            {
                continue;
            }

            int element = _boxes.Styled.SourceIndexOf(node.Index);
            if (element < 0)
            {
                continue;
            }

            if (remembers == 0)
            {
                sizes.Forget(element);
                continue;
            }

            if (v.SkipsContents || !HasClientBox(node, out Fragment f))
            {
                continue;
            }

            var entry = new RememberedSizes.Entry
            {
                OffScreen = !IntersectRects(GetBoundingClientRect(node), ViewportRect(), out _),
            };
            if (v.HasSizeContainment && RememberedSizes.Skips(in v, in entry))
            {
                continue;
            }

            double gl = 0, gr = 0, gb = 0;
            if (ScrollbarBits.Applies(in v))
            {
                ScrollbarBits.PhysicalGuttersOf(_boxes, i, in v, out gl, out gr, out gb);
            }

            Rect bb = f.BorderBox;
            entry.Width = Math.Max(0, bb.Width - f.Border.Horizontal - f.Padding.Horizontal - gl - gr);
            double height = bb.Height - f.Border.Vertical - f.Padding.Vertical - gb;
            // A box broken across columns or pages is as high as its pieces together.
            for (int piece = _fragments.NextFragmentOfBox(f.Index), n = 0; piece >= 0 && n < _fragments.Count; piece = _fragments.NextFragmentOfBox(piece), n++)
            {
                Fragment next = new(_fragments, piece);
                height += Math.Max(0, next.BorderBox.Height - next.Border.Vertical - next.Padding.Vertical);
            }

            // Axes are those of the page, so a turned box's auto width is the one along its height.
            bool turned = v.Frame != FlowFrame.HorizontalTb;
            if ((remembers & (turned ? 2 : 1)) == 0)
            {
                entry.Width = double.NaN;
            }

            entry.Height = (remembers & (turned ? 1 : 2)) == 0 ? double.NaN : Math.Max(0, height);
            sizes.Set(element, entry);
        }
    }
}
