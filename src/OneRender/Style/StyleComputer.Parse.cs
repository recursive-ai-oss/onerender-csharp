using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

[Flags]
internal enum LengthAllow
{
    Length = 0,
    Percent = 1,
    Auto = 2,
    None = 4,
    Normal = 8,
    Number = 16,
    Sizing = 32,
    NonNegative = 64,
}

internal sealed partial class StyleComputer
{
    private static readonly string[] PositionWords = ["static", "relative", "absolute", "fixed", "sticky"];
    private static readonly string[] FloatWords = ["none", "left", "right", "inline-start", "inline-end"];
    private static readonly string[] ClearWords = ["none", "left", "right", "both", "inline-start", "inline-end"];
    private static readonly string[] BoxSizingWords = ["content-box", "border-box"];
    private static readonly string[] BorderStyleWords = ["none", "hidden", "dotted", "dashed", "solid", "double", "groove", "ridge", "inset", "outset"];
    private static readonly string[] ClipMarginWords = ["padding-box", "content-box", "border-box"];
    private static readonly string[] OverflowWords = ["visible", "hidden", "clip", "scroll", "auto", "overlay"];
    private static readonly string[] VisibilityWords = ["visible", "hidden", "collapse"];
    private static readonly string[] VerticalAlignWords = ["baseline", "sub", "super", "text-top", "text-bottom", "middle", "top", "bottom"];
    private static readonly string[] CollapseWords = ["collapse", "preserve", "preserve-breaks", "preserve-spaces", "break-spaces", "discard"];
    private static readonly string[] WrapModeWords = ["wrap", "nowrap"];
    private static readonly string[] TextAlignWords = ["start", "end", "left", "right", "center", "justify", "match-parent", "justify-all"];
    private static readonly string[] TextTransformWords = ["none", "capitalize", "uppercase", "lowercase"];
    private static readonly string[] WordBreakWords = ["normal", "break-all", "keep-all", "break-word", "auto-phrase", "manual"];
    private static readonly string[] OverflowWrapWords = ["normal", "break-word", "anywhere"];
    private static readonly string[] LineBreakWords = ["auto", "loose", "normal", "strict", "anywhere"];
    private static readonly string[] HyphensWords = ["manual", "none", "auto"];
    private static readonly string[] AlignLastWords = ["auto", "start", "end", "left", "right", "center", "justify", "match-parent"];
    private static readonly string[] JustifyWords = ["auto", "none", "inter-word", "inter-character"];
    private static readonly string[] DistributeWord = ["distribute"];
    private static readonly string[] DirectionWords = ["ltr", "rtl"];
    private static readonly string[] BidiWords = ["normal", "embed", "isolate", "bidi-override", "isolate-override", "plaintext"];
    private static readonly string[] ListPositionWords = ["outside", "inside"];
    private static readonly string[] StretchWords = ["ultra-condensed", "extra-condensed", "condensed", "semi-condensed", "normal", "semi-expanded", "expanded", "extra-expanded", "ultra-expanded"];
    private static readonly double[] StretchPercents = [50, 62.5, 75, 87.5, 100, 112.5, 125, 150, 200];

    // CSS Values 4 appendix C: in quirks mode these properties read a number without a unit as pixels.
    internal bool QuirkyLengths { get; set; }

    private static bool TakesQuirkyLength(PropertyId id) => id is PropertyId.Width or PropertyId.Height or PropertyId.MinWidth or PropertyId.MinHeight
        or PropertyId.MaxWidth or PropertyId.MaxHeight or PropertyId.MarginTop or PropertyId.MarginRight or PropertyId.MarginBottom or PropertyId.MarginLeft
        or PropertyId.PaddingTop or PropertyId.PaddingRight or PropertyId.PaddingBottom or PropertyId.PaddingLeft or PropertyId.Top or PropertyId.Right
        or PropertyId.Bottom or PropertyId.Left or PropertyId.BorderTopWidth or PropertyId.BorderRightWidth or PropertyId.BorderBottomWidth
        or PropertyId.BorderLeftWidth or PropertyId.FontSize or PropertyId.LetterSpacing or PropertyId.WordSpacing or PropertyId.TextIndent
        or PropertyId.VerticalAlign;

