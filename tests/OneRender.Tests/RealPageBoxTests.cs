using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>Element boxes that the geometry differential on real pages found apart from the reference browser.</summary>
public class RealPageBoxTests
{
    private static Dictionary<string, ElementBox> Lay(string body, string doctype = "<!DOCTYPE html>")
    {
        string html = doctype + "<html><head><meta charset=utf-8><style>body{margin:0;font-family:serif}ul{margin:0}</style></head><body>" + body + "</body></html>";
        var map = new Dictionary<string, ElementBox>();
        foreach (ElementBox b in GeometryProbe.LayOut(html, null, null, 800, 600, FontProviders.ForCurrentThread()))
        {
            map[b.Path] = b;
        }

        return map;
    }

    // CSS Lists 3 section 3.1: the marker is part of the item's first line, so an item with no line of its own is still one line tall.
    [Theory]
    [InlineData("<ul><li></li></ul>")]
    [InlineData("<ul><li><a></a> </li></ul>")]
    [InlineData("<ul><li><div></div></li></ul>")]
    [InlineData("<ul><li><span style='float:left;width:9px;height:9px'></span></li></ul>")]
    public void AListItemWithoutALineIsAsTallAsItsMarkerLine(string body) =>
        Assert.Equal(18, Lay(body)["0/1/0/0"].Height, 3);

    [Fact]
    public void AListItemWithoutAMarkerAndContentHasNoHeight() =>
        Assert.Equal(0, Lay("<ul style='list-style:none'><li></li></ul>")["0/1/0/0"].Height, 3);

    [Theory]
    [InlineData("<div contenteditable></div>", 18)]
    [InlineData("<div contenteditable> <!-- c --> </div>", 18)]
    [InlineData("<div contenteditable=plaintext-only style='display:flex'></div>", 18)]
    [InlineData("<div contenteditable style='display:inline-block'></div>", 18)]
    [InlineData("<div contenteditable style='display:grid'></div>", 18)]
    [InlineData("<div contenteditable><div></div></div>", 0)]
    [InlineData("<div contenteditable=false></div>", 0)]
    public void AnEmptyEditingHostKeepsOneLine(string body, double height) => Assert.Equal(height, Lay(body)["0/1/0"].Height, 3);

    // HTML: a wbr is a zero width space in the text, so it alone makes a line.
    [Theory]
    [InlineData("<div><wbr></div>")]
    [InlineData("<div><span><wbr></span></div>")]
    public void ALineHoldingOnlyAWbrExists(string body) => Assert.Equal(18, Lay(body)["0/1/0"].Height, 3);

    // The line an input button keeps for an empty value is content height, which a specified height overrides.
    [Fact]
    public void AnInputButtonTakesASpecifiedHeightSmallerThanItsLine() =>
        Assert.Equal(6, Lay("<input type=submit style='width:0;height:0'>")["0/1/0"].Height, 3);

    // A font size relative to a keyword follows the family into and out of the bare monospace list; a length does not.
    [Theory]
    [InlineData("<h5><code style='display:block;width:1em'>x</code></h5>", 10.79)]
    [InlineData("<div style='font-size:150%'><code style='display:block;width:1em'>x</code></div>", 19.5)]
    [InlineData("<div style='font-size:80%'><code style='display:block;width:1em;font-size:1em'>x</code></div>", 10.4)]
    [InlineData("<div style='font-size:20px'><code style='display:block;width:1em'>x</code></div>", 20)]
    public void RelativeFontSizesRebaseIntoMonospace(string body, double px) =>
        Assert.Equal(px, Lay(body)["0/1/0/0"].Width, 1);

