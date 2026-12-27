using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

// What the lines of a long preformatted paragraph (a textarea's text, a pre block) looked like, hard line by hard line, so the next layout
// of the same paragraph after an edit lays out only the hard lines that changed and copies the rest from the earlier fragments.
//
// A hard line is the text up to and including a preserved newline. A forced break ends a bidi paragraph and resets every line-breaking rule,
// so the lines a hard line breaks into depend on its own text, the width, the style and nothing else: an edit changes the hard lines it
// touches and moves the ones after it down by the height difference (and along the source text by the length difference).

/// <summary>Per hard line: where it starts in the text, where its fragments start, where it sits and what its lines reached.</summary>
internal sealed class HardLineRec
{
    internal int Count;
    internal int[] Start = new int[16];      // offset of each hard line in the text box's own text; [Count] is its length
    internal int[] Frag = new int[16];       // index of the line's first fragment from the first fragment of the paragraph; [Count] is the total
    internal double[] Y = new double[16];    // top of the hard line in the container's content coordinates; [Count] is the end of the last
    internal int[] Lines = new int[16];      // line boxes the hard line made
    internal double[] FirstBase = new double[16];
    internal double[] LastBase = new double[16];
    internal double[] OvL = new double[16];
    internal double[] OvT = new double[16];
    internal double[] OvR = new double[16];
    internal double[] OvB = new double[16];

    internal void Ensure(int count)
    {
        int need = count + 1;
        if (Start.Length >= need)
        {
            return;
        }

        int size = Math.Max(need, Start.Length * 2);
        Array.Resize(ref Start, size);
        Array.Resize(ref Frag, size);
        Array.Resize(ref Y, size);
        Array.Resize(ref Lines, size);
        Array.Resize(ref FirstBase, size);
        Array.Resize(ref LastBase, size);
        Array.Resize(ref OvL, size);
        Array.Resize(ref OvT, size);
        Array.Resize(ref OvR, size);
        Array.Resize(ref OvB, size);
    }
}

/// <summary>The record of one paragraph's last layout; one per container, kept by the block layout.</summary>
internal sealed class HardLineMemo
{
    /// <summary>Paragraphs with fewer hard lines are laid out whole: reuse would cost about what it saves.</summary>
    internal static int MinLines = 48;

    /// <summary>How many paragraphs were laid out from the earlier layout's lines, for tests.</summary>
    internal static long Windowed;

    internal bool Valid;
    internal int Gen;
    internal double AvailW;
    internal double ContentLeft;
    internal double ContentTop;
    internal int TextBox;
    internal ComputedValues ContainerValues;
    internal ComputedValues TextValues;

    // The text box's own text as it was laid out, and the spare the next layout is copied into: an edit is found by comparing the new text with it.
    internal char[] Text = [];
    internal int N;
    internal HardLineRec Cur = new();
    internal HardLineRec Next = new();
    internal HardLineRec Win = new();
}

internal sealed partial class InlineWorker
{
    private HardLineRec? _rec;
    private bool _recOpen;
    private int _recBase;
    private int _recCount;
    private int _hlLines;
    private double _hlFirst, _hlLast, _hlOvL, _hlOvT, _hlOvR, _hlOvB;
    private bool _winOn;
    private double _winY;
    private bool _winFirst;

    private void RecBegin(double y)
    {
        HardLineRec r = _rec!;
        r.Ensure(_recCount + 1);
        r.Frag[_recCount] = _out.CountInternal - _recBase;
        r.Y[_recCount] = y;
        _hlLines = 0;
        _hlFirst = _hlLast = double.NaN;
        _hlOvL = _hlOvT = double.PositiveInfinity;
        _hlOvR = _hlOvB = double.NegativeInfinity;
        _recOpen = true;
    }

    private void RecLine(double baseline)
    {
        if (!_recOpen)
        {
            return;
        }

        if (_hlLines == 0)
        {
            _hlFirst = baseline;
        }

        _hlLast = baseline;
        _hlLines++;
    }

