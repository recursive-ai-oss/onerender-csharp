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

            default:
                return false;
        }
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

    // Text 4 word-space-transform: none | [ space | ideographic-space ] && auto-phrase?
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
