using System.Globalization;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Paged;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>Skipped and paint-contained contents add nothing to what can be scrolled to (CSS Containment 2 section 4; HTML, the hidden attribute).</summary>
public class SkippedContentOverflowTests
{
    private const string Big = "<div style='width:900px;height:3000px'>needle</div><div id=abs style='position:absolute;top:2500px;left:700px;width:50px;height:50px'></div>"
        + "<div id=fx style='position:fixed;top:10px;left:10px;width:30px;height:30px'></div>";

    private static InteractivePage Page(string body) => Ix.Page(body, 800, 500, "body{font:18px/20px Liberation Sans}p{margin:0}");

    private static string Size(InteractivePage p, string id)
    {
        var e = id.Length == 0 ? p.Page.Document.DocumentElement : Ix.Id(p, id);
        return string.Create(CultureInfo.InvariantCulture, $"{p.Layout.ScrollWidth(e)}x{p.Layout.ScrollHeight(e)}");
    }

    [Theory]
    [InlineData("<div id=t hidden=until-found>{0}</div>", "800x0")]
    [InlineData("<div id=t hidden=until-found style='padding:7px;border:3px solid'>{0}</div>", "794x14")]
    [InlineData("<div id=t style='content-visibility:hidden'>{0}</div>", "800x0")]
    [InlineData("<div id=t style='content-visibility:hidden;height:40px;position:relative'>{0}</div>", "800x40")]
    [InlineData("<div id=t style='content-visibility:hidden;height:100px;overflow:auto'>{0}</div>", "800x100")]
    [InlineData("<div style='height:100px;overflow:auto'><div id=t hidden=until-found>{0}</div></div>", "800x0")]
    [InlineData("<div style='display:flex'><div id=t style='content-visibility:hidden;width:40px'>{0}</div></div>", "40x0")]
    [InlineData("<div style='display:grid'><div id=t hidden=until-found>{0}</div></div>", "800x0")]
    [InlineData("<div id=t hidden=until-found style='display:flex'>{0}</div>", "800x0")]
    [InlineData("<div id=t hidden=until-found style='display:grid'>{0}</div>", "800x0")]
    [InlineData("<div id=t hidden=until-found style='float:left'>{0}</div>", "0x0")]
    [InlineData("<div id=t hidden=until-found style='position:absolute;width:50px'>{0}</div>", "50x0")]
    [InlineData("<div><div id=t hidden=until-found style='display:inline-block;padding:4px'>{0}</div></div>", "8x8")]
    [InlineData("<table><tr><td id=t style='content-visibility:hidden'>{0}</td></tr></table>", "2x2")]
    [InlineData("<div id=t style='contain:paint;height:40px'>{0}</div>", "900x3000")]
    [InlineData("<div id=t style='contain:layout;height:40px'>{0}</div>", "900x3000")]
    [InlineData("<div style='display:flex'><div id=t style='contain:paint;height:40px;width:100px'>{0}</div></div>", "900x3000")]
    [InlineData("<div id=t style='contain:paint;float:left;height:40px;width:100px'>{0}</div>", "900x3000")]
    [InlineData("<div id=t style='contain:paint;position:absolute;height:40px;width:100px'>{0}</div>", "900x3000")]
    public void ThePageDoesNotScrollToWhatABoxSkipsOrContains(string body, string own)
    {
        InteractivePage p = Page("<p>before</p>" + string.Format(CultureInfo.InvariantCulture, body, Big) + "<p>after</p>");
        Assert.Equal("800x500", Size(p, string.Empty));
        Assert.Equal(own, Size(p, "t"));
    }

    [Theory]
    [InlineData("hidden=until-found")]
    [InlineData("style='content-visibility:hidden;height:40px'")]
    public void SkippedContentsAreNotHit(string how)
    {
        InteractivePage p = Page("<div id=t " + how + ">" + Big + "</div>");
        Assert.NotEqual("fx", Ix.At(p, 20, 20));
        Assert.Equal("html", Ix.At(p, 400, 300));
    }

    [Fact]
    public void FindSearchesUntilFoundAndRevealsIt()
    {
        InteractivePage p = Page("<p>before</p><div id=t hidden=until-found><p>the needle</p></div><div style='content-visibility:hidden'>needle too</div>");
        var log = new List<string>();
        p.Events.AddEventListener(Ix.Id(p, "t"), "beforematch", e => log.Add(e.Type));
        Assert.Equal(1, p.FindText("needle"));
        Assert.Equal(["beforematch"], log);
        Assert.Null(p.GetAttribute(Ix.Id(p, "t"), "hidden"));
        Assert.Equal(0, p.FindActiveIndex);
        Assert.True(p.Layout.ScrollHeight(Ix.Id(p, "t")) >= 20);
    }

    [Fact]
    public void AFragmentRevealsUntilFound()
    {
        InteractivePage p = Page("<div style='height:900px'></div><div id=t hidden=until-found><p id=in>found</p></div>");
        Assert.True(p.ScrollToFragment(Ix.Id(p, "in")));
        Assert.Null(p.GetAttribute(Ix.Id(p, "t"), "hidden"));
        Assert.Equal(20, p.Layout.ScrollHeight(Ix.Id(p, "t")));
    }

    [Theory]
    [InlineData("<div id=t>{0}</div>")]
    [InlineData("<div style='height:100px;overflow:auto'><div id=t>{0}</div></div>")]
    [InlineData("<div style='display:flex'><div id=t>{0}</div></div>")]
    [InlineData("<div style='display:grid'><div id=t style='padding:3px'>{0}</div></div>")]
    [InlineData("<div style='columns:2'><div id=t>{0}</div></div>")]
    public void GoingToAndFromHiddenOnALivePageEqualsAFreshPage(string body)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0;font:18px/20px Liberation Sans}</style></head><body><p>before</p>"
            + string.Format(CultureInfo.InvariantCulture, body, "<div id=in style='height:300px'>text</div><div style='position:absolute;top:900px;width:5px;height:5px'></div>")
            + "<p>after</p></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        foreach (string? value in new[] { "until-found", null, "until-found" })
        {
            MutableNode t = Find(md, "t");
            if (value is null)
            {
                t.RemoveAttribute("hidden");
            }
            else
            {
                t.SetAttribute("hidden", value);
            }

            AssertSameAsFresh(p, md, "hidden=" + value);
        }

        Find(md, "in").SetAttribute("style", "height:2000px;width:900px");
        AssertSameAsFresh(p, md, "resize inside skipped contents");
        Find(md, "in").AppendChild(md.CreateElement("p"));
        AssertSameAsFresh(p, md, "insert inside skipped contents");
    }

    [Theory]
    [InlineData("<div hidden=until-found>{0}</div>")]
    [InlineData("<div style='contain:paint;height:40px'>{0}</div>")]
    [InlineData("<div style='content-visibility:hidden;height:40px'>{0}</div>")]
    public void PrintingMakesNoPagesForThem(string body)
    {
        PagedDocument d = PagedDocument.Create(
            "<!DOCTYPE html><p>before</p>" + string.Format(CultureInfo.InvariantCulture, body, "<div style='height:3000px'>x</div>") + "<p>after</p>",
            new PagedOptions(FontProviders.CreateDefault()) { DefaultPage = new PageGeometry(400, 300, 20, 20, 20, 20) });
        Assert.Equal(1, d.PageCount);
    }
}
