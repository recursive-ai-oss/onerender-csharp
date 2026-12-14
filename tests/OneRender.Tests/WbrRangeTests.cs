using OneRender.Image;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>A <c>wbr</c> element's word break opportunity is a zero width space that no text holds: its fragment's text range still lies inside the text of its box.</summary>
public class WbrRangeTests
{
    [Theory]
    [InlineData("<p><wbr>></p>", 175)]
    [InlineData("<p>ab<wbr>cd</p>", 300)]
    [InlineData("<p>W<br><wbr>></p>", 300)]
    [InlineData("<p><br><wbr><wbr>x</p>", 300)]
    [InlineData("<p>abcdefgh<wbr>ijkl<wbr><wbr>mn</p>", 60)]
    [InlineData("<p style=\"position:relative\">a<span style=\"position:absolute\"></span>\0\0<wbr>>r<wbr>x</p><style>p{word-break:break-all}</style>", 80)]
    public void EveryTextFragmentRangeLiesInsideItsText(string body, int width)
    {
        var page = HtmlPage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px Liberation Sans}p{margin:0}</style></head><body>" + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = width, ViewportHeight = 200 });
        int texts = 0;
        var stack = new Stack<Fragment>();
        stack.Push(page.Fragments.Root);
        while (stack.Count > 0)
        {
            Fragment f = stack.Pop();
            if (f.Kind == FragmentKind.Text)
            {
                texts++;
                Assert.True(f.TextStart >= 0 && f.TextLength >= 0 && f.TextStart + f.TextLength <= f.Box.Text.Length, f.TextStart + "+" + f.TextLength + " of " + f.Box.Text.Length);
            }

            for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }

        Assert.True(texts > 0);
    }
}
