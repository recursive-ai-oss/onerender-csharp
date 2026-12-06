using OneRender.Forms;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Host-visible form state and computed values the way Chrome reports them (caret blink, meter parts, minimum font size, generated content).</summary>
public sealed class FormsAndStyleReportingTests
{
    [Fact]
    public void AKeyThatChangesNothingStillRestartsTheCaretBlink()
    {
        // Backspace with the caret at the start deletes nothing; the caret is drawn solid again after the key, as after any key.
        InteractivePage p = Ix.Page("<input id=t value=hello>");
        Node t = Ix.Id(p, "t");
        p.Focus(t);
        p.SetSelection(t, 0, 0);
        p.Advance(900);
        Assert.False(p.IsCaretVisible);
        p.HandleKey(new KeyInput { Key = "Backspace", Down = true, Time = 900 });
        Assert.True(p.IsCaretVisible);
        Assert.Equal("hello", p.GetValue(t));
        p.Advance(1500);
        Assert.False(p.IsCaretVisible);
        p.SetSelection(t, 5, 5);
        p.HandleKey(new KeyInput { Key = "Delete", Down = true, Time = 1500 });
        Assert.True(p.IsCaretVisible);
    }

    [Theory]
    [InlineData("<meter id=m value=5 min=0 max=10></meter>", 0.5)]
    [InlineData("<meter id=m value=2 min=0 max=10 low=3></meter>", 0.2)]
    [InlineData("<meter id=m value=0 min=0 max=10></meter>", 0)]
    [InlineData("<meter id=m value=10 min=0 max=10></meter>", 1)]
    public void ANativeMeterReportsItsBarAndValueBoxes(string html, double fraction)
    {
        // Chrome 156: the bar is 8 px across, centered in the 16 px control; the value fills it less a 1 px inset (6 px across).
        InteractivePage p = Ix.Page(html);
        Node m = Ix.Id(p, "m");
        Layout.Rect box = p.Layout.GetBoundingClientRect(m);
        Assert.True(p.Layout.TryGetControlPartRect(m, ControlPart.MeterBar, out Layout.Rect bar));
        Assert.True(p.Layout.TryGetControlPartRect(m, ControlPart.MeterValue, out Layout.Rect value));
        Assert.Equal(box.X, bar.X, 3);
        Assert.Equal(box.Y + ((box.Height - 8) / 2), bar.Y, 3);
        Assert.Equal(box.Width, bar.Width, 3);
        Assert.Equal(8, bar.Height, 3);
        Assert.Equal(bar.X + 1, value.X, 3);
        Assert.Equal(bar.Y + 1, value.Y, 3);
        Assert.Equal(6, value.Height, 3);
        Assert.Equal((bar.Width - 2) * fraction, value.Width, 3);
    }

    [Fact]
    public void AMeterWithoutAppearanceFillsHalfTheContentBoxAndRightToLeftStartsOnTheRight()
    {
        InteractivePage p = Ix.Page("<meter id=a value=5 max=10 style='appearance:none'></meter><meter id=b value=5 max=10 style='direction:rtl'></meter><div id=d></div>");
        Node a = Ix.Id(p, "a"), b = Ix.Id(p, "b");
        Layout.Rect box = p.Layout.GetBoundingClientRect(a);
        Assert.True(p.Layout.TryGetControlPartRect(a, ControlPart.MeterBar, out Layout.Rect bar));
        Assert.True(p.Layout.TryGetControlPartRect(a, ControlPart.MeterValue, out Layout.Rect value));
        Assert.Equal(box.Height / 2, bar.Height, 3);
        Assert.Equal(box.Y + (box.Height / 4), bar.Y, 3);
        Assert.Equal(bar.Width / 2, value.Width, 3);
        Assert.Equal(bar.X, value.X, 3);
        Layout.Rect rbox = p.Layout.GetBoundingClientRect(b);
        Assert.True(p.Layout.TryGetControlPartRect(b, ControlPart.MeterValue, out Layout.Rect rvalue));
        Assert.Equal(rbox.Right - 1, rvalue.Right, 3);
        Assert.False(p.Layout.TryGetControlPartRect(Ix.Id(p, "d"), ControlPart.MeterBar, out _));
    }

    [Theory]
    [InlineData("font-size:30%", "6px")]
    [InlineData("font-size:0.3em", "6px")]
    [InlineData("font-size:calc(100% / 3)", "6px")]
    [InlineData("font-size:calc(1em / 3)", "5.33333px")]
    [InlineData("font-size:calc(0.3em + 0px)", "4.8px")]
    [InlineData("font-size:min(30%, 20px)", "4.8px")]
    [InlineData("font-size:5px", "5px")]
    [InlineData("font-size:0%", "0px")]
    [InlineData("font-size:0.3rem", "4.8px")]
    public void AFontSizeRelativeToAKeywordSizeIsRaisedToTheMinimumLogicalSize(string declaration, string expected)
    {
        // Probed on Chrome 156 (the declaration on a child of the default-size body).
        InteractivePage p = Ix.Page("<div id=a style='" + declaration + "'>x</div>");
        Assert.Equal(expected, p.GetResolvedValue(Ix.Id(p, "a"), "font-size"));
    }

