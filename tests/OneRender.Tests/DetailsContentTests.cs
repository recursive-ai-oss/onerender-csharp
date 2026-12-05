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

    // Whether the pinned OneHtml serves ::details-content, which author rules for the box need.
    private static bool Served => Enum.IsDefined((PseudoElementKind)24);

    [Fact]
    public void AClosedDetailsShowsOnlyItsSummaryAndAnOpenOneShowsTheContent()
    {
        InteractivePage closed = Ix.Page("<details id=d><summary id=s>Title</summary><div id=c style='height:50px'>Body</div></details>");
        Assert.True(Height(closed, "s") > 0);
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
        Assert.Equal(0, Height(p, "c"));
        Assert.Equal(0, Height(p, "h"));
        Assert.Equal(40, Height(p, "w"));
        Assert.Empty(p.GetTabOrder());
    }

    [Fact]
    public void AnAuthorRuleForTheBoxCanShowTheContentsOfAClosedDetails()
    {
        Assert.SkipUnless(Served, "the pinned OneHtml does not serve ::details-content");
        InteractivePage p = Ix.Page("<style>details::details-content{content-visibility:visible}</style><details id=d><summary id=s>Title</summary><div id=c style='height:50px'></div></details>");
        Assert.Equal(50, Height(p, "c"));
    }

    [Fact]
    public void TheContentInheritsFromTheBox()
    {
        Assert.SkipUnless(Served, "the pinned OneHtml does not serve ::details-content");
        InteractivePage p = Ix.Page("<style>details::details-content{font-size:40px;line-height:50px}</style><details open><summary>S</summary><div id=c>Body</div></details>");
        Assert.Equal(50, Height(p, "c"));
    }
}
