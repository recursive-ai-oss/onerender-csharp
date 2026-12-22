using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>The border and cellpadding attributes of a table reach its cells.</summary>
public class TableHintTests
{
    private static InteractivePage Page(string html) => InteractivePage.Create(
        html,
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });

    private static OneRender.Tree.StyledNode Id(InteractivePage p, string id) => p.Page.Styled.FindBySource(p.Page.Document.GetElementById(id).Index);

    [Theory]
    [InlineData("")]
    [InlineData("<!doctype html>")]
    public void ZeroBorderAndPaddingReachNestedCells(string doctype)
    {
        InteractivePage p = Page(doctype + "<center><table id=o border=\"0\" cellpadding=\"0\" cellspacing=\"0\" width=\"85%\"><tr><td id=oc bgcolor=\"#ff6600\">"
            + "<table id=i border=\"0\" cellpadding=\"0\" cellspacing=\"0\" width=\"100%\" style=\"padding:2px\"><tr><td id=c style=\"width:18px;padding-right:4px\">x</td></tr></table></td></tr></table></center>");
        foreach (string id in new[] { "o", "oc", "i", "c" })
        {
            Assert.True(p.Layout.GetResolvedValue(Id(p, id), "border-top-width") == "0px", id + " " + p.Layout.GetResolvedValue(Id(p, id), "border-top-width"));
        }

        Assert.Equal("0px", p.Layout.GetResolvedValue(Id(p, "c"), "padding-top"));
    }

    [Theory]
    [InlineData("<table cellpadding=0><tr><td id=c style=padding-right:4px>x</td></tr></table>", "0px 4px 0px 0px")]
    [InlineData("<table cellpadding=5><tr><th id=c style=padding:1px>x</th></tr></table>", "1px 1px 1px 1px")]
    [InlineData("<style>td { padding-top: 7px }</style><table cellpadding=5><tr><td id=c>x</td></tr></table>", "7px 5px 5px 5px")]
    public void ASideTheAuthorStylesKeepsItsPadding(string html, string expected)
    {
        InteractivePage p = Page("<!doctype html>" + html);
        Assert.Equal(expected, string.Join(' ', Sides(p)));
    }

    private static string[] Sides(InteractivePage p) =>
    [
        p.Layout.GetResolvedValue(Id(p, "c"), "padding-top")!, p.Layout.GetResolvedValue(Id(p, "c"), "padding-right")!,
        p.Layout.GetResolvedValue(Id(p, "c"), "padding-bottom")!, p.Layout.GetResolvedValue(Id(p, "c"), "padding-left")!,
    ];
}