    [Fact]
    public void ARelativeSizeUnderAnAbsoluteOneIsNotRaisedButUnderAKeywordOneItIs()
    {
        InteractivePage p = Ix.Page("<div style='font-size:20px'><span id=a style='font-size:20%'>x</span></div>"
            + "<div style='font-size:30%'><span id=b style='font-size:50%'>x</span></div>"
            + "<div style='font-size:1rem'><span id=c style='font-size:0.3em'>x</span></div>"
            + "<div style='font-size:medium'><span id=d style='font-size:30%'>x</span></div>");
        Assert.Equal("4px", p.GetResolvedValue(Ix.Id(p, "a"), "font-size"));
        Assert.Equal("6px", p.GetResolvedValue(Ix.Id(p, "b"), "font-size"));
        Assert.Equal("4.8px", p.GetResolvedValue(Ix.Id(p, "c"), "font-size"));
        Assert.Equal("6px", p.GetResolvedValue(Ix.Id(p, "d"), "font-size"));
    }

    [Theory]
    [InlineData("a", "::before", "content", "\"x\"")]
    [InlineData("a", "::before", "display", "block")]
    [InlineData("a", "::after", "content", "\"y\" counter(n)")]
    [InlineData("b", "::before", "content", "none")]
    [InlineData("b", "::before", "display", "inline")]
    [InlineData("c", "::before", "content", "open-quote")]
    [InlineData("c", "::before", "quotes", "\"<\" \">\"")]
    [InlineData("d", "::after", "content", "\"T\"")]
    [InlineData("d", "::after", "font-size", "32px")]
    [InlineData("e", "::before", "content", "counter(n)")]
    [InlineData("e", "::before", "counter-increment", "n 2")]
    [InlineData("f", "::before", "position", "absolute")]
    [InlineData("f", "::before", "content", "\"z\"")]
    public void GeneratedContentReportsItsComputedValues(string id, string pseudo, string property, string expected)
    {
        // Values as Chrome 156 serializes them (CSSOM getComputedStyle with a pseudo-element).
        InteractivePage p = Ix.Page(
            "<div id=a>a</div><div id=b>b</div><div id=c>c</div><div id=d title=T>d</div><div id=e>e</div><ul><li id=f>l</li></ul>",
            400, 300,
            ".a::before,#a::before{content:'x';color:red;display:block;margin-left:3px}#a::after{content:'y' counter(n);color:blue}#b::before{content:none}#c::before{content:open-quote;quotes:'<' '>'}#d::after{content:attr(title);font-size:2em}#e{counter-reset:n 3}#e::before{counter-increment:n 2;content:counter(n)}li::before{content:'z';position:absolute}");
        PseudoElementTarget target = pseudo == "::before" ? PseudoElementTarget.Before : PseudoElementTarget.After;
        Assert.Equal(expected, p.GetResolvedValue(Ix.Id(p, id), property, target));
    }

    [Theory]
    [InlineData(10, 13)]
    [InlineData(90, 13)]
    [InlineData(99, 13)]
    [InlineData(102, 13)]
    [InlineData(105, 11)]
    [InlineData(111, 11)]
    [InlineData(114, 12)]
    [InlineData(117, 12)]
    [InlineData(120, 10)]
    [InlineData(123, 10)]
    [InlineData(126, 9)]
    [InlineData(150, 6)]
    [InlineData(186, 1)]
    [InlineData(198, 0)]
    public void ALatinRunAtTheEndOfARightToLeftLineTakesTheLineEndsOnItsOuterEdges(double x, int offset)
    {
        // Offsets Chrome 156 gives along the line (caretPositionFromPoint): the left edge of the trailing Latin run is the line's end.
        InteractivePage p = Ix.Page("<p style='margin:100px 0 0;width:200px;direction:rtl'>שלום עולם abc</p>", 400, 300, "body{margin:0;font:16px/20px Arial,sans-serif}");
        Assert.True(p.CaretPositionFromPoint(x, 105, out Node n, out int got));
        Assert.Equal(offset, got);
    }

    [Fact]
    public void TheMinimumFontSizeShowsInTheComputedValueOnlyNotInEmOrRemLengths()
    {
        // Chrome 156: :root at 25% reports 6px, and 25rem is still 100px (4px per rem).
        InteractivePage p = Ix.Page("<div id=a style='width:25rem;height:10px'></div><div id=b style='width:25em;height:10px'></div>", 400, 300, "html{font-size:25%}");
        Assert.Equal("6px", p.GetResolvedValue(p.Page.Document.DocumentElement, "font-size"));
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width, 3);
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Width, 3);
    }
}
