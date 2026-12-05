using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

// writing-mode, text-orientation and text-combine-upright (CSS Writing Modes 4 §3.1, §5.1, §9.1).
internal sealed partial class StyleComputer
{
    private static readonly string[] WritingModeWords = ["horizontal-tb", "vertical-rl", "vertical-lr", "sideways-rl", "sideways-lr"];
    private static readonly string[] TextOrientationWords = ["mixed", "upright", "sideways", "sideways-right", "use-glyph-orientation"];

    private bool ParseTextCombine(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n < 1 || n > 2 || !IsIdentPart(_parts[0], out ReadOnlySpan<char> w))
        {
            return false;
        }

        if (n == 1)
        {
            if (w.Equals("none", StringComparison.OrdinalIgnoreCase)) { _r.TextCombineUpright = TextCombineKind.None; return true; }
            if (w.Equals("all", StringComparison.OrdinalIgnoreCase)) { _r.TextCombineUpright = TextCombineKind.All; return true; }
            if (w.Equals("digits", StringComparison.OrdinalIgnoreCase)) { _r.TextCombineUpright = TextCombineKind.Digits2; return true; }
            return false;
        }

        // "digits <integer>" with an integer of 2, 3 or 4.
        if (!w.Equals("digits", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ReadOnlySpan<char> num = _parts[1].Raw;
        if (num.Length != 1)
        {
            return false;
        }

        switch (num[0])
        {
            case '2': _r.TextCombineUpright = TextCombineKind.Digits2; return true;
            case '3': _r.TextCombineUpright = TextCombineKind.Digits3; return true;
            case '4': _r.TextCombineUpright = TextCombineKind.Digits4; return true;
            default: return false;
        }
    }
}
