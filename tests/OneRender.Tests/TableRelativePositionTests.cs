using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS2 section 9.4.3: relatively positioned table parts move after layout, and what they contain moves with them.</summary>
public class TableRelativePositionTests
{
    private static MutableNode Find(MutableNode n, string id)
    {
        if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
        {
            return n;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            MutableNode r = Find(c, id);
            if (!r.IsNull)
            {
                return r;
            }
        }

        return default;
    }

    private static Rect RectOf(string body, string id)
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}table{border-spacing:0;border-collapse:collapse}td{padding:0}"
            + "td>div{width:50px;height:50px}</style></head><body>" + body + "</body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden });
        return page.Layout.GetBoundingClientRect(Find(doc.Root, id));
    }

    [Theory]
    [InlineData("<table><tbody><tr id=t style='position:relative;top:100px'><td><div id=c></div></td></tr><tr><td><div></div></td></tr></tbody></table>", "t", 100)]
    [InlineData("<table><tbody><tr id=t style='position:relative;top:100px'><td><div id=c></div></td></tr><tr><td><div></div></td></tr></tbody></table>", "c", 100)]
    [InlineData("<table><tbody id=t style='position:relative;top:30px'><tr><td><div id=c></div></td></tr></tbody></table>", "c", 30)]
    [InlineData("<table><tr><td id=t style='position:relative;top:20px'><div id=c></div></td></tr></table>", "t", 20)]
    [InlineData("<table style='height:10px'><tbody id=t style='position:relative;top:100%'><tr><td><div id=c></div></td></tr></tbody></table>", "t", 10)]
    public void PartsAndTheirContentMoveByTheirOffset(string body, string id, double top) => Assert.Equal(top, RectOf(body, id).Y);

    [Fact]
    public void ARelativeCaptionMoves() =>
        Assert.Equal(100, RectOf("<table><caption id=t style='position:relative;top:100px;width:50px;height:50px'></caption></table>", "t").Y);

    [Fact]
    public void AbsoluteBoxInARelativeRowIsPositionedAgainstTheRow() =>
        Assert.Equal(100, RectOf("<table><tbody><tr style='position:relative;top:50px'><td><div id=a style='position:absolute;top:50px'></div></td></tr></tbody></table>", "a").Y);
}
