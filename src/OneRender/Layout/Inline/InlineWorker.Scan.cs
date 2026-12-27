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
        // CSS Text 4 section 4.3.2: a tab that would end less than 0.5ch before its stop reaches the stop after it instead. A tab size
        // that is almost exactly 0.5ch (one space of a proportional font: tab-size 1) is laid out by Chrome 156 as plain stops, not
        // doubled, while a clearly smaller one (0.4ch) is; the rule is skipped only for sizes within 1% below 0.5ch.
        bool threshold = unit > e.W2 + Eps || unit < e.W2 * 0.99;
        return w <= Eps || (threshold && w < e.W2 - Eps) ? w + unit : w;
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

    // Letter-spacing follows every character, at the end of a line and of an inline box too, as the reference browser spaces text
    // (CSS Text 4 section 8.2 asks for neither; see docs/layout-conventions.md).
    private static double SpacingAfter(in Elem e, byte flags) => (flags & CfNoLs) != 0 ? 0 : e.Ls;

    // A line break ends a kern pair (CSS Text 3 section 5.1: the space a line ends at hangs or is removed, and does not pair with the
    // next line's text). Left-to-right text in a right-to-left run is shaped in painted order (bidi-override), so the pair of a space and
    // the letter after it is on that letter's advance, and a line that starts with the letter takes it back. What to add to the advance
    // of cluster i, in logical order, of element e when a line starts with it.
    private double LineStartKern(int e, int i)
    {
        ref Elem el = ref _el[e];
        if (i == 0 || (el.Flags & EF.Rtl) == 0)
        {
            return 0;
        }

        ReadOnlySpan<GlyphCluster> cls = _shaped[e]!.Clusters;
        GlyphCluster first = cls[cls.Length - 1 - i], space = cls[cls.Length - i];
        if (space.TextLength != 1 || _t[el.Start + space.TextStart] != ' ')
        {
            return 0;
        }

        ref readonly ComputedValues v = ref V(el.Box);
        ShapedText pair = ShapeIn(_t.AsSpan(el.Start + space.TextStart, 1 + first.TextLength), in v, true, el.Box);
        if (pair.Clusters.Length != 2)
        {
            return 0;
        }

        double paired = pair.Clusters[0].Advance;
        return ShapeIn(_t.AsSpan(el.Start + first.TextStart, first.TextLength), in v, true, el.Box).Width - paired;
    }

    private double ClusterAdvance(in Elem e, in GlyphCluster cl, byte flags)
    {
        double adv = cl.Advance + SpacingAfter(in e, flags) + AutoAfter(in e, in cl);
        if (_hasTrim)
        {
            adv -= TrimOf(in e, in cl);
        }

        if (e.Tail != 0 && cl.TextStart + cl.TextLength >= e.Len)
        {
            adv += e.Tail;
        }

        if ((flags & CfWordSep) != 0)
        {
            adv += e.Ws;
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
        double trailAuto = 0; // the text-autospace space inside wTrim after the last character placed: a line that ends there has none
        bool firstLine = e0 == 0 && c0 == 0;
        // Preserved spaces and tabs just before a forced break or the end of the block hang only conditionally (CSS Text 4 section 4.3.2): they
        // are left out of the fit, but the max-content size counts them (section 9.2).
        double condTail = 0;
        // The max-content size adds the floats beside the line to the text as it is trimmed: a space that ends the line stays removed
        // with a float after it.
        double floats = 0;
        while (true)
        {
            if ((++_tick & 1023) == 0)
            {
                _ct.ThrowIfCancellationRequested();
            }

            if (e >= _elN)
            {
                SetEnd(e, 0, true, false, wTrim - trailAuto + floats + (_measureWhich == 2 ? condTail : 0));
                return;
            }

            ref Elem el = ref _el[e];
            switch (el.Kind)
            {
                case EK.Open:
                    if (ink && placed > 0 && _opp[el.Start] != OppNone && el.Start != candPos && !HoldsShy(el.Start - 1, el.Box))
                    {
                        if (el.Start > 0 && (_cf[el.Start - 1] & CfShy) != 0 && _opp[el.Start] == OppAllowed && V(el.Box).Hyphens != HyphensKind.None)
                        {
                            // A soft hyphen at the start of an inline box's text: the hyphen is drawn after the text before the box. Where it
                            // does not fit, the break is taken only if the line has no other.
                            double hyphenated = wTrim - trailAuto + HyphenWidth(in el, HyphenBox(el.Start - 1, el.Box));
                            if (hyphenated <= avail + Eps)
                            {
                                candE = e; candC = 0; candPos = el.Start; candW = hyphenated; candHy = true;
                            }
                            else if (ovE < 0 && !_measureMin)
                            {
                                ovE = e; ovC = 0; ovW = hyphenated;
                            }
                        }
                        else
                        {
                            candE = e; candC = 0; candPos = el.Start; candW = wTrim - trailAuto; candHy = false;
                        }
                    }

                    w += el.W;
                    if (el.W != 0)
                    {
                        // A box edge keeps the hanging spaces before it in the line; one with no edge leaves them hanging.
                        wTrim = w;
                        condTail = 0;
                        trailAuto = 0;
                    }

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
                    trailAuto = 0;
                    e++;
                    c = 0;
                    break;
                case EK.Atomic:
                {
                    if (placed > 0 && _opp[el.Start] != OppNone && el.Start != candPos)
                    {
                        candE = e; candC = 0; candPos = el.Start; candW = wTrim - trailAuto; candHy = false;
                    }

                    double aw = AtomicWidth(in el);
                    if (_measureWhich == 2 && (_boxes.Make(el.Box).Flags & BoxTraits.OutOfFlow) != 0)
                    {
                        floats += aw;
                        e++;
                        c = 0;
                        break;
                    }

                    if (placed > 0 && w + aw > avail + Eps && candE >= 0)
                    {
                        SetEnd(candE, candC, false, candHy, candW);
                        return;
                    }

                    w += aw;
                    wTrim = w;
                    condTail = 0;
                    trailAuto = 0;
                    ink = true;
                    placed++;
                    e++;
                    c = 0;
                    break;
                }

                case EK.Float:
                    // How much of the line is before the float, for the "does it fit here" test. With nothing but the indent before it the float
                    // is first on the line, and the indent belongs to the line that comes after it (CSS Text 3 section 9.1: it is the line's own).
                    el.W2 = placed > 0 ? wTrim : Math.Max(0, wTrim - indent);
                    e++;
                    c = 0;
                    break;
                case EK.Tab:
                {
                    double tabW = TabAdvance(in el, w - tabBase);
                    ref readonly ComputedValues tv = ref V(el.Box);
                    bool tabWraps = tv.TextWrapMode == TextWrapModeKind.Wrap;
                    if (tabWraps && placed > 0 && _opp[el.Start] != OppNone && el.Start != candPos)
                    {
                        // UAX #14 gives a break after a tab, so a run of tabs can wrap between its members.
                        candE = e; candC = 0; candPos = el.Start; candW = wTrim - trailAuto; candHy = false;
                    }

                    if (tabWraps && tv.WhiteSpaceCollapse != WhiteSpaceCollapseKind.Preserve && placed > 0 && candE >= 0 && w + tabW > avail + Eps)
                    {
                        // CSS Text 4 section 4.3.2: with break-spaces a tab does not hang, so it takes room like a character and wraps with it.
                        SetEnd(candE, candC, false, candHy, candW);
                        return;
                    }

                    w += tabW;
                    if (tabWraps && tv.WhiteSpaceCollapse == WhiteSpaceCollapseKind.Preserve)
                    {
                        // CSS Text 4 section 4.3.2: a preserved tab at the end of a wrapping line hangs like the preserved spaces.
                        condTail += tabW;
                    }
                    else
                    {
                        wTrim = w;
                        condTail = 0;
                    }

                    trailAuto = 0;
                    ink = true;
                    placed++;
                    e++;
                    c = 0;
                    break;
                }
                case EK.Newline:
                    SetEnd(e + 1, 0, true, false, wTrim - trailAuto + floats + (_measureWhich == 2 ? condTail : 0));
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
                            softE = e; softC = i; softPos = pos; softW = wTrim - trailAuto;
                        }

                        if (placed > 0 && (wrap || _opp[pos] == OppAcross || (IsWbrBreak(pos) && !_ellDisplacing)) && _opp[pos] != OppNone && pos != candPos)
                        {
                            bool hy = pos > 0 && (_cf[pos - 1] & CfShy) != 0 && V(el.Box).Hyphens != HyphensKind.None && _opp[pos] is OppAllowed or OppAcross;
                            double hyW = hy ? HyphenWidth(in el, HyphenBox(pos - 1, el.Box)) : 0;
                            if (!hy || wTrim + hyW <= avail + Eps)
                            {
                                candE = e; candC = i; candPos = pos; candW = wTrim - trailAuto + hyW; candHy = hy;
                            }
                            else if (ovE < 0 && !_measureMin)
                            {
                                ovE = e; ovC = i; ovW = wTrim - trailAuto + hyW;
                            }
                        }

                        if (_hasTrim && placed == 0)
                        {
                            StartTrimLine(e, pos);
                        }

                        double adv = ClusterAdvance(in el, in cl, fl);
                        if (placed == 0)
                        {
                            adv += LineStartKern(e, i);
                        }

                        double ownAuto = AutoAfter(in el, in cl); // the space text-autospace adds is not part of a line that ends at it
                        if (_hasTrim)
                        {
                            // Nor is the blank half of a closing mark that a line ending here is allowed to give up.
                            ownAuto += EndTrimOf(e, in cl, w + adv - ownAuto, avail);
                        }

                        byte hp = V(el.Box).Ext.HangPunct;
                        if (hp != 0 && !collapsible)
                        {
                            char hch = _t[pos];
                            if ((hp & HpFirst) != 0 && firstLine && placed == 0 && Math.Abs(w - indent) <= Eps && IsHangOpen(hch))
                            {
                                // CSS Text 4 section 9.2.1 first: an opening bracket or quote at the start of the first line is not measured.
                                ink = true;
                                placed++;
                                continue;
                            }

                            bool endHang = false;
                            if ((hp & (HpForceEnd | HpAllowEnd)) != 0 && IsHangStop(hch) && LineEndsAfter(e, i, false))
                            {
                                // force-end always hangs at the end of a line; allow-end only when it would overflow it, with what precedes it fitting.
                                endHang = (hp & HpForceEnd) != 0 || (w <= avail + Eps && w + adv - ownAuto > avail + Eps);
                            }

                            if (!endHang && (hp & HpLast) != 0 && IsHangClose(hch) && LineEndsAfter(e, i, true))
                            {
                                endHang = true;
                            }

                            if (endHang)
                            {
                                // The glyph stays in the line but wTrim does not grow: it is not measured unless more content follows it,
                                // and the next glyph placed brings wTrim up to w again.
                                w += adv;
                                ink = true;
                                placed++;
                                continue;
                            }
                        }

                        // CSS Text 4 section 4.1.3: an ideographic space hangs at the end of a wrapped line, whatever the white-space value.
                        // The spaces at the edges of a ruby base or annotation stay in it (CSS Ruby 1 section 3.2: it is not a line of its own).
                        bool hang = collapsible || ((_container.Flags & BoxTraits.RubyPart) == 0 && (((fl & CfPreserved) != 0 && wrap && (fl & CfBreakSpace) == 0 && !markerText)
                            || (wrap && _t[pos] == '\u3000' && V(el.Box).WhiteSpaceCollapse != WhiteSpaceCollapseKind.BreakSpaces)));
                        if (hang)
                        {
                            w += adv;
                            if (!collapsible)
                            {
                                ink = true;
                                placed++;
                                condTail = V(el.Box).WhiteSpaceCollapse == WhiteSpaceCollapseKind.Preserve ? condTail + adv : 0;
                            }

                            continue;
                        }

                        condTail = 0;

                        // CSS Text 3 section 5: edges that stay with the word until the next break opportunity must fit with it. A negative end
                        // margin takes room back only on a box whose start margin is negative too (the reference of hanging-punctuation
                        // first-and-last-together needs it; css-grid/firefox-bug-1881495 needs a lone negative end margin not to).
                        double edges = 0;
                        if (i == k - 1)
                        {
                            edges = TrailingEdges(e);
                            if (edges == 0)
                            {
                                edges = NegativeCloseWidth(e);
                            }
                        }

                        if (placed > 0 && adv > 0 && w + adv + edges - ownAuto > avail + Eps)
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
                                SetEnd(e, i, false, false, wTrim - trailAuto);
                                return;
                            }
                        }

                        w += adv;
                        wTrim = w;
                        trailAuto = ownAuto;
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
    private string HyphenText(in Elem el, int box)
    {
        string? set = V(box).Ext.HyphenString;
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

    // The box whose style the hyphen at a soft hyphen takes: the one the soft hyphen is in (CSS Text 4 section 6.1), else the text's own.
    private int HyphenBox(int pos, int fallback) => _shyBox.TryGetValue(pos, out int b) ? b : fallback;

    // Whether the soft hyphen that follows the character is inside the inline box: the break is then after it, not before the box.
    private bool HoldsShy(int pos, int box)
    {
        if (pos < 0 || (_cf[pos] & CfShy) == 0 || !_shyBox.TryGetValue(pos, out int b))
        {
            return false;
        }

        while (b >= 0 && b != box)
        {
            b = _boxes.ParentOf(b);
        }

        return b == box;
    }

    private double HyphenWidth(in Elem el, int box)
    {
        ref readonly ComputedValues v = ref V(box);
        // CSS Text 4 section 6.3: hyphenate-character names the string drawn at the break; the empty string draws nothing.
        string hs = HyphenText(in el, box);
        if (hs.Length == 0)
        {
            return 0;
        }

        ShapedText h = _fonts.Shape(hs, in v, (el.Flags & EF.Rtl) != 0);
        return h.Width + el.Ls;
    }
}
