using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>display: run-in (CSS Display 3 §7): a run-in sequence joins the inline content of the block that follows it.</summary>
public class RunInTests
{
    private const string Css = "body{margin:0}div{display:block}.r{display:run-in}#t{border:2px solid black}";

    private static InteractivePage Page(string body, string extra = "") => Ix.Page(body, 400, 400, Css + extra);

    [Fact]
    public void TheKeywordComputesAndSerializes()
    {
        InteractivePage p = Page("<div id=r class=r>a</div><div id=t>b</div>");
        Assert.Equal("run-in", p.GetResolvedValue(Ix.Id(p, "r"), "display"));
    }

    [Fact]
    public void ARunInJoinsTheFirstLineOfTheFollowingBlock()
    {
        InteractivePage p = Page("<div id=r class=r>Head</div> <div id=t>Text</div>");
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "r"));
        var t = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.Equal(t.Y + 2, r.Y);
        Assert.Equal(t.X + 2, r.X);
        Assert.True(r.Width > 0 && r.Width < t.Width);
    }

    [Fact]
    public void ABlockInsideTheRunInKeepsItWhereItIs()
    {
        InteractivePage p = Page("<div id=r class=r>Head<div></div></div><div id=t>Text</div>");
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "r"));
        var t = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.True(r.Y < t.Y);
    }

    [Fact]
    public void AnAbsolutelyPositionedBoxBetweenDoesNotStopTheRunIn()
    {
        InteractivePage p = Page("<div id=r class=r>Head</div><div style='position:absolute'></div><div id=t>Text</div>");
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "r"));
        var t = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.Equal(t.Y + 2, r.Y);
    }

    [Fact]
    public void ABlockThatStartsAFormattingContextIsNotRunInto()
    {
        InteractivePage p = Page("<div id=r class=r>Head</div><div id=t style='overflow:hidden'>Text</div>");
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "r"));
        var t = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.True(r.Y < t.Y);
    }
}
