using System.Globalization;
using OneFont;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

// hanging-punctuation (CSS Text 4 section 9.2.1 and section 9.2 "Hanging Glyphs"): a hanging glyph keeps its place in the line but its advance
// is not measured for fit, alignment or justification, as if it were a negative margin on its edge of the line.
internal sealed partial class InlineWorker
{
    private const byte HpFirst = 1;
    private const byte HpLast = 2;
    private const byte HpForceEnd = 4;
    private const byte HpAllowEnd = 8;

    private bool _lineFirst;    // the line being built is the first of the paragraph
    private bool _lineParaEnd;  // the line being built ends the paragraph (no forced break after it)

    // The stops and commas that may hang at the end of a line.
    private static bool IsHangStop(char c) =>
        c is ',' or '.' or '\u060C' or '\u06D4' or '\u3001' or '\u3002' or '\uFF0C' or '\uFF0E' or '\uFE50' or '\uFE51' or '\uFE52' or '\uFF61' or '\uFF64';

    // first: Ps, Pf and Pi, the ASCII quotes and the ideographic space.
    private static bool IsHangOpen(char c)
    {
        if (c is '"' or '\'' or '\u3000')
        {
            return true;
        }

        UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
        return cat is UnicodeCategory.OpenPunctuation or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation;
    }

    // last: Pe, Pf and Pi and the ASCII quotes.
    private static bool IsHangClose(char c)
    {
        if (c is '"' or '\'')
        {
            return true;
        }

        UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
        return cat is UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation;
    }

    // A space that hangs at the end of a wrapped line (or is removed there): collapsible, or preserved on a wrapping line.
    private static bool IsHangSpace(byte fl, in Elem el) =>
        (fl & CfCollapsible) != 0 || ((fl & CfPreserved) != 0 && (el.Flags & EF.Wrap) != 0 && (fl & CfBreakSpace) == 0);

    /// <summary>
    /// Whether the line can only end after cluster <paramref name="i"/> of element <paramref name="e"/>: nothing but hanging spaces and boxes
    /// with no border, padding or margin follows before a break opportunity, a forced break or the end of the paragraph (a non-zero inline edge
    /// between the glyph and the line's edge stops it hanging). With <paramref name="paragraphOnly"/> only the end of the paragraph counts.
    /// </summary>
    private bool LineEndsAfter(int e, int i, bool paragraphOnly)
    {
        while (e < _elN)
        {
            ref Elem el = ref _el[e];
            switch (el.Kind)
            {
                case EK.Open:
                case EK.Close:
                    if (el.W != 0 && !el.OutMarker)
                    {
                        return false;
                    }

                    break;
                case EK.Float:
                    break;
                case EK.Newline:
                    return !paragraphOnly;
                case EK.Tab:
                case EK.Atomic:
                    return !paragraphOnly && _opp[el.Start] != OppNone;
                default:
                {
                    if (el.Leader)
                    {
                        return false;
                    }

                    ReadOnlySpan<GlyphCluster> cls = _shaped[e]!.Clusters;
                    int k = cls.Length;
                    bool rtl = (el.Flags & EF.Rtl) != 0;
                    for (int j = i + 1; j < k; j++)
                    {
                        int pos = el.Start + cls[rtl ? k - 1 - j : j].TextStart;
                        if (IsHangSpace(_cf[pos], in el))
                        {
                            continue;
                        }

                        return !paragraphOnly && _opp[pos] != OppNone;
                    }

                    break;
                }
            }

            e++;
            i = -1;
        }

        return true;
    }

    // The negative widths of the boxes that close right after element e, for those whose opening edge is negative as well.
    private double NegativeCloseWidth(int e)
    {
        double sum = 0;
        for (int j = e + 1; j < _elN && _el[j].Kind == EK.Close; j++)
        {
            if (_el[j].W >= 0)
            {
                continue;
            }

            for (int q = e; q >= 0; q--)
            {
                if (_el[q].Kind == EK.Open && _el[q].Box == _el[j].Box)
                {
                    if (_el[q].W < 0)
                    {
                        sum += _el[j].W;
                    }

                    break;
                }
            }
        }

        return sum;
    }

    /// <summary>
    /// How much of the line's trailing white space hangs (CSS Text 4 section 4.3.2): the preserved spaces, other space separators and tabs at its
    /// end. They hang unconditionally unless the line ends at a forced break or the end of the block and the text is preserved
    /// (<c>white-space-collapse: preserve</c>); those hang conditionally, only the part that does not fit. Unconditional ones before the
    /// conditional ones hang only when every conditional one does.
    /// </summary>
    private struct HangSeps
    {
        public int FromU, FromC, NU, NC;
    }

    private HangSeps[] _hs = new HangSeps[32];

