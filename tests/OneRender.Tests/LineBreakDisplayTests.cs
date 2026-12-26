using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>A br breaks its line whatever display the page gives it, as in browsers; only display: none (and contents) takes the break away.</summary>
public class LineBreakDisplayTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0}div{font:14px/20px Liberation Sans;width:300px}" +
        ".inline br{display:inline}.star *{display:inline}.block br{display:block}.ib br{display:inline-block}.table br{display:table}.cell br{display:table-cell}.item br{display:list-item}.none br{display:none}.contents br{display:contents}</style></head><body>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 400, Scrollbars = ScrollbarMode.Hidden };

    private static float Height(InteractivePage p, string id)
    {
        Assert.True(p.Page.Fragments.TryGetBorderBox(p.Page.Document.GetElementById(id), out Rect r));
        return (float)r.Height;
    }

    [Theory]
    [InlineData("inline", "one<br>two", 40)]
    [InlineData("star", "three<span><br></span>four", 40)]
    [InlineData("block", "five<br>six", 40)]
    [InlineData("ib", "five<br>six", 40)]
    [InlineData("table", "five<br>six", 40)]
    [InlineData("cell", "five<br>six", 40)]
    [InlineData("item", "five<br>six", 40)]
    [InlineData("none", "seven<br>eight", 20)]
    [InlineData("contents", "seven<br>eight", 20)]
    public void ADisplayOnABrKeepsTheBreak(string name, string content, float height)
    {
        InteractivePage p = InteractivePage.Create(Head + "<div id=d class=" + name + ">" + content + "</div></body></html>", Options());
        Assert.Equal(height, Height(p, "d"));
    }

    [Fact]
    public void BreaksInsideAnInlineBoxAndInTheFirstLetterBlockStillBreak()
    {
        InteractivePage p = InteractivePage.Create(Head.Replace("</style>", "#d::first-letter{color:red}</style>", StringComparison.Ordinal) +
            "<div id=d class=star><span>a<br>b<br></span>c</div></body></html>", Options());
        Assert.Equal(60, Height(p, "d"));
    }

    [Theory]
    [InlineData("inline", 40)]
    [InlineData("star", 40)]
    [InlineData("block", 40)]
    [InlineData("none", 20)]
    public void ADisplaySetAndRemovedOnALivePageLaysOutAsAFreshOne(string name, float height)
    {
        MutableDocument md = MutableDocument.Parse(Head + "<div id=d>one<span><br></span>two<br>three</div></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode div = md.Root.QuerySelector("#d");
        Assert.Equal(60, Height(p, "d"));

        div.SetAttribute("class", name);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, name + " set", Options());
        Assert.Equal(height == 20 ? 20 : 60, Height(p, "d"));

        div.RemoveAttribute("class");
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, name + " removed", Options());
        Assert.Equal(60, Height(p, "d"));
    }
}
