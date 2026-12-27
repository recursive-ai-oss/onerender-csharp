using System.IO;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A <c>white-space: nowrap</c> flex item beside a growing control keeps its text on one line and takes its max-content width, however the
/// control is sized (CSS Flexbox 4.5 automatic minimum size; CSS Text 3 white-space). <c>testdata/flex-nowrap/rows.html</c> holds ten rows of
/// that shape, and <c>rows-chrome.png</c> is Chrome's capture of the same page at 340x520: the rows, the spans and the container edges stand
/// where they stand here.
/// </summary>
public class FlexNowrapItemTests
{
    private static List<MutableNode> Spans(MutableNode n, List<MutableNode>? into = null)
    {
        into ??= [];
        if (n.Kind == NodeKind.Element && n.LocalName == "span")
        {
            into.Add(n);
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            Spans(c, into);
        }

        return into;
    }

    [Fact]
    public void NowrapItemKeepsItsLineBesideAnyControl()
    {
        string html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "flex-nowrap", "rows.html"))
            + "<div style='position:absolute;left:0;top:0'><span id=ref style='white-space:nowrap;font-size:14px'>0 / 8</span></div>";
        MutableDocument doc = MutableDocument.Parse(html);
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 340, ViewportHeight = 520 });
        List<MutableNode> spans = Spans(doc.Root);
        MutableNode reference = spans[^1];
        spans.RemoveAt(spans.Count - 1);
        Assert.Equal(10, spans.Count);
        double width = page.GetBoundingClientRect(reference).Width;
        for (int i = 0; i < spans.Count; i++)
        {
            Rect r = page.GetBoundingClientRect(spans[i]);
            // One 14px line at line-height 1.5, as wide as the text is.
            Assert.True(Math.Abs(r.Height - 21) < 0.01, $"row {i}: {r.Width}x{r.Height}");
            Assert.True(Math.Abs(r.Width - width) < 0.01, $"row {i}: width {r.Width}, text {width}");
            if (i < 8)
            {
                // In a 300px row (10px page padding, 1px border) the span ends at the row's content edge.
                Assert.True(Math.Abs(r.X + r.Width - 311) < 0.01, $"row {i}: right edge {r.X + r.Width}");
            }
        }
    }
}
