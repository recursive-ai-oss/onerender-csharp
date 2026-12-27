using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml.Css;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Text;

namespace OneRender.Forms;

internal enum CaretShape : byte
{
    Bar,
    Block,
    Underscore,
}

// CSS UI 4 §5.2 (caret-color, caret-shape, caret-animation): how the caret of the edited element is drawn. "auto" is a bar, as Chrome draws it.
internal readonly record struct CaretLook(CaretShape Shape, bool Manual, bool Hidden)
{
    private static readonly int ShapeId = PropertyTable.IdOf("caret-shape");
    private static readonly int AnimationId = PropertyTable.IdOf("caret-animation");

    // Typing reads this on every key, and reading a value's text or tokens allocates, so the keyword of each shared value is read once.
    private static readonly ConditionalWeakTable<StyleValue, string> Keywords = new();

    private static string? Keyword(ComputedStyle? style, int id) =>
        style?.GetValue(id) is { } value ? Keywords.GetValue(value, static v => ReadKeyword(v)) : null;

    private static string ReadKeyword(StyleValue value)
    {
        foreach (ComponentValue first in value.Tokens)
        {
            if (first.Kind == ComponentValueKind.Token && first.Token.Kind == CssTokenKind.Ident)
            {
                string word = first.Token.Value.ToString();
                return word.Equals("block", StringComparison.OrdinalIgnoreCase) ? "block"
                    : word.Equals("underscore", StringComparison.OrdinalIgnoreCase) ? "underscore"
                    : word.Equals("manual", StringComparison.OrdinalIgnoreCase) ? "manual" : word;
            }

            break;
        }

        return string.Empty;
    }

    public static CaretLook Read(ComputedStyle? style, in ComputedValues v)
    {
        CaretShape shape = Keyword(style, ShapeId) switch
        {
            "block" => CaretShape.Block,
            "underscore" => CaretShape.Underscore,
            _ => CaretShape.Bar,
        };
        bool manual = Keyword(style, AnimationId) == "manual";
        bool hidden = !v.CaretColorAuto && v.CaretColor.Resolve(v.Color).A <= 0;
        return new CaretLook(shape, manual, hidden);
    }

    /// <summary>A bar, which the painter may rewrite in place.</summary>
    public bool IsPlainBar => Shape == CaretShape.Bar && !Hidden;

    // The caret is as tall as the font's ascent and descent (each rounded) and sits on the baseline of the line, so inside a taller line it
    // starts after the half-leading, rounded down as line layout does (CSS Inline 3 section 4.2).
    public static (double Ascent, double Leading) Placement(IFontProvider? fonts, in ComputedValues v, double lineHeight)
    {
        if (fonts is null || !(v.FontSize > 0))
        {
            return (lineHeight * 0.8, 0);
        }

        FontMetricsInfo m = fonts.GetMetrics(in v);
        double a = FormMetrics.Round(m.Ascent), d = FormMetrics.Round(m.Descent);
        double l = InlineWorker.LineHeightOf(in v, a, d, FormMetrics.Round(m.LineGap));
        return (a, Math.Floor((l - (a + d)) / 2));
    }

    /// <summary>The color of the caret: <paramref name="declared"/>, or for <c>auto</c> (transparent here) the text color, halved for a block so the glyph under it stays readable.</summary>
    public PaintColor Color(PaintColor declared, in ComputedValues v)
    {
        if (!declared.IsTransparent)
        {
            return declared;
        }

        return new PaintColor(v.Color.R, v.Color.G, v.Color.B, Shape == CaretShape.Block ? v.Color.A / 2 : v.Color.A);
    }

    /// <summary>The rectangle drawn for a caret at <paramref name="x"/> on a line box part from <paramref name="y"/> of height <paramref name="h"/>; <paramref name="width"/> is how wide a block or underscore is.</summary>
    public Rect Area(double x, double y, double h, double width)
    {
        return Shape switch
        {
            CaretShape.Block => new Rect(x, y, width, h),
            CaretShape.Underscore => new Rect(x, y + h, width, 1),
            _ => new Rect(x, y, 1, h),
        };
    }
}
