using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

internal sealed partial class StyleComputer
{
    private bool ApplyTextExt(PropertyId id, ComponentValueList v)
    {
        switch (id)
        {
            case PropertyId.TextDecorationInset:
                return ParseDecorationInset(v);
            case PropertyId.WordSpaceTransform:
                return ParseWordSpaceTransform(v);
            case PropertyId.BaselineShift:
                return ParseBaselineShift(v);
            case PropertyId.TextDecorationSkipInk:
            {
                if (!Word(v, TextExt.SkipInkWords, out int si))
                {
                    return false;
                }

                _r.Ext.SkipInk = (byte)si;
                return true;
            }

            case PropertyId.RubyAlign:
            {
                if (!Word(v, TextExt.RubyAlignWords, out int ra))
                {
                    return false;
                }

                _r.Ext.RubyAlign = (byte)ra;
                return true;
            }

            case PropertyId.RubyOverhang:
            {
                if (!Word(v, TextExt.RubyOverhangWords, out int ro))
                {
                    return false;
                }

                _r.Ext.RubyOverhang = (byte)ro;
                return true;
            }

            case PropertyId.RubyMerge:
            {
                if (!Word(v, TextExt.RubyMergeWords, out int rm))
                {
                    return false;
                }

                _r.Ext.RubyMerge = (byte)rm;
                return true;
            }

            case PropertyId.RubyPosition:
                return ParseRubyPosition(v);
            case PropertyId.ReadingFlow:
            {
                if (!Word(v, TextExt.ReadingFlowWords, out int rf))
                {
                    return false;
                }

                _r.Ext.ReadingFlow = (byte)rf;
                return true;
            }

            case PropertyId.FrameSizing:
            {
                if (!Word(v, ["auto", "content-height"], out int fs))
                {
                    return false;
                }

                _r.Ext.FrameSizing = (byte)fs;
                return true;
            }
            case PropertyId.ScrollMarkerGroup:
                return ParseScrollMarkerGroup(v);

            case PropertyId.MarginTrim:
                return ParseMarginTrim(v);

            case PropertyId.ForcedColorAdjust:
            {
                // CSS Color Adjust 1 section 3.1: auto | none | preserve-parent-color.
                if (!Word(v, TextExt.ForcedColorAdjustWords, out int fca))
                {
                    return false;
                }

                _r.Ext.ForcedColorAdjust = (byte)fca;
                return true;
            }

            case PropertyId.Interactivity:
            {
                // CSS UI 4 section 6.3: auto | inert.
                if (!Word(v, ["auto", "inert"], out int iv))
                {
                    return false;
                }

                _r.Ext.InteractivityInert = iv == 1;
                return true;
            }

            case PropertyId.AppRegion:
            {
                if (!Word(v, TextExt.AppRegionWords, out int region))
                {
                    return false;
                }

                _r.Ext.AppRegion = (byte)region;
                return true;
            }

            case PropertyId.Resize:
            {
                // CSS UI 4 section 5.1: none | both | horizontal | vertical | block | inline.
                if (!Word(v, TextExt.ResizeWords, out int resize))
                {
                    return false;
                }

                _r.Ext.Resize = (byte)resize;
                return true;
            }

            case PropertyId.UserSelect:
            {
                // CSS UI 4 section 6.1: auto | text | none | contain | all. The computed value is the specified keyword.
                if (!Word(v, TextExt.UserSelectWords, out int us))
                {
                    return false;
                }

                _r.Ext.UserSelect = (byte)us;
                return true;
            }

            case PropertyId.ContainerType:
            {
                // CSS Containment 3 section 3.1: normal | [ size | inline-size ] || scroll-state. scroll-state only matters to queries.
                int type = 0, seen = 0;
                bool normal = false, scrollState = false;
                foreach (ComponentValue c in v)
                {
                    if (c.IsWhitespace)
                    {
                        continue;
                    }

                    if (!IsIdent(c) || ++seen > 2)
                    {
                        return false;
                    }

                    ReadOnlySpan<char> w = c.Raw;
                    if (w.Equals("normal", StringComparison.OrdinalIgnoreCase)) { normal = true; }
                    else if (w.Equals("size", StringComparison.OrdinalIgnoreCase) && type == 0) { type = 2; }
                    else if (w.Equals("inline-size", StringComparison.OrdinalIgnoreCase) && type == 0) { type = 1; }
                    else if (w.Equals("scroll-state", StringComparison.OrdinalIgnoreCase) && !scrollState) { scrollState = true; }
                    else { return false; }
                }

                if (seen == 0 || (normal && seen != 1))
                {
                    return false;
                }

                _r.Ext.ContainerType = (byte)type;
                return true;
            }

            case PropertyId.BlockStepSize:
            {
                // CSS Rhythm 1 section 2.1: none | <length [0,inf]>.
                if (!Len(v, LengthAllow.None | LengthAllow.NonNegative, out Length bs) || bs.Kind is not (LengthKind.None or LengthKind.Px))
                {
                    return false;
                }

                _r.Ext.BlockStepSize = bs.Kind == LengthKind.Px ? bs.Value : 0;
                return true;
            }

            case PropertyId.BlockStepInsert:
            {
                if (!Word(v, TextExt.BlockStepInsertWords, out int bi))
                {
                    return false;
                }

                _r.Ext.BlockStepInsert = (byte)bi;
                return true;
            }

            case PropertyId.BlockStepAlign:
            {
                if (!Word(v, TextExt.BlockStepAlignWords, out int ba))
                {
                    return false;
                }

                _r.Ext.BlockStepAlign = (byte)ba;
                return true;
            }

            case PropertyId.BlockStepRound:
            {
                if (!Word(v, TextExt.BlockStepRoundWords, out int br))
                {
                    return false;
                }

                _r.Ext.BlockStepRound = (byte)br;
                return true;
            }

            case PropertyId.ShapeOutside:
                return ParseShapeOutside(v);
            case PropertyId.CornerTopLeftShape:
            case PropertyId.CornerTopRightShape:
            case PropertyId.CornerBottomRightShape:
            case PropertyId.CornerBottomLeftShape:
                return ParseCornerShape(id, v);
            case PropertyId.BorderShape:
                return ParseBorderShape(v);
            case PropertyId.ShapeMargin:
            {
                // CSS Shapes 1 section 6.2: <length-percentage [0,inf]>.
                if (!Len(v, LengthAllow.Percent | LengthAllow.NonNegative, out Length sm))
                {
                    return false;
                }

                _r.Ext.ShapeMargin = sm;
                return true;
            }

            case PropertyId.ShapeImageThreshold:
            {
                // CSS Shapes 1 section 6.3: <opacity-value>, a number or a percentage, clamped to 0..1.
                if (!TypedProperties.TryParseOpacity(v, out double th))
                {
                    return false;
                }

                _r.Ext.ShapeImageThreshold = th;
                return true;
            }

            case PropertyId.ReadingOrder:
            {
                // CSS Display 4 section 5.1: <integer>.
                if (!SinglePart(v, out ComponentValue ro) || ro.Kind != ComponentValueKind.Token || ro.Token.Kind != CssTokenKind.Number
                    || double.IsInfinity(ro.Token.NumberValue) || ro.Token.NumberValue != Math.Floor(ro.Token.NumberValue))
                {
                    return false;
                }

                _r.Ext.ReadingOrder = (int)Math.Clamp(ro.Token.NumberValue, int.MinValue, int.MaxValue);
                return true;
            }

            case PropertyId.MaxLines:
                return ParseMaxLines(v);
            case PropertyId.BlockEllipsis:
                return ParseBlockEllipsis(v);
            case PropertyId.Continue:
            {
                // CSS Overflow 4 section 5.3 and 5.1.1: normal | discard | collapse, plus the -webkit-legacy value.
                if (!Word(v, TextExt.ContinueWords, out int ct))
                {
                    return false;
                }

                _r.Ext.Continue = (byte)ct;
                return true;
            }

            case PropertyId.WebkitBoxOrient:
            {
                if (!Word(v, ["horizontal", "vertical", "inline-axis", "block-axis"], out int bo))
                {
                    return false;
                }

                _r.Ext.BoxOrientVertical = bo is 1 or 3;
                return true;
            }

            case PropertyId.TextEmphasisStyle:
                return ParseEmphasisStyle(v);
            case PropertyId.TextEmphasisColor:
                if (TryColorList(v, out ColorValue ec))
                {
                    _r.Ext.EmphasisColor = ec;
                    return true;
                }

                return false;
            case PropertyId.TextFillColor:
                if (TryColorList(v, out ColorValue fc))
                {
                    _r.Ext.FillColor = fc;
                    return true;
                }

                return false;
            case PropertyId.TextEmphasisPosition:
                return ParseEmphasisPosition(v);
            case PropertyId.FontSizeAdjust:
                return ParseFontSizeAdjust(v);
            case PropertyId.FontVariantLigatures:
                return ParseFontFeatureText(FontFeatureSet.Ligatures, v);
            case PropertyId.FontVariantCaps:
                return ParseFontFeatureText(FontFeatureSet.Caps, v);
            case PropertyId.FontVariantNumeric:
                return ParseFontFeatureText(FontFeatureSet.Numeric, v);
            case PropertyId.FontVariantEastAsian:
                return ParseFontFeatureText(FontFeatureSet.EastAsian, v);
            case PropertyId.FontVariantEmoji:
                return ParseFontFeatureText(FontFeatureSet.Emoji, v);
            case PropertyId.FontVariantAlternates:
                return ParseFontFeatureText(FontFeatureSet.Alternates, v);
            case PropertyId.FontVariantPosition:
                return ParseFontFeatureText(FontFeatureSet.Position, v);
            case PropertyId.FontPalette:
            {
                // CSS Fonts 4 §9.2: normal | light | dark | <palette-identifier> | <palette-mix()>. A dashed identifier names a @font-palette-values rule.
                if (!SinglePart(v, out ComponentValue pp))
                {
                    return false;
                }

                if (pp.Kind == ComponentValueKind.Function)
                {
                    // palette-mix() is not drawn; the font's normal palette stands in for it.
                    _r.Ext.FontPalette = null;
                    return pp.IsFunctionNamed("palette-mix");
                }

                if (!IsIdentPart(pp, out ReadOnlySpan<char> word))
                {
                    return false;
                }

                if (word.Equals("normal", StringComparison.OrdinalIgnoreCase))
                {
                    _r.Ext.FontPalette = null;
                }
                else if (word.Equals("light", StringComparison.OrdinalIgnoreCase) || word.Equals("dark", StringComparison.OrdinalIgnoreCase))
                {
                    _r.Ext.FontPalette = word.ToString().ToLowerInvariant();
                }
                else if (word.Length > 2 && word[0] == '-' && word[1] == '-')
                {
                    _r.Ext.FontPalette = word.ToString();
                }
                else
                {
                    return false;
                }

                return true;
            }
            case PropertyId.WebkitBoxAlign:
            {
                if (!Word(v, ["stretch", "start", "center", "end", "baseline"], out int ba))
                {
                    return false;
                }

                _r.Ext.BoxAlign = (byte)ba;
                return true;
            }

            case PropertyId.FlexLineCount:
            {
                // Flexbox 2 section 6.1: <integer [1,∞]>.
                if (!SinglePart(v, out ComponentValue lc) || lc.Kind != ComponentValueKind.Token || lc.Token.Kind != CssTokenKind.Number || double.IsInfinity(lc.Token.NumberValue) || lc.Token.NumberValue != Math.Floor(lc.Token.NumberValue) || lc.Token.NumberValue < 1)
                {
                    return false;
                }

                _r.Ext.FlexLineCountM1 = (int)Math.Min(lc.Token.NumberValue, 1_000_000) - 1;
                return true;
            }
            case PropertyId.MathStyle:
            {
                // MathML Core section 3.2.2: normal | compact.
                if (IsWord(v, "normal"))
                {
                    _r.Ext.MathCompact = false;
                    return true;
                }

                if (IsWord(v, "compact"))
                {
                    _r.Ext.MathCompact = true;
                    return true;
                }

                return false;
            }

            case PropertyId.MathDepth:
                return ParseMathDepth(v);

            case PropertyId.FontLanguageOverride:
            {
                if (IsWord(v, "normal"))
                {
                    _r.Ext.LanguageOverride = null;
                    return true;
                }

                int count = SplitParts(v);
                if (count != 1 || _parts[0].Kind != ComponentValueKind.Token || _parts[0].Token.Kind != CssTokenKind.QuotedString)
                {
                    return false;
                }

                string tag = _parts[0].Token.Value.Trim();
                if (tag.Length is < 1 or > 4)
                {
                    return false;
                }

                _r.Ext.LanguageOverride = tag; // language system tags are case-sensitive: "trk" names no system
                return true;
            }

            case PropertyId.HyphenateCharacter:
            {
                // CSS Text 4 section 6.3: auto | <string>.
                if (IsWord(v, "auto"))
                {
                    _r.Ext.HyphenString = null;
                    return true;
                }

                if (SplitParts(v) != 1 || _parts[0].Kind != ComponentValueKind.Token || _parts[0].Token.Kind != CssTokenKind.QuotedString)
                {
                    return false;
                }

                string text = _parts[0].Token.Value ?? string.Empty;
                _r.Ext.HyphenString = text.Length > 64 ? text[..64] : text;
                return true;
            }

            case PropertyId.TextBoxTrim:
            {
                if (!Word(v, TextExt.TextBoxTrimWords, out int tb))
                {
                    return false;
                }

                _r.Ext.TextBoxTrim = (byte)tb;
                return true;
            }

            case PropertyId.TextBoxEdge:
                return ParseTextBoxEdge(v);

            case PropertyId.InitialLetter:
                return ParseInitialLetter(v);

            case PropertyId.TextAutospace:
                return ParseAutospace(v);
            case PropertyId.TextSpacingTrim:
                return ParseSpacingTrim(v);
            case PropertyId.TextFit:
                return ParseTextFit(v);

            case PropertyId.HangingPunctuation:
                return ParseHangingPunctuation(v);

            case PropertyId.TextWrapStyle:
            {
                if (!Word(v, TextExt.TextWrapStyleWords, out int tw))
                {
                    return false;
                }

                _r.Ext.TextWrapStyle = (byte)tw;
                return true;
            }

            case PropertyId.FontSynthesisPosition:
            {
                bool none = IsWord(v, "none");
                if (!none && !IsWord(v, "auto"))
                {
                    return false;
                }

                _r.Ext.NoPositionSynthesis = none;
                return true;
            }

            case PropertyId.FontFeatureSettings:
                return ParseFontFeatureText(FontFeatureSet.Settings, v);
            case PropertyId.Zoom:
                // Read ahead of every other property (see ApplyZoom); here the value only has to be valid.
                return ParseZoom(v, out _);
            default:
                return ApplyAnchor(id, v);
        }
    }