    // Whether a value names one of ex, ch, cap, ic and lh, or their root forms: a digit or point followed by the unit and no further letter.
    // Read from the text, so it holds inside calc() and its like as well; a string that looks the same only costs a recomputation.
    private static bool NamesFontUnit(ComponentValueList v)
    {
        foreach (ComponentValue part in v)
        {
            ReadOnlySpan<char> text = part.Raw;
            for (int i = 1; i < text.Length; i++)
            {
                if (!char.IsAsciiLetter(text[i]) || !(char.IsAsciiDigit(text[i - 1]) || text[i - 1] == '.'))
                {
                    continue;
                }

                int end = i + 1;
                while (end < text.Length && char.IsAsciiLetter(text[end]))
                {
                    end++;
                }

                ReadOnlySpan<char> unit = text[i..end];
                if (unit.Length is >= 2 and <= 4 && (unit[0] | 0x20) == 'r')
                {
                    unit = unit[1..];
                }

                if (unit.Equals("ex", StringComparison.OrdinalIgnoreCase) || unit.Equals("ch", StringComparison.OrdinalIgnoreCase)
                    || unit.Equals("ic", StringComparison.OrdinalIgnoreCase) || unit.Equals("lh", StringComparison.OrdinalIgnoreCase)
                    || unit.Equals("cap", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                i = end - 1;
            }
        }

        return false;
    }

    private bool Apply(PropertyId id, ComponentValueList v)
    {
        if (!_r.ReadsFontMetrics && NamesFontUnit(v))
        {
            _r.ReadsFontMetrics = true;
        }

        if (QuirkyLengths && TakesQuirkyLength(id) && SinglePart(v, out ComponentValue number) && !number.Raw.Contains('(')
            && CssQuantity.TryParse(v, QuantityKinds.Number, out CssQuantity unitless) && unitless.Value != 0)
        {
            v = CssTree.ParseComponentValueList(unitless.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "px").Values;
        }

        if (TryApplyAnchorLength(id, v, out bool anchorValid))
        {
            return anchorValid;
        }

        switch (id)
        {
            case PropertyId.FontSize: return ParseFontSize(v);
            case PropertyId.Display: return ParseDisplay(v);
            case PropertyId.Position:
            {
                if (IsWord(v, "-webkit-sticky"))
                {
                    _r.Position = PositionKind.Sticky;
                    return true;
                }

                if (!Word(v, PositionWords, out int k))
                {
                    return false;
                }

                _r.Position = (PositionKind)k;
                return true;
            }

            case PropertyId.Float:
            {
                if (!Word(v, FloatWords, out int k))
                {
                    return false;
                }

                _floatLogical = k >= 3 ? k - 2 : 0;
                _r.Floating = k is 1 or 2 ? (FloatKind)k : FloatKind.None;
                return true;
            }

            case PropertyId.Clear:
            {
                if (!Word(v, ClearWords, out int k))
                {
                    return false;
                }

                _clearLogical = k >= 4 ? k - 3 : 0;
                _r.Clear = k <= 3 ? (ClearKind)k : ClearKind.None;
                return true;
            }

            case PropertyId.BoxSizing:
            {
                if (!Word(v, BoxSizingWords, out int k))
                {
                    return false;
                }

                _r.BoxSizing = (BoxSizingKind)k;
                return true;
            }

            case PropertyId.Top: return Len(v, LengthAllow.Percent | LengthAllow.Auto, out Length lt) && Set(ref _r, id, lt);
            case PropertyId.Right: return Len(v, LengthAllow.Percent | LengthAllow.Auto, out Length lr) && Set(ref _r, id, lr);
            case PropertyId.Bottom: return Len(v, LengthAllow.Percent | LengthAllow.Auto, out Length lb) && Set(ref _r, id, lb);
            case PropertyId.Left: return Len(v, LengthAllow.Percent | LengthAllow.Auto, out Length ll) && Set(ref _r, id, ll);
            case PropertyId.Width:
            case PropertyId.Height:
                return Len(v, LengthAllow.Percent | LengthAllow.Auto | LengthAllow.Sizing | LengthAllow.NonNegative, out Length size) && Set(ref _r, id, size);
            case PropertyId.MinWidth:
            case PropertyId.MinHeight:
                return Len(v, LengthAllow.Percent | LengthAllow.Auto | LengthAllow.Sizing | LengthAllow.NonNegative, out Length min) && Set(ref _r, id, min);
            case PropertyId.MaxWidth:
            case PropertyId.MaxHeight:
                return Len(v, LengthAllow.Percent | LengthAllow.None | LengthAllow.Sizing | LengthAllow.NonNegative, out Length max) && Set(ref _r, id, max);
            case PropertyId.AspectRatio: return ParseAspectRatio(v);
            case PropertyId.MarginTop:
            case PropertyId.MarginRight:
            case PropertyId.MarginBottom:
            case PropertyId.MarginLeft:
                return Len(v, LengthAllow.Percent | LengthAllow.Auto, out Length margin) && Set(ref _r, id, margin);
            case PropertyId.PaddingTop:
            case PropertyId.PaddingRight:
            case PropertyId.PaddingBottom:
            case PropertyId.PaddingLeft:
                return Len(v, LengthAllow.Percent | LengthAllow.NonNegative, out Length padding) && Set(ref _r, id, padding);
            case PropertyId.BorderTopWidth:
            case PropertyId.BorderRightWidth:
            case PropertyId.BorderBottomWidth:
            case PropertyId.BorderLeftWidth:
                return ParseBorderWidth(id, v);
            case PropertyId.BorderTopStyle:
            case PropertyId.BorderRightStyle:
            case PropertyId.BorderBottomStyle:
            case PropertyId.BorderLeftStyle:
            {
                if (!Word(v, BorderStyleWords, out int k))
                {
                    return false;
                }

                var style = (BorderStyleKind)k;
                switch (id)
                {
                    case PropertyId.BorderTopStyle: _r.BorderTopStyle = style; break;
                    case PropertyId.BorderRightStyle: _r.BorderRightStyle = style; break;
                    case PropertyId.BorderBottomStyle: _r.BorderBottomStyle = style; break;
                    default: _r.BorderLeftStyle = style; break;
                }

                return true;
            }

            case PropertyId.BorderTopColor:
            case PropertyId.BorderRightColor:
            case PropertyId.BorderBottomColor:
            case PropertyId.BorderLeftColor:
            case PropertyId.BackgroundColor:
            case PropertyId.Color:
                return ParseColorProperty(id, v);
            case PropertyId.BorderTopLeftRadius:
            case PropertyId.BorderTopRightRadius:
            case PropertyId.BorderBottomRightRadius:
            case PropertyId.BorderBottomLeftRadius:
                return ParseRadius(id, v);
            case PropertyId.OverflowX:
            case PropertyId.OverflowY:
            {
                if (!Word(v, OverflowWords, out int k))
                {
                    return false;
                }

                // CSS Overflow 4 §3.1: overlay is a legacy alias of auto.
                if (k == 5)
                {
                    k = (int)OverflowKind.Auto;
                }

                if (k == (int)OverflowKind.Visible)
                {
                    _r.OverflowVisibleDeclared = true;
                }

                if (id == PropertyId.OverflowX)
                {
                    _r.OverflowX = (OverflowKind)k;
                }
                else
                {
                    _r.OverflowY = (OverflowKind)k;
                }

                return true;
            }

            case PropertyId.OverflowClipMargin: return ParseOverflowClipMargin(v);
            case PropertyId.ZIndex: return ParseZIndex(v);
            case PropertyId.Visibility:
            {
                if (!Word(v, VisibilityWords, out int k))
                {
                    return false;
                }

                _r.Visibility = (VisibilityKind)k;
                return true;
            }

            case PropertyId.FontFamily: return ParseFontFamily(v);
            case PropertyId.FontWeight: return ParseFontWeight(v);
            case PropertyId.FontStyle: return ParseFontStyle(v);
            case PropertyId.FontStretch: return ParseFontStretch(v);
            case PropertyId.LineHeight: return ParseLineHeight(v);
            case PropertyId.VerticalAlign: return ParseVerticalAlign(v);
            case PropertyId.WhiteSpaceCollapse:
            {
                if (!Word(v, CollapseWords, out int k))
                {
                    return false;
                }

                _r.WhiteSpaceCollapse = (WhiteSpaceCollapseKind)k;
                return true;
            }

            case PropertyId.TextWrapMode:
            {
                if (!Word(v, WrapModeWords, out int k))
                {
                    return false;
                }

                _r.TextWrapMode = (TextWrapModeKind)k;
                return true;
            }

            case PropertyId.TextAlign:
            {
                // The -webkit- spellings align the line contents like their plain keywords; the written keyword is kept for the computed value.
                if (IsWord(v, "-webkit-center") || IsWord(v, "-webkit-left") || IsWord(v, "-webkit-right"))
                {
                    _r.TextAlign = IsWord(v, "-webkit-center") ? TextAlignKind.Center : IsWord(v, "-webkit-left") ? TextAlignKind.Left : TextAlignKind.Right;
                    _r.TextAlignBlocks = true;
                    return true;
                }

                // HTML 15.3.8 (th): the user agent keyword -internal-center centres unless the parent already set an alignment, which it keeps.
                if (IsWord(v, "-internal-center"))
                {
                    _r.TextAlign = _hasParent && _parent.TextAlign != TextAlignKind.Start ? _parent.TextAlign : TextAlignKind.Center;
                    _r.TextAlignBlocks = _hasParent && _parent.TextAlign != TextAlignKind.Start && _parent.TextAlignBlocks;
                    return true;
                }

                // The spelling browsers take for match-parent.
                if (IsWord(v, "-webkit-match-parent"))
                {
                    _r.TextAlign = TextAlignKind.MatchParent;
                    _r.TextAlignBlocks = false;
                    return true;
                }

                if (!Word(v, TextAlignWords, out int k))
                {
                    return false;
                }

                _r.TextAlign = (TextAlignKind)k;
                _r.TextAlignBlocks = false;
                return true;
            }

            case PropertyId.TextTransform:
            {
                return ParseTextTransform(v);
            }

            case PropertyId.WordBreak:
            {
                if (!Word(v, WordBreakWords, out int k)) { return false; }
                _r.WordBreak = (WordBreakKind)k;
                return true;
            }

            case PropertyId.OverflowWrap:
            {
                if (!Word(v, OverflowWrapWords, out int k)) { return false; }
                _r.OverflowWrap = (OverflowWrapKind)k;
                return true;
            }

            case PropertyId.LineBreak:
            {
                if (!Word(v, LineBreakWords, out int k)) { return false; }
                _r.LineBreak = (LineBreakKind)k;
                return true;
            }

            case PropertyId.Hyphens:
            {
                if (!Word(v, HyphensWords, out int k)) { return false; }
                _r.Hyphens = (HyphensKind)k;
                return true;
            }

            case PropertyId.TextAlignLast:
            {
                if (!Word(v, AlignLastWords, out int k)) { return false; }
                _r.TextAlignLast = (TextAlignLastKind)k;
                return true;
            }

            case PropertyId.TextJustify:
            {
                // CSS Text 3 section 7.3: distribute is a legacy spelling of inter-character.
                if (Word(v, DistributeWord, out _))
                {
                    _r.TextJustify = TextJustifyKind.InterCharacter;
                    return true;
                }

                if (!Word(v, JustifyWords, out int k)) { return false; }
                _r.TextJustify = (TextJustifyKind)k;
                return true;
            }

            case PropertyId.TabSize:
                return Len(v, LengthAllow.Number | LengthAllow.NonNegative, out Length tab) && Assign(ref _r, id, tab);
            case PropertyId.TextIndent: return ParseTextIndent(v);
            case PropertyId.LetterSpacing:
            {
                // CSS Text 4 letter-spacing: a percentage is of the element's own font size, and what inherits is the length.
                if (!Len(v, LengthAllow.Normal | LengthAllow.Percent, out Length ls))
                {
                    return false;
                }

                _r.Ext.LetterSpacingRelative = ls.Kind == LengthKind.Percent;
                if (ls.Kind is LengthKind.Percent or LengthKind.Calc)
                {
                    ls = new Length(LengthKind.Px, ls.Resolve(_r.FontSize));
                }

                return Assign(ref _r, id, ls);
            }
            case PropertyId.WordSpacing:
                return Len(v, LengthAllow.Normal | LengthAllow.Percent, out Length ws) && Assign(ref _r, id, ws);
            case PropertyId.Direction:
            {
                if (!Word(v, DirectionWords, out int k))
                {
                    return false;
                }

                _r.Direction = (DirectionKind)k;
                return true;
            }

            case PropertyId.UnicodeBidi:
            {
                if (!Word(v, BidiWords, out int k))
                {
                    return false;
                }

                _r.UnicodeBidi = (UnicodeBidiKind)k;
                return true;
            }

            case PropertyId.Opacity:
            {
                if (!TypedProperties.TryParseOpacity(v, out double o))
                {
                    return false;
                }

                _r.Opacity = o;
                return true;
            }

            case PropertyId.Content: return ParseContent(v);
            case PropertyId.ListStyleType: return ParseListStyleType(v);
            case PropertyId.Quotes: return ParseQuotes(v);
            case PropertyId.FontKerning:
                if (!IsWord(v, "none") && !IsWord(v, "auto") && !IsWord(v, "normal"))
                {
                    return false;
                }

                _r.FontKerningNone = IsWord(v, "none");
                return true;
            case PropertyId.FontSynthesisWeight:
            case PropertyId.FontSynthesisStyle:
            case PropertyId.FontSynthesisSmallCaps:
            {
                // auto | none, and oblique-only for style (faking an oblique, not an italic, which a slant already is here).
                bool none = IsWord(v, "none");
                if (!none && !IsWord(v, "auto") && !(id == PropertyId.FontSynthesisStyle && IsWord(v, "oblique-only")))
                {
                    return false;
                }

                // Bit 1 is weight none, bit 2 style none, bit 4 small-caps none, bit 8 style oblique-only.
                int bit = id == PropertyId.FontSynthesisWeight ? 1 : id == PropertyId.FontSynthesisStyle ? 2 : 4;
                int obliqueOnly = id == PropertyId.FontSynthesisStyle && IsWord(v, "oblique-only") ? 8 : 0;
                int clear = id == PropertyId.FontSynthesisStyle ? 10 : bit;
                _r.FontSynthesisOff = (byte)(none ? (_r.FontSynthesisOff & ~clear) | bit : (_r.FontSynthesisOff & ~clear) | obliqueOnly);
                return true;
            }
            case PropertyId.ListStylePosition:
            {
                if (!Word(v, ListPositionWords, out int k))
                {
                    return false;
                }

                _r.ListStylePosition = (ListStylePositionKind)k;
                return true;
            }

            default:
                return id >= PropertyId.Appearance || id == PropertyId.PointerEvents ? ApplyInteraction(id, v) : id > PropertyId.PointerEvents ? ApplyMotion(id, v) : id >= PropertyId.BorderCollapse ? ApplyTable(id, v) : id >= PropertyId.BackgroundImage ? ApplyPaint(id, v) : id >= PropertyId.GridTemplateColumns ? ApplyGrid(id, v) : ApplyFlex(id, v);
        }
    }

    // ---- small helpers ----

    /// <summary>True when the value is exactly one component value (whitespace around it ignored).</summary>
    private static bool SinglePart(ComponentValueList v, out ComponentValue part)
    {
        part = default;
        bool found = false;
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (found)
            {
                return false;
            }

            part = cv;
            found = true;
        }

        return found;
    }

    private static bool IsIdent(ComponentValue part) => part.Kind == ComponentValueKind.Token && part.Token.Kind == CssTokenKind.Ident;

    private static bool IsWord(ComponentValueList v, string word) =>
        SinglePart(v, out ComponentValue p) && IsIdent(p) && p.Raw.Equals(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>Matches a value that is exactly one identifier from <paramref name="words"/> (ASCII case-insensitive).</summary>
    private static bool Word(ComponentValueList v, string[] words, out int index)
    {
        index = -1;
        if (!SinglePart(v, out ComponentValue p) || !IsIdent(p))
        {
            return false;
        }

        ReadOnlySpan<char> text = p.Raw;
        for (int i = 0; i < words.Length; i++)
        {
            if (text.Equals(words[i], StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                return true;
            }
        }

        return false;
    }

    private static int WordIndex(ReadOnlySpan<char> text, string[] words)
    {
        for (int i = 0; i < words.Length; i++)
        {
            if (text.Equals(words[i], StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private int SplitParts(ComponentValueList v)
    {
        int n = 0;
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (n == MaxParts)
            {
                return -1;
            }

            _parts[n++] = cv;
        }

        return n;
    }

    // One part of a value as a list of its own, which is what the value parsers take. Making one tokenizes the part again, and the same short
    // parts ("0px", "50%") come back for every element and every point of a shape, so those are kept. A parsed list never changes.
    private const int MaxKeptPartLength = 32;
    private const int MaxKeptParts = 1024;
    private Dictionary<string, ComponentValueList>? _keptParts;

    private ComponentValueList ListOf(ComponentValue part)
    {
        ReadOnlySpan<char> raw = part.Raw;
        if (raw.Length > MaxKeptPartLength)
        {
            return CssTree.ParseComponentValueList(raw.ToString()).Values;
        }

        _keptParts ??= new Dictionary<string, ComponentValueList>(StringComparer.Ordinal);
        Dictionary<string, ComponentValueList>.AlternateLookup<ReadOnlySpan<char>> kept = _keptParts.GetAlternateLookup<ReadOnlySpan<char>>();
        if (!kept.TryGetValue(raw, out ComponentValueList list))
        {
            string text = raw.ToString();
            list = CssTree.ParseComponentValueList(text).Values;
            if (_keptParts.Count >= MaxKeptParts)
            {
                _keptParts.Clear();
            }

            _keptParts[text] = list;
        }

        return list;
    }

    private static bool IsSlash(ComponentValue part) => part.Kind == ComponentValueKind.Token && part.Token.Kind == CssTokenKind.Delim && part.Raw.Length == 1 && part.Raw[0] == '/';

    private static bool IsIdentPart(ComponentValue part, out ReadOnlySpan<char> text)
    {
        if (part.Kind == ComponentValueKind.Token && part.Token.Kind == CssTokenKind.Ident)
        {
            text = part.Raw;
            return true;
        }

        text = default;
        return false;
    }

    // ---- lengths ----

    private bool Len(ComponentValueList v, LengthAllow allow, out Length result) => Len(v, allow, in _ctx, out result);

    private bool Len(ComponentValueList v, LengthAllow allow, in LengthContext ctx, out Length result)
    {
        result = Length.Zero;
        if (!SinglePart(v, out ComponentValue cv))
        {
            return false;
        }

        if (IsIdent(cv))
        {
            ReadOnlySpan<char> t = cv.Raw;
            if ((allow & LengthAllow.Auto) != 0 && t.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                result = Length.Auto;
                return true;
            }

            if ((allow & LengthAllow.None) != 0 && t.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                result = Length.None;
                return true;
            }

            if ((allow & LengthAllow.Normal) != 0 && t.Equals("normal", StringComparison.OrdinalIgnoreCase))
            {
                result = Length.Normal;
                return true;
            }

            if ((allow & LengthAllow.Sizing) != 0)
            {
                if (t.Equals("min-content", StringComparison.OrdinalIgnoreCase) || t.Equals("-webkit-min-content", StringComparison.OrdinalIgnoreCase))
                {
                    result = new Length(LengthKind.MinContent, 0);
                    return true;
                }

                if (t.Equals("max-content", StringComparison.OrdinalIgnoreCase) || t.Equals("-webkit-max-content", StringComparison.OrdinalIgnoreCase))
                {
                    result = new Length(LengthKind.MaxContent, 0);
                    return true;
                }

                if (t.Equals("fit-content", StringComparison.OrdinalIgnoreCase) || t.Equals("-webkit-fit-content", StringComparison.OrdinalIgnoreCase))
                {
                    result = new Length(LengthKind.FitContent, 0);
                    return true;
                }

                if (t.Equals("stretch", StringComparison.OrdinalIgnoreCase) || t.Equals("-webkit-fill-available", StringComparison.OrdinalIgnoreCase))
                {
                    result = new Length(LengthKind.Stretch, 0);
                    return true;
                }
            }

            return false;
        }

        if ((allow & LengthAllow.Sizing) != 0 && cv.IsFunctionNamed("fit-content"))
        {
            // CSS Sizing 3 §5.1: fit-content(<length-percentage [0,∞]>). A calculation with a percentage inside is not supported.
            ComponentValueList arg = cv.Children;
            if (!CssQuantity.TryParse(arg, QuantityKinds.LengthPercentage | QuantityKinds.UnitlessZeroLength | QuantityKinds.NonNegative, out CssQuantity aq))
            {
                return false;
            }

            if (aq.Calc is null && aq.Unit == CssUnit.Percent)
            {
                result = new Length(LengthKind.FitContentPercent, aq.Value);
                return true;
            }

            if (aq.IsPercentage)
            {
                return false;
            }

            result = new Length(LengthKind.FitContentPx, Math.Max(0, Px(aq, in ctx)));
            return true;
        }

        if ((allow & LengthAllow.Sizing) != 0 && cv.IsFunctionNamed("calc-size"))
        {
            return TryParseCalcSize(cv, in ctx, out result);
        }

        QuantityKinds kinds = QuantityKinds.Length | QuantityKinds.UnitlessZeroLength;
        if ((allow & LengthAllow.Percent) != 0)
        {
            kinds |= QuantityKinds.Percentage;
        }

        if ((allow & LengthAllow.Number) != 0)
        {
            kinds |= QuantityKinds.Number;
        }

        bool nonNegative = (allow & LengthAllow.NonNegative) != 0;
        if (nonNegative)
        {
            kinds |= QuantityKinds.NonNegative;
        }

        if (!CssQuantity.TryParse(v, kinds, out CssQuantity q))
        {
            return false;
        }

        result = ToLength(q, in ctx, nonNegative, (allow & LengthAllow.Number) != 0);
        return true;
    }

    // A second argument list at the top level is invalid; commas inside min(), max(), clamp() and the like are part of the calculation.
    private static bool HasTopLevelComma(string expr)
    {
        int depth = 0;
        foreach (char c in expr)
        {
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                return true;
            }
        }

        return false;
    }

    // CSS Values 5 calc-size(<basis>, <calc-sum>): the basis is auto, an intrinsic keyword, a length-percentage, `any` or another calc-size().
    private bool _calcSizeAllowsContent;

    private bool TryParseCalcSize(ComponentValue fn, in LengthContext ctx, out Length result)
    {
        result = Length.Zero;
        string raw = fn.Raw.ToString();
        int open = raw.IndexOf('(', StringComparison.Ordinal);
        int close = raw.LastIndexOf(')');
        if (open < 0 || close <= open)
        {
            return false;
        }

        string args = raw.Substring(open + 1, close - open - 1);
        int depth = 0, comma = -1;
        for (int i = 0; i < args.Length && comma < 0; i++)
        {
            switch (args[i])
            {
                case '(': depth++; break;
                case ')': depth--; break;
                case ',' when depth == 0: comma = i; break;
            }
        }

        if (comma < 0)
        {
            return false;
        }

        string basisText = args.Substring(0, comma).Trim(), expr = args.Substring(comma + 1).Trim();
        if (basisText.Length == 0 || expr.Length == 0 || HasTopLevelComma(expr))
        {
            return false;
        }

        bool any = basisText.Equals("any", StringComparison.OrdinalIgnoreCase);
        Length basis = Length.Auto;
        if (!any && _calcSizeAllowsContent && basisText.Equals("content", StringComparison.OrdinalIgnoreCase))
        {
            // CSS Flexbox 1 section 7.2.1: content is a flex-basis keyword; as a calc-size() basis there it is the item's max-content size.
            basis = new Length(LengthKind.MaxContent, 0);
        }
        else if (!any && !Len(CssTree.ParseComponentValueList(basisText).Values, LengthAllow.Auto | LengthAllow.Percent | LengthAllow.Sizing, in ctx, out basis))
        {
            return false;
        }

        var value = new CalcSizeValue(basis, any, expr, in ctx, _zoom);
        if (!value.TryEval(0, 0, out _))
        {
            return false;
        }

        result = new Length(value);
        return true;
    }

    // CSS Viewport 1 §4: the used value of a length is pre-multiplied by the element's effective zoom. Lengths are resolved against the
    // unzoomed font and viewport (so 1em is the unzoomed font size) and scaled once here, which is the same as resolving them zoomed.
    private double Px(CssQuantity q, in LengthContext ctx)
    {
        double px = q.Resolve(in ctx, 0);
        return Length.Clamp(px * _zoom);
    }

    private Length ToLength(CssQuantity q, in LengthContext ctx, bool nonNegative, bool numberAllowed)
    {
        if (q.Calc is not null)
        {
            if (q.Dimension == CssDimension.Number)
            {
                double n = q.Calc.Resolve(in ctx, 0);
                return new Length(LengthKind.Number, double.IsNaN(n) ? 0 : (nonNegative ? Math.Max(0, n) : n));
            }

            if (q.Calc.ContainsPercentage)
            {
                return new Length(LengthKind.Calc, 0, new CalcValue(q, in ctx, _zoom));
            }

            double px = Px(q, in ctx);
            return new Length(LengthKind.Px, nonNegative ? Math.Max(0, px) : px);
        }

        if (q.Unit == CssUnit.Percent)
        {
            return new Length(LengthKind.Percent, Length.Clamp(q.Value));
        }

        if (q.Unit == CssUnit.None && numberAllowed)
        {
            return new Length(LengthKind.Number, q.Value);
        }

        return new Length(LengthKind.Px, Px(q, in ctx));
    }

    private static bool Set(ref ComputedValues r, PropertyId id, Length l)
    {
        Assign(ref r, id, l);
        return true;
    }

    private static bool Assign(ref ComputedValues r, PropertyId id, Length l)
    {
        switch (id)
        {
            case PropertyId.Top: r.Top = l; break;
            case PropertyId.Right: r.Right = l; break;
            case PropertyId.Bottom: r.Bottom = l; break;
            case PropertyId.Left: r.Left = l; break;
            case PropertyId.Width: r.Width = l; break;
            case PropertyId.Height: r.Height = l; break;
            case PropertyId.MinWidth: r.MinWidth = l; break;
            case PropertyId.MinHeight: r.MinHeight = l; break;
            case PropertyId.MaxWidth: r.MaxWidth = l; break;
            case PropertyId.MaxHeight: r.MaxHeight = l; break;
            case PropertyId.MarginTop: r.MarginTop = l; break;
            case PropertyId.MarginRight: r.MarginRight = l; break;
            case PropertyId.MarginBottom: r.MarginBottom = l; break;
            case PropertyId.MarginLeft: r.MarginLeft = l; break;
            case PropertyId.PaddingTop: r.PaddingTop = l; break;
            case PropertyId.PaddingRight: r.PaddingRight = l; break;
            case PropertyId.PaddingBottom: r.PaddingBottom = l; break;
            case PropertyId.PaddingLeft: r.PaddingLeft = l; break;
            case PropertyId.LetterSpacing: r.LetterSpacing = l; break;
            case PropertyId.WordSpacing: r.WordSpacing = l; break;
            case PropertyId.TabSize: r.TabSize = l; break;
            default: return false;
        }

        return true;
    }

    // ---- individual properties ----

    private bool ParseDisplay(ComponentValueList v)
    {
        // CSS Grid 3 §2.2: grid-lanes and inline-grid-lanes, and the two-keyword forms `block grid-lanes` and `inline grid-lanes`.
        int words = SplitParts(v);
        if (words is 1 or 2 && IsIdentPart(_parts[words - 1], out ReadOnlySpan<char> last))
        {
            bool lanes = last.Equals("grid-lanes", StringComparison.OrdinalIgnoreCase);
            bool inlineLanes = last.Equals("inline-grid-lanes", StringComparison.OrdinalIgnoreCase) && words == 1;
            if (lanes || inlineLanes)
            {
                OuterDisplay outer = inlineLanes ? OuterDisplay.Inline : OuterDisplay.Block;
                if (words == 2)
                {
                    if (!IsIdentPart(_parts[0], out ReadOnlySpan<char> first))
                    {
                        return false;
                    }

                    if (first.Equals("inline", StringComparison.OrdinalIgnoreCase))
                    {
                        outer = OuterDisplay.Inline;
                    }
                    else if (!first.Equals("block", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }

                _r.Display = new DisplayType(outer, InnerDisplay.GridLanes);
                return true;
            }
        }

        if (!DisplayValue.TryParse(v, out DisplayValue d))
        {
            return false;
        }

        _webkitBox = d.Kind == DisplayKind.Box && d.Inside == RecursiveAI.OneHtml.Css.DisplayInside.WebkitBox;
        switch (d.Kind)
        {
            case DisplayKind.None:
                _r.Display = DisplayType.None;
                return true;
            case DisplayKind.Contents:
                _r.Display = new DisplayType(OuterDisplay.Contents, InnerDisplay.Flow);
                return true;
            case DisplayKind.Internal:
            {
                InnerDisplay inner;
                switch (d.InternalName)
                {
                    case "table-row-group": inner = InnerDisplay.TableRowGroup; break;
                    case "table-header-group": inner = InnerDisplay.TableHeaderGroup; break;
                    case "table-footer-group": inner = InnerDisplay.TableFooterGroup; break;
                    case "table-row": inner = InnerDisplay.TableRow; break;
                    case "table-cell": inner = InnerDisplay.TableCell; break;
                    case "table-column-group": inner = InnerDisplay.TableColumnGroup; break;
                    case "table-column": inner = InnerDisplay.TableColumn; break;
                    case "table-caption": inner = InnerDisplay.TableCaption; break;
                    case "ruby-base": _r.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.RubyBase); return true;
                    case "ruby-text": _r.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.RubyText); return true;
                    case "ruby-base-container": _r.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.RubyBaseContainer); return true;
                    case "ruby-text-container": _r.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.RubyTextContainer); return true;
                    default:
                        _r.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.Ruby);
                        return true;
                }

                _r.Display = new DisplayType(OuterDisplay.TableInternal, inner);
                return true;
            }

            default:
            {
                if (d.Outside == RecursiveAI.OneHtml.Css.DisplayOutside.RunIn)
                {
                    // CSS Display 3 §7: a run-in box is inline-level; the box tree moves it into the block that follows. Only the flow
                    // inner type is run-in (the sequence is merged as inline content).
                    if (d.Inside != RecursiveAI.OneHtml.Css.DisplayInside.Flow)
                    {
                        return false;
                    }

                    _r.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.Flow, false, true);
                    return true;
                }

                OuterDisplay outer = d.Outside == RecursiveAI.OneHtml.Css.DisplayOutside.Block ? OuterDisplay.Block : OuterDisplay.Inline;
                if (d.Inside == RecursiveAI.OneHtml.Css.DisplayInside.Math && words == 1)
                {
                    // MathML Core §2.1: a lone `math` is inline math; only `block math` is block-level. Math boxes lay out as flow here.
                    outer = OuterDisplay.Inline;
                }

                InnerDisplay inner = d.Inside switch
                {
                    RecursiveAI.OneHtml.Css.DisplayInside.FlowRoot => InnerDisplay.FlowRoot,
                    RecursiveAI.OneHtml.Css.DisplayInside.Table => InnerDisplay.Table,
                    RecursiveAI.OneHtml.Css.DisplayInside.Flex => InnerDisplay.Flex,
                    RecursiveAI.OneHtml.Css.DisplayInside.Grid => InnerDisplay.Grid,
                    RecursiveAI.OneHtml.Css.DisplayInside.Ruby => InnerDisplay.Ruby,
                    _ => InnerDisplay.Flow,
                };
                // list-item only applies to flow and flow-root inner types (CSS Display 3 §2.5).
                _r.Display = new DisplayType(outer, inner, d.IsListItem && inner is InnerDisplay.Flow or InnerDisplay.FlowRoot);
                return true;
            }
        }
    }

    private bool ParseFontSize(ComponentValueList v)
    {
        // CSS Fonts 4 section 2.5: `math` scales the parent's size by the change of math-depth between the parent and this element.
        if (IsWord(v, "math"))
        {
            _r.FontSize = _parentCtx.FontSize * MathScale(_r.Ext.MathDepth - _parent.Ext.MathDepth) * _zoom;
            _r.FontSizeKeyword = 0;
            _r.FontSizeRelative = _parent.FontSizeRelative;
            return true;
        }

        // CSS Fonts 4 §2.5: em and % refer to the parent's font size.
        if (!TypedProperties.TryParseFontSize(v, out FontSizeValue? fs) || fs is null)
        {
            return false;
        }

        // Absolute-size keywords of a generic-monospace list scale from the smaller monospace medium (see MonospaceScale).
        double rebase = MonospaceRebase();
        var basis = rebase == 1 ? _parentCtx : _parentCtx with { FontSize = _parentCtx.FontSize * rebase };
        double px = fs.ResolvePx(in basis, IsMonospaceOnly(_r.FontFamily) ? 16 * MonospaceScale : 16);
        if (double.IsNaN(px))
        {
            return false;
        }

        if (px < 0)
        {
            // A negative literal is invalid, but a math function that resolves below zero is clamped (CSS Values 4 §10.1 range clamping).
            if (!(SinglePart(v, out ComponentValue only) && only.Raw.Contains('(')))
            {
                return false;
            }

            px = 0;
        }

        byte keyword = fs.Keyword is null ? (byte)0 : KeywordNumber(fs.Keyword);
        if (keyword != 0)
        {
            _r.FontSizeRelative = true;
        }
        else if (fs.Keyword is not null || IsRelativeFontSizeSpec(v))
        {
            // A size relative to a keyword-derived one stays relative; the computed value reports it raised to the minimum logical size
            // (see ComputedValueText), while em and rem lengths keep resolving against the unraised size.
            _r.FontSizeRelative = _parent.FontSizeRelative;
        }
        else
        {
            _r.FontSizeRelative = false;
        }

        _r.FontSize = px * _zoom;
        _r.FontSizeKeyword = keyword;
        return true;
    }

    // A font-size written as a bare percentage or em, or as a calc() with percentages and numbers only (no length term): the forms Chrome
    // treats as relative. calc(0.3em + 0px), min(30%, 20px) and rem lengths resolve to absolute sizes there.
    private static bool IsRelativeFontSizeSpec(ComponentValueList v)
    {
        if (!SinglePart(v, out ComponentValue only))
        {
            return false;
        }

        string raw = only.Raw.ToString().Trim();
        if (raw.EndsWith('%'))
        {
            return !raw.Contains('(');
        }

        if (raw.StartsWith("calc(", StringComparison.OrdinalIgnoreCase))
        {
            bool percent = false;
            for (int i = 5; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '%')
                {
                    percent = true;
                }
                else if (!(char.IsAsciiDigit(c) || c is '.' or '+' or '-' or '*' or '/' or '(' or ')' or ' '))
                {
                    return false;
                }
            }

            return percent;
        }

        return raw.EndsWith("em", StringComparison.OrdinalIgnoreCase) && !raw.EndsWith("rem", StringComparison.OrdinalIgnoreCase) && !raw.Contains('(');
    }