    private double TrailingHang(double total, double regionW, bool followedByBreak, ref int seps, bool justify = false)
    {
        double uncond = 0, cond = 0;
        int uncondSeps = 0, condSeps = 0;
        bool condRun = followedByBreak;
        bool done = false;
        Ensure(ref _hs, _pn);
        for (int i = 0; i < _pn; i++)
        {
            _hs[i] = new HangSeps { FromU = int.MaxValue, FromC = int.MaxValue };
        }

        for (int i = _pn - 1; i >= 0 && !done; i--)
        {
            ref Piece p = ref _pc[i];
            if (p.Kind is PK.Close or PK.Open or PK.Abs or PK.Br or PK.Dead)
            {
                continue;
            }

            if (p.Kind == PK.Tab)
            {
                ref readonly ComputedValues tv = ref V(_el[p.Elem].Box);
                if (tv.TextWrapMode != TextWrapModeKind.Wrap || tv.WhiteSpaceCollapse != WhiteSpaceCollapseKind.Preserve)
                {
                    break;
                }

                if (condRun)
                {
                    cond += p.W;
                }
                else
                {
                    uncond += p.W;
                }

                continue;
            }

            if (p.Kind != PK.Text || (_el[p.Elem].Flags & EF.Wrap) == 0)
            {
                break;
            }

            ref Elem el = ref _el[p.Elem];
            ReadOnlySpan<GlyphCluster> cls = _shaped[p.Elem]!.Clusters;
            int k = cls.Length;
            bool rtlRun = (el.Flags & EF.Rtl) != 0;
            bool preserve = V(el.Box).WhiteSpaceCollapse == WhiteSpaceCollapseKind.Preserve;
            for (int c = p.Cb - 1; c >= p.Ca; c--)
            {
                GlyphCluster cl = cls[rtlRun ? k - 1 - c : c];
                byte fl = _cf[el.Start + cl.TextStart];
                // The ideographic spaces around a ruby base are what ruby-overhang spaces lets annotations overhang, so they stay in the base.
                if ((fl & CfPreserved) == 0 || (fl & CfBreakSpace) != 0 || ((_container.Flags & BoxTraits.RubyPart) != 0 && _t[el.Start + cl.TextStart] == '　'))
                {
                    done = true;
                    break;
                }

                double adv = ClusterAdvance(in el, in cl, fl);
                bool sep = Expands(in el, in cl, V(el.Box).TextJustify, MayJustify());
                if (preserve && condRun)
                {
                    cond += adv;
                    if (sep)
                    {
                        condSeps++;
                        _hs[i].NC++;
                        _hs[i].FromC = Math.Min(_hs[i].FromC, c);
                    }
                }
                else
                {
                    condRun = false;
                    uncond += adv;
                    if (sep)
                    {
                        uncondSeps++;
                        _hs[i].NU++;
                        _hs[i].FromU = Math.Min(_hs[i].FromU, c);
                    }
                }
            }
        }

        // The conditional part hangs only where it overflows the line; what precedes it, unconditional spaces included, is measured in full.
        // When the whole trailing run hangs, its separators take no part in justification.
        bool useU = true, useC = false;
        double hang;
        if (cond <= 0)
        {
            hang = uncond;
        }
        else
        {
            // A justified line spreads its content over the whole line, so the spaces that end it hang whether or not they would fit.
            double fit = justify ? 0 : Math.Clamp(regionW - (total - cond), 0, cond);
            if (fit <= Eps)
            {
                hang = cond + uncond;
                useC = true;
            }
            else
            {
                hang = cond - fit;
                useU = false;
                seps -= (int)(condSeps * hang / cond);
            }
        }

        for (int i = 0; i < _pn; i++)
        {
            int from = int.MaxValue, n = 0;
            if (useU)
            {
                from = Math.Min(from, _hs[i].FromU);
                n += _hs[i].NU;
            }

            if (useC)
            {
                from = Math.Min(from, _hs[i].FromC);
                n += _hs[i].NC;
            }

            if (n > 0)
            {
                _pc[i].Seps -= n;
                _pc[i].HangFrom1 = from + 1;
                seps -= n;
            }
        }

        return hang;
    }

