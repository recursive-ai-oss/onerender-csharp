using OneRender.Image;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>A soft hyphen that opens a text node: the hyphen drawn at the break belongs to that node, so its text range lies inside that node's text.</summary>
public class SoftHyphenRangeTests
{
    [Fact]
    public void AHyphenBeforeASoftHyphenInTheNextTextNodeKeepsItsRangeInsideThatText()
    {
        // "xxxxxxxxxxxx" is longer than the text of the second node, so the offset of its last character is not a valid offset in the second node.
        var page = HtmlPage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px Liberation Sans}p{width:110px;margin:0}</style></head>" +
            "<body><p>xxxxxxxxxxxx<i>&shy;yyyyyyyy</i></p></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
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

        Assert.True(texts >= 3, "the word breaks at the soft hyphen, so the paragraph has the two text runs and a hyphen");
    }
}
