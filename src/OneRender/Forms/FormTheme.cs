namespace OneRender.Forms;

/// <summary>
/// The look unstyled form controls take (HTML Standard §15.5, "widgets"; CSS UI 4 §6.1, <c>appearance: auto</c>). The user agent decides how a
/// control looks when the author has not styled it, and a phone's browser decides differently from a desktop's. Author styles and
/// <c>appearance: none</c> win over either theme.
/// </summary>
public enum FormTheme
{
    /// <summary>The desktop look: a date or time input has editable fields and a calendar or clock button.</summary>
    Desktop = 0,

    /// <summary>
    /// The look of Chrome for Android: a date, time, month, week or datetime-local input is a field showing its value as plain text with the
    /// drop-down chevron a <c>select</c> has (the system picker opens on a tap), the chevron strokes are two device pixels thick whatever the
    /// device pixel ratio, and resize handles are the small phone glyph. Other controls look as they do on the desktop.
    /// </summary>
    Android = 1,
}
