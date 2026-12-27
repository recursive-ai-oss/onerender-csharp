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

    /// <summary>
    /// The look of Safari on iOS (captured in the iOS simulator, light and dark): text fields and text areas have a light 1 px border and rounded
    /// corners; date, time, file, drop-down and button controls are grey pills, a drop-down with an up and down chevron; a search field is a grey
    /// pill with a magnifier; check boxes and radio buttons are blue when on; a slider has a white thumb; progress and meter bars are rounded
    /// and a meter is green. Date and time inputs show their value as plain text, as on Android.
    /// </summary>
    Ios = 2,
}