    // HTML rendering section 15.4.1: in no-quirks mode the alt text of a broken inline image is inline content, so dimensions do not apply;
    // a block takes them, and quirks mode makes it a box of the given size.
    [Theory]
    [InlineData("<!DOCTYPE html>", "width=200 height=50", false)]
    [InlineData("<!DOCTYPE html>", "style='width:200px;height:50px'", false)]
    [InlineData("<!DOCTYPE html>", "width=200 height=50 style='display:block'", true)]
    [InlineData("", "width=200 height=50", true)]
    public void ABrokenImageWithAltTextTakesItsDimensionsOnlyAsABox(string doctype, string attributes, bool sized)
    {
        ElementBox img = Lay("<div style='line-height:12px'><img src=x alt='Hello world' " + attributes + "></div>", doctype)["0/1/0/0"];
        Assert.Equal(sized, img.Height == 50 && img.Width == 200);
        if (!sized)
        {
            Assert.Equal(16, img.Height, 3);
        }
    }

    // HTML rendering section 15.4.1: an img with no src represents nothing; only given dimensions size it.
    [Theory]
    [InlineData("<img>", 0, 0)]
    [InlineData("<img src=''>", 0, 0)]
    [InlineData("<img data-src=x>", 0, 0)]
    [InlineData("<img width=100>", 100, 0)]
    [InlineData("<img width=100 height=50>", 100, 50)]
    public void AnImageWithoutASourceHasNoSizeOfItsOwn(string body, double width, double height)
    {
        ElementBox img = Lay(body)["0/1/0"];
        Assert.Equal((width, height), (img.Width, img.Height));
    }

    // The ratio the size attributes map to still applies once a width or height is given (CSS Sizing 4 section 5.1).
    [Theory]
    [InlineData("width:100%;height:auto", 600, 300)]
    [InlineData("width:auto;height:50px", 100, 50)]
    [InlineData("width:auto;height:auto", 0, 0)]
    [InlineData("max-width:100%;height:auto", 400, 200)]
    [InlineData("height:100px;width:auto", 200, 100)]
    public void AnImageWithoutASourceKeepsTheRatioOfItsSizeAttributes(string style, double width, double height)
    {
        ElementBox img = Lay("<div style='width:600px'><img width=400 height=200 style='display:block;" + style + "'></div>")["0/1/0/0"];
        Assert.Equal((width, height), (img.Width, img.Height));
    }

    [Theory]
    [InlineData("src=''")]
    [InlineData("alt=''")]
    public void AnEmptySourceOrAltKeepsTheRatioToo(string attribute)
    {
        ElementBox img = Lay("<div style='width:300px'><img width=400 height=200 " + attribute + " style='max-width:100%;height:auto'></div>")["0/1/0/0"];
        Assert.Equal((300d, 150d), (img.Width, img.Height));
    }

    // SVG 2 section 5.5: definitions are never rendered; they, and graphics elements that draw nothing, still report empty boxes.
    [Fact]
    public void SvgElementsThatDrawNothingHaveEmptyBoxes()
    {
        Dictionary<string, ElementBox> m = Lay("<svg width=50 height=50><defs></defs><use href='#none'></use><path></path></svg>");
        Assert.Equal((0, 0, 0, 0), (m["0/1/0/0"].X, m["0/1/0/0"].Y, m["0/1/0/0"].Width, m["0/1/0/0"].Height));
        Assert.Equal(0, m["0/1/0/1"].Width);
        Assert.Equal(0, m["0/1/0/2"].Width);
    }

    // The line of an empty grid host is along the block axis of its writing mode.
    [Fact]
    public void AnEmptyVerticalEditingHostGridKeepsOneLineOfWidth() =>
        Assert.Equal(20, Lay("<div contenteditable style='display:grid;writing-mode:vertical-rl;height:100px;line-height:20px'></div>")["0/1/0"].Width, 3);

    [Fact]
    public void TogglingContentEditableOnALivePageMatchesAFreshLayout()
    {
        InteractivePage page = InteractivePage.Create("<!DOCTYPE html><body style='margin:0;font-family:serif'><div id=a></div><div>after</div>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        double Height() => page.Layout.GetBoundingClientRect(Ix.Id(page, "a")).Height;
        Assert.Equal(0, Height());
        page.SetAttribute(Ix.Id(page, "a"), "contenteditable", "true");
        Assert.Equal(18, Height(), 3);
        page.SetAttribute(Ix.Id(page, "a"), "contenteditable", "false");
        Assert.Equal(0, Height());
    }
}
