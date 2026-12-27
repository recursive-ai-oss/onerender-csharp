using System.Globalization;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

// CSS Text 4 section 8.6 (text-spacing-trim): fullwidth CJK punctuation fills half of its advance with blank space, which is taken out
// next to other punctuation and, as the value says, at the start and end of a line. The blank half is kerned away geometrically, which is
// what the OpenType halt feature does; a glyph narrower than a full width has no blank half and keeps its advance.
internal sealed partial class InlineWorker
{
    private const byte TrOpen = 1, TrClose = 2, TrMiddle = 3, TrClassMask = 3;
    private const byte TrCollapsed = 4; // trimmed wherever it is on the line (a neighbour, or trim-all)
    private const double FullWidthAtLeast = 0.8; // of the font size

    private byte[] _tr = new byte[256];
    private bool _hasTrim;
    private int _trimStartAt = -1; // the text position of the line's first character, where the start rule replaces the neighbour rule
    private bool _trimStartHalf;

    private void ComputeSpacingTrim(int n)
    {
        _hasTrim = false;
        _trimStartAt = -1;
        int first = 0;
        while (first < n && _t[first] < '\u3000')
        {
            first++;
        }

        // Text with nothing from the CJK blocks up has no glyph with a blank half (the quotation marks are only wide in CJK text).
        if (first == n)
        {
            return;
        }

        Array.Clear(_tr, 0, n);
        int r = 0;
        for (int p = 0; p < n; p++)
        {
            char ch = _t[p];
            int cls = TrimClass(ch);
            if (cls == 0)
            {
                continue;
            }

            while (r < _rawN && !(_raw[r].Kind == EK.Text && p < _raw[r].Start + _raw[r].Len))
            {
                r++;
            }

            if (r >= _rawN || p < _raw[r].Start)
            {
                continue;
            }

            int box = _raw[r].Box;
            ref readonly ComputedValues v = ref V(box);
            // In vertical text a font draws these colons upright with no blank half to take, so they belong to no class there.
            if (cls == ByLanguageColon && IsUprightColon(ch, box))
            {
                continue;
            }

            if (cls == ByLanguageColon || cls == ByLanguageDot)
            {
                cls = LanguageClass(box, cls == ByLanguageColon);
            }

            byte mode = v.Ext.SpacingTrim;
            bool collapsed = mode == SpacingTrims.TrimAll;
            if (!collapsed && mode != SpacingTrims.SpaceAll)
            {
                if (cls == TrOpen)
                {
                    int q = p - 1;
                    while (q >= 0 && IsBidiControl(_t[q]))
                    {
                        q--;
                    }

                    if (q >= 0)
                    {
                        char b = _t[q];
                        int bc = IsUprightColon(b, box) ? 0 : TrimClass(b);
                        collapsed = b == '\u3000' || bc == TrOpen || bc == TrMiddle || bc == ByLanguageColon || char.GetUnicodeCategory(b) == UnicodeCategory.OpenPunctuation
                            // A curly closing quote is full width in Chinese only; elsewhere it is a narrow closer, after which nothing is trimmed.
                            || (((bc == TrClose && (b is not ('\u2019' or '\u201D') || IsChinese(box))) || bc == ByLanguageDot) && FontSizeAt(q, r) >= v.FontSize);
                    }
                }
                else if (cls == TrClose)
                {
                    int q = p + 1;
                    while (q < n && IsBidiControl(_t[q]))
                    {
                        q++;
                    }

                    if (q < n)
                    {
                        char a = _t[q];
                        int ac = IsUprightColon(a, box) ? 0 : TrimClass(a);
                        collapsed = a == '\u3000' || ac == TrClose || ac == TrMiddle || ac == ByLanguageColon || ac == ByLanguageDot
                            || char.GetUnicodeCategory(a) == UnicodeCategory.ClosePunctuation || (ac == TrOpen && FontSizeAt(q, r) > v.FontSize);
                    }
                }
            }

            _tr[p] = (byte)(cls | (collapsed ? TrCollapsed : 0));
            _hasTrim = true;
        }
    }

    private const int ByLanguageColon = 4, ByLanguageDot = 5;

    // CSS Text 4 section 8.6.3: the character classes. Colons and stops depend on where the language's fonts draw them.
    private static int TrimClass(char c) => c switch
    {
        '\u2018' or '\u201C' or '\u3008' or '\u300A' or '\u300C' or '\u300E' or '\u3010' or '\u3014' or '\u3016' or '\u3018' or '\u301A' or '\u301D'
            or '\uFF08' or '\uFF3B' or '\uFF5B' or '\uFF5F' => TrOpen,
        '\u2019' or '\u201D' or '\u3009' or '\u300B' or '\u300D' or '\u300F' or '\u3011' or '\u3015' or '\u3017' or '\u3019' or '\u301B' or '\u301E' or '\u301F'
            or '\uFF09' or '\uFF3D' or '\uFF5D' or '\uFF60' => TrClose,
        '\u00B7' or '\u2027' or '\u30FB' => TrMiddle,
        '\uFF1A' or '\uFF1B' => ByLanguageColon,
        '\u3001' or '\u3002' or '\uFF0C' or '\uFF0E' => ByLanguageDot,
        _ => 0,
    };

    // CSS Text 4 section 8.6.3 lets the writing mode and the fonts decide a colon's class. In upright and mixed vertical text the
    // semicolon stands upright, as does the colon in Chinese fonts (the Japanese colon is rotated and stays a middle dot).
    private bool IsUprightColon(char c, int box) =>
        c is '\uFF1A' or '\uFF1B' && CentralBaseline(in V(box)) && (c == '\uFF1B' || IsChinese(box));

