using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS 2 §17.2.1 as browsers apply it to absolutely positioned children of a table part: they are wrapped like other content.</summary>
public class TableAbsoluteChildTests
{
    private const string Css = "<!DOCTYPE html><style>body{margin:0;font:14px/20px sans-serif}.t{display:table;width:300px;border-spacing:2px}.g{display:table-row-group}.r{display:table-row}.c{display:table-cell}.h{position:absolute}</style>";

    [Theory]
    [InlineData("<div class=g><div class=r><div class=c>a</div></div><div class=h id=h>x</div><div class=h>y</div></div>", 2, 24, 26)]
    [InlineData("<div class=h id=h>x</div><div class=g><div class=r><div class=c>a</div></div></div>", 2, 2, 26)]
    [InlineData("<div class=g><div class=r><div class=c>a</div></div></div><div class=h id=h>x</div>", 2, 24, 26)]
    [InlineData("<div class=r><div class=c>a</div><div class=h id=h>x</div><div class=c>b</div></div>", 150, 2, 24)]
    public void AnAbsoluteBoxTakesARowOrCell(string content, double x, double y, double height)
    {
        InteractivePage p = InteractivePage.Create(Css + "<div class=t id=t>" + content + "</div>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        var box = p.Layout.GetBoundingClientRect(p.Page.Document.GetElementById("h"));
        Assert.Equal((x, y), (box.X, box.Y));
        Assert.Equal(height, p.Layout.GetBoundingClientRect(p.Page.Document.GetElementById("t")).Height);
    }
}
