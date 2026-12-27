using OneRender.Painting;
using OneRender.Style;

namespace OneRender.Forms;

/// <summary>How a misspelled range is drawn when the author styled <c>::spelling-error</c>.</summary>
internal sealed class SpellingStyle
{
    /// <summary>The background behind the range, or null for none.</summary>
    public PaintColor? Background { get; set; }

    /// <summary>The text color of the range when the rule changes it, or null to keep the text's own.</summary>
    public PaintColor? Color { get; set; }

    /// <summary>The text shadows the rule sets on the range, first on top; empty for none.</summary>
    public SpellingShadow[] Shadows { get; set; } = [];

    /// <summary>The thickness of the decoration lines in CSS px, or null for the automatic one.</summary>
    public double? Thickness { get; set; }

    /// <summary>True when the author chose the decoration; false draws the user agent's wave.</summary>
    public bool Custom { get; set; }

    /// <summary>The decoration lines of an author-chosen decoration.</summary>
    public TextDecorationLines Lines { get; set; }

    /// <summary>The style of an author-chosen decoration.</summary>
    public TextDecorationStyleKind LineStyle { get; set; }

    /// <summary>The color of an author-chosen decoration.</summary>
    public PaintColor LineColor { get; set; }
}

/// <summary>A text shadow of a highlight pseudo-element, its color already resolved.</summary>
internal readonly record struct SpellingShadow(double OffsetX, double OffsetY, double Blur, PaintColor Color);

/// <summary>
/// The misspelled ranges of the page's editable text, as the painter draws them. An entry names the text it lies in by the document index of a
/// text node, or by the index of a text control (whose value is its text); offsets are UTF-16 units into that text.
/// </summary>
internal sealed class SpellingView
{
    internal readonly record struct Entry(int Source, bool Control, int From, int To, SpellingStyle? Style);

    internal List<Entry> Entries { get; } = [];

    public int Count => Entries.Count;

    public void Add(int source, bool control, int from, int to, SpellingStyle? style)
    {
        if (to > from)
        {
            Entries.Add(new Entry(source, control, from, to, style));
        }
    }
}