    // CSS Text 4 section 8.6.3, the table of conventions: Traditional Chinese centres both, Simplified Chinese sets both to one side,
    // Japanese (also the default) and Korean centre the colons only.
    private int LanguageClass(int box, bool colon)
    {
        StyledNode node = _boxes.Make(box).Node;
        string lang = node.IsNull ? string.Empty : node.Tree!.LanguageOf(node.Index);
        if (!lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            return colon ? TrMiddle : TrClose;
        }

        bool traditional = lang.Contains("Hant", StringComparison.OrdinalIgnoreCase) || lang.EndsWith("-TW", StringComparison.OrdinalIgnoreCase)
            || lang.EndsWith("-HK", StringComparison.OrdinalIgnoreCase) || lang.EndsWith("-MO", StringComparison.OrdinalIgnoreCase);
        return traditional ? TrMiddle : TrClose;
    }

    // The font size of the text holding position p, looked for from the raw entry r of the character beside it, so that all the pairs of
    // a paragraph are found in one pass over its entries.
    private float FontSizeAt(int p, int r)
    {
        int step = p < _raw[r].Start ? -1 : 1;
        for (; r >= 0 && r < _rawN; r += step)
        {
            if (_raw[r].Kind == EK.Text && p >= _raw[r].Start && p < _raw[r].Start + _raw[r].Len)
            {
                return (float)V(_raw[r].Box).FontSize;
            }
        }

        return 0;
    }

    // The advance text-spacing-trim takes from the cluster where it stands on the current line.
    private double TrimOf(in Elem e, in GlyphCluster cl)
    {
        int p = e.Start + cl.TextStart;
        byte t = _tr[p];
        if (t == 0)
        {
            return 0;
        }

        // Outside Chinese, a curly quote set upright in vertical text has no blank half: the fonts have no vertical half-width form for it.
        if (_t[p] is '\u2018' or '\u2019' or '\u201C' or '\u201D' && V(e.Box) is { TextOrientation: TextOrientationKind.Upright } q && CentralBaseline(in q) && !IsChinese(e.Box))
        {
            return 0;
        }

        bool half = p == _trimStartAt && (t & TrClassMask) == TrOpen ? _trimStartHalf : (t & TrCollapsed) != 0;
        return half ? BlankHalf(in e, in cl) : 0;
    }

    private double BlankHalf(in Elem e, in GlyphCluster cl) => cl.Advance >= FullWidthAtLeast * V(e.Box).FontSize * _fit ? cl.Advance / 2 : 0;

    // Called for the first character placed on a line: whether an opening mark there is set flush.
    private void StartTrimLine(int e, int pos)
    {
        _trimStartAt = -1;
        if ((_tr[pos] & TrClassMask) != TrOpen)
        {
            return;
        }

        byte mode = V(_el[e].Box).Ext.SpacingTrim;
        _trimStartAt = pos;
        _trimStartHalf = mode is SpacingTrims.TrimStart or SpacingTrims.TrimBoth or SpacingTrims.TrimAll or SpacingTrims.Auto;
        if (mode == SpacingTrims.SpaceFirst)
        {
            // Full width on the first line and after a forced break.
            int q = pos - 1;
            while (q >= 0 && ((_cf[q] & CfCollapsible) != 0 || IsBidiControl(_t[q])))
            {
                q--;
            }

            _trimStartHalf = q >= 0 && _t[q] != '\n';
        }
    }

    // What a closing mark would give up were the line to end after it, beyond what its neighbour already took.
    private double EndTrimOf(int e, in GlyphCluster cl, double widthWithIt, double avail)
    {
        ref Elem el = ref _el[e];
        int p = el.Start + cl.TextStart;
        byte t = _tr[p];
        if ((t & TrClassMask) != TrClose || (t & TrCollapsed) != 0)
        {
            return 0;
        }

        byte mode = V(el.Box).Ext.SpacingTrim;
        bool trim = mode switch
        {
            SpacingTrims.SpaceAll => false,
            SpacingTrims.TrimBoth or SpacingTrims.Auto => true,
            _ => widthWithIt > avail + Eps, // allow-end: only when it does not otherwise fit
        };
        return trim ? BlankHalf(in el, in cl) : 0;
    }

    // Sets the closing mark that ends the built line flush, when the value asks for it.
    private void TrimLineEnd(double indent, double avail)
    {
        double width = indent;
        for (int i = 0; i < _pn; i++)
        {
            width += _pc[i].W;
        }

        for (int i = _pn - 1; i >= 0; i--)
        {
            ref Piece p = ref _pc[i];
            if (p.Kind is PK.Close or PK.Abs or PK.Br or PK.Dead || (p.Kind == PK.Open && p.W == 0))
            {
                continue;
            }

            if (p.Kind != PK.Text || p.Cb <= p.Ca)
            {
                return;
            }

            ReadOnlySpan<GlyphCluster> cls = _shaped[p.Elem]!.Clusters;
            GlyphCluster cl = cls[(_el[p.Elem].Flags & EF.Rtl) != 0 ? cls.Length - p.Cb : p.Cb - 1];
            double trim = EndTrimOf(p.Elem, in cl, width, avail);
            p.W -= trim;
            p.LsTrim += trim;
            return;
        }
    }
}
