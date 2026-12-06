namespace OneRender.Text;

/// <summary>How the characters of a run stand in a vertical line (CSS Writing Modes 4 section 5.1, <c>text-orientation</c>).</summary>
public enum VerticalTextMode : byte
{
    /// <summary>A horizontal run, or text set sideways (<c>text-orientation: sideways</c>, <c>sideways-rl</c>, <c>sideways-lr</c>): every glyph is shaped for a line and turned.</summary>
    None = 0,

    /// <summary><c>text-orientation: mixed</c>: characters whose UAX 50 Vertical_Orientation is Upright (and the transformed ones the font has a vertical form for) stand upright, shaped for a column; the rest are set sideways.</summary>
    Mixed = 1,

    /// <summary><c>text-orientation: upright</c>: every character stands upright, shaped for a column.</summary>
    Upright = 2,
}
