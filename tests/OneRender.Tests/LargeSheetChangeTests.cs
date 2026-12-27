using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>A sheet that restyles more elements than the change list usually holds is taken in place, equal to a fresh page.</summary>
public class LargeSheetChangeTests
{
    private const string Css = "body{margin:0;font:10px/12px Liberation Sans}.s{width:30px;overflow:auto;height:12px}"
        + "@keyframes k{from{color:lime}to{color:blue}}.gone{display:none}";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 500 };

    // A page built afresh starts its animations at its first frame: both pages are taken past the end of them.
    private static void Ended(InteractivePage p)
    {
        p.Advance(100_000);
        p.Advance(200_000);
    }

    private static MutableDocument Document(int rows)
    {
        var html = new StringBuilder("<!DOCTYPE html><html lang=en><head><style>").Append(Css).Append("</style></head><body><div class=s>a long line of words</div>");
        for (int i = 0; i < rows; i++)
        {
            html.Append("<div class='r").Append(i % 100 == 7 ? " h" : i % 100 == 9 ? " gone" : string.Empty).Append("'><b>x</b> <i>y").Append(i).Append("</i></div>");
        }

        return MutableDocument.Parse(html.Append("</body></html>").ToString());
    }

    private static void AddSheet(MutableDocument md, string rules)
    {
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode(rules));
        md.Root.QuerySelector("head").AppendChild(style);
    }

    [Theory]
    [InlineData("*{letter-spacing:1px}")]
    [InlineData("*{color:red;transition:color 1s}.r{padding-left:3px}")]
    // A few elements appear, disappear or get another kind of box among the many that change.
    [InlineData("*{color:red}.h{display:none}.gone{display:block}.r:nth-child(500) b{display:block}.r:nth-child(900)::before{content:'w'}.r:nth-child(901){animation:k 9s}")]
    public void ALargeRestyleKeepsThePage(string rules)
    {
        MutableDocument md = Document(2000);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        p.Advance(100);
        HtmlPage page = p.Page;
        AddSheet(md, rules);
        p.Flush();
        Assert.True(ReferenceEquals(page, p.Page), p.LastMutationRebuildReason);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, rules, Options(), Ended);

        // The next change starts from a list that is bounded again.
        md.Root.QuerySelector("b").SetAttribute("style", "word-spacing:5px");
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "after", Options(), Ended);
    }

    [Fact]
    public void ManyBoxesThatComeAndGoBuildThePage()
    {
        MutableDocument md = Document(2000);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        HtmlPage page = p.Page;
        AddSheet(md, "*{color:red}b{display:none}");
        p.Flush();
        Assert.False(ReferenceEquals(page, p.Page));
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "hidden", Options(), Ended);
    }
}