    private static byte KeywordNumber(string keyword) => keyword switch
    {
        "xx-small" => 1,
        "x-small" => 2,
        "small" => 3,
        "medium" => MediumKeyword,
        "large" => 5,
        "x-large" => 6,
        "xx-large" => 7,
        "xxx-large" => 8,
        _ => 0,
    };

    private bool ParseFontWeight(ComponentValueList v)
    {
        if (!TypedProperties.TryParseFontWeight(v, out FontWeightValue? w) || w is null)
        {
            return false;
        }

        _r.FontWeight = w.Resolve(_parent.FontWeight);
        return true;
    }

    private bool ParseFontStyle(ComponentValueList v)
    {
        if (!TypedProperties.TryParseFontStyle(v, out FontStyleValue s))
        {
            return false;
        }

        switch (s.Keyword)
        {
            case "italic":
                _r.FontStyle = FontStyleKind.Italic;
                break;
            case "oblique":
                // CSS Fonts 4 §2.3: oblique 0deg computes to normal.
                _r.FontStyle = s.AngleWritten && s.ObliqueAngleDegrees == 0 ? FontStyleKind.Normal : FontStyleKind.Oblique;
                _r.ObliqueAngle = s.ObliqueAngleDegrees;
                break;
            default:
                _r.FontStyle = FontStyleKind.Normal;
                break;
        }

        return true;
    }

