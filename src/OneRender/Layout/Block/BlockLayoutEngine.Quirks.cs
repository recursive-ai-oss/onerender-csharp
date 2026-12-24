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

    private void StrutClear() => _pos = _neg = _firmPos = _firmNeg = 0;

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
}
