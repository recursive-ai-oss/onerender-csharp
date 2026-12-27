namespace OneRender.Interaction;

/// <summary>The character formats an editing host applies (Input Events Level 2 §5.1.2, <c>formatBold</c> and its siblings).</summary>
public enum TextFormat : byte
{
    /// <summary><c>formatBold</c>: <c>b</c>.</summary>
    Bold,

    /// <summary><c>formatItalic</c>: <c>i</c>.</summary>
    Italic,

    /// <summary><c>formatUnderline</c>: <c>u</c>.</summary>
    Underline,

    /// <summary><c>formatStrikeThrough</c>: <c>s</c>.</summary>
    StrikeThrough,

    /// <summary><c>formatSuperscript</c>: <c>sup</c>; removes <c>sub</c> from the same text.</summary>
    Superscript,

    /// <summary><c>formatSubscript</c>: <c>sub</c>; removes <c>sup</c> from the same text.</summary>
    Subscript,
}