    private bool ParseFontFamily(ComponentValueList v)
    {
        if (!TypedProperties.TryParseFontFamily(v, out FontFamilyValue? f) || f is null || f.Names.Count > 64)
        {
            return false;
        }

        var names = new string[f.Names.Count];
        var generic = new bool[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = f.Names[i];
            generic[i] = f.IsGeneric[i];
        }

        _r.FontFamily = new FontFamilyList(names, generic);
        return true;
    }

    private bool ParseFontStretch(ComponentValueList v)
    {
        if (SinglePart(v, out ComponentValue sp) && IsIdent(sp))
        {
            int k = WordIndex(sp.Raw, StretchWords);
            if (k < 0)
            {
                return false;
            }

            _r.FontStretch = StretchPercents[k];
            return true;
        }

        if (!CssQuantity.TryParse(v, QuantityKinds.Percentage | QuantityKinds.NonNegative, out CssQuantity q))
        {
            return false;
        }

        double p = q.Calc is not null ? q.Calc.Resolve(in _ctx, 100) : q.Value;
        _r.FontStretch = double.IsNaN(p) ? 100 : Math.Max(0, p);
        return true;
    }

    private bool ParseLineHeight(ComponentValueList v)
    {
        // CSS Inline 3 §4.2: normal | <number [0,∞]> | <length-percentage [0,∞]>; a percentage computes to a length from the element's own font size.
        if (!Len(v, LengthAllow.Percent | LengthAllow.Normal | LengthAllow.Number | LengthAllow.NonNegative, out Length l))
        {
            return false;
        }

        if (l.IsPercentage)
        {
            l = new Length(LengthKind.Px, l.Resolve(_r.FontSize));
        }

        _r.LineHeight = l;
        return true;
    }

