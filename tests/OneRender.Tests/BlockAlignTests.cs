using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>center, the align attribute and text-align: -webkit-* place block children; a table starts its own text over.</summary>
public class BlockAlignTests
{
    private static InteractivePage Page(string html) => InteractivePage.Create(
        html,
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });

    private static OneRender.Tree.StyledNode Id(InteractivePage p, string id) => p.Page.Styled.FindBySource(p.Page.Document.GetElementById(id).Index);

    [Theory]
    [InlineData("<center><div id=t style=width:100px></div></center>", 150)]
    [InlineData("<center><table id=t width=100></table></center>", 150)]
    [InlineData("<div align=center><div><div id=t style=width:100px></div></div></div>", 150)]
    [InlineData("<div align=right><table id=t width=100></table></div>", 300)]
    [InlineData("<div style='text-align:-webkit-center'><div id=t style='width:100px;margin-left:20px'></div></div>", 160)]
    [InlineData("<table width=400 cellspacing=0 cellpadding=0><tr><td align=center><div id=t style=width:100px></div></td></tr></table>", 150)]
    [InlineData("<div style=text-align:center><table id=t width=100></table></div>", 0)]
    [InlineData("<center><div style=text-align:left><table id=t width=100></table></div></center>", 0)]
    [InlineData("<div align=center style=text-align:left><div id=t style=width:100px></div></div>", 0)]
    public void ABlockIsPlacedByTheAlignment(string body, double x)
    {
        InteractivePage p = Page("<!DOCTYPE html><body style=margin:0>" + body);
        Assert.Equal(x, p.Layout.GetBoundingClientRect(Id(p, "t")).X, 0.5);
    }

    [Theory]
    [InlineData("<!DOCTYPE html>")]
    [InlineData("")]
    public void ATableInACenteredElementStartsItsTextOver(string doctype)
    {
        InteractivePage p = Page(doctype + "<center><table><tr><td id=c>x</td></tr></table></center>");
        Assert.Equal("start", p.Layout.GetResolvedValue(Id(p, "c"), "text-align"));
    }

    [Theory]
    [InlineData("<div id=h align=center><div><div id=t style=width:100px>x</div></div></div>")]
    [InlineData("<table width=400 cellspacing=0 cellpadding=0><tr id=h align=center><td><div id=t style=width:100px>x</div></td></tr></table>")]
    public void TheAlignmentHoldsThroughARestyle(string body)
    {
        var md = RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<!DOCTYPE html><style>.a{color:red}.b{width:300px}</style><body style=margin:0>" + body);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        var t = Find(md.Root, "t");
        var h = Find(md.Root, "h");
        double X() => p.Layout.GetBoundingClientRect(p.NodeOf(t)).X;
        Assert.Equal(150, X(), 0.5);
        t.SetAttribute("class", "a");
        Assert.Equal(150, X(), 0.5);
        h.SetAttribute("class", "a");
        Assert.Equal(150, X(), 0.5);
        h.SetAttribute("style", "text-align:left");
        Assert.Equal(0, X(), 0.5);
        h.RemoveAttribute("style");
        Assert.Equal(150, X(), 0.5);
    }

    private static RecursiveAI.OneHtml.Mutation.MutableNode Find(RecursiveAI.OneHtml.Mutation.MutableNode n, string id)
    {
        for (var c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.GetAttribute("id") == id)
            {
                return c;
            }

            if (Find(c, id) is { IsNull: false } found)
            {
                return found;
            }
        }

        return default;
    }
}
