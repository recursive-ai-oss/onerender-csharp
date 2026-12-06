using OneRender.Image;
using OneRender.Layout;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

public class SmallCapsTests
{
    private static double WidthOf(string css, string text)
    {
        HtmlPage page = HtmlPage.Create("<!DOCTYPE html><style>body{margin:0} span{" + css + "}</style><span id=s>" + text + "</span>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, Scrollbars = ScrollbarMode.Hidden });
        double min = double.MaxValue;
        for (int i = 0; i < page.Fragments.Count; i++)
        {
            double w = page.Fragments.BorderBoxOf(i).Width;
            if (w > 0)
            {
                min = System.Math.Min(min, w);
            }
        }

        return min;
    }

    // CSS Fonts 4 section 6.5: a font with no small capitals gets them made from smaller capital letters, so lowercase text is narrower than
    // the same text in capitals and wider than nothing; font-synthesis-small-caps: none turns it off.
    [Fact]
    public void LowercaseLettersBecomeSmallerCapitals()
    {
        double capitals = WidthOf("font:20px sans-serif", "WWWW");
        double small = WidthOf("font:20px sans-serif;font-variant:small-caps", "wwww");
        double none = WidthOf("font:20px sans-serif;font-variant:small-caps;font-synthesis-small-caps:none", "wwww");
        Assert.InRange(small, capitals * 0.6, capitals * 0.8);
        Assert.True(none > small);
        Assert.NotEqual(small, none);
    }
}