    private void RecEnd(double y)
    {
        if (!_recOpen)
        {
            return;
        }

        HardLineRec r = _rec!;
        int i = _recCount++;
        r.Lines[i] = _hlLines;
        r.FirstBase[i] = _hlFirst;
        r.LastBase[i] = _hlLast;
        r.OvL[i] = _hlOvL;
        r.OvT[i] = _hlOvT;
        r.OvR[i] = _hlOvR;
        r.OvB[i] = _hlOvB;
        r.Frag[_recCount] = _out.CountInternal - _recBase;
        r.Y[_recCount] = y;
        r.Ensure(_recCount + 1);
        _recOpen = false;
    }

    // Whether the container can hold a remembered paragraph at all: plain lines, no clamp, balance, initial letter or bidi plaintext.
    private bool HardLineContainerEligible(in InlineLayoutRequest request)
    {
        ref readonly ComputedValues cv = ref _container.Values;
        return !(request.HasLineLimit || request.BalanceLines != 0 || cv.Frame != FlowFrame.HorizontalTb || cv.Ext.InitialLetterOwner || cv.Ext.TextWrapStyle == 1 || cv.Ext.TextFit != 0
            || cv.UnicodeBidi != UnicodeBidiKind.Normal || cv.Ext.BlockEllipsisKind != 0 || _boxes.TwinOf(_container.Index) >= 0);
    }

    // Whether the paragraph just collected can be remembered: plain text split by preserved newlines (and tabs) in one text box, under a style whose
    // lines depend only on the hard line they are in.
    private bool HardLinesEligible(in InlineLayoutRequest request, out int textBox)
    {
        textBox = -1;
        if (!HardLineContainerEligible(in request) || _hasMarkerEnd || _wstN != 0 || _shyBox.Count != 0 || _n < HardLineMemo.MinLines * 2 || _n >= MaxChars)
        {
            return false;
        }

        int newlines = 0;
        for (int i = 0; i < _rawN; i++)
        {
            ref Elem e = ref _raw[i];
            if (e.Kind == EK.Newline)
            {
                if ((e.Flags & EF.Br) != 0)
                {
                    return false;
                }

                newlines++;
            }
            else if (e.Kind is not (EK.Text or EK.Tab) || e.Leader)
            {
                return false;
            }

            if (textBox < 0)
            {
                textBox = e.Box;
            }
            else if (e.Box != textBox || e.Owner != _container.Index)
            {
                return false;
            }
        }

        if (newlines < HardLineMemo.MinLines || textBox < 0 || _out.FirstChildOf(_parent.Index) >= 0)
        {
            return false;
        }

        // Fragments carry offsets into the box's text, so the characters of the paragraph must come from it in increasing order. A window is
        // reused only after the hard lines around it are known to be the same source text, so the mapping need not be one to one.
        return StrictlyIncreasingSource(0, _n);
    }

