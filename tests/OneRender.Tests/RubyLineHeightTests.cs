using OneRender.Image;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tests.Support;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

// Over annotations and the height of the line they sit on (CSS Ruby 1 section 3.6), as measured in Chrome 156 with Liberation Sans 16px.
public class RubyLineHeightTests
{
    private const string Style = "body{margin:0;font:16px Liberation Sans}div{margin:30px 0}rt{font-size:50%;line-height:normal}";

    private static double HeightOf(string body, string id)
    {
        Pipeline p = Pipeline.FromHtml("<!DOCTYPE html><html><head><meta charset=utf-8><style>" + Style + "</style></head><body>" + body + "</body></html>", 800, 600);
        var f = new FragmentTree(p.Boxes);
        new BlockLayoutEngine().Layout(p.Boxes, new LayoutInput(800, double.NaN, FontProviders.ForCurrentThread()), f);
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById(id), out Rect r));
        return r.Height;
    }

    [Fact]
    public void TheFirstLineOfABlockWithATopMarginLetsTheAnnotationOverflow()
    {
        Assert.Equal(18, HeightOf("<div id=a><ruby>base<rt>rt</rt></ruby></div>", "a"));
        Assert.Equal(36, HeightOf("<div id=a><ruby>base<rt>rt</rt></ruby><br>line two</div>", "a"));
    }

    [Fact]
    public void ALaterLineGrowsByWhatThePreviousLineDoesNotLeave()
    {
        Assert.Equal(43, HeightOf("<div id=a>line one<br><ruby>base<rt>rt</rt></ruby></div>", "a"));
    }

    [Fact]
    public void AFirstLineInsideATopBorderGrowsByTheAnnotation()
    {
        Assert.True(HeightOf("<div id=a style='border-top:1px solid;line-height:1'><ruby>base<rt>rt</rt></ruby></div>", "a") > 24);
    }
}
