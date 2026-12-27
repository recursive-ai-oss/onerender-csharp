using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Position 3 §2.1: a positioned inline box that a block splits contains the absolutely positioned boxes inside that block.</summary>
public class SplitInlineContainingBlockTests
{
    [Theory]
    [InlineData("<span style=position:relative><div><div id=a></div></div></span>")]
    [InlineData("<span style=position:relative><div><div><div id=a></div></div></div></span>")]
    public void PercentagesResolveAgainstTheEmptyInlineBox(string body) => Assert.Equal(0, RedWidth(body));

    [Fact]
    public void APositionedBlockInTheSplitStillContains() =>
        Assert.Equal(40, RedWidth("<span style=position:relative><div style=position:relative;width:40px><div id=a></div></div></span>"));

    private static float RedWidth(string body)
    {
        var document = MutableDocument.Parse("<!DOCTYPE html><style>#a{position:absolute;width:100%;height:10px;background:red}</style>" + body);
        var page = InteractivePage.Create(document, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 }, new InteractionOptions());
        var list = new DisplayList();
        new Painter().Paint(page.Page.Fragments, list, new PaintOptions(800, 600));
        float width = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.FillRect)
            {
                width += list[i].Rect.Width;
            }
        }

        return width;
    }
}

/// <summary>CSS Position 3 §4.3: the used value of an auto margin between two insets is what getComputedStyle reports.</summary>
public class PositionedAutoMarginTests
{
    [Theory]
    [InlineData("horizontal-tb")]
    [InlineData("vertical-lr")]
    public void AutoMarginsReportTheirUsedValue(string mode)
    {
        var document = MutableDocument.Parse("<!DOCTYPE html><div style=position:relative;width:400px;height:400px><div id=t style='position:absolute;inset:100px;margin:auto;width:100px;height:100px;writing-mode:" + mode + "'></div></div>");
        var page = InteractivePage.Create(document, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 }, new InteractionOptions());
        foreach (string side in new[] { "top", "right", "bottom", "left" })
        {
            Assert.Equal("50px", page.GetResolvedValue(document.GetElementById("t"), "margin-" + side));
        }
    }
}