    // CSS Text 4 section 9.2.1: none | [ first || [ force-end | allow-end ] || last ]; each keyword at most once.
    private bool ParseHangingPunctuation(ComponentValueList v)
    {
        if (IsWord(v, "none"))
        {
            _r.Ext.HangPunct = 0;
            return true;
        }

        int count = SplitParts(v);
        if (count is < 1 or > 3)
        {
            return false;
        }

        int flags = 0;
        for (int i = 0; i < count; i++)
        {
            if (!IsIdent(_parts[i]))
            {
                return false;
            }

            string w = _parts[i].Token.Value ?? string.Empty;
            int bit = string.Equals(w, "first", StringComparison.OrdinalIgnoreCase) ? 1
                : string.Equals(w, "last", StringComparison.OrdinalIgnoreCase) ? 2
                : string.Equals(w, "force-end", StringComparison.OrdinalIgnoreCase) ? 4
                : string.Equals(w, "allow-end", StringComparison.OrdinalIgnoreCase) ? 8 : 0;
            if (bit == 0 || (flags & bit) != 0 || ((bit & 12) != 0 && (flags & 12) != 0))
            {
                return false;
            }

            flags |= bit;
        }

        _r.Ext.HangPunct = (byte)flags;
        return true;
    }

    // CSS Text 4 section 8.4: normal | auto | no-autospace | [ ideograph-alpha || ideograph-numeric || punctuation ] || [ insert | replace ]. The
    // value is kept as the spacings that are off; auto is taken as normal, and punctuation (French spacing only) adds nothing here.
    private bool ParseAutospace(ComponentValueList v)
    {
        if (IsWord(v, "normal") || IsWord(v, "auto"))
        {
            _r.Ext.Autospace = 0;
            return true;
        }

        if (IsWord(v, "no-autospace"))
        {
            _r.Ext.Autospace = 3;
            return true;
        }

        int count = SplitParts(v);
        if (count is < 1 or > 4)
        {
            return false;
        }

        int on = 0;
        bool any = false;
        for (int i = 0; i < count; i++)
        {
            if (!IsIdent(_parts[i]))
            {
                return false;
            }

            string w = _parts[i].Token.Value ?? string.Empty;
            if (string.Equals(w, "ideograph-alpha", StringComparison.OrdinalIgnoreCase))
            {
                on |= 1;
                any = true;
            }
            else if (string.Equals(w, "ideograph-numeric", StringComparison.OrdinalIgnoreCase))
            {
                on |= 2;
                any = true;
            }
            else if (string.Equals(w, "punctuation", StringComparison.OrdinalIgnoreCase))
            {
                any = true;
            }
            else if (!string.Equals(w, "insert", StringComparison.OrdinalIgnoreCase) && !string.Equals(w, "replace", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        // insert or replace alone mean normal.
        _r.Ext.Autospace = (byte)(any ? 3 & ~on : 0);
        return true;
    }

    // CSS Text 4 section 8.6: text-spacing-trim, one keyword.
    private bool ParseSpacingTrim(ComponentValueList v)
    {
        for (int i = 0; i < SpacingTrims.Names.Length; i++)
        {
            if (IsWord(v, SpacingTrims.Names[i]))
            {
                _r.Ext.SpacingTrim = (byte)i;
                return true;
            }
        }

        return false;
    }

    // CSS Text 5 section 1.1: none | [ grow | shrink ] [ consistent | per-line | per-line-all ]? <percentage>?, in that order.
    private static readonly string[] TextFitKinds = ["grow", "shrink"];
    private static readonly string[] TextFitScopes = ["consistent", "per-line", "per-line-all"];

    private bool ParseTextFit(ComponentValueList v)
    {
        if (IsWord(v, "none"))
        {
            _r.Ext.TextFit = 0;
            _r.Ext.TextFitLimit = 0;
            return true;
        }

        int count = SplitParts(v);
        if (count is < 1 or > 3 || !IsIdentPart(_parts[0], out ReadOnlySpan<char> first) || WordIndex(first, TextFitKinds) is not (>= 0 and var kind))
        {
            return false;
        }

        int at = 1, scope = 0;
        if (at < count && IsIdentPart(_parts[at], out ReadOnlySpan<char> second) && WordIndex(second, TextFitScopes) is >= 0 and var s)
        {
            scope = s;
            at++;
        }

        double limit = 0;
        if (at < count)
        {
            if (!Len(ListOf(_parts[at]), LengthAllow.Percent, out Length percent) || percent.Kind != LengthKind.Percent || percent.Value < 0)
            {
                return false;
            }

            limit = percent.Value / 100;
            at++;
        }

        if (at != count)
        {
            return false;
        }

        _r.Ext.TextFit = (byte)((kind + 1) | (scope << 2));
        _r.Ext.TextFitLimit = limit;
        return true;
    }

    // CSS Inline 3 section 6.3: text-box-edge: auto | <text-edge>, where text-edge is [ text | cap | ex | ideographic | ideographic-ink ]
    // [ text | alphabetic | ideographic | ideographic-ink ]?. With one keyword, text and the ideographic ones name both edges; cap and ex
    // take the alphabetic baseline for the under edge.
    private bool ParseTextBoxEdge(ComponentValueList v)
    {
        if (IsWord(v, "auto"))
        {
            _r.Ext.TextBoxOver = 0;
            _r.Ext.TextBoxUnder = 0;
            return true;
        }

        int count = SplitParts(v);
        if (count is < 1 or > 2)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            if (!IsIdent(_parts[i]))
            {
                return false;
            }
        }

        int over = -1;
        for (int i = 1; i < TextExt.TextBoxOverWords.Length; i++)
        {
            if (_parts[0].Raw.Equals(TextExt.TextBoxOverWords[i], StringComparison.OrdinalIgnoreCase))
            {
                over = i;
            }
        }

        if (over < 0)
        {
            return false;
        }

        int under;
        if (count == 2)
        {
            under = -1;
            for (int i = 1; i < TextExt.TextBoxUnderWords.Length; i++)
            {
                if (_parts[1].Raw.Equals(TextExt.TextBoxUnderWords[i], StringComparison.OrdinalIgnoreCase))
                {
                    under = i;
                }
            }

            if (under < 0)
            {
                return false;
            }
        }
        else
        {
            under = over switch { 1 => 1, 2 or 3 => 2, 4 => 3, _ => 4 };
        }

        _r.Ext.TextBoxOver = (byte)over;
        _r.Ext.TextBoxUnder = (byte)under;
        return true;
    }

    // CSS Overflow 5 section 3.2: scroll-marker-group: none | [ [ before | after ] || [ links | tabs ] ].
    private bool ParseScrollMarkerGroup(ComponentValueList v)
    {
        int place = 0, mode = -1, seen = 0;
        bool none = false;
        foreach (ComponentValue c in v)
        {
            if (c.IsWhitespace)
            {
                continue;
            }

            if (!IsIdent(c) || ++seen > 2)
            {
                return false;
            }

            ReadOnlySpan<char> w = c.Raw;
            if (w.Equals("none", StringComparison.OrdinalIgnoreCase)) { none = true; }
            else if (w.Equals("before", StringComparison.OrdinalIgnoreCase) && place == 0) { place = 1; }
            else if (w.Equals("after", StringComparison.OrdinalIgnoreCase) && place == 0) { place = 2; }
            else if (w.Equals("links", StringComparison.OrdinalIgnoreCase) && mode < 0) { mode = 0; }
            else if (w.Equals("tabs", StringComparison.OrdinalIgnoreCase) && mode < 0) { mode = 1; }
            else { return false; }
        }

        if (none)
        {
            if (seen != 1)
            {
                return false;
            }

            _r.Ext.ScrollMarkerGroup = 0;
            return true;
        }

        if (place == 0)
        {
            return false;
        }

        _r.Ext.ScrollMarkerGroup = (byte)(place | (mode == 1 ? 4 : 0));
        return true;
    }

    // CSS Fonts 4 sections 6 and 7: the font-variant-* and font-feature-settings values are kept as written once they are valid; the text
    // service turns them into shaper features.
    private bool ParseFontFeatureText(int kind, ComponentValueList v)
    {
        string text = v.Raw.ToString().Trim();
        if (kind == FontFeatureSet.Settings && text.Contains('(', StringComparison.Ordinal))
        {
            text = FoldMathNumbers(v);
        }

        if (text.Length == 0 || !OneRender.Text.FontVariantParser.IsValid(kind, text))
        {
            return false;
        }

        _r.Ext.Features = (_r.Ext.Features ?? FontFeatureSet.Empty).With(kind, text);
        return true;
    }

    // A feature's value may be a calculation (CSS Values 4 section 10.9): an integer, rounded to the nearest one. A function that is not
    // a number is left in place, so the value stays invalid.
    private string FoldMathNumbers(ComponentValueList v)
    {
        var text = new System.Text.StringBuilder();
        foreach (ComponentValue part in v)
        {
            if (part.Kind == ComponentValueKind.Function && TryMathNumber(part, out double n))
            {
                text.Append(Math.Floor(Math.Clamp(n, 0, int.MaxValue) + 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                text.Append(part.Raw);
            }
        }

        return text.ToString().Trim();
    }

    // CSS Box 4 section 3.3: margin-trim: none | [ block || inline ] | [ block-start || inline-start || block-end || inline-end ].
    private bool ParseMarginTrim(ComponentValueList v)
    {
        int bits = 0, seen = 0;
        bool longhand = false, axis = false, none = false;
        foreach (ComponentValue c in v)
        {
            if (c.IsWhitespace)
            {
                continue;
            }

            if (!IsIdent(c) || ++seen > 4)
            {
                return false;
            }

            ReadOnlySpan<char> w = c.Raw;
            int bit;
            if (w.Equals("none", StringComparison.OrdinalIgnoreCase)) { none = true; continue; }
            else if (w.Equals("block", StringComparison.OrdinalIgnoreCase)) { bit = 3; axis = true; }
            else if (w.Equals("inline", StringComparison.OrdinalIgnoreCase)) { bit = 12; axis = true; }
            else if (w.Equals("block-start", StringComparison.OrdinalIgnoreCase)) { bit = 1; longhand = true; }
            else if (w.Equals("block-end", StringComparison.OrdinalIgnoreCase)) { bit = 2; longhand = true; }
            else if (w.Equals("inline-start", StringComparison.OrdinalIgnoreCase)) { bit = 4; longhand = true; }
            else if (w.Equals("inline-end", StringComparison.OrdinalIgnoreCase)) { bit = 8; longhand = true; }
            else { return false; }

            if ((bits & bit) != 0 || (axis && longhand))
            {
                return false;
            }

            bits |= bit;
        }

        if (seen == 0 || (none && seen != 1))
        {
            return false;
        }

        _r.Ext.MarginTrim = (byte)bits;
        return true;
    }

    // CSS Fonts 5 §2.5: font-size-adjust: none | [ ex-height | cap-height | ch-width | ic-width | ic-height ]? [ from-font | <number [0,∞]> ].
    // MathML Core section 3.2.1: auto-add | add(<integer>) | <integer>. Relative forms count from the parent's computed depth; auto-add adds one
    // under a compact parent math-style and nothing otherwise. The depth is kept inside a range where the font-size scale stays finite.
    private bool ParseMathDepth(ComponentValueList v)
    {
        const int Limit = 1 << 20;
        long parent = _parent.Ext.MathDepth;
        long depth;
        if (IsWord(v, "auto-add"))
        {
            depth = parent + (_parent.Ext.MathCompact ? 1 : 0);
        }
        else if (SinglePart(v, out ComponentValue f) && f.IsFunctionNamed("add"))
        {
            if (!CssQuantity.TryParse(f.Children, QuantityKinds.Number | QuantityKinds.IntegerOnly, out CssQuantity a))
            {
                return false;
            }

            double n = a.Calc is not null ? a.Calc.Resolve(in _ctx, 0) : a.Value;
            depth = parent + (long)Math.Clamp(double.IsNaN(n) ? 0 : Math.Round(n), -Limit, Limit);
        }
        else
        {
            if (!CssQuantity.TryParse(v, QuantityKinds.Number | QuantityKinds.IntegerOnly, out CssQuantity q))
            {
                return false;
            }

            double n = q.Calc is not null ? q.Calc.Resolve(in _ctx, 0) : q.Value;
            depth = (long)Math.Clamp(double.IsNaN(n) ? 0 : Math.Round(n), -Limit, Limit);
        }

        _r.Ext.MathDepth = (int)Math.Clamp(depth, -Limit, Limit);
        return true;
    }

    /// <summary>
    /// The factor <c>font-size: math</c> scales the parent's size by when the depth moves by <paramref name="delta"/> (MathML Core section
    /// 3.2.3): scriptPercentScaleDown, 71% when the font has no MATH table, for each level. Repeated squaring keeps it deterministic.
    /// </summary>
    internal static double MathScale(int delta)
    {
        const double Down = 0.71;
        long n = Math.Abs((long)delta);
        if (n > 400)
        {
            n = 400;
        }

        double result = 1, b = Down;
        for (long e = n; e > 0; e >>= 1)
        {
            if ((e & 1) != 0)
            {
                result *= b;
            }

            b *= b;
        }

        return delta >= 0 ? result : 1 / result;
    }

    private bool ParseFontSizeAdjust(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        int metric = 0;
        int last = n - 1;
        if (n == 2)
        {
            if (!IsIdentPart(_parts[0], out ReadOnlySpan<char> m))
            {
                return false;
            }

            metric = -1;
            for (int i = 0; i < TextExt.AdjustMetrics.Length; i++)
            {
                if (m.Equals(TextExt.AdjustMetrics[i], StringComparison.OrdinalIgnoreCase))
                {
                    metric = i;
                }
            }

            if (metric < 0)
            {
                return false;
            }
        }

        ComponentValue p = _parts[last];
        if (IsIdentPart(p, out ReadOnlySpan<char> w))
        {
            if (n == 1 && w.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                _r.Ext.FontSizeAdjust = 0;
                _r.Ext.FontSizeAdjustMetric = 0;
                return true;
            }

            if (w.Equals("from-font", StringComparison.OrdinalIgnoreCase))
            {
                _r.Ext.FontSizeAdjust = -1;
                _r.Ext.FontSizeAdjustMetric = (byte)metric;
                return true;
            }

            return false;
        }

        // CSS Values 4 §10: the number may be a calc() of numbers.
        double aspect = 0;
        bool isNumber = p.Kind == ComponentValueKind.Token ? PartNumber(p, out aspect) : p.Kind == ComponentValueKind.Function && ListNumber(ListOf(p), out aspect);
        if (isNumber)
        {
            // CSS Fonts 5 §2.5: 0 makes the used font size 0, which differs from none. It is stored as the smallest positive value, which
            // the serializer writes back as 0.
            _r.Ext.FontSizeAdjust = aspect > 0 ? aspect : double.Epsilon;
            _r.Ext.FontSizeAdjustMetric = (byte)metric;
            return true;
        }

        return false;
    }

    // CSS Inline 3 §4.3: baseline-shift: <length-percentage> | sub | super | top | center | bottom. The shift is the one vertical-align gives
    // an inline box (the two share the computed fields), the percentage being of the line height.
    private bool ParseBaselineShift(ComponentValueList v)
    {
        if (IsWord(v, "center"))
        {
            _r.VerticalAlign = VerticalAlignKind.Center;
            _r.VerticalAlignOffset = Length.Zero;
            return true;
        }

        if (Word(v, VerticalAlignWords, out int k) && k is 1 or 2 or 6 or 7)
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

    // Text 4 text-transform: none | [capitalize | uppercase | lowercase] || full-width || full-size-kana
    private bool ParseTextTransform(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 3)
        {
            return false;
        }

        int kase = -1;
        byte flags = 0;
        bool none = false;
        for (int i = 0; i < n; i++)
        {
            if (!IsIdentPart(_parts[i], out ReadOnlySpan<char> t))
            {
                return false;
            }

            int w = WordIndex(t, TextTransformWords);
            if (w == 0 && n == 1)
            {
                none = true;
                kase = 0;
            }
            else if (w > 0 && kase < 0)
            {
                kase = w;
            }
            else if (t.Equals("full-width", StringComparison.OrdinalIgnoreCase) && (flags & 1) == 0)
            {
                flags |= 1;
            }
            else if (t.Equals("full-size-kana", StringComparison.OrdinalIgnoreCase) && (flags & 2) == 0)
            {
                flags |= 2;
            }
            else
            {
                return false;
            }
        }

        _ = none;
        _r.TextTransform = (TextTransformKind)Math.Max(kase, 0);
        _r.Ext.TransformFlags = flags;
        return true;
    }

    // Text Decoration 3 §3.1: none | [ [ filled | open ] || [ dot | circle | double-circle | triangle | sesame ] ] | <string>.
    // CSS Overflow 4 section 5.2: <integer [1,inf]> || auto.
    // CSS Inline 3 section 7.3: normal | <number [1,inf]> <integer [1,inf]> | <number [1,inf]> && [ drop | raise ]?.
    // drop (the default) sinks the letter by its size floored; raise sinks it by one line.
    private bool ParseInitialLetter(ComponentValueList v)
    {
        if (IsWord(v, "normal"))
        {
            _r.Ext.InitialLetterSize = 0;
            _r.Ext.InitialLetterSink = 0;
            return true;
        }

        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        double size = 0;
        int sink = 0;
        int keyword = 0;
        bool haveSize = false, haveSink = false;
        for (int i = 0; i < n; i++)
        {
            ComponentValue p = _parts[i];
            if (p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Number)
            {
                double d = p.Token.NumberValue;
                if (double.IsNaN(d) || double.IsInfinity(d) || d < 1)
                {
                    return false;
                }

                if (!haveSize)
                {
                    size = d;
                    haveSize = true;
                }
                else if (!haveSink && keyword == 0 && d == Math.Floor(d) && d <= 1000000)
                {
                    sink = (int)d;
                    haveSink = true;
                }
                else
                {
                    return false;
                }
            }
            else if (IsIdentPart(p, out ReadOnlySpan<char> t) && keyword == 0 && !haveSink)
            {
                if (t.Equals("drop", StringComparison.OrdinalIgnoreCase))
                {
                    keyword = 1;
                }
                else if (t.Equals("raise", StringComparison.OrdinalIgnoreCase))
                {
                    keyword = 2;
                }
                else
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        if (!haveSize || size > 1000000)
        {
            return false;
        }

        _r.Ext.InitialLetterSize = size;
        _r.Ext.InitialLetterSink = haveSink ? sink : keyword == 2 ? 1 : Math.Max(1, (int)Math.Floor(size));
        return true;
    }

    private bool ParseMaxLines(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        int count = 0;
        bool auto = false;
        for (int i = 0; i < n; i++)
        {
            ComponentValue p = _parts[i];
            if (p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Number && count == 0)
            {
                double d = p.Token.NumberValue;
                if (double.IsNaN(d) || d < 1 || d != Math.Floor(d))
                {
                    return false;
                }

                count = (int)Math.Min(d, int.MaxValue);
            }
            else if (IsIdentPart(p, out ReadOnlySpan<char> t) && t.Equals("auto", StringComparison.OrdinalIgnoreCase) && !auto)
            {
                auto = true;
            }
            else
            {
                return false;
            }
        }

        _r.Ext.MaxLines = count;
        _r.Ext.MaxLinesAuto = auto || count == 0;
        return true;
    }

    // CSS Overflow 4 section 4.2: no-ellipsis | ellipsis | <string>. The empty string behaves as no-ellipsis.
    private bool ParseBlockEllipsis(ComponentValueList v)
    {
        if (!SinglePart(v, out ComponentValue p))
        {
            return false;
        }

        if (p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.QuotedString)
        {
            string text = p.Token.Value ?? string.Empty;
            _r.Ext.BlockEllipsisKind = text.Length == 0 ? (byte)0 : (byte)2;
            _r.Ext.BlockEllipsisString = text.Length == 0 ? null : text;
            return true;
        }

        if (IsIdent(p) && p.Raw.Equals("no-ellipsis", StringComparison.OrdinalIgnoreCase))
        {
            _r.Ext.BlockEllipsisKind = 0;
            _r.Ext.BlockEllipsisString = null;
            return true;
        }

        if (IsIdent(p) && p.Raw.Equals("ellipsis", StringComparison.OrdinalIgnoreCase))
        {
            _r.Ext.BlockEllipsisKind = 1;
            _r.Ext.BlockEllipsisString = null;
            return true;
        }

        return false;
    }

    private bool ParseEmphasisStyle(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        if (n == 1 && _parts[0].Kind == ComponentValueKind.Token && _parts[0].Token.Kind == CssTokenKind.QuotedString)
        {
            // A string mark uses its first typographic character; an empty string draws nothing, as none does.
            string text = _parts[0].Token.Value ?? string.Empty;
            _r.Ext.EmphasisOpen = false;
            _r.Ext.EmphasisString = text.Length == 0 ? null : text;
            _r.Ext.EmphasisShape = text.Length == 0 ? (byte)0 : (byte)6;
            return true;
        }

        byte shape = 0;
        int fill = -1; // 0 filled, 1 open
        for (int i = 0; i < n; i++)
        {
            if (!IsIdentPart(_parts[i], out ReadOnlySpan<char> t))
            {
                return false;
            }

            if (t.Equals("none", StringComparison.OrdinalIgnoreCase) && n == 1)
            {
                _r.Ext.EmphasisShape = 0;
                _r.Ext.EmphasisOpen = false;
                _r.Ext.EmphasisString = null;
                return true;
            }

            if (fill < 0 && t.Equals("filled", StringComparison.OrdinalIgnoreCase))
            {
                fill = 0;
            }
            else if (fill < 0 && t.Equals("open", StringComparison.OrdinalIgnoreCase))
            {
                fill = 1;
            }
            else if (shape == 0 && t.Equals("dot", StringComparison.OrdinalIgnoreCase))
            {
                shape = 1;
            }
            else if (shape == 0 && t.Equals("circle", StringComparison.OrdinalIgnoreCase))
            {
                shape = 2;
            }
            else if (shape == 0 && t.Equals("double-circle", StringComparison.OrdinalIgnoreCase))
            {
                shape = 3;
            }
            else if (shape == 0 && t.Equals("triangle", StringComparison.OrdinalIgnoreCase))
            {
                shape = 4;
            }
            else if (shape == 0 && t.Equals("sesame", StringComparison.OrdinalIgnoreCase))
            {
                shape = 5;
            }
            else
            {
                return false;
            }
        }

        _r.Ext.EmphasisShape = shape == 0 ? (byte)7 : shape;
        _r.Ext.EmphasisOpen = fill == 1;
        _r.Ext.EmphasisString = null;
        return true;
    }

    // Text Decoration 3 §3.3: [ over | under ] && [ right | left ]?; at least over or under is needed in the grammar of the level 3 draft,
    // but Chrome also takes a side alone, which keeps the default over.
    private bool ParseEmphasisPosition(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n == 1 && IsIdentPart(_parts[0], out ReadOnlySpan<char> autoWord) && autoWord.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            _r.Ext.EmphasisPosition = TextExt.EmphasisAuto;
            return true;
        }

        if (n is < 1 or > 2)
        {
            return false;
        }

        int vert = -1, side = -1; // vert 0 over 1 under; side 0 right 1 left
        for (int i = 0; i < n; i++)
        {
            if (!IsIdentPart(_parts[i], out ReadOnlySpan<char> t))
            {
                return false;
            }

            if (vert < 0 && t.Equals("over", StringComparison.OrdinalIgnoreCase))
            {
                vert = 0;
            }
            else if (vert < 0 && t.Equals("under", StringComparison.OrdinalIgnoreCase))
            {
                vert = 1;
            }
            else if (side < 0 && t.Equals("right", StringComparison.OrdinalIgnoreCase))
            {
                side = 0;
            }
            else if (side < 0 && t.Equals("left", StringComparison.OrdinalIgnoreCase))
            {
                side = 1;
            }
            else
            {
                return false;
            }
        }

        int p = vert == 1 ? TextExt.EmphasisUnder : 0;
        if (side >= 0)
        {
            p |= TextExt.EmphasisSideGiven | (side == 1 ? TextExt.EmphasisLeft : 0);
        }

        _r.Ext.EmphasisPosition = (byte)p;
        return true;
    }

    // Text 4 word-space-transform: none | [ space | ideographic-space ] && auto-phrase?
    // CSS Ruby 1 section 4.1: [ alternate || [ over | under ] ] | inter-character.
    private bool ParseRubyPosition(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        bool alternate = false, over = false, under = false, inter = false;
        for (int i = 0; i < n; i++)
        {
            if (!IsIdentPart(_parts[i], out ReadOnlySpan<char> t))
            {
                return false;
            }

            if (t.Equals("alternate", StringComparison.OrdinalIgnoreCase) && !alternate)
            {
                alternate = true;
            }
            else if (t.Equals("over", StringComparison.OrdinalIgnoreCase) && !over && !under)
            {
                over = true;
            }
            else if (t.Equals("under", StringComparison.OrdinalIgnoreCase) && !over && !under)
            {
                under = true;
            }
            else if (t.Equals("inter-character", StringComparison.OrdinalIgnoreCase) && n == 1)
            {
                inter = true;
            }
            else
            {
                return false;
            }
        }

        _r.Ext.RubyPosition = inter ? (byte)4 : alternate ? (under ? (byte)1 : (byte)0) : under ? (byte)3 : over ? (byte)2 : (byte)0;
        return true;
    }

    private bool ParseWordSpaceTransform(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        byte kind = 0;
        bool phrase = false, none = false;
        for (int i = 0; i < n; i++)
        {
            if (!IsIdentPart(_parts[i], out ReadOnlySpan<char> t))
            {
                return false;
            }

            if (t.Equals("none", StringComparison.OrdinalIgnoreCase) && n == 1)
            {
                none = true;
            }
            else if (t.Equals("space", StringComparison.OrdinalIgnoreCase) && kind == 0)
            {
                kind = 1;
            }
            else if (t.Equals("ideographic-space", StringComparison.OrdinalIgnoreCase) && kind == 0)
            {
                kind = 2;
            }
            else if (t.Equals("auto-phrase", StringComparison.OrdinalIgnoreCase) && !phrase)
            {
                phrase = true;
            }
            else
            {
                return false;
            }
        }

        if (!none && kind == 0)
        {
            return false;
        }

        _r.Ext.WordSpaceTransform = (byte)(kind | (phrase ? TextExt.WordSpaceAutoPhrase : 0));
        return true;
    }

    // Text Decoration 4 §2.9: <length-percentage>{1,2} | auto; one value is both ends.
    private bool ParseDecorationInset(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        Length a = Length.Zero, b = Length.Zero;
        for (int i = 0; i < n; i++)
        {
            if (!Len(n == 1 ? v : ListOf(_parts[i]), LengthAllow.Percent | LengthAllow.Auto, out Length l))
            {
                return false;
            }

            if (i == 0)
            {
                a = l;
            }
            else
            {
                b = l;
            }
        }

        // auto cannot be combined with another value.
        if (n == 2 && (a.Kind == LengthKind.Auto || b.Kind == LengthKind.Auto))
        {
            return false;
        }

        _r.Ext.InsetStart = a;
        _r.Ext.InsetEnd = n == 1 ? a : b;
        return true;
    }
}
