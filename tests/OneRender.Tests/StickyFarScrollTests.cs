using System;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Positioned Layout 3 section 3.4: a sticky box keeps painting at any scroll offset of its scroller, however far from its place in the flow.</summary>
public class StickyFarScrollTests
{
    private const string Html = "<!DOCTYPE html><html><head><style>body{margin:0}div{box-sizing:border-box}</style></head><body>"
        + "<div id=s style='overflow:auto;width:200px;height:300px'><div style='position:sticky;top:0;height:40px;background:#ff0000'></div>"
        + "<div style='height:20000px;background:#0000ff'></div></div></body></html>";

    private static HtmlPage Page() =>
        HtmlPage.Create(Html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 400, Scrollbars = ScrollbarMode.Hidden });

    private static bool HasRed(DisplayList list, out RectF bounds)
    {
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && it.Paint.Color.R > 0.9f && it.Paint.Color.G < 0.1f && it.Paint.Color.B < 0.1f)
            {
                bounds = it.RootBounds;
                return true;
            }
        }

        bounds = default;
        return false;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(480)]
    [InlineData(2000)]
    [InlineData(9000)]
    [InlineData(19700)]
    public void TheHeaderPaintsAtTheScrollOffset(double top)
    {
        HtmlPage page = Page();
        var s = page.Boxes.PrincipalBox(page.Styled.FindBySource(page.Document.GetElementById("s").Index));
        page.Scroll.SetOffset(s, 0, top);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        painter.Paint(page.Fragments, retained, new PaintOptions(300, 400) { Scroll = page.Scroll });
        Assert.True(HasRed(retained.Current, out RectF b), "full paint lost the sticky header");
        Assert.Equal(0, b.Y, 0.5);
        Assert.Equal(40, b.Height, 0.5);

        // And the in-place patch from another offset ends in the same place.
        page.Scroll.SetOffset(s, 0, 0);
        painter.Paint(page.Fragments, retained, new PaintOptions(300, 400) { Scroll = page.Scroll });
        page.Scroll.SetOffset(s, 0, top);
        painter.PatchScroll(retained);
        Assert.True(HasRed(retained.Current, out b), "patched list lost the sticky header");
        Assert.Equal(0, b.Y, 0.5);
        Assert.Equal(40, b.Height, 0.5);
    }
}
