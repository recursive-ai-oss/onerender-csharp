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
}
