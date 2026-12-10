namespace OneRender.Forms;

/// <summary>
/// A part of a native control that the engine paints inside the control's box without a node of its own, as the user agent shadow tree of a
/// browser's control would hold. <see cref="Interaction.LayoutQueries.TryGetControlPartRect(RecursiveAI.OneHtml.Node, ControlPart, out Layout.Rect)"/> reports its box.
/// </summary>
public enum ControlPart : byte
{
    /// <summary>The bar of a <c>meter</c> (<c>::-webkit-meter-bar</c>): the whole track, centered across the control.</summary>
    MeterBar,

    /// <summary>
    /// The filled part of a <c>meter</c> (<c>::-webkit-meter-optimum-value</c>, <c>-suboptimum-value</c> or <c>-even-less-good-value</c>,
    /// whichever the value's region selects): it starts at the bar's inline-start side and is zero wide for a value at the minimum.
    /// </summary>
    MeterValue,

    /// <summary>The calendar or clock icon button at the inline-end of a date, time, month, week or datetime-local input (<c>::-webkit-calendar-picker-indicator</c>): a square as high as the field row.</summary>
    PickerIndicator,

    /// <summary>The area before the indicator that holds the fields of a date or time input (<c>::-webkit-datetime-edit</c>), as high as one text line plus 2 px, centered in the row.</summary>
    DateTimeEdit,

    /// <summary>The run of fields and separators inside the edit area (<c>::-webkit-datetime-edit-fields-wrapper</c>), as wide as its text.</summary>
    DateTimeFieldsWrapper,

    /// <summary>The month field (<c>::-webkit-datetime-edit-month-field</c>): its text and 1 px of padding on each side, one line plus 1 px high.</summary>
    DateTimeMonthField,

    /// <summary>The day field (<c>::-webkit-datetime-edit-day-field</c>).</summary>
    DateTimeDayField,

    /// <summary>The year field (<c>::-webkit-datetime-edit-year-field</c>).</summary>
    DateTimeYearField,

    /// <summary>The week field (<c>::-webkit-datetime-edit-week-field</c>).</summary>
    DateTimeWeekField,

    /// <summary>The hour field (<c>::-webkit-datetime-edit-hour-field</c>).</summary>
    DateTimeHourField,

    /// <summary>The minute field (<c>::-webkit-datetime-edit-minute-field</c>).</summary>
    DateTimeMinuteField,

    /// <summary>The second field (<c>::-webkit-datetime-edit-second-field</c>).</summary>
    DateTimeSecondField,

    /// <summary>The millisecond field (<c>::-webkit-datetime-edit-millisecond-field</c>).</summary>
    DateTimeMillisecondField,

    /// <summary>The AM/PM field (<c>::-webkit-datetime-edit-ampm-field</c>).</summary>
    DateTimeAmPmField,

    /// <summary>The box around the swatch of a <c>color</c> input (<c>::-webkit-color-swatch-wrapper</c>).</summary>
    ColorSwatchWrapper,

    /// <summary>The swatch of a <c>color</c> input (<c>::-webkit-color-swatch</c>).</summary>
    ColorSwatch,

    /// <summary>The button of a <c>file</c> input (<c>::file-selector-button</c>).</summary>
    FileButton,

    /// <summary>The text after the button of a <c>file</c> input ("No file chosen" or the file name).</summary>
    FileLabel,
}