    private bool StrictlyIncreasingSource(int from, int to)
    {
        if (to <= from)
        {
            return true;
        }

        ReadOnlySpan<int> src = _src.AsSpan(from, to - from);
        if (src[0] < 0)
        {
            return false;
        }

        for (int i = 1; i < src.Length; i++)
        {
            if (src[i] <= src[i - 1])
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameLines(in ComputedValues a, in ComputedValues b) => ComputedValues.ValueEquals(in a, in b) || ComputedValues.DiffersOnlyInPaint(in a, in b);

    // The lines of the paragraph after an edit, from the earlier layout: the text of the box is compared with the one laid out, the hard lines
    // around the change are collected and laid out alone, and the fragments of the others are copied from the earlier tree (moved by the
    // height and text-length difference). Nothing outside the changed hard lines is collected, shaped or laid out. Returns false when the earlier
    // layout cannot be built on; `touched` says the worker's paragraph was replaced by the window's, so the caller must collect again.
    private bool TryHardLineWindow(in InlineLayoutRequest request, HardLineMemo m, out bool touched, out InlineLayoutResult result)
    {
        touched = false;
        result = default;
        FragmentTree? prev = request.PreviousTree;
        HardLineRec cur = m.Cur;
        Box container = _container;
        if (!m.Valid || prev is null || !HardLineContainerEligible(in request) || container.FirstChild.IsNull || !container.FirstChild.NextSibling.IsNull)
        {
            return false;
        }

        Box tb = container.FirstChild;
        int textBox = tb.Index;
        ref readonly ComputedValues tv = ref tb.Values;
        if (tb.Kind != BoxKind.Text || m.TextBox != textBox || m.AvailW != request.AvailableWidth || m.ContentLeft != request.ContentLeft
            || m.ContentTop != request.ContentTop || !SameLines(in m.ContainerValues, in container.Values) || !SameLines(in m.TextValues, in tv))
        {
            return false;
        }

        // Only plain preserved-newline text is windowed: no case mapping, no word-space transform (which look at their neighbours), and a
        // style that keeps newlines, so every hard line starts from the state the paragraph starts in.
        if (tv.TextTransform != TextTransformKind.None || tv.Ext.TransformFlags != 0 || (tv.Ext.WordSpaceTransform & 3) != 0
            || tv.WhiteSpaceCollapse is not (WhiteSpaceCollapseKind.Preserve or WhiteSpaceCollapseKind.PreserveBreaks or WhiteSpaceCollapseKind.BreakSpaces)
            || _out.FirstChildOf(_parent.Index) >= 0)
        {
            return false;
        }

        ReadOnlySpan<char> text = tb.Text;
        int n = text.Length;
        int oldN = m.N;
        if (n == 0 || n >= MaxChars / 2)
        {
            return false;
        }

        int pf = prev.FirstFragmentOfBox(container.Index);
        if (pf < 0 || prev.BoxColumnOf(pf) != container.Index || prev.NextOfBoxOf(pf) >= 0)
        {
            return false;
        }

        int pFirst = prev.FirstChildOf(pf);
        int pLast = prev.LastChildOf(pf);
        if (pFirst < 0 || pLast < pFirst || pLast >= pFirst + cur.Frag[cur.Count] || !prev.IsSiblingRun(pFirst, cur.Frag[cur.Count], pf))
        {
            return false;
        }

        ReadOnlySpan<char> old = m.Text.AsSpan(0, oldN);
        int common = text.CommonPrefixLength(old);

        // p: the first hard line that differs; the window runs from its start.
        int p = cur.Count;
        if (common < oldN || common < n)
        {
            p = UpperBound(cur.Start, cur.Count, common);
        }

        int wa = cur.Start[p];
        int limit = Math.Min(n, oldN) - common;
        int cs = 0;
        while (cs < limit && text[n - 1 - cs] == old[oldN - 1 - cs])
        {
            cs++;
        }

        // q: where the first untouched hard line after the window starts, in the new text; oldQ in the old one.
        int q = n;
        if (cs > 0)
        {
            int q0 = n - cs;
            if (q0 > 0 && text[q0 - 1] == '\n' && old[oldN - cs - 1] == '\n')
            {
                q = q0;
            }
            else
            {
                int nl = text.Slice(q0).IndexOf('\n');
                if (nl >= 0 && q0 + nl + 1 < n)
                {
                    q = q0 + nl + 1;
                }
            }
        }

        if (q < wa)
        {
            return false;
        }

        int oldQ = oldN - (n - q);
        int qi = cur.Count;
        if (q < n)
        {
            qi = UpperBound(cur.Start, cur.Count, oldQ);
            if (cur.Start[qi] != oldQ || qi < p)
            {
                return false;
            }
        }
        else if (oldQ != oldN)
        {
            return false;
        }

        int dText = q - oldQ;
        int wn = q - wa;
        int recCount = 0;
        HardLineRec win = m.Win;
        win.Count = 0;

        // Collect, and later lay out, only the window's part of the box's text. It is a paragraph of its own.
        if (wn > 0)
        {
            touched = true;
            _cFrom = wa;
            _cTo = q;
            try
            {
                Collect();
            }
            finally
            {
                _cFrom = 0;
                _cTo = -1;
            }

            if (_rawN == 0 || _hasMarkerEnd || _wstN != 0 || _shyBox.Count != 0 || _n >= MaxChars || !WindowRawPlain(textBox) || !StrictlyIncreasingSource(0, _n))
            {
                return false;
            }
        }

        // From here nothing may give up: the output tree is written.
        double y0 = cur.Y[p];
        int baseIdx = _out.CountInternal;
        FragmentTree output = _out;
        int parent = _parent.Index;
        output.CopySiblingRun(prev, pFirst, cur.Frag[p], parent, 0, 0);
        bool consistent = true;
        if (wn > 0)
        {
            _elN = 0;
            Prepare();
            _winOn = true;
            _winY = y0;
            _winFirst = p == 0;
            _rec = win;
            _recBase = baseIdx;
            _recCount = 0;
            _recOpen = false;
            try
            {
                LayoutLines(in request);
            }
            finally
            {
                _winOn = false;
                _rec = null;
            }

            recCount = _recCount;
            consistent = !_recOpen;
        }

        double endY = recCount > 0 ? win.Y[recCount] : y0;
        int fragAfterWindow = output.CountInternal - baseIdx;
        double dy = endY - cur.Y[qi];
        int suffixFrags = cur.Frag[cur.Count] - cur.Frag[qi];
        output.CopySiblingRun(prev, pFirst + cur.Frag[qi], suffixFrags, parent, dy, dText);

        // The new record: the hard lines before the window, the window's, the ones after it moved.
        HardLineRec next = m.Next;
        int count = p + recCount + (cur.Count - qi);
        next.Ensure(count);
        next.Count = count;
        Array.Copy(cur.Start, next.Start, p);
        Array.Copy(cur.Frag, next.Frag, p);
        Array.Copy(cur.Y, next.Y, p);
        Array.Copy(cur.Lines, next.Lines, p);
        Array.Copy(cur.FirstBase, next.FirstBase, p);
        Array.Copy(cur.LastBase, next.LastBase, p);
        Array.Copy(cur.OvL, next.OvL, p);
        Array.Copy(cur.OvT, next.OvT, p);
        Array.Copy(cur.OvR, next.OvR, p);
        Array.Copy(cur.OvB, next.OvB, p);
        int at = p;
        int scan = wa;
        for (int i = 0; i < recCount; i++, at++)
        {
            next.Start[at] = scan;
            int nl = text.Slice(scan, q - scan).IndexOf('\n');
            if (nl < 0)
            {
                consistent &= i == recCount - 1;
                scan = q;
            }
            else
            {
                scan += nl + 1;
            }

            next.Frag[at] = win.Frag[i];
            next.Y[at] = win.Y[i];
            next.Lines[at] = win.Lines[i];
            next.FirstBase[at] = win.FirstBase[i];
            next.LastBase[at] = win.LastBase[i];
            next.OvL[at] = win.OvL[i];
            next.OvT[at] = win.OvT[i];
            next.OvR[at] = win.OvR[i];
            next.OvB[at] = win.OvB[i];
        }

        consistent &= scan == q;
        int fragShift = fragAfterWindow - cur.Frag[qi];
        for (int i = qi; i < cur.Count; i++, at++)
        {
            next.Start[at] = cur.Start[i] + dText;
            next.Frag[at] = cur.Frag[i] + fragShift;
            next.Y[at] = cur.Y[i] + dy;
            next.Lines[at] = cur.Lines[i];
            next.FirstBase[at] = cur.FirstBase[i] + dy;
            next.LastBase[at] = cur.LastBase[i] + dy;
            next.OvL[at] = cur.OvL[i];
            next.OvT[at] = cur.OvT[i] + dy;
            next.OvR[at] = cur.OvR[i];
            next.OvB[at] = cur.OvB[i] + dy;
        }

        next.Start[count] = n;
        next.Frag[count] = output.CountInternal - baseIdx;
        next.Y[count] = cur.Y[cur.Count] + dy;
        if (next.Frag[count] != fragAfterWindow + suffixFrags)
        {
            consistent = false;
        }

        result = Summarize(next, request);
        Commit(m, request, textBox, text, consistent);
        Interlocked.Increment(ref HardLineMemo.Windowed);
        return true;
    }

    // The collected window holds only text, tabs and preserved newlines of the one text box.
    private bool WindowRawPlain(int textBox)
    {
        for (int i = 0; i < _rawN; i++)
        {
            ref Elem e = ref _raw[i];
            if (e.Kind == EK.Newline ? (e.Flags & EF.Br) != 0 : e.Kind is not (EK.Text or EK.Tab) || e.Leader)
            {
                return false;
            }

            if (e.Box != textBox || e.Owner != _container.Index)
            {
                return false;
            }
        }

        return true;
    }

    private void Commit(HardLineMemo m, in InlineLayoutRequest request, int textBox, ReadOnlySpan<char> text, bool consistent)
    {
        if (!consistent)
        {
            m.Valid = false;
            return;
        }

        (m.Cur, m.Next) = (m.Next, m.Cur);
        if (m.Text.Length < text.Length)
        {
            m.Text = new char[Math.Max(text.Length, m.Text.Length * 2)];
        }

        text.CopyTo(m.Text);
        m.N = text.Length;
        m.AvailW = request.AvailableWidth;
        m.ContentLeft = request.ContentLeft;
        m.ContentTop = request.ContentTop;
        m.TextBox = textBox;
        m.ContainerValues = _container.Values;
        m.TextValues = V(textBox);
        m.Valid = true;
    }

    // The first index i in [0, count] with start[i] > value, minus one: the hard line that holds the offset (count for the end of the text).
    private static int UpperBound(int[] start, int count, int value)
    {
        int lo = 0, hi = count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (start[mid] <= value)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return Math.Max(0, lo - 1);
    }

    private InlineLayoutResult Summarize(HardLineRec r, in InlineLayoutRequest request)
    {
        int lines = 0;
        double ovL = double.PositiveInfinity, ovT = double.PositiveInfinity, ovR = double.NegativeInfinity, ovB = double.NegativeInfinity;
        double first = double.NaN, last = double.NaN;
        for (int i = 0; i < r.Count; i++)
        {
            lines += r.Lines[i];
            ovL = Math.Min(ovL, r.OvL[i]);
            ovT = Math.Min(ovT, r.OvT[i]);
            ovR = Math.Max(ovR, r.OvR[i]);
            ovB = Math.Max(ovB, r.OvB[i]);
            if (double.IsNaN(first) && !double.IsNaN(r.FirstBase[i]))
            {
                first = r.FirstBase[i];
            }

            if (!double.IsNaN(r.LastBase[i]))
            {
                last = r.LastBase[i];
            }
        }

        return new InlineLayoutResult(r.Y[r.Count], lines, first, last, ovL, ovT, ovR, ovB, _host is not null);
    }

    // The first layout of a paragraph, or one that cannot build on the last: laid out whole, remembering each hard line.
    private InlineLayoutResult LayoutHardLinesWhole(in InlineLayoutRequest request, HardLineMemo m, int textBox)
    {
        ReadOnlySpan<char> text = _boxes.Make(textBox).Text;
        BeginFirstLine();
        Prepare();
        HardLineRec win = m.Win;
        win.Count = 0;
        _rec = win;
        _recBase = _out.CountInternal;
        _recCount = 0;
        _recOpen = false;
        InlineLayoutResult r;
        try
        {
            r = LayoutLines(in request);
        }
        finally
        {
            _rec = null;
        }

        bool consistent = !_recOpen;
        HardLineRec next = m.Next;
        next.Ensure(_recCount);
        next.Count = _recCount;
        int n = text.Length;
        int scan = 0;
        for (int i = 0; i < _recCount; i++)
        {
            next.Start[i] = scan;
            int nl = text.Slice(scan).IndexOf('\n');
            if (nl < 0)
            {
                consistent &= i == _recCount - 1;
                scan = n;
            }
            else
            {
                scan += nl + 1;
            }

            next.Frag[i] = win.Frag[i];
            next.Y[i] = win.Y[i];
            next.Lines[i] = win.Lines[i];
            next.FirstBase[i] = win.FirstBase[i];
            next.LastBase[i] = win.LastBase[i];
            next.OvL[i] = win.OvL[i];
            next.OvT[i] = win.OvT[i];
            next.OvR[i] = win.OvR[i];
            next.OvB[i] = win.OvB[i];
        }

        consistent &= scan == n;
        next.Start[_recCount] = n;
        next.Frag[_recCount] = _out.CountInternal - _recBase;
        next.Y[_recCount] = _recCount > 0 ? win.Y[_recCount] : 0;
        Commit(m, request, textBox, text, consistent);
        return r;
    }
}
