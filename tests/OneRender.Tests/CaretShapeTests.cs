using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS UI 4 section 5.2: caret-shape and caret-animation, and the caret of a selection that was put into an editing host.</summary>
public class CaretShapeTests
{
    private static (InteractivePage Page, MutableNode Editor) Make(string style)
    {
        MutableDocument md = MutableDocument.Parse(
            "<!DOCTYPE html><body style='margin:0'><div id=ed contenteditable style='font:20px/1 Liberation Mono;width:200px;caret-color:#f00;" + style + "'>abc</div>");
        var page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 100 });
        return (page, md.Root.LastChild.LastChild.LastChild);
    }

    private static List<(Layout.Rect Box, float Alpha, int Index)> Red(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        var found = new List<(Layout.Rect, float, int)>();
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && it.Paint.Color.R > 0.9f && it.Paint.Color.G < 0.1f)
            {
                RectF b = it.RootBounds;
                found.Add((new Layout.Rect(b.X, b.Y, b.Width, b.Height), it.Paint.Color.A, i));
            }
        }

        return found;
    }

    // The caret after the first character: Liberation Mono at 20 px advances 12 px and its content area is 22.7 px high.
    [Theory]
    [InlineData("", 12, 1, 22.7)]
    [InlineData("caret-shape:bar", 12, 1, 22.7)]
    [InlineData("caret-shape:block", 12, 12, 22.7)]
    [InlineData("caret-shape:underscore", 12, 12, 1)]
    public void TheShapeSetsTheRectangle(string style, double x, double width, double height)
    {
        (InteractivePage p, MutableNode ed) = Make(style);
        p.CollapseSelection(ed.FirstChild, 1);
        var caret = Assert.Single(Red(p));
        Assert.Equal(x, caret.Box.X, 1.0);
        Assert.Equal(width, caret.Box.Width, 1.0);
        Assert.Equal(height, caret.Box.Height, 1.0);
    }

    [Fact]
    public void ABlockAtTheEndOfTheTextIsOneZeroWide()
    {
        (InteractivePage p, MutableNode ed) = Make("caret-shape:block");
        p.CollapseSelection(ed.FirstChild, 3);
        Assert.Equal(12, Assert.Single(Red(p)).Box.Width, 1.0);
    }

    [Fact]
    public void ACaretThatDoesNotBlinkStaysOn()
    {
        (InteractivePage p, MutableNode ed) = Make("caret-animation:manual");
        p.CollapseSelection(ed.FirstChild, 1);
        p.Advance(600);
        Assert.Single(Red(p));
    }

    [Theory]
    [InlineData("vertical-rl")]
    [InlineData("vertical-lr")]
    [InlineData("sideways-lr")]
    public void InAVerticalLineTheBlockLiesAcrossTheColumn(string mode)
    {
        (InteractivePage p, MutableNode ed) = Make("caret-shape:block;height:100px;writing-mode:" + mode);
        p.CollapseSelection(ed.FirstChild, 1);
        var caret = Assert.Single(Red(p));
        Assert.Equal(22.7, caret.Box.Width, 1.0);
        Assert.Equal(12, caret.Box.Height, 1.0);
        Assert.Equal(mode == "sideways-lr" ? 100 - 24 : 12, caret.Box.Y, 1.0);
    }

    [Theory]
    [InlineData("<img style='width:40px;height:20px'>")]
    [InlineData("<svg width=40 height=20></svg>")]
    public void ABlockBeforeAnAtomicInlineIsOneZeroWide(string atom)
    {
        MutableDocument md = MutableDocument.Parse(
            "<!DOCTYPE html><body style='margin:0'><div id=ed contenteditable style='font:20px/1 Liberation Mono;caret-color:#f00;caret-shape:block'>a" + atom + "</div>");
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 100 });
        p.CollapseSelection(md.Root.LastChild.LastChild.LastChild, 1);
        var caret = Assert.Single(Red(p));
        Assert.Equal(12, caret.Box.X, 1.0);
        Assert.Equal(12, caret.Box.Width, 1.0);
    }

    [Fact]
    public void ASelectionPutInWithoutFocusShowsItsCaretUntilTheFocusMoves()
    {
        (InteractivePage p, MutableNode ed) = Make("");
        p.CollapseSelection(ed.FirstChild, 1);
        Assert.Single(Red(p));
        p.Focus(ed, FocusReason.Script);
        p.Focus(default(MutableNode), FocusReason.Script);
        Assert.Empty(Red(p));
    }
}
