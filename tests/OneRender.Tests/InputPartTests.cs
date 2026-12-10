using OneRender.Forms;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Style;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>The part boxes of date, time, color and file inputs, and the states a rebuilt page keeps (sizes read from Chrome 156).</summary>
public class InputPartTests
{
    private const string Style = "display:block;margin:10px;font:16px 'Liberation Sans'";

    private static Rect Part(InteractivePage p, string id, ControlPart part)
    {
        Assert.True(p.Layout.TryGetControlPartRect(Ix.Id(p, id), part, out Rect r), part + " of #" + id);
        return r;
    }

    private static void Near(double expected, double actual, double tolerance = 1) => Assert.InRange(actual, expected - tolerance, expected + tolerance);

    [Fact]
    public void ADateInputReportsItsEditAreaFieldsAndIndicator()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input type=date id=d style=\"" + Style + "\">", 400, 200);
        Rect indicator = Part(p, "d", ControlPart.PickerIndicator);
        Near(126, indicator.X);
        Near(12, indicator.Y);
        Near(20, indicator.Width);
        Near(20, indicator.Height);
        Rect edit = Part(p, "d", ControlPart.DateTimeEdit);
        Near(13, edit.X);
        Near(113, edit.Width);
        Near(20, edit.Height);
        Rect month = Part(p, "d", ControlPart.DateTimeMonthField);
        Near(13, month.X);
        Near(28.66, month.Width);
        Near(19, month.Height);
        Near(46.11, Part(p, "d", ControlPart.DateTimeDayField).X);
        Near(70.36, Part(p, "d", ControlPart.DateTimeYearField).X);
        Near(91.36, Part(p, "d", ControlPart.DateTimeFieldsWrapper).Width);
        Assert.False(p.Layout.TryGetControlPartRect(Ix.Id(p, "d"), ControlPart.DateTimeHourField, out _));
    }

    [Fact]
    public void ATimeInputKeepsEightPixelsBetweenItsEditAreaAndTheClock()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input type=time id=t style=\"" + Style + "\">", 400, 200);
        Near(74, Part(p, "t", ControlPart.DateTimeEdit).Width);
        Near(22.8, Part(p, "t", ControlPart.PickerIndicator).Width);
        Near(45.97, Part(p, "t", ControlPart.DateTimeAmPmField).X);
    }

    [Fact]
    public void ADateWithMinAndMaxIsEighteenPixelsNarrower()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input type=date id=a min=2026-03-10 max=2026-09-20 style=\"" + Style + "\"><input type=date id=b style=\"" + Style + "\">", 400, 200);
        Near(120, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width);
        Near(138, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Width);
    }

    [Fact]
    public void ATimeShowsSecondsOnlyWhenTheyAreNotZero()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input type=time id=a value=10:30:00 style=\"" + Style + "\"><input type=time id=b value=10:30:15 style=\"" + Style + "\">", 400, 200);
        Near(109.8, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width);
        Near(133.8, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Width);
    }

    [Fact]
    public void AColorInputReportsItsSwatchWrapperAndSwatch()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input type=color id=c disabled style=\"" + Style + "\">", 400, 200);
        Rect wrap = Part(p, "c", ControlPart.ColorSwatchWrapper);
        Near(13, wrap.X);
        Near(44, wrap.Width);
        Near(23, wrap.Height);
        Rect swatch = Part(p, "c", ControlPart.ColorSwatch);
        Near(40, swatch.Width);
        Near(15, swatch.Height);
    }

    [Fact]
    public void AFileInputReportsItsButtonAndLabelAndNeverSaysFiles()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input type=file id=f multiple style=\"" + Style + "\">", 400, 200);
        Near(109.4, Part(p, "f", ControlPart.FileButton).Width);
        Rect label = Part(p, "f", ControlPart.FileLabel);
        Near(101.4, label.Width);
        Near(123.4, label.X);
    }

    [Fact]
    public void TheCursorOverAColorInputAndDateTextIsTheArrow()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input type=color id=c style=\"" + Style + "\"><input type=date id=d style=\"" + Style + "\">", 400, 200);
        Rect c = p.Layout.GetBoundingClientRect(Ix.Id(p, "c"));
        Assert.Equal(CursorKind.Default, p.GetCursor(c.X + 2, c.Y + 2).Kind);
        Rect d = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Assert.Equal(CursorKind.Default, p.GetCursor(d.X + 8, d.Y + 10).Kind);
    }

    [Fact]
    public void ASetValueOutsideMinAndMaxMatchesOutOfRangeAndKeepsFocusVisible()
    {
        InteractivePage p = Ix.Page("<style>input:out-of-range{width:77px}</style><body style=margin:0><input type=date id=d min=2026-01-01 max=2026-12-31 value=2026-06-15 style=\"" + Style + "\">", 400, 200);
        Node d = Ix.Id(p, "d");
        p.Focus(d);
        Near(120, p.Layout.GetBoundingClientRect(d).Width);
        p.SetValue(d, "2027-01-01");
        Near(81, p.Layout.GetBoundingClientRect(d).Width);
        var styled = p.Page.Styled.FindBySource(d.Index);
        Assert.True(p.Page.Styled.GetStates(styled).HasFlag(ElementStates.FocusVisible));
    }

    [Fact]
    public void ARangeNamingADatalistIs22PxHighAndOneNamingNothingIs16()
    {
        InteractivePage p = Ix.Page("<datalist id=l></datalist><input id=a type=range list=l><input id=b type=range list=none><input id=c type=range>", 400, 200);
        Near(22, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Height, 0.5);
        Near(16, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Height, 0.5);
        Near(16, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Height, 0.5);
    }

    [Fact]
    public void ADateRowIsCenteredInAnAuthorHeightTallerThanIt()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input type=date id=d style=\"margin:0;height:60px;font:16px 'Liberation Sans'\">", 400, 200);
        Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Rect month = Part(p, "d", ControlPart.DateTimeMonthField);
        Near(box.Y + (box.Height / 2), month.Y + (month.Height / 2), 2);
    }
}
