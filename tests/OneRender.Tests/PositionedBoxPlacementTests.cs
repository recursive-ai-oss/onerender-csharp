using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS2 §9.4.3, §10.1 and Box Alignment 3 §9: where relatively and absolutely positioned boxes end up around inline splits, tables and flex containers.</summary>
public class PositionedBoxPlacementTests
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
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}</style></head><body>" + body + "</body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400, Scrollbars = ScrollbarMode.Hidden });
        return page.Layout.GetBoundingClientRect(Find(doc.Root, id));
    }

    [Fact]
    public void ABlockInARelativeInlineMovesWithIt() =>
        Assert.Equal(new Rect(100, 100, 50, 50), RectOf("<div style='width:300px'><span style='position:relative;top:100px;left:100px'><div id=b style='width:50px;height:50px'></div></span></div>", "b"));

    [Fact]
    public void ACenteredBoxInAFlexContainerHasTwiceTheDistanceToTheNearerEdge() =>
        Assert.Equal(60, RectOf("<div style='position:relative;width:100px;height:100px;display:flex'><div style='flex-grow:1;margin:10px;display:flex;justify-content:center'>"
            + "<div id=a style='position:absolute;top:0'><span style='display:inline-block;width:50px;height:10px'></span> <span style='display:inline-block;width:50px;height:10px'></span></div></div><div style='flex-grow:1'></div></div>", "a").Width);

    [Fact]
    public void AnAutoHeightTableBetweenTwoInsetsIsCenteredByItsAutoMargins() =>
        Assert.Equal(50, RectOf("<div style='position:relative;width:100px;height:200px'><div id=t style='display:table;position:absolute;top:0;bottom:0;margin:auto;width:100px'><div style='height:100px'></div></div></div>", "t").Y);

    [Fact]
    public void TheContainingBlockOfAnInlineSplitByABlockStartsAtItsFirstPiece()
    {
        // The span's first piece is on the line of "B" (below the 60px block), so top:-60px puts the box at the top of the container,
        // give or take the difference between the font's content area and the line.
        Rect r = RectOf("<div style='font:20px/1 sans-serif;width:100px;height:100px'><div style='height:60px'></div>B<span style='position:relative'><div></div>AA"
            + "<div id=a style='position:absolute;top:-60px;left:0;width:100px;height:100px'></div></span></div>", "a");
        Assert.InRange(r.Y, -3, 0);
    }
}
