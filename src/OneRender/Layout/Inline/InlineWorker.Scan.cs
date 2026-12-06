using OneFont;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class InlineWorker
{
    private const double Eps = 1e-5;

    // What ScanLine reports.
    private int _endE;
    private int _endC;
    private bool _endForced;     // the line ends at a forced break or the end of the paragraph
    private bool _endHyphen;     // the line ends at a soft hyphen: a hyphen is drawn after its last character
    private double _lineW;       // width of the line's content without trailing collapsible or hanging spaces
    private int _measureWhich;   // 0 layout; 1 min-content (atomic W); 2 max-content (atomic W2)
    private bool _measureMin;

    private double AtomicWidth(in Elem e) => _measureWhich == 2 ? e.W2 : e.W;

    private static double TabAdvance(in Elem e, double x)
    {
        double unit = e.W;
        if (unit <= 0)
        {
            return 0;
        }

        double stops = Math.Floor((x + Eps) / unit) + 1;
        double w = stops * unit - x;
        return w <= Eps ? unit : w;
    }

    // CSS Text 4 letter-spacing: the spacing goes between characters of one element, so the last character of a text has none after it.
    // CSS Text 3 section 5: the end margin, border and padding of inline boxes that close right after a word, and the start edges of boxes that open
    // there, stay with it until the next break opportunity (a space follows), so the word fits only if they do too.
    private double TrailingEdges(int e)
    {
        double sum = 0;
        int j = e + 1;
        for (; j < _elN; j++)
        {
            EK k = _el[j].Kind;
            if (k == EK.Close || (k == EK.Open && !_el[j].OutMarker))
            {
                sum += _el[j].W;
            }
            else
            {
                break;
            }
        }

        if (sum <= 0 || j >= _elN || _el[j].Kind != EK.Text || _el[j].Len == 0)
        {
            return 0;
        }

        int pos = _el[j].Start;
        return (_cf[pos] & CfCollapsible) != 0 || _opp[pos] != OppNone ? sum : 0;
    }

    private static double SpacingAfter(in Elem e, bool lastOfText, byte flags = 0) => (flags & CfNoLs) != 0 || (lastOfText && (e.Flags & EF.LsEnd) != 0) ? 0 : e.Ls;

    private static double ClusterAdvance(in Elem e, in GlyphCluster cl, byte flags, bool lastOfText = false)
    {
        double adv = cl.Advance + SpacingAfter(in e, lastOfText, flags);
        if (e.Tail != 0 && cl.TextStart + cl.TextLength >= e.Len)
        {
            adv += e.Tail;
        }

        if ((flags & CfWordSep) != 0)
        {
            adv += (e.Flags & EF.WsPercent) != 0 ? e.Ws * cl.Advance : e.Ws;
        }

        return adv;
    }

    /// <summary>
    /// Finds where the line that starts at (<paramref name="e0"/>, <paramref name="c0"/>) ends: greedy breaking at the last opportunity
    /// that fits (CSS Text 3 §5), with trailing collapsible spaces and hanging preserved spaces not counted, and an emergency break
    /// inside a word only when the line has no other opportunity (<c>overflow-wrap</c>). Elements are counted in whole clusters.
    /// </summary>
    /// <param name="e0">The first element of the line.</param>
    /// <param name="c0">The first cluster of that element (logical order).</param>
    /// <param name="avail">The width the line may fill, including the indent.</param>
    /// <param name="indent">The part of the width taken by <c>text-indent</c>.</param>
    private void ScanLine(int e0, int c0, double avail, double indent)
    {
        int e = e0;
        int c = c0;
        double w = indent;     // everything placed so far
        double wTrim = indent; // w without the trailing hanging spaces
        bool ink = false;
        int placed = 0;
        double tabBase = 0;
        int tabBox = -1;
        int candE = -1, candC = 0, candPos = -1;
        double candW = 0;
        bool candHy = false;
        int softE = -1, softC = 0, softPos = -1;
        double softW = 0;
        // The first hyphenation break whose hyphen does not fit: where an overfull line ends when nothing else lets it break.
        int ovE = -1, ovC = 0;
        double ovW = 0;
        double trailLs = 0; // the letter-spacing inside wTrim after the last character placed: a line has none after its last character
        while (true)
        {
            if ((++_tick & 1023) == 0)
            {
                _ct.ThrowIfCancellationRequested();
            }

            if (e >= _elN)
            {
                SetEnd(e, 0, true, false, wTrim - trailLs);
                return;
            }

            ref Elem el = ref _el[e];
            switch (el.Kind)
            {
                case EK.Open:
                    if (ink && placed > 0 && _opp[el.Start] != OppNone && el.Start != candPos)
                    {
                        candE = e; candC = 0; candPos = el.Start; candW = wTrim - trailLs; candHy = false;
                    }

                    w += el.W;
                    wTrim = w;
                    trailLs = 0;
                    if (el.OutMarker)
                    {
                        tabBase = w;
                        tabBox = el.Box; // tab stops of an outside marker count from the marker's own start (CSS Text 3 section 7.3)
                    }

                    e++;
                    c = 0;
                    break;
                case EK.Close:
                    if (el.Box == tabBox)
                    {
                        tabBase = 0;
                    }

                    w += el.W;
                    wTrim += el.W;
                    trailLs = 0;
                    e++;
                    c = 0;
                    break;
                case EK.Atomic:
                {
                    if (placed > 0 && _opp[el.Start] != OppNone && el.Start != candPos)
                    {
                        candE = e; candC = 0; candPos = el.Start; candW = wTrim - trailLs; candHy = false;
                    }

                    double aw = AtomicWidth(in el);
                    if (placed > 0 && w + aw > avail + Eps && candE >= 0)
                    {
                        SetEnd(candE, candC, false, candHy, candW);
                        return;
                    }

                    w += aw;
                    wTrim = w;
                    trailLs = 0;
                    ink = true;
                    placed++;
                    e++;
                    c = 0;
                    break;
                }

                case EK.Float:
                    el.W2 = wTrim; // how much of the line is before the float, for the "does it fit here" test
                    e++;
                    c = 0;
                    break;
                case EK.Tab:
                    w += TabAdvance(in el, w - tabBase);
                    wTrim = w;
                    trailLs = 0;
                    ink = true;
                    placed++;
                    e++;
                    c = 0;
                    break;
                case EK.Newline:
                    SetEnd(e + 1, 0, true, false, wTrim - trailLs);
                    return;
                default:
                {
                    if (el.Leader)
                    {
                        // A leader takes no room of its own while the line is measured; it is given what is left when the line is laid out.
                        ink = true;
                        placed++;
                        e++;
                        c = 0;
                        break;
                    }

                    ShapedText st = _shaped[e]!;
                    ReadOnlySpan<GlyphCluster> cls = st.Clusters;
                    int k = cls.Length;
                    bool rtl = (el.Flags & EF.Rtl) != 0;
                    bool wrap = (el.Flags & EF.Wrap) != 0;
                    // A list marker's spaces are part of it when its width is measured (CSS Lists 3 section 3.1, white-space: pre), so an item with
                    // nothing after the marker still takes the room of its trailing space; on a real line the space hangs as usual.
                    bool markerText = _measureWhich != 0 && IsMarkerText(el.Box);
                    bool emergency = _ellAnywhere || (!_ellNarrow && (el.Flags & (_measureMin ? EF.EmergencyMeasure : EF.Emergency)) != 0);
                    for (int i = c; i < k; i++)
                    {
                        GlyphCluster cl = cls[rtl ? k - 1 - i : i];
                        int pos = el.Start + cl.TextStart;
                        byte fl = _cf[pos];
                        bool collapsible = (fl & CfCollapsible) != 0;
                        if (!ink && collapsible)
                        {
                            continue; // CSS Text 3 §4.1.2: collapsible spaces at the start of a line are removed
                        }

                        if (placed > 0 && wrap && _soft[pos] != 0 && _opp[pos] == OppNone && pos != softPos)
                        {
                            softE = e; softC = i; softPos = pos; softW = wTrim - trailLs;
                        }

                        if (placed > 0 && wrap && _opp[pos] != OppNone && pos != candPos)
                        {
                            bool hy = pos > 0 && (_cf[pos - 1] & CfShy) != 0 && V(el.Box).Hyphens != HyphensKind.None && (_opp[pos] == OppAllowed);
                            double hyW = hy ? HyphenWidth(in el) : 0;
                            if (!hy || wTrim + hyW <= avail + Eps)
                            {
                                candE = e; candC = i; candPos = pos; candW = wTrim - trailLs + hyW; candHy = hy;
                            }
                            else if (ovE < 0 && !_measureMin)
                            {
                                ovE = e; ovC = i; ovW = wTrim - trailLs + hyW;
                            }
                        }

                        bool lastOfText = i == k - 1;
                        double adv = ClusterAdvance(in el, in cl, fl, lastOfText);
                        double ownLs = SpacingAfter(in el, lastOfText, fl);
                        // CSS Text 4 section 4.1.3: an ideographic space hangs at the end of a wrapped line, whatever the white-space value.
                        bool hang = collapsible || ((fl & CfPreserved) != 0 && wrap && (fl & CfBreakSpace) == 0 && !markerText)
                            || (wrap && _t[pos] == '\u3000' && V(el.Box).WhiteSpaceCollapse != WhiteSpaceCollapseKind.BreakSpaces);
                        if (hang)
                        {
                            w += adv;
                            if (!collapsible)
                            {
                                ink = true;
                                placed++;
                            }

                            continue;
                        }

                        if (placed > 0 && w + adv + (lastOfText ? TrailingEdges(e) : 0) - ownLs > avail + Eps)
                        {
                            if (candE >= 0)
                            {
                                SetEnd(candE, candC, false, candHy, candW);
                                return;
                            }

                            if (softE >= 0)
                            {
                                SetEnd(softE, softC, false, false, softW);
                                return;
                            }

                            if (ovE >= 0)
                            {
                                // CSS Text 3 section 5.4: with no other break in the line, breaking at a hyphenation opportunity beats overflowing
                                // further, though the hyphen itself hangs past the edge.
                                SetEnd(ovE, ovC, false, true, ovW);
                                return;
                            }

                            if (emergency)
                            {
                                SetEnd(e, i, false, false, wTrim - trailLs);
                                return;
                            }
                        }

                        w += adv;
                        wTrim = w;
                        trailLs = ownLs;
                        ink = true;
                        placed++;
                    }

                    e++;
                    c = 0;
                    break;
                }
            }
        }
    }

    // Whether a text box is the text of a list marker: its own node, or its parent's, is the ::marker.
    private bool IsMarkerText(int box)
    {
        Box b = _boxes.Make(box);
        if (!b.Node.IsNull && b.Node.Kind == StyledNodeKind.Marker)
        {
            return true;
        }

        Box parent = b.Parent;
        return !parent.IsNull && !parent.Node.IsNull && parent.Node.Kind == StyledNodeKind.Marker;
    }

    private void SetEnd(int e, int c, bool forced, bool hyphen, double lineW)
    {
        _endE = e;
        _endC = c;
        _endForced = forced;
        _endHyphen = hyphen;
        _lineW = lineW;
    }

    // CSS Text 4 section 6.3: with hyphenate-character auto the user agent picks the hyphen for the script; Arabic script joins its letters
    // with a tatweel, so a break there shows a joining kashida instead of a hyphen-minus.
    private string HyphenText(in Elem el)
    {
        string? set = V(el.Box).Ext.HyphenString;
        if (set is not null)
        {
            return set;
        }

        int end = Math.Min(_t.Length, el.Start + Math.Max(0, el.Len));
        for (int i = el.Start; i < end; i++)
        {
            char c = _t[i];
            if (c is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF')
            {
                return "\u200D\u0640";
            }

            if (char.IsLetter(c))
            {
                break;
            }
        }

        return "-";
    }

    private double HyphenWidth(in Elem el)
    {
        ref readonly ComputedValues v = ref V(el.Box);
        // CSS Text 4 section 6.3: hyphenate-character names the string drawn at the break; the empty string draws nothing.
        string hs = HyphenText(in el);
        if (hs.Length == 0)
        {
            return 0;
        }

        ShapedText h = _fonts.Shape(hs, in v, (el.Flags & EF.Rtl) != 0);
        return h.Width + el.Ls;
    }
}
