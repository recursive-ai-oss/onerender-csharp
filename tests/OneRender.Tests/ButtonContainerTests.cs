using OneRender.Interaction;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>A button whose display is flex or grid lays its children out as a div with that display does (HTML 15.5.2).</summary>
public class ButtonContainerTests
{
    private const string Items = "<span id=@1 class=i></span><span id=@2 class=i></span>";

    private static InteractivePage Page(string boxStyle)
    {
        string css = ".b{box-sizing:border-box;width:120px;height:60px;padding:0;border:1px solid #000;font:14px sans-serif;" + boxStyle + "}"
            + ".i{display:block;width:10px;height:10px}";
        string body = "<button id=b class=b>" + Items.Replace("@", "b") + "</button> <div id=d class=b>" + Items.Replace("@", "d") + "</div>";
        return Ix.Page(body, 600, 300, css);
    }

    private static Rect Box(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id));

    private static void AssertSame(string boxStyle)
    {
        InteractivePage p = Page(boxStyle);
        Rect b = Box(p, "b"), d = Box(p, "d");
        if (boxStyle.StartsWith("display:inline", System.StringComparison.Ordinal))
        {
            // Both boxes share a line, so they sit on the same baseline-derived y.
            Assert.Equal(d.Y, b.Y, 1.0);
        }

        Assert.Equal(d.Height, b.Height, 0.01);
        foreach (string n in new[] { "1", "2" })
        {
            Rect cb = Box(p, "b" + n), cd = Box(p, "d" + n);
            Assert.Equal(cd.X - d.X, cb.X - b.X, 1.0);
            Assert.Equal(cd.Y - d.Y, cb.Y - b.Y, 1.0);
            Assert.Equal(cd.Width, cb.Width, 1.0);
            Assert.Equal(cd.Height, cb.Height, 1.0);
        }
    }

    [Fact]
    public void AnInlineFlexButtonCentersItsChildrenAndSitsOnTheLineLikeADiv()
    {
        const string s = "display:inline-flex;align-items:center;justify-content:center;gap:10px";
        AssertSame(s);
        InteractivePage p = Page(s);
        Rect b = Box(p, "b"), c = Box(p, "b1");
        // CSS Flexbox 8.3: the 10 px items are centred in the 58 px content box.
        Assert.Equal(b.Y + 1 + (58 - 10) / 2.0, c.Y, 0.5);
    }

    [Theory]
    [InlineData("display:inline-flex;align-items:flex-start")]
    [InlineData("display:inline-flex;align-items:flex-end")]
    [InlineData("display:inline-flex;align-items:baseline")]
    [InlineData("display:inline-flex;align-items:stretch")]
    [InlineData("display:flex;align-items:center;gap:4px")]
    [InlineData("display:flex;flex-direction:column;justify-content:center")]
    [InlineData("display:inline-grid;align-items:center;grid-auto-flow:column")]
    [InlineData("display:grid;align-items:end")]
    [InlineData("display:inline-grid;align-items:end")]
    [InlineData("display:grid")]
    [InlineData("display:inline-grid;align-content:start;align-items:start")]
    public void FlexAndGridButtonsMatchADivWithTheSameStyle(string style) => AssertSame(style);

    [Fact]
    public void APlainButtonStillCentersItsContentInTheBlockDirection()
    {
        InteractivePage p = Ix.Page("<button id=b style='height:60px;width:100px'><span id=s style='display:block;height:10px'></span></button>", 600, 300, "");
        Rect b = Box(p, "b"), s = Box(p, "s");
        // The content as a whole is centred in the block direction: 25 px above a 10 px child of a 60 px button, as in Chrome.
        Assert.Equal(b.Y + 25, s.Y, 0.5);
    }
}
