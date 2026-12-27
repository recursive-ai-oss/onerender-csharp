using System;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Tests.Support;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSSOM View getBoundingClientRect over the rectangles of an inline that blocks split: rectangles with no height do not stretch it.</summary>
public class BoundingRectEmptyPiecesTests
{
    private static Rect RectOf(string body)
    {
        InteractivePage p = Ix.Page("<body style='margin:0'>" + body, 600, 600);
        return p.Layout.GetBoundingClientRect(Ix.Id(p, "a"));
    }

    [Fact]
    public void AnInlineAroundABlockOfNoHeightHasTheEmptyFirstRectangle()
    {
        Rect r = RectOf("<span id=a><div></div></span>");
        Assert.Equal((0d, 0d), (r.Width, r.Height));
    }

    [Fact]
    public void ABlockOfNoHeightDoesNotWidenTheTextBesideIt()
    {
        Rect r = RectOf("<span id=a>x<div></div></span>");
        Assert.InRange(r.Width, 1, 100);
    }

    [Fact]
    public void ABlockWithAHeightCounts()
    {
        Rect r = RectOf("<span id=a><div style='height:10px'></div></span>");
        Assert.Equal((600d, 10d), (r.Width, r.Height));
    }

    [Theory]
    [InlineData("<span id=a> <i style='position:absolute'></i><div></div> </span>")]
    [InlineData("<x-a id=a>\n <x-s> </x-s>\n <x-i><div></div></x-i>\n</x-a>")]
    [InlineData("<div style='position:fixed;inset:0'></div><span id=a><span> </span><div></div></span>")]
    public void PiecesWithoutALineStillAnswerClientRects(string body)
    {
        InteractivePage p = Ix.Page("<body style='margin:0'>" + body, 600, 600);
        Span<Rect> rects = stackalloc Rect[8];
        Assert.InRange(p.Layout.GetClientRects(Ix.Id(p, "a"), rects), 1, 8);
    }
}
