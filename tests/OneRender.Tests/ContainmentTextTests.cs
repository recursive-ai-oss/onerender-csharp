using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>Layout rules that need real text: containment and inline boxes, a right-to-left scroll container's extent, and the alt-text box of a broken image.</summary>
public class ContainmentTextTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Liberation Sans}</style></head><body>";

    private static InteractivePage Open(string body, string css = "") =>
        InteractivePage.Create(Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 400, Scrollbars = ScrollbarMode.Hidden });

    private static Rect Box(InteractivePage p, string id)
    {
        Assert.True(p.Page.Fragments.TryGetBorderBox(p.Page.Document.GetElementById(id), out Rect r));
        return r;
    }

    [Fact]
    public void LayoutContainmentAndNonAtomicInlinesAreNotContainingBlocks()
    {
        // CSS Containment 2 §3.2, §3.3: layout and paint containment do not apply to a non-atomic inline, so it neither contains absolute boxes
        // nor forms a formatting context.
        InteractivePage p = Open("<div style='position:relative;width:100px;height:100px'><span style='contain:paint'><div id=b style='position:absolute;right:0;bottom:0;width:10px;height:10px'></div>x</span></div>");
        Assert.Equal(90, Box(p, "b").X, 6);
        Assert.Equal(90, Box(p, "b").Y, 6);
        // An inline-block with the same containment does contain it.
        p = Open("<div style='position:relative;width:100px;height:100px'><span style='contain:paint;display:inline-block;width:30px;height:30px'><div id=b style='position:absolute;right:0;bottom:0;width:10px;height:10px'></div></span></div>");
        Assert.Equal(20, Box(p, "b").X, 6);
        Assert.Equal(20, Box(p, "b").Y, 6);
    }

    [Fact]
    public void ALayoutContainmentInlineBlockSitsOnItsBottomMarginEdgeAndASizeContainedOneKeepsTheBaselineOfItsContent()
    {
        // CSS Containment 2 §3.2: no baseline of its own; the box sits on its bottom margin edge. Two boxes on one line: the 30 px tall layout box
        // (a 10 px block and a text line) and a box whose text line has its baseline 15 px below its top.
        InteractivePage p = Open("<div style='width:300px'><div id=a style='contain:layout;display:inline-block'><div style='height:10px'></div>base</div><div id=b style='display:inline-block;height:20px'>text</div></div>");
        Rect a = Box(p, "a"), b = Box(p, "b");
        Assert.Equal(30, a.Height, 6);
        // The line's baseline is a's bottom edge (30); b's text baseline is 15 below its top.
        Assert.Equal(a.Bottom - 15, b.Y, 1);
    }

    [Fact]
    public void ARightToLeftScrollContainerReachesTheStartMarginEdgeOfAnOverflowingBox()
    {
        InteractivePage p = Open("<div id=s dir=rtl style='width:100px;height:60px;overflow:auto'><div style='width:300px;height:30px;margin:5px'></div></div>");
        // The 300 px box ends 5 px (its right margin) inside the container's content edge; its left margin edge is at -205 from the right edge of the 100 px box.
        Assert.Equal(310, p.Layout.ScrollWidth(p.Page.Document.GetElementById("s")));
    }

    [Fact]
    public void ABrokenImageWithAltTextIsAnInlineBlockBoxThatIgnoresWidthAndHeightAttributes()
    {
        // HTML §15.4.1: the alt text box is sized by its text (and the 16 px icon), whatever the width and height attributes say.
        InteractivePage p = Open("<div style='width:300px'><img id=a src=missing.png alt='broken'><br><img id=b src=missing.png alt='broken sized' width=100 height=40><br><img id=c src=missing.png alt='inline block' style='display:inline-block;width:60px'></div>");
        Assert.Equal(20, Box(p, "a").Height, 6);
        Assert.Equal(20, Box(p, "b").Height, 6);
        Assert.Equal(40, Box(p, "c").Height, 6);
        Assert.Equal(60, Box(p, "c").Width, 6);
    }

    [Fact]
    public void ALayoutContainedButtonAlignsLikeAPlainOne()
    {
        // CSS Containment 2 §3.2 does not change how a form control is aligned: an empty button and a contained one share a baseline.
        InteractivePage p = Open("<div style='width:300px'><button id=a style='border:5px solid;padding:10px;width:20px;height:20px'></button> <button id=b style='contain:layout;border:5px solid;padding:10px;width:20px;height:20px'></button></div>");
        Assert.Equal(Box(p, "a").Y, Box(p, "b").Y, 6);
    }
}
