using OneRender.Image;
using OneRender.Layout;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

// A Tailwind font-serif stack (ui-serif, Georgia, Cambria, ...) is drawn by Chrome on Linux in Liberation Serif, bold and italic included:
// CSS Fonts 4 section 5.2 matches the first family in the list that exists, and ui-serif stands for the default serif.
public class UiSerifStackTests
{
    private static double TextWidth(string css, string text)
    {
        HtmlPage page = HtmlPage.Create("<!DOCTYPE html><style>body{margin:0} span{" + css + "}</style><span>" + text + "</span>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, Scrollbars = ScrollbarMode.Hidden });
        double w = 0;
        for (int i = 0; i < page.Fragments.Count; i++)
        {
            double b = page.Fragments.BorderBoxOf(i).Width;
            if (b > 0 && b < 800)
            {
                w = b;
            }
        }

        return w;
    }

    [Theory]
    [InlineData("font-weight:700", "Timers over scans.")]
    [InlineData("font-style:italic", "on time")]
    [InlineData("font-weight:700;font-style:italic", "on time")]
    public void StackMatchesTheDefaultSerifWidths(string style, string text)
    {
        const string Stack = "font-size:16px;font-family:ui-serif,Georgia,Cambria,'Times New Roman',Times,serif;";
        Assert.Equal(TextWidth("font-size:16px;font-family:serif;" + style, text), TextWidth(Stack + style, text), 6);
    }
}
