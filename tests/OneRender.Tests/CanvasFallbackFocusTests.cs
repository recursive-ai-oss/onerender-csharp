using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

// HTML §4.12.5: a canvas's fallback content is not rendered, but what in it is focusable takes focus and is in sequential navigation.
public class CanvasFallbackFocusTests
{
    private const string Body = "<button id=a></button><canvas width=100 height=50><button id=b>x</button><div><a id=l href='#'>y</a></div><button id=h hidden>z</button></canvas><button id=z></button>";

    [Fact]
    public void ScriptFocusReachesAnElementInsideACanvas()
    {
        InteractivePage p = Ix.Page(Body);
        p.Focus(Ix.Id(p, "b"));
        Assert.Equal("b", Ix.IdOf(p.FocusedElement));
        p.Focus(Ix.Id(p, "l"));
        Assert.Equal("l", Ix.IdOf(p.FocusedElement));
    }

    [Fact]
    public void TabVisitsFallbackContentInDocumentOrderAndSkipsWhatIsHidden()
    {
        InteractivePage p = Ix.Page(Body);
        Assert.Equal(["a", "b", "l", "z"], p.GetTabOrder().Select(Ix.IdOf).ToList());
        var seen = new List<string>();
        for (int i = 0; i < 4; i++)
        {
            p.HandleKey(Ix.Key("Tab"));
            seen.Add(Ix.IdOf(p.FocusedElement));
        }

        Assert.Equal(["a", "b", "l", "z"], seen);
        p.Focus(Ix.Id(p, "h"));
        Assert.NotEqual("h", Ix.IdOf(p.FocusedElement));
    }

    [Fact]
    public void ACanvasThatIsNotRenderedTakesNoFocusInside()
    {
        InteractivePage p = Ix.Page("<canvas style='display:none'><button id=b>x</button></canvas>");
        p.Focus(Ix.Id(p, "b"));
        Assert.NotEqual("b", Ix.IdOf(p.FocusedElement));
    }

    [Fact]
    public void AuthorStylesThatHideFallbackContentTakeItOutOfFocus()
    {
        InteractivePage p = Ix.Page("<style>.n{display:none}.v{visibility:hidden}.v2{visibility:hidden}.v2 .back{visibility:visible}</style>"
            + "<canvas width=100 height=50><button id=ok>a</button><button id=n class=n>b</button><button id=v class=v>c</button>"
            + "<div class=n><button id=inner>d</button></div><div class=v2><button id=back class=back>e</button></div></canvas>");
        Assert.Equal(["ok", "back"], p.GetTabOrder().Select(Ix.IdOf).ToList());
        p.Focus(Ix.Id(p, "n"));
        Assert.NotEqual("n", Ix.IdOf(p.FocusedElement));
        p.Focus(Ix.Id(p, "inner"));
        Assert.NotEqual("inner", Ix.IdOf(p.FocusedElement));
        p.Focus(Ix.Id(p, "back"));
        Assert.Equal("back", Ix.IdOf(p.FocusedElement));
    }

    [Fact]
    public void FocusInFallbackContentSurvivesALaterRelayout()
    {
        InteractivePage p = Ix.Page("<canvas width=100 height=50><button id=b>x</button></canvas>");
        p.Focus(Ix.Id(p, "b"));
        p.Resize(300, 200);
        Assert.Equal("b", Ix.IdOf(p.FocusedElement));
    }
}
