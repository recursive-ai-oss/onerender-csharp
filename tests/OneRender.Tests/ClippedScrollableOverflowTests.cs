using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What a box clips or scrolls is not scrollable overflow of the boxes around it, whatever lays it out: only its border box is (CSS Overflow 3
/// section 2.2).
/// </summary>
public class ClippedScrollableOverflowTests
{
    private const string Inside = "<div style='width:2000px;height:900px'></div>";

    [Theory]
    [InlineData("<div>{0}</div>")]
    [InlineData("<div style=display:flex>{0}</div>")]
    [InlineData("<div style=display:flex;flex-direction:column>{0}</div>")]
    [InlineData("<div style=display:grid>{0}</div>")]
    [InlineData("<div style=display:grid;grid-template-rows:100px>{0}</div>")]
    [InlineData("<div style=display:inline-grid;width:100%>{0}</div>")]
    [InlineData("<div style=display:grid><div style=display:grid;grid-template-columns:subgrid>{0}</div></div>")]
    [InlineData("<table style=width:100%;table-layout:fixed><caption>{0}</caption><tr><td>x</td></tr></table>")]
    [InlineData("<table style=width:100%;table-layout:fixed><tr><td>{0}</td></tr></table>")]
    [InlineData("<div style=position:relative;height:100px>{1}</div>")]
    [InlineData("<table style=width:100%;table-layout:fixed><caption style=overflow:{2};height:100px><div style=position:relative;left:2000px;top:900px>x</div></caption><tr><td>x</td></tr></table>")]
    [InlineData("<table style=width:100%;table-layout:fixed><tr><td style=overflow:{2}><div style=position:relative;left:2000px;top:900px>x</div></td></tr></table>")]
    public void ThePageDoesNotScrollToWhatIsClipped(string page)
    {
        foreach (string overflow in new[] { "scroll", "auto", "hidden", "clip" })
        {
            string box = "<div style='overflow:" + overflow + ";width:1000px;max-width:100%;height:100px'>" + Inside + "</div>";
            var md = MutableDocument.Parse("<!DOCTYPE html><body style=margin:0><div id=r>"
                + string.Format(page, box, box.Replace("style='", "style='position:absolute;"), overflow) + "</div>");
            InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 700 });
            var root = md.Root.QuerySelector("html");
            Assert.True(p.Layout.ScrollWidth(root) == 1280 && p.Layout.ScrollHeight(root) == 700, overflow + ": " + p.Layout.ScrollWidth(root) + " x " + p.Layout.ScrollHeight(root));
        }
    }
}
