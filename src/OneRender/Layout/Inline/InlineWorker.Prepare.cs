using System.Globalization;
using System.Text;
using OneFont;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class InlineWorker
{
    private const byte OppNone = 0;
    private const byte OppAllowed = 1;
    private const byte OppMandatory = 2;
    private const byte OppAcross = 3; // allowed although the text after the break does not wrap: the box around the boundary does

    // ------------------------------------------------------------------ opportunities

    private static bool IsCjk(char c) =>
        c is >= '\u2E80' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF';

    private static bool IsLetterOrNumber(char c)
    {
        if (char.IsSurrogate(c))
        {
            return true;
        }

        UnicodeCategory k = CharUnicodeInfo.GetUnicodeCategory(c);
        return k is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber
            or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber or UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark;
    }

    // Bidi controls that open an isolate or embedding stay with what follows, and the ones that close it with what came before: a break goes
    // outside them, so an atomic inline inside the isolate (a list marker) is not parted from the edges of its box by a break just inside.
    private static bool OpensBidiScope(char c) => c is >= '\u2066' and <= '\u2068' or >= '\u202A' and <= '\u202B' or '\u202D' or '\u202E';

    private static bool ClosesBidiScope(char c) => c is '\u2069' or '\u202C';

    // Whether the break at pos follows the zero width space of a wbr element (not a space that word-space-transform made of one).
    private bool IsWbrBreak(int pos) => pos > 0 && (_cf[pos - 1] & CfWbr) != 0 && (_t[pos - 1] == '\u200B' || (_cf[pos - 1] & CfCollapsible) != 0);

    // UAX 14 glue (GL) characters, and the combining ones (U+034F, U+180E), that stay attached to the atomic inline beside them (CSS Text 3 section 5.1).
    private static bool NoBreakNeighbour(char c) => c is '\u2060' or '\u200D' or '\uFEFF' or '\u202F' or '\u2007' or '\u2011' or '\u034F' or '\u180E' or '\u0F08' or '\u0F0C' or '\u0F12';

    /// <summary>
    /// Turns the UAX #14 opportunities of the paragraph into the opportunities CSS allows: <c>white-space</c> and
    /// <c>text-wrap-mode</c>, <c>word-break</c>, <c>line-break: anywhere</c>, soft hyphens and the break-spaces rule (CSS Text 3 §5).
    /// Each text element's own style governs the positions after its characters, so <c>white-space: nowrap</c> on an inline box
    /// stops breaks inside it and at its end.
    /// </summary>
    // CSS Text 4 section 6.2: with hyphens: auto the hyphenator for the text's language finds break points inside words; each is marked like a
    // soft hyphen after the character before it, so the hyphen is drawn when a line ends there. A word runs across inline boxes, and boxes
    // that take no text (out-of-flow ones) do not split it.
    private void MarkAutomaticHyphens()
    {
        int rs = -1, re = -1;
        string lang = string.Empty;
        for (int r = 0; r < _rawN; r++)
        {
            ref Elem e = ref _raw[r];
            if (e.Kind != EK.Text || e.Leader || e.Len <= 0)
            {
                continue;
            }

            ref readonly ComputedValues v = ref V(e.Box);
            // CSS Text 4 section 5.2: line-break: anywhere breaks between all letters, and no hyphenation is done.
            if (v.TextWrapMode != TextWrapModeKind.Wrap || v.Hyphens != HyphensKind.Auto || v.LineBreak == LineBreakKind.Anywhere)
            {
                continue;
            }

            if (rs >= 0 && e.Start <= re)
            {
                re = Math.Max(re, e.Start + e.Len);
                continue;
            }

            if (rs >= 0)
            {
                MarkWords(rs, re, lang);
            }

            StyledNode node = _boxes.Make(e.Box).Node;
            lang = node.IsNull ? string.Empty : node.Tree!.LanguageOf(node.Index);
            rs = e.Start;
            re = e.Start + e.Len;
        }

        if (rs >= 0)
        {
            MarkWords(rs, re, lang);
        }
    }

    private void MarkWords(int start, int end, string lang)
    {
        IHyphenator hyphenator = (_fonts as TextFontProvider)?.Hyphenator ?? PatternHyphenator.BuiltIn;
        end = Math.Min(end, _n);
        Span<bool> points = stackalloc bool[PatternHyphenator.MaxWordLength];
        int i = start;
        while (i < end)
        {
            if (!IsWordCharacter(_t[i]))
            {
                i++;
                continue;
            }

            int ws = i;
            bool conditional = false;
            while (i < end && IsWordCharacter(_t[i]))
            {
                conditional |= (_cf[i] & CfShy) != 0 && i + 1 < end && IsWordCharacter(_t[i + 1]);
                i++;
            }

            int len = i - ws;
            if (conditional || len < 2 || len > PatternHyphenator.MaxWordLength)
            {
                continue; // a word with a soft hyphen of its own keeps only that one
            }

            Span<bool> found = points.Slice(0, len);
            found.Clear();
            if (!hyphenator.TryHyphenate(lang, _t.AsSpan(ws, len), found))
            {
                return; // no patterns for this language
            }

            for (int j = 1; j < len; j++)
            {
                if (found[j])
                {
                    _cf[ws + j - 1] |= CfShy;
                }
            }
        }
    }

    private static bool IsWordCharacter(char c) =>
        char.IsLetter(c) || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark;

    private static bool BreaksBetweenAscii(char a, char b) => a switch
    {
        '-' => char.IsAsciiLetter(b) || b is '"' or '#' or '%' or '&' or '\'' or '(' or '*' or '+' or '-' or '<' or '=' or '>' or '@' or '[' or '\\' or '^' or '_' or '`' or '{' or '|' or '~',
        '?' => char.IsAsciiLetterOrDigit(b) || b is '#' or '$' or '%' or '&' or '(' or '*' or '+' or '-' or '<' or '=' or '>' or '@' or '[' or '\\' or '^' or '_' or '`' or '{' or '|' or '~',
        _ => b is '(' or '<' or '[' or '{' && a is '!' or '"' or '#' or '%' or '&' or ')' or '*' or '+' or ',' or '.' or ':' or ';' or '=' or '>' or '\\' or ']' or '|' or '}' or '~',
    };

    private void AdjustOpportunities()
    {
        int n = _n;
        MarkAutomaticHyphens();
        for (int r = 0; r < _rawN; r++)
        {
            ref Elem e = ref _raw[r];
            switch (e.Kind)
            {
                case EK.Text:
                {
                    if (e.Leader)
                    {
                        _opp[e.Start] = OppNone;
                        _opp[Math.Min(n, e.Start + e.Len)] = OppNone;
                        break;
                    }

                    ref readonly ComputedValues v = ref V(e.Box);
                    bool wrap = v.TextWrapMode == TextWrapModeKind.Wrap;
                    int end = e.Start + e.Len;
                    byte[]? phrases = null;
                    if (wrap && v.WordBreak == WordBreakKind.AutoPhrase)
                    {
                        StyledNode pn = _boxes.Make(e.Box).Node;
                        string lang = pn.IsNull ? string.Empty : pn.Tree!.LanguageOf(pn.Index);
                        if (lang.StartsWith("ja", StringComparison.OrdinalIgnoreCase))
                        {
                            phrases = new byte[e.Len + 1];
                            TextSegmentation.FillPhraseStarts(_t.AsSpan(e.Start, e.Len), lang, phrases);
                        }
                    }

                    // Whether the boundary with the next text may be broken at, and whether that text wraps itself: where only one of the two
                    // holds, the boundary is not this element's to decide.
                    int next = end < n ? NextText(r) : -1;
                    int across = next >= 0 && _raw[next].Box != e.Box && (_cf[end - 1] & (CfCollapsible | CfPreserved)) == 0 && _t[end - 1] != '\u200B'
                        ? CommonBox(e.Box, _raw[next].Box)
                        : -1;
                    bool governs = across < 0 ? wrap : V(across).TextWrapMode == TextWrapModeKind.Wrap;
                    bool nextWraps = next < 0 ? wrap : V(_raw[next].Box).TextWrapMode == TextWrapModeKind.Wrap;

                    for (int p = e.Start + 1; p <= end && p <= n; p++)
                    {
                        if (p == end && (governs != wrap || governs && !nextWraps))
                        {
                            if (!governs && _opp[p] == OppAllowed && !IsWbrBreak(p))
                            {
                                _opp[p] = OppNone;
                            }
                            else if (governs)
                            {
                                if (_opp[p] == OppNone && across >= 0 && _gs[p] != 0 && V(across).WordBreak == WordBreakKind.BreakAll
                                    && IsLetterOrNumber(_t[p - 1]) && IsLetterOrNumber(_t[p]))
                                {
                                    _opp[p] = OppAllowed;
                                }

                                if (_opp[p] == OppAllowed && !nextWraps)
                                {
                                    _opp[p] = OppAcross;
                                }
                            }

                            continue;
                        }

                        if (!wrap)
                        {
                            // A wbr element is a break opportunity whatever white-space says: the reference browser wraps at it under
                            // nowrap and pre as well, where a literal U+200B stays put.
                            if (_opp[p] == OppAllowed && !IsWbrBreak(p))
                            {
                                _opp[p] = OppNone;
                            }

                            continue;
                        }

                        byte prev = _cf[p - 1];
                        if ((prev & CfShy) != 0 && v.Hyphens != HyphensKind.None)
                        {
                            _opp[p] = OppAllowed;
                        }

                        if (_t[p - 1] == '-' && p < n && _opp[p] == OppNone && p >= 2 && _t[p] >= '0' && _t[p] <= '9' && char.IsLetterOrDigit(_t[p - 2]))
                        {
                            // UAX #14 LB25 joins a hyphen to the digits after it. The reference browser applies that only where the hyphen
                            // is a sign (after a currency or percent sign, or at the start of a word); after a letter or digit, as in
                            // "INV-2026-0418", it breaks after the hyphen (evidence: docs/layout-conventions.md, hyphen before digits).
                            _opp[p] = OppAllowed;
                        }

                        if (v.WordBreak != WordBreakKind.BreakAll && p < n && _opp[p] != OppMandatory && _t[p - 1] is > ' ' and < '\u007F' && _t[p] is > ' ' and < '\u007F'
                            && !(char.IsAsciiLetterOrDigit(_t[p - 1]) && char.IsAsciiLetterOrDigit(_t[p])) && !(_t[p - 1] == '-' && char.IsAsciiDigit(_t[p]))
                            && (prev & CfShy) == 0 && !IsWbrBreak(p))
                        {
                            // Between two printable ASCII characters the reference browser does not follow UAX #14 but a table of its own,
                            // which keeps paths, URLs, "c++" and "and/or" in one piece (evidence: docs/layout-conventions.md). A hyphen
                            // before a digit is decided above, and word-break: break-all keeps the UAX #14 breaks.
                            _opp[p] = BreaksBetweenAscii(_t[p - 1], _t[p]) ? OppAllowed : OppNone;
                        }

                        if ((prev & CfBreakSpace) != 0 && p < n)
                        {
                            // CSS Text 3 §5.1: break-spaces gives a break after every preserved space, including between two.
                            _opp[p] = OppAllowed;
                        }

                        if (p >= n || _gs[p] == 0)
                        {
                            continue;
                        }

                        char a = _t[p - 1];
                        char b = _t[p];
                        switch (v.WordBreak)
                        {
                            case WordBreakKind.KeepAll:
                                // CSS Text 3 §5.2: no breaks between letters of CJK text, only at spaces and punctuation.
                                if (_opp[p] == OppAllowed && a != '\u3000' && IsCjk(a) && IsCjk(b) && IsLetterOrNumber(a) && IsLetterOrNumber(b))
                                {
                                    _opp[p] = OppNone;
                                    _soft[p] = 1; // CSS Text 3 section 5.2: restored when the line has no other break
                                }

                                break;
                            case WordBreakKind.AutoPhrase:
                                // CSS Text 4 word-break: auto-phrase: in Japanese text a line breaks only at phrase starts. Without a Japanese
                                // language there is no segmentation and the text breaks as normal.
                                if (_opp[p] == OppAllowed && phrases is not null && IsCjk(a) && IsCjk(b) && phrases[p - e.Start] == 0)
                                {
                                    // CSS Text 4 word-phrase-detection: the suppressed break is given back when the line would otherwise overflow.
                                    _opp[p] = OppNone;
                                    _soft[p] = 1;
                                }

                                break;
                            case WordBreakKind.BreakAll:
                                // word-break: break-all makes letters break like ideographs (UAX 14 ID), which may also be followed by a prefix
                                // (PR) or opening (OP) character, unlike an alphabetic letter (LB24, LB30).
                                if (_opp[p] == OppNone && IsLetterOrNumber(a) && (IsLetterOrNumber(b) || b is '$' or '+' or '\\' or '\u00A3' or '\u00A5' or '\u20AC' or '(' or '[' or '{'))
                                {
                                    _opp[p] = OppAllowed;
                                }

                                break;
                            default:
                                break;
                        }

                        if (v.LineBreak == LineBreakKind.Anywhere && _opp[p] == OppNone)
                        {
                            _opp[p] = OppAllowed;
                        }
                    }

                    break;
                }

                case EK.Atomic:
                {
                    // CSS Text 3 section 5.1: a boundary between two characters or atomic inlines is governed by text-wrap-mode of their nearest
                    // common ancestor, so a nowrap box that starts right after normal text does not forbid the break before it.
                    int before = e.Owner, after = e.Owner;
                    for (int q = r - 1; q >= 0; q--)
                    {
                        if (_raw[q].Kind is EK.Text or EK.Atomic)
                        {
                            before = CommonBox(_raw[q].Kind == EK.Text ? _raw[q].Box : _raw[q].Owner, e.Owner);
                            break;
                        }
                    }

                    for (int q = r + 1; q < _rawN; q++)
                    {
                        if (_raw[q].Kind is EK.Text or EK.Atomic)
                        {
                            after = CommonBox(_raw[q].Kind == EK.Text ? _raw[q].Box : _raw[q].Owner, e.Owner);
                            break;
                        }
                    }

                    bool wrap = V(before).TextWrapMode == TextWrapModeKind.Wrap;
                    bool wrapAfter = V(after).TextWrapMode == TextWrapModeKind.Wrap;
                    int p = e.Start;
                    // CSS Text 3 §5.1: a break is allowed before and after an atomic inline, unless a glue or joiner character is adjacent.
                    // CSS Writing Modes 4 §9.1.2: before and after combined text, breaking follows its actual contents, so a letter beside it
                    // stays attached the way two letters would.
                    bool combined = (_boxes.Make(e.Box).Flags & BoxTraits.CombinedText) != 0;
                    if (wrap || wrapAfter)
                    {
                        if (wrap && p > 0 && !NoBreakNeighbour(_t[p - 1]) && !OpensBidiScope(_t[p - 1]))
                        {
                            _opp[p] = combined && (IsLetterOrNumber(_t[p - 1]) && !IsCjk(_t[p - 1]) || IsOpeningPunctuation(_t[p - 1])) ? OppNone : OppAllowed; // UAX 14 LB14: no break after an opening bracket
                        }

                        if (wrapAfter && p + 1 < n && !NoBreakNeighbour(_t[p + 1]) && !ClosesBidiScope(_t[p + 1]))
                        {
                            _opp[p + 1] = combined && (IsLetterOrNumber(_t[p + 1]) && !IsCjk(_t[p + 1]) || IsClosingPunctuation(_t[p + 1])) ? OppNone : OppAllowed; // LB13: no break before a closing bracket
                        }
                    }

                    if (!wrap)
                    {
                        _opp[p] = OppNone;
                    }

                    if (!wrapAfter)
                    {
                        _opp[p + 1] = OppNone;
                    }

                    break;
                }

                case EK.Newline:
                    _opp[e.Start + 1] = OppMandatory;
                    break;
                case EK.Tab:
                    // CSS Text 3 section 5.1: break-spaces gives a break after every preserved space, and a tab is one; UAX #14 alone
                    // forbids the break between two tabs (LB21 keeps a tab, class BA, with what precedes it).
                    if (V(e.Box).WhiteSpaceCollapse == WhiteSpaceCollapseKind.BreakSpaces && V(e.Box).TextWrapMode == TextWrapModeKind.Wrap
                        && e.Start + 1 < n && _opp[e.Start + 1] == OppNone)
                    {
                        _opp[e.Start + 1] = OppAllowed;
                    }

                    break;
                default:
                    break;
            }
        }

        TailorLineBreaks();

        // A break goes outside a bidi isolate or embedding: one just inside it (after its opening control or before its closing one) moves
        // to the other side of the control, so the box the isolate wraps keeps its edges with the content that follows the break.
        for (int p = 1; p < n; p++)
        {
            if (_opp[p] == OppAllowed && OpensBidiScope(_t[p - 1]))
            {
                _opp[p] = OppNone;
                if (_opp[p - 1] == OppNone)
                {
                    _opp[p - 1] = OppAllowed;
                }
            }
        }

        for (int p = n - 1; p >= 1; p--)
        {
            if (_opp[p] == OppAllowed && ClosesBidiScope(_t[p]))
            {
                _opp[p] = OppNone;
                if (_opp[p + 1] == OppNone)
                {
                    _opp[p + 1] = OppAllowed;
                }
            }
        }

        // No break at the very start of the paragraph; the end is always a break.
        _opp[0] = OppNone;
        _opp[n] = OppMandatory;
    }

    // The text that follows the raw element on the same line, with nothing between that decides the break itself; -1 when there is none.
    private int NextText(int r)
    {
        for (int q = r + 1; q < _rawN; q++)
        {
            EK kind = _raw[q].Kind;
            if (kind == EK.Text)
            {
                return q;
            }

            if (kind is EK.Atomic or EK.Newline or EK.Tab)
            {
                break;
            }
        }

        return -1;
    }

    // The nearest box that contains both boxes (the one whose white-space governs a boundary between their contents).
    private int CommonBox(int a, int b)
    {
        int da = 0, db = 0;
        for (int x = a; x >= 0; x = _boxes.ParentOf(x))
        {
            da++;
        }

        for (int x = b; x >= 0; x = _boxes.ParentOf(x))
        {
            db++;
        }

        while (da > db && a >= 0)
        {
            a = _boxes.ParentOf(a);
            da--;
        }

        while (db > da && b >= 0)
        {
            b = _boxes.ParentOf(b);
            db--;
        }

        while (a != b && a >= 0 && b >= 0)
        {
            a = _boxes.ParentOf(a);
            b = _boxes.ParentOf(b);
        }

        return a >= 0 ? a : b;
    }

    private static bool IsOpeningPunctuation(char c) =>
        System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.OpenPunctuation or System.Globalization.UnicodeCategory.InitialQuotePunctuation;

    private static bool IsClosingPunctuation(char c) =>
        System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.ClosePunctuation or System.Globalization.UnicodeCategory.FinalQuotePunctuation;

    // CSS Text 3 section 5.3 line-break: the strictness of Japanese line breaking. The segmenter gives the strict rules (small kana, the
    // prolonged sound mark, iteration marks and the like stay with the character before them); an explicit normal allows a break before the
    // small kana, the prolonged sound mark, the wave dash and the double hyphen, and loose also before iteration marks, centered
    // punctuation, postfixes and hyphens, after prefixes, and between inseparable characters. The wave dash, the double hyphen, the
    // centered punctuation, the postfixes and the prefixes are so only where the writing system is Chinese or Japanese, and the last two
    // only for characters whose East Asian width is ambiguous, full or wide.
    private void TailorLineBreaks()
    {
        for (int r = 0; r < _rawN; r++)
        {
            ref Elem e = ref _raw[r];
            if (e.Kind != EK.Text || e.Leader)
            {
                continue;
            }

            ref readonly ComputedValues v = ref V(e.Box);
            if (v.TextWrapMode == TextWrapModeKind.Wrap && v.LineBreak != LineBreakKind.Anywhere && IsChinese(e.Box))
            {
                AllowChineseQuoteBreaks(e.Start, e.Start + e.Len);
            }

            if (v.TextWrapMode != TextWrapModeKind.Wrap || v.LineBreak is LineBreakKind.Strict or LineBreakKind.Anywhere)
            {
                continue;
            }

            bool loose = v.LineBreak == LineBreakKind.Loose;
            bool chineseOrJapanese = v.LineBreak == LineBreakKind.Auto ? IsChinese(e.Box) : IsChineseOrJapanese(e.Box);
            int end = e.Start + e.Len;
            for (int p = Math.Max(1, e.Start); p < end; p++)
            {
                if (_opp[p] != OppNone || _gs[p] == 0)
                {
                    continue;
                }

                char a = _t[p - 1], b = _t[p];
                if (a is ' ' or '\u200B' or '\u2060' or '\u00A0' || b is '\u200D' or '\u2060')
                {
                    continue;
                }

                bool allow = IsSmallKana(b) || b is '\u30FC' or '\uFF70';
                if (!allow && b is '\u301C' or '\u30A0')
                {
                    // Under auto the reference browser breaks before these two in Chinese text only.
                    allow = chineseOrJapanese;
                }
                if (!allow && loose)
                {
                    allow = b is '\u3005' or '\u303B' or '\u309D' or '\u309E' or '\u30FD' or '\u30FE'
                        || (a == b && a is '\u2025' or '\u2026')
                        || (b is '\u2010' or '\u2013' && (IsCjk(a) && IsLetterOrNumber(a) || v.WordBreak == WordBreakKind.BreakAll && IsLetterOrNumber(a)))
                        || chineseOrJapanese
                        && (b is '\u30FB' or '\uFF1A' or '\uFF1B' or '\uFF65' or '\u203C' or '\u2047' or '\u2048' or '\u2049' or '\uFF01' or '\uFF1F'
                            || b is '\u00B0' or '\u2030' or '\u2032' or '\u2033' or '\u2035' or '\u2103' or '\u2109' or '\uFE6A' or '\uFF05' or '\uFFE0'
                            || a is '\u00B1' or '\u20AC' or '\u2116' or '\uFE69' or '\uFF04' or '\uFFE1' or '\uFFE5' or '\uFFE6');
                }

                if (allow)
                {
                    _opp[p] = OppAllowed;
                }
            }
        }
    }

    // Chinese sets the curly quotation marks full width and writes no space around them, so a line may break before an opening one and
    // after a closing one between ideographs, where UAX #14 (class QU) otherwise holds them to both neighbours.
    private void AllowChineseQuoteBreaks(int start, int end)
    {
        for (int p = Math.Max(1, start); p < end; p++)
        {
            if (_opp[p] == OppNone && _gs[p] != 0
                && ((_t[p] is '\u2018' or '\u201C' && IsCjk(_t[p - 1])) || (_t[p - 1] is '\u2019' or '\u201D' && IsCjk(_t[p]))))
            {
                _opp[p] = OppAllowed;
            }
        }
    }

    private bool IsChinese(int box)
    {
        StyledNode node = _boxes.Make(box).Node;
        return !node.IsNull && node.Tree!.LanguageOf(node.Index).StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    }

    // The writing system a language tag names (CSS Text 3 section 1.4): its script subtag where it has one, else the language's usual one.
    private bool IsChineseOrJapanese(int box)
    {
        StyledNode node = _boxes.Make(box).Node;
        if (node.IsNull)
        {
            return false;
        }

        ReadOnlySpan<char> tag = node.Tree!.LanguageOf(node.Index);
        int dash = tag.IndexOf('-');
        ReadOnlySpan<char> language = dash < 0 ? tag : tag[..dash];
        if (dash >= 0)
        {
            ReadOnlySpan<char> script = tag[(dash + 1)..];
            int next = script.IndexOf('-');
            script = next < 0 ? script : script[..next];
            if (script.Length == 4)
            {
                return IsOneOf(script, "Hans", "Hant", "Hani", "Jpan", "Hira", "Kana", "Hrkt", "Bopo");
            }
        }

        return IsOneOf(language, "zh", "ja", "yue");
    }

    private static bool IsOneOf(ReadOnlySpan<char> value, params ReadOnlySpan<string> names)
    {
        foreach (string name in names)
        {
            if (value.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBidiControl(char c) => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069';

    // A break that UAX #14 puts before a closing bidi control (a PDI or PDF after a space) is also a break after the control: the
    // control belongs to the box that ends there, and the next box may begin right after it, where the line breaker looks for
    // candidates (CSS Writing Modes 3 section 2.4: the controls are only a model of the box structure).
    private void MoveBreaksPastClosers(int n)
    {
        for (int q = 0; q < n; q++)
        {
            if (_opp[q] == OppAllowed && _t[q] is '\u2069' or '\u202C')
            {
                int r = q;
                while (r < n && _t[r] is '\u2069' or '\u202C')
                {
                    r++;
                }

                if (_opp[r] == OppNone)
                {
                    _opp[r] = OppAllowed;
                }
            }
        }
    }

    private static bool IsSmallKana(char c) =>
        c is '\u3041' or '\u3043' or '\u3045' or '\u3047' or '\u3049' or '\u3063' or '\u3083' or '\u3085' or '\u3087' or '\u308E' or '\u3095' or '\u3096'
            or '\u30A1' or '\u30A3' or '\u30A5' or '\u30A7' or '\u30A9' or '\u30C3' or '\u30E3' or '\u30E5' or '\u30E7' or '\u30EE' or '\u30F5' or '\u30F6'
            or >= '\u31F0' and <= '\u31FF' or >= '\uFF67' and <= '\uFF6F';

    // ------------------------------------------------------------------ elements: bidi, split, shape

    private static readonly LineBreakOptions DictionaryBreaks = new() { Dictionary = true };
    private static readonly LineBreakOptions PlainBreaks = new() { Dictionary = false };

    private void Prepare()
    {
        int n = _n;
        ReadOnlySpan<char> text = _t.AsSpan(0, n);
        ref readonly ComputedValues cv = ref _container.Values;
        bool rtl = cv.Direction == DirectionKind.Rtl;
        if (n > 0)
        {
            // Thai, Lao, Khmer and Burmese break between dictionary words, as the reference browser does.
            // word-break: manual (CSS Text 4) turns the dictionary off.
            TextSegmentation.FillLineBreakOpportunities(text, _opp.AsSpan(0, n + 1), cv.WordBreak == WordBreakKind.Manual ? PlainBreaks : DictionaryBreaks);
            _soft.AsSpan(0, n + 1).Clear();
            TextSegmentation.FillGraphemeStarts(text, _gs.AsSpan(0, n + 1));
        }
        else
        {
            _opp[0] = OppMandatory;
            _gs[0] = 1;
        }

        AdjustOpportunities();
        ComputeAutospace(n);
        ComputeSpacingTrim(n);
        MoveBreaksPastClosers(n);
        if (_hasMarkerEnd)
        {
            // CSS Lists 3 section 3.1: an inside marker stays with the first content of its item, so no break follows it (nor the
            // bidi controls that close it).
            for (int i = 0; i < n; i++)
            {
                if ((_cf[i] & CfMarkerEnd) == 0)
                {
                    continue;
                }

                int j = i + 1;
                _opp[j] = _opp[j] == OppAllowed ? OppNone : _opp[j];
                while (j < n && IsBidiControl(_t[j]))
                {
                    j++;
                    _opp[j] = _opp[j] == OppAllowed ? OppNone : _opp[j];
                }
            }
        }

        TextDirection dir = cv.UnicodeBidi == UnicodeBidiKind.Plaintext ? TextDirection.Auto : rtl ? TextDirection.RightToLeft : TextDirection.LeftToRight;
        _paraLevel = rtl ? 1 : 0;
        if (n > 0)
        {
            if (!rtl && dir == TextDirection.LeftToRight && IsPlainLeftToRight(text))
            {
                // UAX #9: with a left-to-right base and no right-to-left character or direction control, every rule resolves to level 0.
                // Skipping the algorithm keeps the common case cheap.
                _lv.AsSpan(0, n).Clear();
                _paraLevel = 0;
            }
            else if (dir == TextDirection.Auto)
            {
                // unicode-bidi: plaintext resolves each paragraph by its own first strong character, and a segment break ends a
                // paragraph (UAX #9 P1, CSS Writing Modes 4 §2.4), so the lines a <br> or a preserved newline separates differ.
                int from = 0;
                bool first = true;
                if (_paraRtl.Length < n)
                {
                    Array.Resize(ref _paraRtl, Math.Max(n, _paraRtl.Length * 2));
                }

                while (from < n)
                {
                    int to = from;
                    while (to < n && text[to] != '\n')
                    {
                        to++;
                    }

                    int end = to < n ? to + 1 : to;
                    TextShaping.GetBidiLevels(text.Slice(from, end - from), dir, _lv.AsSpan(from, end - from), out int level);
                    if (first)
                    {
                        _paraLevel = level;
                        first = false;
                    }

                    _paraRtl.AsSpan(from, end - from).Fill((level & 1) != 0);
                    from = end;
                }
            }
            else
            {
                // A forced line break (<br>, a preserved newline) ends a bidi paragraph, so the text after it starts afresh at the
                // base direction (UAX #9 rule P1: a paragraph separator closes the paragraph; CSS Writing Modes 3 section 2.4).
                int from = 0;
                bool first = true;
                bool overrideContainer = cv.UnicodeBidi is UnicodeBidiKind.BidiOverride or UnicodeBidiKind.IsolateOverride;
                int overrideLevel = -1;
                while (from < n)
                {
                    // The end-of-text newline closes the last paragraph anyway: leave it to the one resolution so it keeps the level of its run.
                    int nl = text.Slice(from, n - 1 - from).IndexOf('\n');
                    int to = nl < 0 ? n : from + nl + 1;
                    TextShaping.GetBidiLevels(text.Slice(from, to - from), dir, _lv.AsSpan(from, to - from), out int level);
                    if (first)
                    {
                        _paraLevel = level;
                        first = false;
                        if (overrideContainer && n > 1)
                        {
                            overrideLevel = _lv[1];
                        }
                    }
                    else if (overrideContainer && overrideLevel >= 0)
                    {
                        // CSS Writing Modes 3 section 2.4: the override covers every line of the container, but the one directional
                        // override character at its start ends with the first paragraph (UAX #9 rule P1), so the lines after a forced
                        // break take the level the override gave the first.
                        for (int q = from; q < to; q++)
                        {
                            if (!IsBidiControl(text[q]))
                            {
                                _lv[q] = (byte)overrideLevel;
                            }
                        }
                    }

                    // The break itself is not drawn: it stays with the text before it, so the box it ends keeps one level across the line.
                    if (nl > 0)
                    {
                        _lv[to - 1] = _lv[to - 2];
                    }

                    from = to;
                }
            }
        }

        BuildElements();
    }

    /// <summary>True when UAX #9 resolves every character to level 0 under a left-to-right base: nothing at U+0590 or above except the object replacement character (neutral).</summary>
    // True when the text holds nothing of bidi class R, AL or AN and no explicit direction formatting character, so that with a
    // left-to-right base every level is 0 (UAX #9 rules W7 and I1). The ranges are the right-to-left blocks of DerivedBidiClass.txt:
    // Latin text with typographic punctuation, symbols or CJK stays on the fast path.
    internal static bool IsPlainLeftToRight(ReadOnlySpan<char> text)
    {
        // Not IndexOfAnyExceptInRange: its precompiled code for char boxes its bounds on every call, until the runtime has compiled it again
        // (and for good with tiered compilation off), so a warm page would allocate with each change of its text.
        if (Ascii.IsValid(text))
        {
            return true;
        }

        foreach (char c in text)
        {
            if (c >= '\u0590' && (c <= '\u08FF'
                || c is '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')
                || c is '\uD802' or '\uD803' or '\uD83A' or '\uD83B'
                || c is (>= '\uFB1D' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFE')))
            {
                return false;
            }
        }

        return true;
    }

    private byte LevelAt(int p) => p >= 0 && p < _n ? _lv[p] : (byte)_paraLevel;

    private void AddElem(in Elem e, ShapedText? shaped)
    {
        if (_elN == _el.Length)
        {
            int size = _el.Length * 2;
            Array.Resize(ref _el, size);
            Array.Resize(ref _shaped, size);
        }

        _el[_elN] = e;
        _shaped[_elN] = shaped;
        _elN++;
    }

    private void BuildElements()
    {
        PlaceAutospaceInBidi();
        for (int r = 0; r < _rawN; r++)
        {
            if ((r & 255) == 0)
            {
                _ct.ThrowIfCancellationRequested();
            }

            Elem e = _raw[r];
            switch (e.Kind)
            {
                case EK.Text:
                    BuildText(in e);
                    break;
                case EK.Open or EK.Close:
                {
                    // A start edge takes the level of the content after it and an end edge the level of the content before it, so a
                    // box's edges stay next to its content when the line is reordered.
                    int p = e.Start;
                    e.Level = e.Kind == EK.Open ? LevelAt(p) : LevelAt(p - 1);
                    e.Flags |= (e.Level & 1) != 0 ? EF.Rtl : EF.None;
                    AddElem(in e, null);
                    break;
                }

                case EK.Atomic:
                    e.Level = _lv[e.Start];
                    e.Flags |= (e.Level & 1) != 0 ? EF.Rtl : EF.None;
                    PrepareAtomic(ref e);
                    AddElem(in e, null);
                    break;
                case EK.Float:
                    e.Level = LevelAt(e.Start);
                    AddElem(in e, null);
                    break;
                case EK.Tab:
                {
                    ref readonly ComputedValues v = ref V(e.Box);
                    e.Level = (byte)_paraLevel;
                    e.Ls = v.LetterSpacing.Kind == LengthKind.Px ? v.LetterSpacing.Value : v.LetterSpacing.Kind == LengthKind.Percent ? v.LetterSpacing.Value / 100 * v.FontSize : 0; // CSS Text 4 §8.2: a percentage is of the font size
                    e.Ws = v.WordSpacing.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? v.WordSpacing.Resolve(v.FontSize) : 0;
                    // CSS Text 3 section 7.3: the unit of a tab stop is the space of the block container, with its spacing, whatever inline box
                    // the tab is in.
                    ref readonly ComputedValues bv = ref _container.Values;
                    e.W2 = _fonts.GetMetrics(in bv).ZeroAdvance * 0.5; // the shortest a tab may be (0.5ch)
                    Length ts = v.TabSize;
                    if (ts.Kind == LengthKind.Px)
                    {
                        e.W = Math.Max(0, ts.Value);
                    }
                    else
                    {
                        // A number is a multiple of the advance of a space, plus the spacing it carries.
                        double ls = bv.LetterSpacing.Kind == LengthKind.Px ? bv.LetterSpacing.Value : bv.LetterSpacing.Kind == LengthKind.Percent ? bv.LetterSpacing.Value / 100 * bv.FontSize : 0;
                        double ws = bv.WordSpacing.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? bv.WordSpacing.Resolve(bv.FontSize) : 0;
                        e.W = Math.Max(0, ts.Value) * (_fonts.Shape(" ", in bv).Width + ls + ws);
                    }

                    AddElem(in e, null);
                    break;
                }

                default:
                    e.Level = _lv[e.Start];
                    e.Flags |= (e.Level & 1) != 0 ? EF.Rtl : EF.None;
                    AddElem(in e, null);
                    break;
            }
        }

        ComputeTails(0);
        ApplyOutsideMarkers();
    }

    // CSS Lists 3 section 3.1: an outside marker sits before the start of the list item's first line, so its box takes no room there:
    // the start edge gets a negative width that cancels the marker's own content and end edge.
    private void ApplyOutsideMarkers()
    {
        for (int i = 0; i < _elN; i++)
        {
            if (_el[i].Kind == EK.Atomic && _el[i].OutMarker)
            {
                // An atomic marker (display: grid and the like) is drawn against the start edge and leaves the line as it found it.
                _el[i].Dx = -_el[i].W - IndentFor(in _container.Values, true, true, Edge(_container.Values.TextIndent, _layout ? _availW : 0));
                _el[i].W = 0;
                continue;
            }

            if (_el[i].Kind != EK.Open || !_el[i].OutMarker)
            {
                continue;
            }

            // The marker sits against the list item's start edge, not at the indented start of its first line (CSS Lists 3 section 3.1), so
            // the indent is taken back before the marker and given again after it.
            double indent = IndentFor(in _container.Values, true, true, Edge(_container.Values.TextIndent, _layout ? _availW : 0));
            double sum = 0;
            for (int j = i + 1; j < _elN; j++)
            {
                ref Elem e = ref _el[j];
                if (e.Kind == EK.Text && _shaped[j] is { } st)
                {
                    sum += TextWidth(j, 0, st.Clusters.Length, out _);
                }
                else if (e.Kind == EK.Tab)
                {
                    sum += TabAdvance(in e, sum); // stops count from the marker's own start
                }
                else if (e.Kind is EK.Open or EK.Close or EK.Atomic)
                {
                    sum += e.W;
                    if (e.Kind == EK.Close && e.Box == _el[i].Box)
                    {
                        e.W += indent;
                        break;
                    }
                }
            }

            _el[i].W = -sum - indent;
        }
    }

    // The nearest box, from the text's own up to the line's container, that is raised or lowered by vertical-align; text on a different
    // baseline shift is shaped apart (CSS Text 3 section 4.4).
    private int AlignKey(int box)
    {
        int container = _container.Index;
        for (int guard = 0; box >= 0 && box != container && guard < 256; guard++)
        {
            Box b = _boxes.Make(box);
            if (b.Values.VerticalAlign != VerticalAlignKind.Baseline || b.Values.VerticalAlignOffset.Value != 0)
            {
                return box;
            }

            box = b.Parent.Index;
        }

        return -1;
    }

    private static bool SameShaping(in ComputedValues a, in ComputedValues b) =>
        a.FontSize == b.FontSize && a.FontWeight == b.FontWeight && a.FontStyle == b.FontStyle && a.ObliqueAngle == b.ObliqueAngle && a.FontStretch == b.FontStretch
        && a.FontOpticalSizingNone == b.FontOpticalSizingNone && a.FontSynthesisOff == b.FontSynthesisOff && a.FontKerningNone == b.FontKerningNone && Equals(a.FontVariationSettings, b.FontVariationSettings) && Equals(a.Ext.Features, b.Ext.Features) && TextFontProvider.Spaced(in a) == TextFontProvider.Spaced(in b) && string.Equals(a.Ext.LanguageOverride, b.Ext.LanguageOverride, StringComparison.Ordinal) && a.Ext.FontSizeAdjust.Equals(b.Ext.FontSizeAdjust) && a.Ext.FontSizeAdjustMetric == b.Ext.FontSizeAdjustMetric && a.Ext.NoPositionSynthesis == b.Ext.NoPositionSynthesis
        && (ReferenceEquals(a.FontFamily, b.FontFamily) || (a.FontFamily is not null && a.FontFamily.Equals(b.FontFamily)));

    private bool HasEdge(EK kind, int box, int from, int to)
    {
        for (int k = from; k < to; k++)
        {
            if (_el[k].Kind == kind && _el[k].Box == box)
            {
                return true;
            }
        }

        return false;
    }

    // The margin, border and padding that lie between the letters of text elements `p` and `e` on the line (CSS Text 3 section 4.4: shaping is
    // broken there). Logical order is not enough once the text runs against its boxes: an ltr box around Arabic has its right padding between
    // two letters that follow each other leftwards, though that is the box's end edge, and its start edge, at the other side of the
    // text, is not between them at all. A box running the way the text does has its edges between the letters when they are between the
    // elements; a box running against it when it wraps just one of the texts and the edge on the side facing the other text, or lies wholly between.
    private double FacingEdges(int p, int e)
    {
        if (e == p + 1)
        {
            return 0;
        }

        bool rtlText = (_el[e].Flags & EF.Rtl) != 0;
        double sum = 0;
        for (int k = p + 1; k < e; k++)
        {
            ref Elem x = ref _el[k];
            double edge = Math.Abs(x.W) + Math.Abs(x.Outer);
            if ((V(x.Box).Direction == DirectionKind.Rtl) == rtlText || HasEdge(x.Kind == EK.Open ? EK.Close : EK.Open, x.Box, p + 1, e))
            {
                sum += edge;
            }
        }

        int limit = 32; // bounds the look past the texts for deeply nested boxes
        for (int k = p - 1; k >= 0 && limit-- > 0 && _el[k].Kind is EK.Open or EK.Close; k--)
        {
            ref Elem x = ref _el[k];
            if (x.Kind == EK.Open && (V(x.Box).Direction == DirectionKind.Rtl) != rtlText && HasEdge(EK.Close, x.Box, p + 1, e))
            {
                sum += Math.Abs(x.W) + Math.Abs(x.Outer);
            }
        }

        limit = 32;
        for (int k = e + 1; k < _elN && limit-- > 0 && _el[k].Kind is EK.Open or EK.Close; k++)
        {
            ref Elem x = ref _el[k];
            if (x.Kind == EK.Close && (V(x.Box).Direction == DirectionKind.Rtl) != rtlText && HasEdge(EK.Open, x.Box, p + 1, e))
            {
                sum += Math.Abs(x.W) + Math.Abs(x.Outer);
            }
        }

        return sum;
    }

    // CSS Text 3 section 4.4 / CSS Fonts 4 section 6.4: text in adjacent inline boxes that use the same font XX
    private void ComputeTails(int from)
    {
        Span<char> pair = stackalloc char[40];
        for (int i = Math.Max(0, from); i < _elN; i++)
        {
            _el[i].Tail = 0;
        }

        List<int>? zwjBefore = null, zwjAfter = null; // texts that take a joiner before / after them
        List<(int Elem, int Chars, int Other)>? joinBefore = null, joinAfter = null; // (element, characters of the neighbour before / after it that shape with it)
        int prev = -1;
        double between = 0; // margin, border and padding between the two texts: shaping is broken there (CSS Text 3 section 4.4)
        for (int i = Math.Max(0, from); i < _elN; i++)
        {
            ref Elem e = ref _el[i];
            if (e.Kind is EK.Open or EK.Close)
            {
                between += Math.Abs(e.W) + Math.Abs(e.Outer);
                continue;
            }

            if (e.Kind == EK.Float)
            {
                continue; // a float or absolutely positioned box is out of the line: the texts on both sides still shape as one
            }

            if (e.Kind == EK.Text && e.Len > 0 && !e.Leader)
            {
                if (prev >= 0)
                {
                    ref Elem p = ref _el[prev];
                    if (((p.Flags ^ e.Flags) & EF.Rtl) == 0)
                    {
                        between = FacingEdges(prev, i);
                    }

                    if (between == 0 && p.Start + p.Len == e.Start && (_opp[e.Start] == OppNone || _t[e.Start - 1] == ' ') && e.Box != p.Box && ((p.Flags ^ e.Flags) & EF.Rtl) == 0)
                    {
                        ref readonly ComputedValues pv = ref V(p.Box);
                        ref readonly ComputedValues ev = ref V(e.Box);
                        if (!(SameShaping(in pv, in ev) && AlignKey(e.Box) == AlignKey(p.Box)))
                        {
                            // A style change that keeps the font apart still keeps cursive text joined (CSS Text 3 section 4.4): each side is shaped
                            // with a zero width joiner where the other begins, which is what the specification's own examples write out.
                            if (IsCursiveLetter(_t[e.Start - 1]) && IsCursiveLetter(_t[e.Start]))
                            {
                                (zwjAfter ??= []).Add(prev);
                                (zwjBefore ??= []).Add(i);
                            }
                        }
                        else
                        {
                            int a = e.Start - 1;
                            while (a > p.Start && _gs[a] == 0)
                            {
                                a--;
                            }

                            int b = e.Start + 1;
                            while (b < e.Start + e.Len && _gs[b] == 0)
                            {
                                b++;
                            }

                            int la = e.Start - a, lb = b - e.Start;
                            if (la + lb <= pair.Length)
                            {
                                _t.AsSpan(a, la).CopyTo(pair);
                                _t.AsSpan(e.Start, lb).CopyTo(pair[la..]);
                                bool rtl = (e.Flags & EF.Rtl) != 0;
                                ShapedText joinedRun = _fonts.Shape(pair[..(la + lb)], in pv, rtl);
                                ShapedText partA = _fonts.Shape(_t.AsSpan(a, la), in pv, rtl);
                                ShapedText partB = _fonts.Shape(_t.AsSpan(e.Start, lb), in pv, rtl);
                                if (ChangesForms(joinedRun, rtl ? partB : partA, rtl ? partA : partB))
                                {
                                    // CSS Text 3 section 4.4: shaping is not broken at a boundary with no styling change, so the letters on each side
                                    // take the joining or contextual form the other side gives them; each piece is then laid out apart.
                                    (joinAfter ??= []).Add((prev, lb, i));
                                    (joinBefore ??= []).Add((i, la, prev));
                                    prev = i;
                                    between = 0;
                                    continue;
                                }

                                double joined = joinedRun.Width;
                                double apart = partA.Width + partB.Width;
                                double d = joined - apart;
                                if (Math.Abs(d) > 1e-4 && Math.Abs(d) < pv.FontSize)
                                {
                                    p.Tail = d;
                                }
                            }
                        }
                    }
                }

                prev = i;
                between = 0;
            }
            else
            {
                prev = -1;
                between = 0;
            }
        }

        if (joinBefore is not null || joinAfter is not null)
        {
            ReshapeJoined(joinBefore ?? [], joinAfter ?? []);
        }

        if (zwjBefore is not null || zwjAfter is not null)
        {
            ReshapeWithJoiners(zwjBefore, zwjAfter, joinBefore, joinAfter);
        }
    }

    // Shapes a text with a joiner at the edges that meet a cursive neighbour of another style and keeps the part for its own characters.
    private void ReshapeWithJoiners(List<int>? before, List<int>? after, List<(int Elem, int Chars, int Other)>? chainBefore, List<(int Elem, int Chars, int Other)>? chainAfter)
    {
        var seen = new HashSet<int>();
        for (int pass = 0; pass < 2; pass++)
        {
            List<int>? list = pass == 0 ? before : after;
            if (list is null)
            {
                continue;
            }

            foreach (int idx in list)
            {
                if (!seen.Add(idx))
                {
                    continue;
                }

                ref Elem e = ref _el[idx];
                bool inChain = false;
                for (int pass2 = 0; pass2 < 2; pass2++)
                {
                    List<(int Elem, int Chars, int Other)>? chain = pass2 == 0 ? chainBefore : chainAfter;
                    if (chain is null)
                    {
                        continue;
                    }

                    foreach ((int i, int _, int _) in chain)
                    {
                        inChain |= i == idx;
                    }
                }

                if (inChain || _shaped[idx] is null || e.Len == 0 || e.Len > 4096)
                {
                    continue;
                }

                bool rtl = (e.Flags & EF.Rtl) != 0;
                bool joinBefore = before is not null && before.Contains(idx), joinAfter = after is not null && after.Contains(idx);
                // Logical order: the joiner goes before the first character of the text and after its last one.
                int pre = joinBefore ? 1 : 0;
                var buf = new char[e.Len + pre + (joinAfter ? 1 : 0)];
                if (joinBefore)
                {
                    buf[0] = '\u200D';
                }

                _t.AsSpan(e.Start, e.Len).CopyTo(buf.AsSpan(pre));
                if (joinAfter)
                {
                    buf[^1] = '\u200D';
                }

                ref readonly ComputedValues v = ref V(e.Box);
                ShapedText whole = ShapeIn(buf, in v, rtl, e.Box);
                if (whole.Slice(pre, pre + e.Len, _t.AsSpan(e.Start, e.Len), allowJoiners: true) is { } piece)
                {
                    _shaped[idx] = piece;
                }
            }
        }
    }

    // Whether shaping two texts together gives other glyphs than shaping them apart (display order: first, then second).
    private static bool ChangesForms(ShapedText joined, ShapedText first, ShapedText second)
    {
        ReadOnlySpan<int> j = joined.GlyphIds, x = first.GlyphIds, y = second.GlyphIds;
        if (j.Length != x.Length + y.Length)
        {
            return false; // ligatures and other many-to-one changes keep the width correction below
        }

        for (int i = 0; i < x.Length; i++)
        {
            if (j[i] != x[i])
            {
                return true;
            }
        }

        for (int i = 0; i < y.Length; i++)
        {
            if (j[x.Length + i] != y[i])
            {
                return true;
            }
        }

        // Cursive attachment raises or lowers a glyph to meet its neighbour without changing which glyph it is (dots and marks follow).
        ReadOnlySpan<float> jy = joined.Y, xy = first.Y, yy = second.Y;
        for (int i = 0; i < x.Length; i++)
        {
            if (Math.Abs(jy[i] - xy[i]) > 1e-3f)
            {
                return true;
            }
        }

        for (int i = 0; i < y.Length; i++)
        {
            if (Math.Abs(jy[x.Length + i] - yy[i]) > 1e-3f)
            {
                return true;
            }
        }

        return false;
    }

    // Shapes each text of a joined group with the rest of its chain of joined texts around it (cursive attachment runs along the whole word)
    // and keeps its own part of the result.
    private void ReshapeJoined(List<(int Elem, int Chars, int Other)> before, List<(int Elem, int Chars, int Other)> after)
    {
        foreach ((int idx, int _, int _) in before)
        {
            ReshapeOne(idx, before, after);
        }

        foreach ((int idx, int _, int _) in after)
        {
            ReshapeOne(idx, before, after);
        }
    }

    private void ReshapeOne(int idx, List<(int Elem, int Chars, int Other)> before, List<(int Elem, int Chars, int Other)> after)
    {
        ref Elem e = ref _el[idx];
        if (_shaped[idx] is null || e.Len == 0 || e.Len > 4096)
        {
            return;
        }

        int first = idx, last = idx;
        for (int guard = 0; guard < 32; guard++)
        {
            int f = -1;
            foreach ((int i, int _, int other) in before)
            {
                if (i == first)
                {
                    f = other;
                }
            }

            if (f < 0 || _el[idx].Start - _el[f].Start > 512)
            {
                break;
            }

            first = f;
        }

        for (int guard = 0; guard < 32; guard++)
        {
            int l = -1;
            foreach ((int i, int _, int other) in after)
            {
                if (i == last)
                {
                    l = other;
                }
            }

            if (l < 0 || _el[l].Start + _el[l].Len - e.Start > 512)
            {
                break;
            }

            last = l;
        }

        int start = _el[first].Start, end = _el[last].Start + _el[last].Len;
        int b = e.Start - start;
        ref readonly ComputedValues v = ref V(e.Box);
        bool rtl = (e.Flags & EF.Rtl) != 0;
        ShapedText whole = ShapeIn(_t.AsSpan(start, end - start), in v, rtl, e.Box);
        if (whole.Slice(b, b + e.Len, _t.AsSpan(e.Start, e.Len)) is { } piece)
        {
            _shaped[idx] = piece;
        }
    }

    // Shapes a piece of the text of a box with the language of the box's element, so the font's language-specific forms (OpenType locl and
    // the language systems of GSUB and GPOS) follow the lang attribute.
    private ShapedText ShapeIn(ReadOnlySpan<char> text, in ComputedValues v, bool rtl, int box)
    {
        if (_fonts is not Text.TextFontProvider provider)
        {
            return _fonts.Shape(text, in v, rtl);
        }

        StyledNode n = _boxes.Make(box).Node;
        provider.ContentLanguage = n.IsNull ? null : n.Tree!.LanguageOf(n.Index);
        try
        {
            return provider.Shape(text, in v, rtl);
        }
        finally
        {
            provider.ContentLanguage = null;
        }
    }

    // The flags and spacing of the text of one box, which come from its style.
    private static void TextStyleFlags(in ComputedValues v, out EF baseFlags, out double ls, out double ws)
    {
        baseFlags = EF.None;
        if (v.TextWrapMode == TextWrapModeKind.Wrap)
        {
            baseFlags |= EF.Wrap;
            // CSS Text 3 §5.5: break-word and anywhere allow a break inside a word when nothing else on the line fits; word-break:
            // break-word is the same. Only anywhere (and break-word) changes the min-content size.
            if (v.OverflowWrap != OverflowWrapKind.Normal || v.WordBreak == WordBreakKind.BreakWord)
            {
                baseFlags |= EF.Emergency;
            }

            if (v.OverflowWrap == OverflowWrapKind.Anywhere || v.WordBreak == WordBreakKind.BreakWord)
            {
                baseFlags |= EF.EmergencyMeasure;
            }
        }

        ls = v.LetterSpacing.Kind == LengthKind.Px ? v.LetterSpacing.Value : v.LetterSpacing.Kind == LengthKind.Percent ? v.LetterSpacing.Value / 100 * v.FontSize : 0;
        ws = 0;
        if (v.WordSpacing.Kind == LengthKind.Px)
        {
            ws = v.WordSpacing.Value;
        }
        else if (v.WordSpacing.Kind is LengthKind.Percent or LengthKind.Calc)
        {
            // CSS Text 3 section 8.2 (word-spacing): a percentage is of the font size, like letter-spacing's; it stays a percentage
            // through inheritance, so each box resolves it against its own font.
            ws = v.WordSpacing.Resolve(v.FontSize);
        }
    }

    private void BuildText(in Elem raw)
    {
        ref readonly ComputedValues v = ref V(raw.Box);
        TextStyleFlags(in v, out EF baseFlags, out double ls, out double ws);
        int pos = raw.Start;
        int end = raw.Start + raw.Len;
        while (pos < end)
        {
            byte lvl = _lv[pos];
            int runEnd = pos + 1;
            int limit = Math.Min(end, pos + MaxChunk);
            while (runEnd < limit && _lv[runEnd] == lvl)
            {
                runEnd++;
            }

            if (runEnd == pos + MaxChunk && runEnd < end && _lv[runEnd] == lvl)
            {
                // Cut a long run at a break opportunity if one is near, otherwise at a grapheme boundary; each piece is shaped alone, so
                // shaping cost is linear and every piece fits the shaped-run cache.
                // The cut is chosen by the text around it, not by the distance from the start of the run: after an edit the cuts beyond it
                // fall at the same words again, so their shaped runs are found in the cache instead of being shaped over.
                int cut = AnchoredCut(pos, runEnd);
                int low = Math.Max(pos + 1, runEnd - 256);
                for (int q = runEnd; cut < 0 && q >= low; q--)
                {
                    if (_opp[q] != OppNone && _gs[q] != 0)
                    {
                        cut = q;
                        break;
                    }
                }

                if (cut < 0)
                {
                    for (int q = runEnd; q > pos; q--)
                    {
                        if (_gs[q] != 0)
                        {
                            cut = q;
                            break;
                        }
                    }
                }

                if (cut > pos)
                {
                    runEnd = cut;
                }
            }

            Elem e = raw;
            e.Start = pos;
            e.Len = runEnd - pos;
            e.Level = lvl;
            e.Ls = ls;
            e.Ws = ws;
            bool rtl = (lvl & 1) != 0;
            e.Flags = baseFlags | (rtl ? EF.Rtl : EF.None);
            ShapedText st = ShapeIn(_t.AsSpan(pos, runEnd - pos), in v, rtl, e.Box);
            if ((_container.Flags & BoxTraits.CombinedText) != 0 && st.Width > v.FontSize && pos == raw.Start && runEnd == end)
            {
                st = ShapeNarrow(_t.AsSpan(pos, runEnd - pos), in v, rtl, e.Box) ?? st;
            }

            AddElem(in e, st);
            pos = runEnd;
        }
    }

    // CSS Writing Modes 4 §9.1.3: combined text wider than its one-em cell is first set with the font's half, third or quarter width forms,
    // by the number of characters; what is still too wide is squeezed when painted.
    private ShapedText? ShapeNarrow(ReadOnlySpan<char> text, in ComputedValues v, bool rtl, int box)
    {
        int characters = 0;
        for (int at = 0; at < text.Length && characters < 4; characters++)
        {
            at += StringInfo.GetNextTextElementLength(text[at..]);
        }

        string? feature = characters switch { 2 => "\"hwid\"", 3 => "\"twid\"", 4 => "\"qwid\"", _ => null };
        if (feature is null)
        {
            return null;
        }

        ComputedValues narrow = v;
        FontFeatureSet set = narrow.Ext.Features ?? FontFeatureSet.Empty;
        narrow.Ext.Features = set.With(FontFeatureSet.Settings, set.Get(FontFeatureSet.Settings) is { } own ? own + ", " + feature : feature);
        return ShapeIn(text, in narrow, rtl, box);
    }

    // The first break opportunity (or, where white space is preserved and nothing breaks, the first place after a space) in the second half of
    // a long run's next chunk whose preceding eight characters hash to a multiple of 16
    // (about one in sixteen opportunities); -1 when there is none, and the caller falls back to cutting by distance.
    private int AnchoredCut(int pos, int runEnd)
    {
        for (int q = pos + (MaxChunk / 2); q <= runEnd; q++)
        {
            if (_gs[q] == 0 || (_opp[q] == OppNone && _t[q - 1] != ' '))
            {
                continue;
            }

            uint h = 0;
            for (int k = 1; k <= 8; k++)
            {
                h = (h * 131) + _t[q - k];
            }

            if ((h & 15) == 0)
            {
                return q;
            }
        }

        return -1;
    }

    private void PrepareAtomic(ref Elem e)
    {
        if (_boxes.Make(e.Box).Kind == BoxKind.Marker)
        {
            // The bullet and the gap after it, sized from the font like the outside marker's box (see the painter).
            ref readonly ComputedValues mv = ref V(e.Box);
            // Chrome 156, measured at 10 to 48 px in Liberation Sans (inside disc, circle and square give 14, 17, 19, 22, 27, 32, 43, 63 px at
            // 10, 12, 14, 16, 20, 24, 32, 48 px): the bullet is a third of the ascent rounded, and the gap after it is the font size plus 1.
            if (!mv.ListStyleTypeIsString && CounterStyles.IsDisclosure(mv.ListStyleType) && _boxes.Styled.AuthorCounterStyles?.Map.ContainsKey(mv.ListStyleType) != true)
            {
                // A disclosure triangle, measured in Chrome 156 from 16 to 128 px: the text after it starts 1.02 to 1.06 em from the start edge.
                e.W = e.W2 = OneRender.Painting.Painter.DisclosureInsideAdvance(mv.FontSize);
                e.H = 0;
                e.Base = 0;
                e.Frag = -1;
                return;
            }

            double ascent = _fonts.GetMetrics(in mv).Ascent;
            e.W = e.W2 = Math.Max(1.0, Math.Round(ascent / 3, MidpointRounding.AwayFromZero)) + mv.FontSize + 1;
            e.H = 0;
            e.Base = 0;
            e.Frag = -1;
            return;
        }

        if (!_layout)
        {
            if (_host is null)
            {
                return;
            }

            Box mb = _boxes.Make(e.Box);
            _host.GetAtomicContribution(mb, out double min, out double max);
            e.W = min;
            e.W2 = max;
            if ((mb.Flags & BoxTraits.RubyColumn) != 0)
            {
                RubyOverhang(in e, mb, max, out double ohl, out double ohr);
                e.W -= ohl + ohr;
                e.W2 -= ohl + ohr;
            }

            return;
        }

        e.Frag = -1;
        if (_host is null)
        {
            return;
        }

        Box b = _boxes.Make(e.Box);
        int absBefore = _host.AbsoluteCount;
        Fragment f = _host.LayoutAtomic(b, _parent, _availW, out Insets m);
        if (f.IsNull)
        {
            return;
        }

        if (_host.AbsoluteCount > absBefore)
        {
            int cbBox = (b.Flags & BoxTraits.RubyColumn) != 0 ? _boxes.RubyPositionedContainerOf(b.Index) : -1;
            if (cbBox < 0)
            {
                cbBox = PositionedInlineAncestor(e.Box);
            }

            if (cbBox >= 0)
            {
                _host.SetAbsoluteContainingBox(absBefore, cbBox, f.Index);
            }
        }

        Rect bb = f.BorderBox;
        e.Frag = f.Index;
        // An atomic inline's margins are its own: auto is zero, and a specified width never turns the right margin into the
        // leftover space the way it does for a block (CSS2 §10.3.9).
        ref readonly ComputedValues bv = ref b.Values;
        m = new Insets(Edge(bv.MarginTop, _availW), Edge(bv.MarginRight, _availW), Edge(bv.MarginBottom, _availW), Edge(bv.MarginLeft, _availW));
        e.Ml = m.Left;
        e.Mt = m.Top;
        e.W = m.Left + bb.Width + m.Right;
        e.H = m.Top + bb.Height + m.Bottom;
        e.Base = bv.BaselineAtBorderEdge ? m.Top + bb.Height : e.H;
        e.Over = e.Under = 0;
        e.NoLine = false;
        e.RubyMoved = false;
        e.RubyTop = 0;
        e.RubyUnder = 0;
        if ((b.Flags & BoxTraits.RubyColumn) != 0 && bv.Frame == FlowFrame.HorizontalTb && RubyBaseRow(f, out double rowTop, out double rowHeight, out double rowBase))
        {
            // CSS Ruby 1 section 3.6: a ruby column sits on its bases' baseline, and the annotation rows above and below it hang outside the
            // line's own height.
            e.Base = m.Top + rowTop + (double.IsNaN(rowBase) ? 0 : rowBase);
            e.NoLine = double.IsNaN(rowBase);
            e.Over = m.Top + rowTop;
            e.Under = Math.Max(0, bb.Height - rowTop - rowHeight) + m.Bottom;
            RubyOverhang(in e, b, bb.Width, out double ohLeft, out double ohRight);
            e.Ml -= ohLeft;
            e.W -= ohLeft + ohRight;
            return;
        }
        if (bv.IsFlowRoot && bv.Frame != FlowFrame.HorizontalTb && bv.OwnFrame != FlowFrame.HorizontalTb && b.Kind == BoxKind.Container
            && b.Context is FormattingContext.Block or FormattingContext.FlowRoot && !bv.IsScrollContainer && CentralBaseline(in _container.Values) && !double.IsNaN(LastLineCentre(f, out double centreX, out bool nested, out _)) && nested)
        {
            // A vertical-lr box among vertical-rl lines whose last line sits in a nested block: its last line box (the one on the right) holds the baseline, which is the
            // middle of that line (CSS Inline 3 §3.2, central). The fragment's content is in page terms, so measure from the right edge.
            e.Base = m.Top + (bb.Height - centreX);
            return;
        }

        if (bv.Frame != FlowFrame.HorizontalTb && b.Kind == BoxKind.Container && b.Context == FormattingContext.Table && !bv.IsScrollContainer
            && CentralBaseline(in _container.Values))
        {
            // An inline-table among central-baseline text sits on the middle of its first row (CSS Tables 3 §2.5, CSS Inline 3 §3.2): the table's
            // baseline is its first row's, which in vertical text is the central one. A table of another block direction was turned into the
            // page's axes, so its first row is measured from the right edge.
            double centre = FirstRowCentre(f, bv.IsFlowRoot);
            if (!double.IsNaN(centre))
            {
                e.Base = m.Top + (bv.IsFlowRoot ? bb.Height - centre : centre);
                return;
            }
        }

        if (bv.Frame != FlowFrame.HorizontalTb && CentralBaseline(in _container.Values)
            && !(b.Kind == BoxKind.Container && !bv.IsFlowRoot && !bv.IsScrollContainer && !double.IsNaN(LastLineBaseline(f))))
        {
            // A replaced or flow-root box among central-baseline text is centred on the line's central baseline (CSS Inline 3 §3.2).
            e.Base = e.H / 2;
            return;
        }

        if (bv.IsFlowRoot && bv.Frame == FlowFrame.VerticalRl && bv.OwnFrame == FlowFrame.VerticalLr && b.Kind == BoxKind.Container
            && b.Context is FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Grid && !bv.IsScrollContainer && !CentralBaseline(in _container.Values)
            && !double.IsNaN(LastLineCentre(f, out _, out _, out double baseX)))
        {
            // Sideways text in vertical-lr lines sits on the alphabetic baseline: the inline-block's is that of its last line box, whose
            // content was turned into the page's axes, so it is measured from the right edge.
            e.Base = m.Top + (bb.Height - baseX);
            return;
        }

        if (b.Kind == BoxKind.Replaced && bv.BrokenImage == 1)
        {
            // A broken image drawn as a frame of its given size sits on the bottom of its content box, not of its margin box (probed
            // against the reference browser).
            e.Base = m.Top + bb.Height - f.Border.Bottom - f.Padding.Bottom;
            return;
        }

        if (bv.IsFlowRoot)
        {
            // The lines of a flow root were turned into the page's axes; the baseline is the margin box's own edge (CSS Writing Modes 4 §4.1).
            return;
        }
        if (bv.Control == OneRender.Forms.ControlKind.Range)
        {
            // A slider sits on its bottom border edge (set above) wherever its thumb is: the parts inside it give it no baseline.
            return;
        }

        if (b.Kind == BoxKind.Container && b.Context is FormattingContext.Flex or FormattingContext.Grid && !double.IsNaN(f.Baseline) && !bv.HidesBaseline)
        {
            // Flexbox §8.5 and Grid §11.6: an inline flex or grid container sits on the first baseline set it computed, whatever its
            // overflow. Reading it from the container keeps it right when the container was only measured, with no line boxes of its
            // items to look at (evidence: docs/layout-conventions.md, inline flex baseline).
            e.Base = m.Top + f.Baseline;
        }
        else if (b.Kind == BoxKind.Container && (!b.Values.IsScrollContainer || bv.Control == OneRender.Forms.ControlKind.Button) && (!bv.HidesBaseline || bv.Control is not (OneRender.Forms.ControlKind.None or OneRender.Forms.ControlKind.TextField or OneRender.Forms.ControlKind.Password or OneRender.Forms.ControlKind.Fieldset)))
        {
            // CSS Containment 2 §3.2: a layout containment box has no baseline of its own, so it sits on its bottom margin edge (the default above); a button, a menu and the
            // other widgets keep the baseline they have (an empty button and a contained one align alike), but a text field and a fieldset do not.
            // CSS2 §10.8.1: the baseline of an inline-block is that of its last line box in normal flow; with none, or with a
            // scrolling overflow, it is the bottom margin edge. overflow: clip does not scroll (CSS Overflow 3 §3.1), so the baseline stays
            // on the text; a text field depends on it (probe: the baseline of an input is its text's, not its bottom edge).
            // A button keeps the baseline of its text whatever its overflow, as browsers do for widgets that scroll nothing.
            // An inline-table sits on the bottom of its first row's content box; any other inline-block on its last line box.
            double last = b.Context == FormattingContext.Table ? FirstRowContentBottom(f) : LastLineBaseline(f);
            if (double.IsNaN(last) && b.Context == FormattingContext.Table)
            {
                last = LastLineBaseline(f, true);
                if (double.IsNaN(last) && !double.IsNaN(f.Baseline))
                {
                    // CSS2 section 17.5.3 and 10.8.1: the first row of the table gives it its baseline even when its cells are empty (the
                    // bottom of their content, which the table layout worked out).
                    last = f.Baseline;
                }
            }

            if (bv.Control == OneRender.Forms.ControlKind.Button && (bv.Contain & ContainParts.Layout) != 0)
            {
                // CSS Containment 2 §3.2: the text inside a layout-contained button gives no baseline, so the baseline is synthesized from the
                // content box's bottom edge, as for a button with no line (not from the margin edge).
                last = double.NaN;
            }

            if (!double.IsNaN(last))
            {
                e.Base = m.Top + last;
            }
            else if (bv.Control == OneRender.Forms.ControlKind.Button)
            {
                // Probe: a button whose content has no line (a block child) sits on the bottom edge of its content box, not of its margin box.
                e.Base = m.Top + bb.Height - f.Border.Bottom - f.Padding.Bottom;
            }
            else if (!double.IsNaN(bv.InnerBaseline))
            {
                // A text field with no text has no line, but sits on the baseline its text would have.
                Insets pad = f.Padding;
                Insets bor = f.Border;
                e.Base = m.Top + bor.Top + pad.Top + bv.InnerBaseline;
            }
        }
    }

    // CSS Ruby 1 section 4.4 (ruby-overhang): where an annotation reaches past its base, the ruby may overlap the text next to it. The
    // column keeps its width for painting, and its margins shrink by the overlap so that the neighbours sit closer. `spaces` allows only
    // what the neighbour leaves blank (spaces and the empty half of fullwidth punctuation, summed outward); `auto` allows half an
    // annotation em over any plain text. The part of the column the base does not fill is split by ruby-align: start leaves it all on
    // the end side, anything else halves it.
    private void RubyOverhang(in Elem e, Box table, double tableWidth, out double left, out double right)
    {
        left = right = 0;
        double baseWidth = 0, noteSize = table.Values.FontSize;
        byte align = 0;
        bool haveBase = false;
        for (Box row = table.FirstChild; !row.IsNull; row = row.NextSibling)
        {
            bool isBase = (row.Flags & BoxTraits.RubyBaseRow) != 0;
            if (!isBase)
            {
                if (!row.FirstChild.IsNull)
                {
                    noteSize = row.FirstChild.Values.FontSize;
                }

                continue;
            }

            for (Box cell = row.FirstChild; !cell.IsNull; cell = cell.NextSibling)
            {
                _host!.GetAtomicContribution(cell, out _, out double cellMax);
                baseWidth += cellMax;
                if (!haveBase)
                {
                    align = cell.Values.Ext.RubyAlign;
                    haveBase = true;
                }
            }
        }

        double excess = tableWidth - baseWidth;
        if (!haveBase || excess <= 0.01)
        {
            return;
        }

        double leftExcess = align == 1 ? 0 : excess / 2, rightExcess = excess - leftExcess;
        byte mode = table.Values.Ext.RubyOverhang;
        left = Math.Min(leftExcess, OverhangAllowance(mode, e.Start - 1, -1, noteSize, leftExcess));
        right = Math.Min(rightExcess, OverhangAllowance(mode, e.Start + 1, 1, noteSize, rightExcess));
    }

    // How far a ruby may reach over the text starting at paragraph index `at` and going in direction `step`, at most `limit`.
    private double OverhangAllowance(byte mode, int at, int step, double noteSize, double limit)
    {
        // The legacy value none overlaps nothing.
        if (mode == 1 || at < 0 || at >= _n)
        {
            return 0;
        }

        // The bidi controls an isolated ruby box brings into the paragraph text are not content.
        while (at >= 0 && at < _n && _t[at] is >= '\u2066' and <= '\u2069' or >= '\u202A' and <= '\u202E' or '\u200E' or '\u200F' or '\u061C')
        {
            at += step;
        }

        if (at < 0 || at >= _n)
        {
            return 0;
        }

        if (mode == 0)
        {
            char c0 = _t[at];
            return char.IsLetterOrDigit(c0) || char.IsPunctuation(c0) || char.IsSymbol(c0) ? Math.Min(limit, noteSize / 2) : 0;
        }

        double sum = 0;
        // The bound keeps a long run of spaces without width from being walked for every ruby beside it.
        for (int i = at, seen = 0; i >= 0 && i < _n && sum < limit && seen < 256; i += step, seen++)
        {
            char c = _t[i];
            if (c is >= '\u2066' and <= '\u2069' or >= '\u202A' and <= '\u202E' or '\u200E' or '\u200F' or '\u061C')
            {
                continue;
            }

            int owner = -1;
            double tab = 0;
            for (int r = 0; r < _rawN; r++)
            {
                if (_raw[r].Kind is EK.Text or EK.Tab && i >= _raw[r].Start && i < _raw[r].Start + _raw[r].Len)
                {
                    owner = _raw[r].Box;
                    if (_raw[r].Kind == EK.Tab)
                    {
                        ref readonly ComputedValues bv = ref V(owner);
                        tab = bv.TabSize.Kind == LengthKind.Px ? bv.TabSize.Value : bv.TabSize.Value * _fonts.Shape(" ", in _container.Values).Width;
                    }

                    break;
                }
            }

            if (owner < 0)
            {
                break;
            }

            ref readonly ComputedValues tv = ref V(owner);
            if (tab > 0)
            {
                sum += tab;
                continue;
            }

            // Spaces of every kind, collapsible ones included, may be covered whole.
            if (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.SpaceSeparator)
            {
                sum += c == '\u3000' ? tv.FontSize : _fonts.Shape(c.ToString(), in tv).Width;
                continue;
            }

            // So may the blank part of a fullwidth mark that text-spacing-trim has left in place. It lies away from the mark's text: half
            // on the start side of an opening mark, half on the end side of a closing one, a quarter on each side of a centred one.
            byte t = _hasTrim ? _tr[i] : (byte)0;
            if ((t & TrCollapsed) == 0)
            {
                int cls = t & TrClassMask;
                if ((step > 0 && cls == TrOpen) || (step < 0 && cls == TrClose))
                {
                    sum += tv.FontSize / 2;
                }
                else if (cls == TrMiddle)
                {
                    sum += tv.FontSize / 4;
                }
            }

            break;
        }

        return Math.Min(limit, sum);
    }

    // CSS Ruby 1 section 3.6 as browsers lay it out: the annotation rows over a ruby column sit above the base glyphs, their bottom edge
    // 0.8 em above the base baseline (a hair inside the content area for fonts whose ascent is taller than that, which is what Chrome 156
    // does with the Liberation faces), so they overlap the half-leading of the base row. The line grows only by what the rows need beyond
    // that and beyond the room the previous line leaves below its text; on the first line of a block nothing is available, so the rows
    // overflow the block's start instead of growing the line. The base row and what follows it move up by the overlap and the over rows
    // stay put (or, when they are shorter than the overlap, move down to touch it).
    private static void RubyOverlap(Fragment table, double halfLeading, double halfBottom, double inset, double roomAbove, ref Elem e)
    {
        if (!FindRubyBaseRow(table, out _, out _, out double baseTop, out double baseH))
        {
            e.Over = 0;
            return;
        }

        Rect tb = table.BorderBox;
        double rowsH = baseTop;
        double underH = Math.Max(0, tb.Height - baseTop - baseH);
        double hl = halfLeading + inset;
        double up = Math.Min(hl, rowsH);
        double down = Math.Max(0, hl - rowsH);
        // The under rows hang from the content area's bottom edge, which a line shorter than its text leaves below the line: then the
        // half-leading is negative and the rows start below the base row. Without under rows there is nothing to place.
        double bottom = underH > 0 ? halfBottom : Math.Max(0, halfBottom);
        double above = baseTop - up;
        double lift = Math.Min(above, roomAbove);
        FragmentTree tree = table.Tree!;
        MoveRubyRows(tree, table, baseTop, baseH, up, down, bottom, lift);
        double newH = baseTop - up + baseH + Math.Max(0, underH - bottom) - lift;
        tree.SetBorderBox(table, new Rect(tb.X, tb.Y, tb.Width, newH));
        e.RubyTop = baseTop - up - lift;
        e.RubyUnder = Math.Max(0, underH - bottom);
        e.Base -= up + lift;
        e.H -= tb.Height - newH;
        e.Over = 0;
        e.Under = Math.Max(0, e.Under - underH);
    }

    // An under annotation's box is its content area, not its line (CSS Ruby 1 section 4: the annotation is an inline box of the ruby container,
    // and an inline box is as tall as its font's ascent plus descent whatever its line-height). With the default line-height of 1 that area is
    // taller than the row, and browsers let it reach up into the base row by the difference while its glyphs stay where the row put them.
    // The rows keep their size, so the lines around the column are unchanged; only the annotation's own box grows upward.
    private void FitUnderAnnotationBoxes(Fragment table)
    {
        bool passedBase = false;
        FitUnderRows(table, ref passedBase);
    }

    private void FitUnderRows(Fragment parent, ref bool passedBase)
    {
        FragmentTree tree = parent.Tree!;
        for (Fragment row = parent.FirstChild; !row.IsNull; row = row.NextSibling)
        {
            if (row.Kind != FragmentKind.Box)
            {
                continue;
            }

            FormattingContext ctx = row.Box.Context;
            if (ctx is FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup)
            {
                FitUnderRows(row, ref passedBase);
                continue;
            }

            if (ctx != FormattingContext.TableRow)
            {
                continue;
            }

            if ((row.Box.Flags & BoxTraits.RubyBaseRow) != 0)
            {
                passedBase = true;
                continue;
            }

            if (!passedBase)
            {
                continue;
            }

            for (Fragment cell = row.FirstChild; !cell.IsNull; cell = cell.NextSibling)
            {
                if (cell.Kind != FragmentKind.Box)
                {
                    continue;
                }

                ref readonly ComputedValues cv = ref cell.Box.Values;
                FontBox(in cv, cell.Box.Style, out double asc, out double desc, out _, out _);
                Rect r = cell.BorderBox;
                double grow = asc + desc - r.Height;
                if (grow <= 0.001)
                {
                    continue;
                }

                double up = grow;

                for (Fragment c = cell.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    Rect cr = c.BorderBox;
                    tree.SetBorderBox(c, new Rect(cr.X, cr.Y + up, cr.Width, cr.Height));
                }

                tree.SetBorderBox(cell, new Rect(r.X, r.Y - up, r.Width, r.Height + grow));
            }
        }
    }

    private static void MoveRubyRows(FragmentTree tree, Fragment parent, double baseTop, double baseH, double up, double down, double bottom, double lift)
    {
        for (Fragment c = parent.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind != FragmentKind.Box)
            {
                continue;
            }

            FormattingContext ctx = c.Box.Context;
            Rect r = c.BorderBox;
            if (ctx == FormattingContext.TableRow)
            {
                double y;
                if (r.Y < baseTop - 0.0001)
                {
                    y = r.Y + down;
                }
                else if (r.Y < baseTop + baseH - 0.0001 && (c.Box.Flags & BoxTraits.RubyBaseRow) != 0)
                {
                    y = r.Y - up;
                }
                else
                {
                    // Under rows touch the content area's bottom edge, inside the base row's half-leading.
                    y = r.Y - up - bottom;
                }

                tree.SetBorderBox(c, new Rect(r.X, y - lift, r.Width, r.Height));
            }
            else if (ctx is FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup)
            {
                MoveRubyRows(tree, c, baseTop - r.Y, baseH, up, down, bottom, lift);
            }
        }
    }

    // The base row of a ruby column's table: its top, height and first baseline, measured from the table's border edge.
    private static bool RubyBaseRow(Fragment table, out double top, out double height, out double baseline)
    {
        baseline = 0;
        if (!FindRubyBaseRow(table, out Fragment row, out _, out top, out height))
        {
            return false;
        }

        baseline = FirstLineIn(row);
        return true;
    }

    private static bool FindRubyBaseRow(Fragment table, out Fragment row, out double x, out double top, out double height)
    {
        row = default;
        x = top = height = 0;
        double offX = 0, offY = 0;
        Fragment cur = table.FirstChild;
        for (int guard = 0; !cur.IsNull && guard < 64; guard++)
        {
            if (cur.Kind != FragmentKind.Box)
            {
                cur = cur.NextSibling;
                continue;
            }

            Rect r = cur.BorderBox;
            FormattingContext c = cur.Box.Context;
            if (c == FormattingContext.TableRow && (cur.Box.Flags & BoxTraits.RubyBaseRow) != 0)
            {
                row = cur;
                x = offX + r.X;
                top = offY + r.Y;
                height = r.Height;
                return true;
            }

            if (c is FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup)
            {
                offX += r.X;
                offY += r.Y;
                cur = cur.FirstChild;
                continue;
            }

            cur = cur.NextSibling;
        }

        return false;
    }

    // True when a ruby column's table holds another ruby column among its bases whose annotation rows count in its height: they already
    // took the overlap with the glyphs, and the outer rows stack on them as they do in one table with two annotation levels.
    private static bool HoldsRubyColumn(Fragment table)
    {
        Fragment cur = table.FirstChild;
        for (int guard = 0; !cur.IsNull && guard < 100000; guard++)
        {
            if (cur.Kind == FragmentKind.Box && (cur.Box.Flags & BoxTraits.RubyColumn) != 0 && FindRubyBaseRow(cur, out _, out _, out double top, out _) && top > 0.0001)
            {
                return true;
            }

            if (!cur.FirstChild.IsNull)
            {
                cur = cur.FirstChild;
                continue;
            }

            while (true)
            {
                if (!cur.NextSibling.IsNull)
                {
                    cur = cur.NextSibling;
                    break;
                }

                cur = cur.Parent;
                if (cur.IsNull || cur == table)
                {
                    return false;
                }
            }
        }

        return false;
    }

    // The baseline of the first line box under a fragment, from the fragment's top edge; NaN when it holds no line.
    private static double FirstLineIn(Fragment root)
    {
        double off = 0;
        Fragment cur = root.FirstChild;
        for (int guard = 0; !cur.IsNull && guard < 100000;)
        {
            guard++;
            Rect r = cur.BorderBox;
            if (cur.Kind == FragmentKind.Line)
            {
                return off + r.Y + cur.Baseline;
            }

            if (cur.Kind == FragmentKind.Box && !cur.FirstChild.IsNull)
            {
                off += r.Y;
                cur = cur.FirstChild;
                continue;
            }

            while (true)
            {
                if (!cur.NextSibling.IsNull)
                {
                    cur = cur.NextSibling;
                    break;
                }

                cur = cur.Parent;
                if (cur.IsNull || cur == root)
                {
                    return double.NaN;
                }

                off -= cur.BorderBox.Y;
            }
        }

        return double.NaN;
    }

    // Where an inline-table sits among text: the bottom edge of the first row's cells' content boxes, below their padding and border, measured
    // from the table's border edge (a table with a top caption has the caption above it). Browsers set a table on that edge, not on the
    // text baseline inside its first cell (the user agent sheet makes a row's cells vertical-align: middle). NaN when the table has no row or
    // the row has a cell on the baseline; the first line's baseline serves then.
    private static double FirstRowContentBottom(Fragment table)
    {
        double off = 0;
        Fragment cur = table.FirstChild;
        for (int guard = 0; !cur.IsNull && guard < 64; guard++)
        {
            Rect r = cur.BorderBox;
            if (cur.Kind != FragmentKind.Box)
            {
                cur = cur.NextSibling;
                continue;
            }

            FormattingContext c = cur.Box.Context;
            if (c == FormattingContext.TableRow)
            {
                double bottom = double.NaN;
                for (Fragment cell = cur.FirstChild; !cell.IsNull; cell = cell.NextSibling)
                {
                    if (cell.Kind != FragmentKind.Box || cell.Box.Context != FormattingContext.TableCell)
                    {
                        continue;
                    }

                    if (cell.Box.Values.VerticalAlign is not (VerticalAlignKind.Top or VerticalAlignKind.Bottom or VerticalAlignKind.Middle))
                    {
                        // A cell on the baseline gives the row a baseline of its own: the first line's.
                        return double.NaN;
                    }

                    if (double.IsNaN(bottom))
                    {
                        Rect cb = cell.BorderBox;
                        bottom = off + r.Y + cb.Y + cb.Height - cell.Border.Bottom - cell.Padding.Bottom;
                    }
                }

                return bottom;
            }

            if (c is FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup)
            {
                off += r.Y;
                cur = cur.FirstChild;
                continue;
            }

            cur = cur.NextSibling;
        }

        return double.NaN;
    }

    // The middle of the first table row inside a table fragment, measured on the block axis from the table's border edge; NaN when it has none.
    private static double FirstRowCentre(Fragment table, bool pageTerms)
    {
        double off = 0;
        Fragment cur = table.FirstChild;
        for (int guard = 0; !cur.IsNull && guard < 64; guard++)
        {
            Rect r = cur.BorderBox;
            if (cur.Kind != FragmentKind.Box)
            {
                cur = cur.NextSibling;
                continue;
            }

            FormattingContext c = cur.Box.Context;
            if (c == FormattingContext.TableRow)
            {
                return pageTerms ? off + r.X + (r.Width / 2) : off + r.Y + (r.Height / 2);
            }

            if (c is FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup)
            {
                off += pageTerms ? r.X : r.Y;
                cur = cur.FirstChild;
                continue;
            }

            cur = cur.NextSibling;
        }

        return double.NaN;
    }

    /// <summary>The y of the baseline of the last in-flow line box inside a fragment, from its border-box top; NaN when there is none.</summary>
    private double LastLineBaseline(Fragment root, bool first = false)
    {
        double best = double.NaN;
        Fragment cur = root.FirstChild;
        double off = 0;
        int guard = 0;
        while (!cur.IsNull)
        {
            if ((++guard & 1023) == 0)
            {
                _ct.ThrowIfCancellationRequested();
            }

            Rect r = cur.BorderBox;
            bool descend = false;
            if (cur.Kind == FragmentKind.Line)
            {
                best = off + r.Y + cur.Baseline;
                if (first)
                {
                    return best;
                }
            }
            else if (cur.Kind == FragmentKind.Box)
            {
                bool inColumnsDone = false;
                if (!first && _host is IColumnBaselines columns)
                {
                    // Box Alignment 3 section 9.1: a multi-column container's last baseline is the lowest of its columns', not that of the
                    // last line of the strip its columns are cut from.
                    double inColumns = columns.ColumnLastBaseline(cur);
                    if (!double.IsNaN(inColumns))
                    {
                        best = off + r.Y + inColumns;
                        inColumnsDone = true;
                    }
                }

                ref readonly ComputedValues v = ref cur.Box.Values;
                // A block-level field or menu has the baseline of its text although it clips, as an inline one does (observed in Chrome).
                if (!v.IsOutOfFlow && cur.Box.Level == BoxLevel.Block && !double.IsNaN(v.InnerBaseline) && v.Control is OneRender.Forms.ControlKind.TextField
                    or OneRender.Forms.ControlKind.Password or OneRender.Forms.ControlKind.Temporal or OneRender.Forms.ControlKind.SelectMenu or OneRender.Forms.ControlKind.ButtonInput)
                {
                    best = off + r.Y + cur.Border.Top + cur.Padding.Top + v.InnerBaseline;
                    if (first)
                    {
                        return best;
                    }

                    inColumnsDone = true;
                }

                // Box Alignment 3 §9.1: a flex or grid container has the baseline it computed from its items, with or without a line in them.
                // Browsers give an enclosing inline-block its first baseline, not that of the lines inside, so the walk goes no deeper.
                if (!inColumnsDone && !v.IsOutOfFlow && cur.Box.Level == BoxLevel.Block && cur.Box.Context is FormattingContext.Flex or FormattingContext.Grid
                    && v.OwnFrame == FlowFrame.HorizontalTb && !v.HidesBaseline && !double.IsNaN(cur.Baseline))
                {
                    // CSS Align 3 §9.1: a scroll container's baseline is that of its content, held inside its border box.
                    best = off + r.Y + (v.IsScrollContainer ? Math.Clamp(cur.Baseline, 0, Math.Max(0, r.Height)) : cur.Baseline);
                    if (first)
                    {
                        return best;
                    }

                    inColumnsDone = true;
                }

                // The rows and cells of a table are searched too: a table's baseline comes from its rows (CSS2 §17.4, §10.8.1).
                // CSS Align 3 §9.1: an orthogonal flow contributes no baseline to its parent, so the walk skips over it.
                // CSS Containment 2 §3.2: a box with layout containment has no baseline, so no line inside it is looked at.
                descend = !inColumnsDone && !v.IsOutOfFlow && v.OverflowX == OverflowKind.Visible && v.OverflowY == OverflowKind.Visible
                    && !v.HidesBaseline
                    && cur.Box.Kind == BoxKind.Container && cur.Box.Context != FormattingContext.Table && (cur.Box.Level == BoxLevel.Block || cur.Box.Context is FormattingContext.Table or FormattingContext.TableRowGroup
                        or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup or FormattingContext.TableRow or FormattingContext.TableCell)
                    && !(_boxes.IsFlowRootBox(cur.Box.Index) && cur.Box.Context is not (FormattingContext.TableCell));
            }

            if (descend && !cur.FirstChild.IsNull)
            {
                off += r.Y;
                cur = cur.FirstChild;
                continue;
            }

            while (true)
            {
                if (!cur.NextSibling.IsNull)
                {
                    cur = cur.NextSibling;
                    break;
                }

                cur = cur.Parent;
                if (cur.IsNull || cur == root)
                {
                    return best;
                }

                off -= cur.BorderBox.Y;
            }
        }

        return best;
    }

    /// <summary>The page x of the baseline of the last in-flow line box in a flow root's mapped content, from the fragment's left edge; NaN when there is none.</summary>
    private double LastLineCentre(Fragment root, out double centreX, out bool nested, out double baselineX)
    {
        centreX = double.NaN;
        baselineX = double.NaN;
        nested = false;
        Fragment cur = root.FirstChild;
        double offX = 0;
        int guard = 0;
        while (!cur.IsNull)
        {
            if ((++guard & 1023) == 0)
            {
                _ct.ThrowIfCancellationRequested();
            }

            Rect r = cur.BorderBox;
            bool descend = false;
            if (cur.Kind == FragmentKind.Line)
            {
                centreX = offX + r.X + (r.Width / 2);
                // The line's over side is its right edge in vertical-lr (Writing Modes 4 §7.5), and its baseline is measured from there.
                baselineX = offX + r.X + r.Width - cur.Baseline;
                nested = cur.Parent.Index != root.Index;
            }
            else if (cur.Kind == FragmentKind.Box)
            {
                ref readonly ComputedValues v = ref cur.Box.Values;
                descend = !v.IsOutOfFlow && cur.Box.Kind == BoxKind.Container && cur.Box.Level == BoxLevel.Block;
            }

            if (descend && !cur.FirstChild.IsNull)
            {
                offX += r.X;
                cur = cur.FirstChild;
                continue;
            }

            while (true)
            {
                if (!cur.NextSibling.IsNull)
                {
                    cur = cur.NextSibling;
                    break;
                }

                cur = cur.Parent;
                if (cur.IsNull || cur == root)
                {
                    return centreX;
                }

                offX -= cur.BorderBox.X;
            }
        }

        return centreX;
    }
}
