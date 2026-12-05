using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

internal sealed partial class StyleComputer
{
    // The keyword order matches BreakKind. "always" is the legacy page-break-* spelling of "page" (Fragmentation 3 §3.4).
    private static readonly string[] BreakWords = ["auto", "avoid", "avoid-page", "avoid-column", "avoid-region", "page", "left", "right", "recto", "verso", "column", "region"];
    private static readonly string[] BreakInsideWords = ["auto", "avoid", "avoid-page", "avoid-column", "avoid-region"];
    private static readonly string[] BoxDecorationWords = ["slice", "clone"];
    private static readonly string[] ColumnFillWords = ["balance", "auto"];
    private static readonly string[] ColumnWrapWords = ["auto", "nowrap", "wrap"];
    private static readonly string[] ColumnSpanWords = ["none", "all"];


    private bool ApplyFragmentation(PropertyId id, ComponentValueList v)
    {
        switch (id)
        {
            case PropertyId.BreakBefore:
            case PropertyId.BreakAfter:
            {
                if (IsWord(v, "always"))
                {
                    SetBreak(id, BreakKind.Page);
                    return true;
                }

                if (!Word(v, BreakWords, out int k))
                {
                    return false;
                }

                SetBreak(id, (BreakKind)k);
                return true;
            }

            case PropertyId.Contain:
            {
                // CSS Containment 2 §3: none | strict | content | [size || layout || style || paint || inline-size].
                ContainParts f = ContainParts.None;
                int words = 0;
                bool single = false, ok = true;
                foreach (ComponentValue cv in v)
                {
                    if (cv.IsWhitespace)
                    {
                        continue;
                    }

                    if (!IsIdent(cv))
                    {
                        ok = false;
                        break;
                    }

                    words++;
                    ReadOnlySpan<char> t = cv.Raw;
                    ContainParts add;
                    if (t.Equals("none", StringComparison.OrdinalIgnoreCase)) { single = true; add = ContainParts.None; }
                    else if (t.Equals("strict", StringComparison.OrdinalIgnoreCase)) { single = true; add = ContainParts.Size | ContainParts.Layout | ContainParts.Paint; }
                    else if (t.Equals("content", StringComparison.OrdinalIgnoreCase)) { single = true; add = ContainParts.Layout | ContainParts.Paint | ContainParts.Style; }
                    else if (t.Equals("size", StringComparison.OrdinalIgnoreCase)) { add = ContainParts.Size; }
                    else if (t.Equals("layout", StringComparison.OrdinalIgnoreCase)) { add = ContainParts.Layout; }
                    else if (t.Equals("style", StringComparison.OrdinalIgnoreCase)) { add = ContainParts.Style; }
                    else if (t.Equals("paint", StringComparison.OrdinalIgnoreCase)) { add = ContainParts.Paint; }
                    else if (t.Equals("inline-size", StringComparison.OrdinalIgnoreCase)) { add = ContainParts.InlineSize; }
                    else { ok = false; break; }

                    if (add != ContainParts.None && (f & add) == add && !single)
                    {
                        ok = false; // a keyword written twice
                        break;
                    }

                    f |= add;
                }

                if (!ok || words == 0 || (single && words > 1))
                {
                    return false;
                }

                _r.Contain = f;
                return true;
            }

            case PropertyId.BreakInside:
            {
                if (!Word(v, BreakInsideWords, out int k))
                {
                    return false;
                }

                _r.BreakInside = (BreakInsideKind)k;
                return true;
            }

            case PropertyId.BoxDecorationBreak:
            {
                if (!Word(v, BoxDecorationWords, out int k))
                {
                    return false;
                }

                _r.BoxDecorationBreak = (BoxDecorationBreakKind)k;
                return true;
            }

            case PropertyId.Page:
            {
                // Paged Media 3 §7.3: auto is the parent's used name (and none at the root), so it keeps the inherited value.
                if (!SinglePart(v, out ComponentValue pn) || pn.Kind != ComponentValueKind.Token || pn.Token.Kind != CssTokenKind.Ident)
                {
                    return false;
                }

                string word = pn.Token.Value;
                if (!word.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    _r.PageName = word;
                }

                return true;
            }

            case PropertyId.Orphans:
            case PropertyId.Widows:
            {
                // Fragmentation 3 §3.3: only positive integers.
                if (!SinglePart(v, out ComponentValue p) || !PartNumber(p, out double n) || n < 1 || n != Math.Floor(n))
                {
                    return false;
                }

                int count = (int)Math.Min(n, 1_000_000);
                if (id == PropertyId.Orphans)
                {
                    _r.Orphans = count;
                }
                else
                {
                    _r.Widows = count;
                }

                return true;
            }

            case PropertyId.ColumnCount:
            {
                if (Word(v, ["auto"], out _))
                {
                    _r.ColumnCount = 0;
                    return true;
                }

                // Multicol 1 §3.2: <integer [1,∞]>.
                if (!SinglePart(v, out ComponentValue p) || !PartNumber(p, out double n) || n < 1 || n != Math.Floor(n))
                {
                    return false;
                }

                _r.ColumnCount = (int)Math.Min(n, 1_000_000);
                return true;
            }

            case PropertyId.ColumnWidth:
            {
                if (!Len(v, LengthAllow.Auto | LengthAllow.NonNegative, out Length w) || (w.Kind != LengthKind.Auto && w.Kind != LengthKind.Px))
                {
                    return false;
                }

                _r.ColumnWidth = w;
                return true;
            }

            case PropertyId.ColumnHeight:
            {
                // Multicol 2 section 4.2: auto | <length [0,inf]>.
                if (!Len(v, LengthAllow.Auto | LengthAllow.NonNegative, out Length ch) || (ch.Kind != LengthKind.Auto && ch.Kind != LengthKind.Px))
                {
                    return false;
                }

                _r.ColumnHeight = ch;
                return true;
            }

            case PropertyId.ColumnWrap:
            {
                if (!Word(v, ColumnWrapWords, out int wk))
                {
                    return false;
                }

                _r.ColumnWrap = (ColumnWrapKind)wk;
                return true;
            }

            case PropertyId.ColumnFill:
            {
                if (!Word(v, ColumnFillWords, out int k))
                {
                    return false;
                }

                _r.ColumnFill = (ColumnFillKind)k;
                return true;
            }

            case PropertyId.ColumnSpan:
            {
                if (!Word(v, ColumnSpanWords, out int k))
                {
                    return false;
                }

                _r.ColumnSpan = (ColumnSpanKind)k;
                return true;
            }

            case PropertyId.ColumnRuleWidth:
            case PropertyId.ColumnRuleStyle:
            case PropertyId.ColumnRuleColor:
                return ApplyGaps(id, v);

            default:
                return false;
        }
    }

