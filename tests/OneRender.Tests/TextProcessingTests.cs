using System.Text;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Tests.Support;
using OneRender.TestSupport;
using OneRender.Style;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Text processing that CJK and extended text properties depend on: segment break transformation (CSS Text 3 section 4.1.2), the
/// hanging ideographic space (CSS Text 4 section 4.1.3).
/// </summary>
public class TextProcessingTests
{
    private const string Base = "body{margin:0;font:16px/20px 'Liberation Sans'}div{margin:0}";

    private static (Pipeline P, FragmentTree F) Run(string body, string css = "", double width = 800)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>" + Base + css + "</style></head><body>" + body + "</body></html>";
        Pipeline p = Pipeline.FromHtml(html, width, 600);
        var f = new FragmentTree(p.Boxes);
        new BlockLayoutEngine().Layout(p.Boxes, new LayoutInput(width, double.NaN, FontProviders.ForCurrentThread()), f);
        return (p, f);
    }

    private static double WidthOf(string id, string body, string css = "")
    {
        (Pipeline p, FragmentTree f) = Run(body, css);
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById(id), out Rect r));
        return r.Width;
    }

    private static double Shrink(string text, string style = "") =>
        WidthOf("m", "<div id=m style='float:left;" + style + "'>" + text + "</div>");

    [Fact]
    public void ASegmentBreakBetweenWideCharactersIsRemoved()
    {
        // CSS Text 3 section 4.1.2: no space where both neighbours are East Asian wide.
        Assert.Equal(Shrink("\u4E00\u4E9B\u4E2D\u6587"), Shrink("\u4E00\u4E9B\n\u4E2D\u6587"), 3);
        Assert.Equal(Shrink("\u4E00\u4E9B\u4E2D\u6587"), Shrink("\u4E00\u4E9B \n \u4E2D\u6587"), 3);
    }

    [Fact]
    public void ASegmentBreakNextToLatinOrHangulStaysASpace()
    {
        Assert.True(Shrink("\u4E00\u4E9B\nab") > Shrink("\u4E00\u4E9Bab") + 1);
        Assert.True(Shrink("\u4E00\u4E9B\n\uC5B8\uBB38") > Shrink("\u4E00\u4E9B\uC5B8\uBB38") + 1);
    }

    [Fact]
    public void ASegmentBreakNextToAZeroWidthSpaceIsRemoved()
    {
        Assert.Equal(Shrink("ab\u200Bcd"), Shrink("ab\u200B\ncd"), 3);
    }

    [Fact]
    public void AVariationSelectorDoesNotStopSegmentBreakRemoval()
    {
        Assert.Equal(Shrink("\u793E\uFE00\u798F"), Shrink("\u793E\uFE00\n\u798F"), 3);
    }

    [Fact]
    public void AnUnpairedSurrogateAfterASegmentBreakLaysOutWithoutThrowing()
    {
        // A lone high surrogate is a character of its own, not the start of a pair.
        foreach (string tail in new[] { "\uD800a", "\uD800", "\uD800\uD800", "\uDC00a" })
        {
            Assert.True(Shrink("\u4E00\n" + tail) > 0);
            Assert.True(Shrink("\uD800\n\u4E00" + tail) > 0);
        }
    }

    [Fact]
    public void AnIdeographicSpaceHangsAtTheEndOfAWrappedLine()
    {
        // Two characters and an ideographic space in a box 2.5 characters wide: the space hangs, the next character wraps.
        (Pipeline p, FragmentTree f) = Run("<div id=a>\u4E00\u4E00<span id=s>\u3000</span>\u4E00\u4E00</div>", "#a{width:40px}");
        Box a = p.Boxes.PrincipalBox(p.Styled.FindBySource(p.Document.GetElementById("a").Index));
        int lines = 0;
        for (Fragment c = f.FragmentOf(a).FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == FragmentKind.Line)
            {
                lines++;
            }
        }

        Assert.Equal(2, lines);
    }
}