    private bool ParseVerticalAlign(ComponentValueList v)
    {
        if (Word(v, VerticalAlignWords, out int k))
        {
            _r.VerticalAlign = (VerticalAlignKind)k;
            _r.VerticalAlignOffset = Length.Zero;
            return true;
        }

        if (!Len(v, LengthAllow.Percent, out Length l))
        {
            return false;
        }

        _r.VerticalAlign = VerticalAlignKind.Length;
        _r.VerticalAlignOffset = l;
        return true;
    }

    private bool ParseTextIndent(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 3)
        {
            return false;
        }

        bool hanging = false, eachLine = false, haveLength = false;
        Length length = Length.Zero;
        for (int i = 0; i < n; i++)
        {
            if (IsIdentPart(_parts[i], out ReadOnlySpan<char> t))
            {
                if (t.Equals("hanging", StringComparison.OrdinalIgnoreCase) && !hanging)
                {
                    hanging = true;
                }
                else if (t.Equals("each-line", StringComparison.OrdinalIgnoreCase) && !eachLine)
                {
                    eachLine = true;
                }
                else
                {
                    return false;
                }
            }
            else if (!haveLength && Len(n == 1 ? v : ListOf(_parts[i]), LengthAllow.Percent, out length))
            {
                haveLength = true;
            }
            else
            {
                return false;
            }
        }