    private void SetBreak(PropertyId id, BreakKind kind)
    {
        if (id == PropertyId.BreakBefore)
        {
            _r.BreakBefore = kind;
        }
        else
        {
            _r.BreakAfter = kind;
        }
    }

    private static void CopyFragmentationProperty(PropertyId id, ref ComputedValues d, in ComputedValues s, bool fromParent)
    {
        switch (id)
        {
            case PropertyId.BreakBefore: d.BreakBefore = s.BreakBefore; break;
            case PropertyId.BreakAfter: d.BreakAfter = s.BreakAfter; break;
            case PropertyId.BreakInside: d.BreakInside = s.BreakInside; break;
            case PropertyId.Contain: d.Contain = s.Contain; break;
            case PropertyId.Orphans: d.Orphans = s.Orphans; break;
            case PropertyId.Widows: d.Widows = s.Widows; break;
            case PropertyId.Page: d.PageName = s.PageName; break;
            case PropertyId.BoxDecorationBreak: d.BoxDecorationBreak = s.BoxDecorationBreak; break;
            case PropertyId.ColumnCount: d.ColumnCount = s.ColumnCount; break;
            case PropertyId.ColumnWidth: d.ColumnWidth = s.ColumnWidth; break;
            case PropertyId.ColumnFill: d.ColumnFill = s.ColumnFill; break;
            case PropertyId.ColumnHeight: d.ColumnHeight = s.ColumnHeight; break;
            case PropertyId.ColumnWrap: d.ColumnWrap = s.ColumnWrap; break;
            case PropertyId.ColumnSpan: d.ColumnSpan = s.ColumnSpan; break;
        }
    }
}
