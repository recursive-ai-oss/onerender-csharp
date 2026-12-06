using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private const int MaxTrimDepth = 256;

    // CSS Inline 3 section 6.2 (text-box-trim) on a block container: the block-start side of its first formatted line and the block-end side
    // of its last are cut back to the text-box-edge metrics of the block that holds the line, by moving the content up and taking the
    // trimmed space off the content height. Called as the container closes, when its children are final. Padding or a border of the
    // container itself does not count as intervening; that of a block between it and the line does (the trim then has no effect).
    private void ApplyTextBoxTrim(ref Frame t, ref double cursor)
    {
        if (t.Box < 0)
        {
            return;
        }

        Box c = _boxes.Make(t.Box);
        int trim = c.Values.Ext.TextBoxTrim;
        if (trim == 0 || c.Kind != BoxKind.Container || c.Context is not (FormattingContext.Block or FormattingContext.FlowRoot)
            || c.Values.WritingMode != WritingModeKind.HorizontalTb)
        {
            return;
        }

        int frag = t.Frag;
        double startTrim = 0, endTrim = 0;
        bool any = false;
        if ((trim & 1) != 0 && FindEdgeLine(frag, true, out int sl, out double sTop))
        {
            startTrim = sTop + _out.LineEdgeOf(sl).Over - t.ContentTop;
            any = true;
        }

        if ((trim & 2) != 0 && FindEdgeLine(frag, false, out int el, out double eTop))
        {
            endTrim = t.ContentTop + cursor - (eTop + _out.BorderBoxOf(el).Height - _out.LineEdgeOf(el).Under);
            any = true;
        }

        if (!any || (startTrim == 0 && endTrim == 0))
        {
            return;
        }

        if (startTrim != 0 && !t.MemoHit)
        {
            for (int ch = _out.FirstChildOf(frag); ch >= 0; ch = _out.NextSiblingOf(ch))
            {
                if (_out.KindOf(ch) == (byte)FragmentKind.Box && _out.BoxOf(ch) >= 0 && (_boxes.Make(_out.BoxOf(ch)).Flags & BoxTraits.OutOfFlow) != 0)
                {
                    continue;
                }

                Rect b = _out.BorderBoxOf(ch);
                _out.SetBorderBox(new Fragment(_out, ch), new Rect(b.X, b.Y - startTrim, b.Width, b.Height));
            }

            if (!double.IsNaN(t.FirstBaseline))
            {
                t.FirstBaseline -= startTrim;
            }

            t.OvT -= startTrim;
            t.OvB -= startTrim;
        }

        cursor -= startTrim + endTrim;
        t.Cursor = cursor;
    }

    // The first (or last) line box under the fragment through blocks that have no border or padding on that side, with the top of that line
    // in the fragment's border-box coordinates. Out-of-flow boxes are skipped; any other box that is not a plain block ends the search.
    private bool FindEdgeLine(int frag, bool start, out int line, out double top)
    {
        line = -1;
        top = 0;
        double y = 0;
        int cur = frag;
        for (int depth = 0; depth < MaxTrimDepth; depth++)
        {
            int ch = start ? _out.FirstChildOf(cur) : _out.LastChildOf(cur);
            while (ch >= 0 && _out.KindOf(ch) == (byte)FragmentKind.Box && _out.BoxOf(ch) >= 0 && (_boxes.Make(_out.BoxOf(ch)).Flags & BoxTraits.OutOfFlow) != 0)
            {
                ch = start ? _out.NextSiblingOf(ch) : _out.PreviousSiblingOf(ch);
            }

            if (ch < 0)
            {
                return false;
            }

            byte kind = _out.KindOf(ch);
            if (kind == (byte)FragmentKind.Line)
            {
                line = ch;
                top = y + _out.BorderBoxOf(ch).Y;
                return true;
            }

            if (kind != (byte)FragmentKind.Box || _out.BoxOf(ch) < 0)
            {
                return false;
            }

            Box b = _boxes.Make(_out.BoxOf(ch));
            if (b.Kind != BoxKind.Container || b.Context is not (FormattingContext.Block or FormattingContext.FlowRoot)
                || !b.Values.Display.IsBlockLevel || b.Values.WritingMode != WritingModeKind.HorizontalTb)
            {
                return false;
            }

            Insets border = _out.BorderOf(ch), padding = _out.PaddingOf(ch);
            if (start ? border.Top + padding.Top != 0 : border.Bottom + padding.Bottom != 0)
            {
                return false;
            }

            y += _out.BorderBoxOf(ch).Y;
            cur = ch;
        }

        return false;
    }
}