        if (!haveLength)
        {
            return false;
        }

        _r.TextIndent = length;
        _r.TextIndentHanging = hanging;
        _r.TextIndentEachLine = eachLine;
        return true;
    }

    private bool ParseAspectRatio(ComponentValueList v)
    {
        // CSS Sizing 4 §5.1: auto || <ratio>, <ratio> = <number [0,∞]> [ / <number [0,∞]> ]?
        int n = SplitParts(v);
        if (n < 1)
        {
            return false;
        }

        bool auto = false;
        bool haveRatio = false;
        double ratioW = 0, ratioH = 0;
        int i = 0;
        while (i < n)
        {
            if (IsIdentPart(_parts[i], out ReadOnlySpan<char> t))
            {
                if (!t.Equals("auto", StringComparison.OrdinalIgnoreCase) || auto)
                {
                    return false;
                }

                auto = true;
                i++;
                continue;
            }

            if (haveRatio || !PartNumber(_parts[i], out double w))
            {
                return false;
            }

            double h = 1;
            i++;
            if (i < n && IsSlash(_parts[i]))
            {
                if (i + 1 >= n || !PartNumber(_parts[i + 1], out h))
                {
                    return false;
                }

                i += 2;
            }

            haveRatio = true;
            ratioW = w;
            ratioH = h;
        }

        if (!auto && !haveRatio)
        {
            return false;
        }

        _r.AspectRatioAuto = auto;
        _r.AspectRatioWidth = ratioW;
        _r.AspectRatioHeight = ratioH;
        return true;
    }

    // A <number> that may be a calc() of numbers (CSS Values 4 §10): flex factors, orphans, widows and column-count take one.
    private bool ListNumber(ComponentValueList v, out double value)
    {
        value = 0;
        if (SinglePart(v, out ComponentValue p) && PartNumber(p, out value))
        {
            return true;
        }

        if (!CssQuantity.TryParse(v, QuantityKinds.Number, out CssQuantity q))
        {
            return false;
        }

        value = q.Calc is not null ? q.Calc.Resolve(in _ctx, 0) : q.Value;
        return value >= 0 && double.IsFinite(value);
    }

    private bool PartNumber(ComponentValue part, out double value)
    {
        value = 0;
        if (part.Kind == ComponentValueKind.Function)
        {
            return TryMathNumber(part, out value) && value >= 0 && !double.IsInfinity(value);
        }

        if (part.Kind != ComponentValueKind.Token || part.Token.Kind != CssTokenKind.Number)
        {
            return false;
        }

        value = part.Token.NumberValue;
        return value >= 0 && !double.IsInfinity(value);
    }

    private bool ParseBorderWidth(PropertyId id, ComponentValueList v)
    {
        // CSS Backgrounds 3 §4.1: <line-width> = <length [0,∞]> | thin | medium | thick. Chrome's values are 1, 3 and 5 px.
        double px;
        if (SinglePart(v, out ComponentValue bp) && IsIdent(bp))
        {
            ReadOnlySpan<char> t = bp.Raw;
            if (t.Equals("thin", StringComparison.OrdinalIgnoreCase))
            {
                px = 1 * _zoom;
            }
            else if (t.Equals("medium", StringComparison.OrdinalIgnoreCase))
            {
                px = 3 * _zoom;
            }
            else if (t.Equals("thick", StringComparison.OrdinalIgnoreCase))
            {
                px = 5 * _zoom;
            }
            else
            {
                return false;
            }
        }
        else
        {
            if (!Len(v, LengthAllow.NonNegative, out Length l))
            {
                return false;
            }

            px = l.Value;
        }

        _rawBorderWidth[id - PropertyId.BorderTopWidth] = px;
        return true;
    }

    private bool ParseColorProperty(PropertyId id, ComponentValueList v)
    {
        if (!CssColor.TryParse(v, out CssColor c, ColorOptions))
        {
            return false;
        }

        ColorValue value;
        if (c.IsCurrentColor)
        {
            // CSS Color 4 §4.5: for the `color` property itself currentcolor means inherit.
            if (id == PropertyId.Color)
            {
                value = _hasParent ? _parent.Color : SystemColors.CanvasText(_r.DarkScheme, _env.Palette);
            }
            else
            {
                value = ColorValue.CurrentColor;
            }
        }
        else
        {
            _legacyFunction = SinglePart(v, out ComponentValue only) && IsLegacyFunction(only);
            value = ToColorValue(in c);
            _legacyFunction = false;
            if (id == PropertyId.Color && value.IsFunctionOfCurrentColor && _hasParent && !_source.Declares(id))
            {
                // An inherited color is the parent's computed one; resolving the function again would compound it.
                value = _parent.Color;
            }
            else if (id == PropertyId.Color && value.IsFunctionOfCurrentColor)
            {
                // For `color` itself currentcolor is the inherited color (CSS Color 4 section 4.5), inside a function too.
                value = value.Resolve(_hasParent ? _parent.Color : SystemColors.CanvasText(_r.DarkScheme, _env.Palette));
            }
        }

        switch (id)
        {
            case PropertyId.BorderTopColor: _r.BorderTopColor = value; break;
            case PropertyId.BorderRightColor: _r.BorderRightColor = value; break;
            case PropertyId.BorderBottomColor: _r.BorderBottomColor = value; break;
            case PropertyId.BorderLeftColor: _r.BorderLeftColor = value; break;
            case PropertyId.BackgroundColor: _r.BackgroundColor = value; break;
            default: _r.Color = value; break;
        }

        return true;
    }

    private bool ParseRadius(PropertyId id, ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        const LengthAllow Allow = LengthAllow.Percent | LengthAllow.NonNegative;
        if (!Len(n == 1 ? v : ListOf(_parts[0]), Allow, out Length h))
        {
            return false;
        }

        Length vert = h;
        if (n == 2 && !Len(ListOf(_parts[1]), Allow, out vert))
        {
            return false;
        }

        var radius = new CornerRadius(h, vert);
        switch (id)
        {
            case PropertyId.BorderTopLeftRadius: _r.BorderTopLeftRadius = radius; break;
            case PropertyId.BorderTopRightRadius: _r.BorderTopRightRadius = radius; break;
            case PropertyId.BorderBottomRightRadius: _r.BorderBottomRightRadius = radius; break;
            default: _r.BorderBottomLeftRadius = radius; break;
        }

        return true;
    }

    private bool ParseOverflowClipMargin(ComponentValueList v)
    {
        // CSS Overflow 4 §3.2: <visual-box> || <length>; the box defaults to padding-box and a negative length shrinks the edge.
        int n = SplitParts(v);
        if (n < 1 || n > 2)
        {
            return false;
        }

        bool haveBox = false, haveLength = false;
        var box = ClipMarginBoxKind.PaddingBox;
        double px = 0;
        for (int i = 0; i < n; i++)
        {
            if (IsIdentPart(_parts[i], out ReadOnlySpan<char> t))
            {
                int k = WordIndex(t, ClipMarginWords);
                if (k < 0 || haveBox)
                {
                    return false;
                }

                box = (ClipMarginBoxKind)k;
                haveBox = true;
            }
            else
            {
                if (haveLength || !Len(RecursiveAI.OneHtml.Css.CssTree.ParseComponentValueList(_parts[i].Raw.ToString()).Values, LengthAllow.Length, out Length l) || l.Kind != LengthKind.Px)
                {
                    return false;
                }

                px = l.Value;
                haveLength = true;
            }
        }

        _r.OverflowClipMarginBox = box;
        _r.OverflowClipMarginPx = px;
        return true;
    }

    private bool ParseZIndex(ComponentValueList v)
    {
        if (IsWord(v, "auto"))
        {
            _r.ZIndexAuto = true;
            _r.ZIndex = 0;
            return true;
        }

        if (!TryInteger(v, out int index))
        {
            return false;
        }

        _r.ZIndexAuto = false;
        _r.ZIndex = index;
        return true;
    }

    // Values 4 §10.9: an <integer> may come from a math function, rounded to the nearest, halves toward positive infinity.
    private bool TryInteger(ComponentValueList v, out int value)
    {
        value = 0;
        if (!CssQuantity.TryParse(v, QuantityKinds.Number | QuantityKinds.IntegerOnly, out CssQuantity q))
        {
            return false;
        }

        double n = q.Calc is not null ? q.Calc.Resolve(in _ctx, 0) : q.Value;
        value = double.IsNaN(n) ? 0 : (int)Math.Clamp(Math.Floor(n + 0.5), int.MinValue, int.MaxValue);
        return true;
    }

    private bool ParseContent(ComponentValueList v)
    {
        _r.ContentImage = ImageSpec.None;
        _r.ContentAlt = string.Empty;
        if (IsWord(v, "normal"))
        {
            _r.Content = ContentKind.Normal;
            _r.ContentText = string.Empty;
            return true;
        }

        if (IsWord(v, "none"))
        {
            _r.Content = ContentKind.None;
            _r.ContentText = string.Empty;
            return true;
        }

        int n = SplitParts(v);
        if (n < 1)
        {
            return false;
        }

        // CSS Generated Content 3 §2: [ <content-replacement> | <content-list> ] [ / [ <string> | <counter> ]+ ]?
        // Only strings are expanded here; every other item makes the value `Other`, which generates an empty box until counters and quotes are built.
        bool onlyStrings = true;
        string text = string.Empty;
        int strings = 0;
        for (int i = 0; i < n; i++)
        {
            ComponentValue p = _parts[i];
            if (p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.QuotedString)
            {
                string s = p.Token.Value;
                text = strings == 0 ? s : string.Concat(text, s);
                strings++;
            }
            else if (IsSlash(p))
            {
                break;
            }
            else
            {
                onlyStrings = false;
                if (p.Kind == ComponentValueKind.Function && !OneRender.Tree.ContentList.IsValidCounterCall(p.Raw.ToString().Trim()))
                {
                    return false;
                }
            }
        }

        if (onlyStrings && strings > 0)
        {
            _r.Content = ContentKind.Text;
            _r.ContentText = text;
            for (int i = 0; i < n; i++)
            {
                if (IsSlash(_parts[i]))
                {
                    var alt = new System.Text.StringBuilder();
                    for (int k = i + 1; k < n; k++)
                    {
                        alt.Append(alt.Length > 0 ? " " : string.Empty);
                        if (_parts[k].Kind == ComponentValueKind.Token && _parts[k].Token.Kind == CssTokenKind.QuotedString)
                        {
                            alt.Append('"').Append(_parts[k].Token.Value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)).Append('"');
                        }
                        else
                        {
                            alt.Append(_parts[k].Raw);
                        }
                    }

                    _r.ContentAlt = alt.ToString();
                    break;
                }
            }
        }
        else
        {
            _r.Content = ContentKind.Other;
            _r.ContentText = v.Raw.ToString().Trim();
            // A lone <image> (before any `/ alt`) is the replaced content of CSS Generated Content 3 section 2.
            if (!onlyStrings && strings == 0 && !IsSlash(_parts[0]) && (n == 1 || IsSlash(_parts[1])) && TryImage(_parts[0], out ImageSpec image) && image.Kind != ImageSourceKind.None)
            {
                _r.ContentImage = image;
            }
            else if (!onlyStrings)
            {
                _r.ContentText = MarkContentImages(n, _r.ContentText);
            }
        }

        return true;
    }

    /// <summary>Marks the start of an image inside the text of a content list; the resolved address follows, then <see cref="ImageEnd"/>.</summary>
    internal const char ImageStart = '\uE0FA';

    /// <summary>Ends an image mark in the text of a content list.</summary>
    internal const char ImageEnd = '\uE0FB';

    // CSS Generated Content 3 section 2: a content list may hold images between its strings and counters. Each url() becomes a string item
    // made of the marks around the address resolved against the sheet, so the list evaluates to text the box builder splits into text and
    // image boxes. Other image kinds in a list are left as they were (they generate nothing).
    private string MarkContentImages(int n, string raw)
    {
        var sb = new System.Text.StringBuilder(raw.Length + 16);
        bool any = false;
        for (int i = 0; i < n; i++)
        {
            ComponentValue p = _parts[i];
            if (IsSlash(p))
            {
                break;
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            if (TryImage(p, out ImageSpec image) && image.Kind == ImageSourceKind.Url && image.Url is not null)
            {
                any = true;
                sb.Append('"').Append(ImageStart);
                foreach (char c in image.Url)
                {
                    if (c is '"' or '\\')
                    {
                        sb.Append('\\');
                    }

                    sb.Append(c);
                }

                sb.Append(ImageEnd).Append('"');
            }
            else
            {
                sb.Append(p.Raw);
            }
        }

        return any ? sb.ToString() : raw;
    }

    // CSS Generated Content 3 section 3: quotes: auto | none | [ <string> <string> ]+
    private bool ParseQuotes(ComponentValueList v)
    {
        if (SinglePart(v, out ComponentValue one) && IsIdent(one))
        {
            if (one.Raw.Equals("none", StringComparison.OrdinalIgnoreCase) || one.Raw.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                _r.Quotes = one.Raw.ToString().ToLowerInvariant();
                return true;
            }

            return false;
        }

        var sb = new System.Text.StringBuilder();
        int count = 0;
        foreach (ComponentValue p in v)
        {
            if (p.IsWhitespace)
            {
                continue;
            }

            if (p.Kind != ComponentValueKind.Token || p.Token.Kind != CssTokenKind.QuotedString || ++count > 64)
            {
                return false;
            }

            if (count > 1)
            {
                sb.Append('\u0001');
            }

            sb.Append(p.Token.Value);
        }

        if (count == 0 || (count & 1) != 0)
        {
            return false; // pairs only
        }

        _r.Quotes = sb.ToString();
        return true;
    }

    private bool ParseListStyleType(ComponentValueList v)
    {
        if (!SinglePart(v, out ComponentValue p))
        {
            return false;
        }

        if (p.Kind == ComponentValueKind.Function)
        {
            // CSS Counter Styles 3 section 8: symbols() is the one function a counter style may be written as; the marker
            // code reads it from the text, and an invalid one makes the declaration invalid.
            string raw = p.Raw.ToString();
            if (!OneRender.Tree.CounterStyles.TryParseSymbols(raw, out _))
            {
                return false;
            }

            _r.ListStyleType = raw;
            _r.ListStyleTypeIsString = false;
            return true;
        }

        if (p.Kind != ComponentValueKind.Token)
        {
            return false;
        }

        switch (p.Token.Kind)
        {
            case CssTokenKind.Ident:
                _r.ListStyleType = p.Token.Value;
                _r.ListStyleTypeIsString = false;
                return true;
            case CssTokenKind.QuotedString:
                _r.ListStyleType = p.Token.Value;
                _r.ListStyleTypeIsString = true;
                return true;
            default:
                return false;
        }
    }
}
