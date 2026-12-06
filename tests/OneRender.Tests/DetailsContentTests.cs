using System.Linq;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// HTML §15.5.5 (details and summary) and CSS Containment 2 §3: the content of a details element sits in its <c>::details-content</c> box,
/// which skips its contents with <c>content-visibility: hidden</c> while the details is closed.
/// </summary>
public class DetailsContentTests
{
    private static double Height(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Height;


    [Fact]
    public void AClosedDetailsShowsOnlyItsSummaryAndAnOpenOneShowsTheContent()
    {
        InteractivePage closed = Ix.Page("<details id=d><summary id=s>Title</summary><div id=c style='height:50px'>Body</div></details>");
        Assert.True(Height(closed, "s") > 0);
        // HTML rendering section 15.5.4: the content of a closed details has no boxes, so its rectangle is empty.
        Assert.Equal(0, Height(closed, "c"));
        Assert.Equal(Height(closed, "s"), Height(closed, "d"));

        InteractivePage open = Ix.Page("<details id=d open><summary id=s>Title</summary><div id=c style='height:50px'>Body</div></details>");
        Assert.Equal(50, Height(open, "c"));
        Assert.Equal(Height(open, "s") + 50, Height(open, "d"));
    }

    [Fact]
    public void TheSummaryComesFirstWhereverItIsWritten()
    {
        InteractivePage p = Ix.Page("<details id=d open><div id=c style='height:50px'></div><summary id=s>Title</summary></details>");
        Assert.True(p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Y < p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Y);
    }

    [Fact]
    public void ContentIsNotFocusableWhileTheDetailsIsClosed()
    {
        InteractivePage closed = Ix.Page("<details><summary id=s>Title</summary><button id=b>Go</button></details>");
        Assert.Equal(["s"], closed.GetTabOrder().Select(n => Ix.IdOf(n)).ToArray());
        InteractivePage open = Ix.Page("<details open><summary id=s>Title</summary><button id=b>Go</button></details>");
        Assert.Equal(["s", "b"], open.GetTabOrder().Select(n => Ix.IdOf(n)).ToArray());
    }

    [Fact]
    public void ContentVisibilityHiddenSkipsTheContentsOfAnyElement()
    {
        InteractivePage p = Ix.Page("<div id=h style='content-visibility:hidden'><div id=c style='height:40px'></div><button id=b>x</button></div><div id=v style='content-visibility:visible'><div id=w style='height:40px'></div></div>");
        Assert.Equal(40, Height(p, "c"));
        Assert.Equal(0, Height(p, "h"));
        Assert.Equal(40, Height(p, "w"));
        Assert.Empty(p.GetTabOrder());
    }

    [Fact]
    public void AnAuthorRuleForTheBoxCanShowTheContentsOfAClosedDetails()
    {
        InteractivePage p = Ix.Page("<style>details::details-content{content-visibility:visible}</style><details id=d><summary id=s>Title</summary><div id=c style='height:50px'></div></details>");
        Assert.Equal(50, Height(p, "c"));
    }

    [Fact]
    public void TheContentInheritsFromTheBox()
    {
        InteractivePage p = Ix.Page("<style>details::details-content{font-size:40px;line-height:50px}</style><details open><summary>S</summary><div id=c>Body</div></details>");
        Assert.Equal(50, Height(p, "c"));
    }

    [Fact]
    public void ContentVisibilityDoesNotApplyToRubyBoxes()
    {
        // Containment 2 §3: size containment does not apply to non-atomic inline boxes, so a hidden ruby still shows.
        InteractivePage p = Ix.Page("<p><ruby id=r style='content-visibility:hidden;font:20px/1 sans-serif'>base<rt>note</rt></ruby></p>");
        Assert.True(Height(p, "r") > 0);
    }

    [Fact]
    public void PaintContainmentClipsHitTestingToThePaddingBox()
    {
        InteractivePage p = Ix.Page("<div id=a style='contain:paint;width:100px;height:100px'><div id=b style='width:300px;height:100px'></div></div><div id=c style='height:50px'></div>");
        Assert.Equal("b", Ix.IdOf(p.ElementFromPoint(50, 50)));
        Assert.NotEqual("b", Ix.IdOf(p.ElementFromPoint(200, 50)));
    }

    [Fact]
    public void ADetailsWithoutABoxPassesThatOnToItsContentWrapper()
    {
        // Display 3 §2.5: with display: contents on the details, its content adds no line break between the text around it.
        InteractivePage p = Ix.Page("<style>details,summary{display:contents}</style><p id=p>P<details open><summary>A</summary><span id=s>S</span></details>S</p>");
        Assert.True(Height(p, "p") < 2 * Height(p, "s"));
    }

    [Fact]
    public void ADetailsWithoutASummaryShowsTheDefaultSummaryAndHidesItsContentWhileClosed()
    {
        InteractivePage p = Ix.Page("<details id=d><div id=c style='height:50px'>Body</div></details>");
        Assert.Equal(0, Height(p, "c"));
        Assert.True(Height(p, "d") > 0);
        InteractivePage open = Ix.Page("<details id=d open><div id=c style='height:50px'>Body</div></details>");
        Assert.Equal(50, Height(open, "c"));
        Assert.True(Height(open, "d") > 50);
    }

    [Fact]
    public void ContentVisibilityAutoImpliesPaintContainment()
    {
        InteractivePage p = Ix.Page("<div id=a style='content-visibility:auto;width:100px;height:100px'><div id=b style='width:300px;height:100px'></div></div>");
        Assert.Equal("b", Ix.IdOf(p.ElementFromPoint(50, 50)));
        Assert.NotEqual("b", Ix.IdOf(p.ElementFromPoint(200, 50)));
    }

    [Fact]
    public void AColumnSpannerInsideAnOpenMulticolDetailsStillSpans()
    {
        InteractivePage p = Ix.Page("<details id=d open style='column-count:3;width:400px'><summary>S</summary><h3 id=h style='column-span:all;margin:0'>spanner</h3><div id=c>block</div></details>");
        Assert.Equal(400, p.Layout.GetBoundingClientRect(Ix.Id(p, "h")).Width);
    }

    [Fact]
    public void TheChildrenOfAClosedDetailsGetNoBoxesAndAnOpenOneDoes()
    {
        // HTML rendering section 15.5.4: only the summary of a closed details is rendered.
        string Page(string attr) => "<!DOCTYPE html><body style='margin:0'><details" + attr + "><summary>S</summary><div id=a style='height:30px'>x<p>y</p></div><span>z</span></details></body>";
        var fonts = OneRender.Image.FontProviders.CreateDefault();
        string[] closed = [.. GeometryProbe.LayOut(Page(""), null, null, 400, 300, fonts).Select(b => b.Tag)];
        Assert.Equal(["html", "body", "details", "summary"], closed);
        Assert.Contains("p", GeometryProbe.LayOut(Page(" open"), null, null, 400, 300, fonts).Select(b => b.Tag));
    }
}
