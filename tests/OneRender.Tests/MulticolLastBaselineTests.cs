using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>Box Alignment 3 section 9.1 with Multicol 1: a multi-column container's last baseline is the lowest of its columns' last baselines, in its own coordinates.</summary>
public class MulticolLastBaselineTests
{
    [Fact]
    public void FlexLastBaselineAlignmentUsesTheLowestColumnBaseline()
    {
        InteractivePage p = Ix.Page("<!DOCTYPE html><style>body{margin:0;font:16px/1 monospace}.c{display:flex;align-items:last baseline;width:600px}"
            + ".mc{column-count:2;column-gap:0;width:200px}.a{break-after:column}.b{padding-top:30px}</style>"
            + "<div class=c><div id=t>Ref</div><div class=mc id=mc><div class=a>One</div><div class=b>Two</div></div></div>", 800, 600);
        Layout.Rect t = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Layout.Rect mc = p.Layout.GetBoundingClientRect(Ix.Id(p, "mc"));
        Assert.Equal(30, t.Y - mc.Y, 2);
    }
}
