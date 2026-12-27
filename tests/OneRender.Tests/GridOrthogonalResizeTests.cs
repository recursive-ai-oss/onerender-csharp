using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>An inline grid takes its width from a vertical item, whose lines are as long as the grid is high.</summary>
public class GridOrthogonalResizeTests
{
    private const string Html = "<!DOCTYPE html><body style='margin:0'><div id=g style='display:inline-grid;STYLE'><div style='writing-mode:vertical-lr;line-height:0'>"
        + "<span style='display:inline-block;height:100px;width:50px'></span> <span style='display:inline-block;height:50px;width:50px'></span></div></div>";

    private static double Width(InteractivePage p)
    {
        Assert.True(p.Page.Fragments.TryGetBorderBox(p.Page.Document.GetElementById("g"), out Rect r));
        return r.Width;
    }

    [Theory]
    [InlineData("height:100px", 100)]
    [InlineData("height:200px", 50)]
    public void AHeightSetLaterSizesTheColumnAsAFreshPageDoes(string style, double width)
    {
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 };
        InteractivePage fresh = InteractivePage.Create(Html.Replace("STYLE", style), options);
        Assert.Equal(width, Width(fresh), 6);
        InteractivePage p = InteractivePage.Create(Html.Replace("STYLE", ""), options);
        p.SetAttribute(p.Page.Document.GetElementById("g"), "style", "display:inline-grid;" + style);
        p.Flush();
        Assert.Equal(width, Width(p), 6);
    }

    // The vertical box may hang from the resized one by a percentage height, or through a plain block, and the height may change back.
    [Theory]
    [InlineData("display:inline-grid", "")]
    [InlineData("display:inline-grid", "height:100%")]
    [InlineData("display:inline-block", "")]
    [InlineData("display:inline-block", "height:100%")]
    [InlineData("display:inline-flex", "")]
    public void ResizingEqualsAFreshPage(string display, string wrapper)
    {
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 };
        string html = Html.Replace("display:inline-grid;STYLE", "STYLE");
        if (wrapper.Length > 0)
        {
            html = html.Replace("<div style='writing-mode", "<div style='" + wrapper + "'><div style='writing-mode") + "</div>";
        }

        InteractivePage p = InteractivePage.Create(html.Replace("STYLE", display), options);
        foreach (string height in new[] { "height:100px", "height:200px", "", "height:100px", "height:160px" })
        {
            p.SetAttribute(p.Page.Document.GetElementById("g"), "style", display + ";" + height);
            p.Flush();
            InteractivePage fresh = InteractivePage.Create(html.Replace("STYLE", display + ";" + height), options);
            Assert.Equal(Width(fresh), Width(p), 6);
        }
    }
}
