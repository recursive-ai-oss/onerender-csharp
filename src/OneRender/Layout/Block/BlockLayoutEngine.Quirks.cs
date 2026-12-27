using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

// HTML rendering section, margin collapsing quirks, as browsers apply it (docs/layout-conventions.md, quirks mode margins): a default
// margin of a paragraph, heading, list and the like counts for nothing where it meets the start of the body or of a table cell, through
// however many boxes; at the end of a cell, or of a body whose margins do not reach through it, the default bottom margin of a paragraph or
// preformatted block counts for nothing either. So the run of adjoining margins is kept twice: whole, and without those default margins.
public sealed partial class BlockLayoutEngine
{
    // The margin run without the default margins, the figure that counts where the run ends a cell or a body. Kept in quirks mode only.
    private double _firmPos;
    private double _firmNeg;

    // CSS2 section 8.3.1: the run holds margins of a box with clearance, so it does not collapse with the bottom margin of the parent.
    private bool _clearedRun;

    private void StrutClear()
    {
        _pos = _neg = _firmPos = _firmNeg = 0;
        _clearedRun = false;
    }

    private void StrutAdd(double margin, bool quirky)
    {
        if (_quirks && quirky && AtQuirkyStart())
        {
            return;
        }

        if (margin > _pos)
        {
            _pos = margin;
        }
        else if (margin < _neg)
        {
            _neg = margin;
        }

        if (quirky)
        {
            return;
        }

        if (margin > _firmPos)
        {
            _firmPos = margin;
        }
        else if (margin < _firmNeg)
        {
            _firmNeg = margin;
        }
    }

    // Whether a margin added now meets the start of a body or table cell: nothing has been placed between the two.
    private bool AtQuirkyStart()
    {
        for (int i = _sp - 1; i >= 0; i--)
        {
            ref Frame f = ref _frames[i];
            if (f.Cursor != 0 || f.Box < 0)
            {
                break;
            }

            if (IsQuirkyContainer(_boxes.Make(f.Box)))
            {
                return true;
            }

            if ((f.Flags & FrameFlags.TopPending) == 0)
            {
                break;
            }
        }

        return false;
    }

    private static bool IsQuirkyContainer(Box c) =>
        c.Context == FormattingContext.TableCell
        || (!c.Parent.IsNull && c.Parent.Index == 0 && !c.Node.IsNull && c.Node.TagName.Equals("body", StringComparison.OrdinalIgnoreCase));

    // The margin run that counts inside the box a frame closes: the whole run, or in a cell or body without its default margins.
    private double StrutAtEnd(in Frame f) => _quirks && f.Box >= 0 && IsQuirkyContainer(_boxes.Make(f.Box)) ? _firmPos + _firmNeg : _pos + _neg;

    // Whether the margin at the start of a box is a default one that the quirk may drop.
    private static bool QuirkyStart(in ComputedValues v) => (v.QuirkyMargins & QuirkyMargin.Start) != 0;

    // The same for its end margin. A box that margins collapse through has both in one run: a default start margin makes the end one default.
    private static bool QuirkyEnd(in ComputedValues v, bool collapsedThrough) =>
        (v.QuirkyMargins & (collapsedThrough ? QuirkyMargin.Start | QuirkyMargin.End : QuirkyMargin.End)) != 0;

    // Quirks Mode Standard sections 3.6 (the html element fills the viewport) and 3.7 (the body element fills the html element), for a
    // box with an auto height. Chrome 156 leaves out a root that floats or is positioned absolutely, and a body that is not the child
    // of a block container (an item of a flex or grid root is stretched by that layout, or keeps its own height).
    private static bool QuirkFillsViewport(in Frame parent, Box c, in ComputedValues v)
    {
        if (v.Height.Kind != LengthKind.Auto || v.Floating != FloatKind.None || v.Position is PositionKind.Absolute or PositionKind.Fixed
            || v.OwnFrame != FlowFrame.HorizontalTb)
        {
            return false;
        }

        if (c.Index == 0)
        {
            return true;
        }

        return !c.Node.IsNull && !c.Parent.IsNull && c.Parent.Index == 0 && parent.Box == 0
            && c.Node.TagName.Equals("body", StringComparison.OrdinalIgnoreCase)
            && c.Parent.Context is FormattingContext.Block or FormattingContext.FlowRoot
            && v.Display.IsBlockLevel
            && c.Context is FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Flex or FormattingContext.Grid;
    }

    // The height of the content box the root or body fills: the initial containing block's, or the root's.
    private static double QuirkFillHeight(in Frame parent) =>
        parent.Box < 0 ? PercentBasisH(in parent) : double.IsNaN(parent.SpecH) ? Math.Max(parent.MinH, 0) : parent.SpecH;

    // A block body that fills the root: its height, given that its margins (those collapsed through its edges included) come off the fill.
    private double QuirkFilledHeight(in Frame t, int pi, double contentH)
    {
        double top = t.Y - _frames[pi].ContentTop;
        double bottom = Math.Max(_pos, t.MarginBottom) + Math.Min(_neg, t.MarginBottom);
        double least = t.QuirkFill - top - bottom;
        return least > contentH ? Math.Max(contentH, Math.Min(least, t.MaxH)) : contentH;
    }
}