    /// <summary>
    /// UAX #9 rule L1: white space that ends the line takes the paragraph's level whatever the text before it resolved to, so a hanging
    /// space sits at the line's end edge, not inside the run it follows. Each piece whose hanging spaces are at another level (by parity)
    /// gives them up as a piece of their own at the paragraph level, or just takes that level when it is nothing but hanging spaces.
    /// </summary>
    private void ResetHangLevels(bool baseRtl)
    {
        byte baseLevel = baseRtl ? (byte)1 : (byte)0;
        for (int i = 0; i < _pn; i++)
        {
            ref Piece p = ref _pc[i];
            if (p.HangFrom1 == 0 || p.Kind != PK.Text || ((p.Level ^ baseLevel) & 1) == 0)
            {
                continue;
            }

            int from = p.HangFrom1 - 1;
            if (from <= p.Ca)
            {
                p.Level = baseLevel;
                continue;
            }

            if (from >= p.Cb)
            {
                continue;
            }

            ref Elem el = ref _el[p.Elem];
            ReadOnlySpan<GlyphCluster> cls = _shaped[p.Elem]!.Clusters;
            int k = cls.Length;
            bool rtlRun = (el.Flags & EF.Rtl) != 0;
            double w = 0;
            for (int c = from; c < p.Cb; c++)
            {
                GlyphCluster cl = cls[rtlRun ? k - 1 - c : c];
                w += ClusterAdvance(in el, in cl, _cf[el.Start + cl.TextStart]);
            }

            if (_pn == _pc.Length)
            {
                Array.Resize(ref _pc, _pc.Length * 2);
            }

            Array.Copy(_pc, i + 1, _pc, i + 2, _pn - i - 1);
            _pn++;
            p = ref _pc[i];
            ref Piece h = ref _pc[i + 1];
            h = p;
            h.Ca = from;
            h.W = w;
            h.Level = baseLevel;
            h.Seps = 0;
            p.Cb = from;
            p.W -= w;
            p.LsTrim = 0;
            p.HangFrom1 = 0;
            i++;
        }
    }

    /// <summary>
    /// The advances of the glyphs of the line being emitted that hang at its start edge (<c>first</c>) and its end edge (<c>last</c>,
    /// <c>force-end</c>, and <c>allow-end</c> when the line does not fit without it). <paramref name="total"/> is the width of all pieces,
    /// <paramref name="spaceHang"/> the part of it that is hanging spaces.
    /// </summary>
    private void PunctuationHang(double total, double spaceHang, double regionW, bool baseRtl, out double hangStart, out double hangEnd)
    {
        hangStart = 0;
        hangEnd = 0;
        if (_lineFirst)
        {
            for (int i = 0; i < _pn; i++)
            {
                ref Piece p = ref _pc[i];
                if (p.Kind == PK.Open && p.W == 0)
                {
                    continue;
                }

                if (p.Kind != PK.Text || (p.Level & 1) != (baseRtl ? 1 : 0))
                {
                    break;
                }

                ref Elem el = ref _el[p.Elem];
                if ((V(el.Box).Ext.HangPunct & HpFirst) == 0)
                {
                    break;
                }

                ReadOnlySpan<GlyphCluster> cls = _shaped[p.Elem]!.Clusters;
                int k = cls.Length;
                bool rtl = (el.Flags & EF.Rtl) != 0;
                for (int c = p.Ca; c < p.Cb; c++)
                {
                    GlyphCluster cl = cls[rtl ? k - 1 - c : c];
                    int pos = el.Start + cl.TextStart;
                    if ((_cf[pos] & CfCollapsible) != 0)
                    {
                        continue;
                    }

                    if (IsHangOpen(_t[pos]))
                    {
                        hangStart = ClusterAdvance(in el, in cl, _cf[pos]);
                    }

                    break;
                }

                break;
            }
        }

        for (int i = _pn - 1; i >= 0; i--)
        {
            ref Piece p = ref _pc[i];
            if (p.Kind is PK.Open or PK.Close)
            {
                if (p.W != 0)
                {
                    return;
                }

                continue;
            }

            if (p.Kind is PK.Abs or PK.Br or PK.Dead)
            {
                continue;
            }

            if (p.Kind == PK.Ellipsis && _ellHang > 0 && (p.Level & 1) == (baseRtl ? 1 : 0))
            {
                hangEnd = _ellHang;
                return;
            }

            if (p.Kind != PK.Text || (p.Level & 1) != (baseRtl ? 1 : 0))
            {
                return;
            }

            ref Elem el = ref _el[p.Elem];
            byte hp = V(el.Box).Ext.HangPunct;
            ReadOnlySpan<GlyphCluster> cls = _shaped[p.Elem]!.Clusters;
            int k = cls.Length;
            bool rtl = (el.Flags & EF.Rtl) != 0;
            for (int c = p.Cb - 1; c >= p.Ca; c--)
            {
                GlyphCluster cl = cls[rtl ? k - 1 - c : c];
                int pos = el.Start + cl.TextStart;
                byte fl = _cf[pos];
                if (IsHangSpace(fl, in el))
                {
                    continue;
                }

                char ch = _t[pos];
                bool hangs = false;
                if ((hp & (HpForceEnd | HpAllowEnd)) != 0 && IsHangStop(ch))
                {
                    // CSS Text 4 section 9.2.1: allow-end hangs the stop only when the line does not fit with it.
                    hangs = (hp & HpForceEnd) != 0 || total - spaceHang - hangStart > regionW + Eps;
                }

                if (!hangs && (hp & HpLast) != 0 && _lineParaEnd && IsHangClose(ch))
                {
                    hangs = true;
                }

                if (hangs)
                {
                    hangEnd = ClusterAdvance(in el, in cl, fl);
                }

                return;
            }
        }
    }
}
