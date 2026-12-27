using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// The sizing rules of a page without a doctype (Quirks Mode Standard), with the figures Chrome 156 gives the same markup in a
/// viewport of 800 by 400.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class QuirksSizingTests
{
    private static InteractivePage Page(string body) =>
        InteractivePage.Create((body.StartsWith("<!doctype html>", StringComparison.Ordinal) ? "<!doctype html>" : string.Empty)
            + "<style>body{font:14px/20px 'Liberation Sans'}</style>" + body.Replace("<!doctype html>", string.Empty, StringComparison.Ordinal),
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 400, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });

    private static Layout.Rect Of(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id));

    [Theory]
    // Sections 3.6 and 3.7: the root and the body fill the viewport, less their margins (collapsed ones included).
    [InlineData("<body id=a>", 8, 384)]
    [InlineData("<style>body{margin:20px 8px 30px}</style><body id=a>", 20, 350)]
    [InlineData("<body id=a><div style='margin:30px 0 40px'>x</div>", 30, 330)]
    [InlineData("<style>html{margin:5px;padding:7px;border:3px solid}body{margin:11px 0;padding:2px;border:1px solid}</style><body id=a>", 26, 348)]
    [InlineData("<style>html{height:100px}</style><body id=a>", 8, 84)]
    [InlineData("<style>body{max-height:100px}</style><body id=a>", 8, 100)]
    [InlineData("<style>body{display:flex}</style><body id=a>x", 8, 384)]
    [InlineData("<style>body{position:absolute}</style><body id=a>x", 8, 20)]
    [InlineData("<!doctype html><body id=a>x", 8, 20)]
    // Percentage heights resolve against what the root and body leave.
    [InlineData("<div id=a style='height:50%'></div>", 8, 192)]
    // Section 3.13: the height of a cell is that of its border box, and its max-height counts for nothing.
    [InlineData("<table><tr><td id=a style='height:100px;padding:10px;border:5px solid'>x</td></tr></table>", 10, 100)]
    [InlineData("<table><tr><td id=a style='height:100px;max-height:30px'>x</td></tr></table>", 10, 100)]
    // Section 3.10: a table without rows or a caption is as high as its borders.
    [InlineData("<table id=a style='height:50px;border:3px solid;width:30px'></table>", 8, 6)]
    [InlineData("<!doctype html><table id=a style='height:50px;border:3px solid;width:30px'></table>", 8, 50)]
    // Section 3.3: an inline box with no text and nothing at its sides adds nothing to the line.
    [InlineData("<div id=a><span style='font-size:40px'> </span>x</div>", 8, 20)]
    // HTML rendering section: text fields are sized by their border boxes.
    [InlineData("<input id=a style='height:30px;padding:5px;border:3px solid;vertical-align:top'>", 8, 30)]
    // CSS Values 4 appendix C: a unitless length.
    [InlineData("<div id=a style='height:50'></div>", 8, 50)]
    [InlineData("<!doctype html><div id=a style='height:50'></div>", 8, 0)]
    public void TopAndHeight(string body, double y, double height)
    {
        Layout.Rect r = Of(Page(body), "a");
        Assert.Equal((y, height), (r.Y, r.Height));
    }

    [Fact]
    public void CenteredContentIsCentredInTheViewport()
    {
        InteractivePage p = Page("<style>body{display:flex;align-items:center}</style><div id=a>x</div>");
        Assert.Equal(190, Of(p, "a").Y);
    }

    [Theory]
    [InlineData("")]
    [InlineData("body{margin:20px 8px}")]
    [InlineData("body{display:flex;align-items:center}")]
    [InlineData("body{display:flex;flex-direction:column}html{height:300px}")]
    public void EditsOnAFilledPageEqualAFreshPage(string css)
    {
        var md = MutableDocument.Parse(
            "<style>.fc{display:flow-root;height:40px}.big{height:500px}.pc{height:50%}.own{margin:12px 0}" + css + "</style>"
            + "<div id=t0><p id=t1>a</p></div><div id=t2></div><table><tr><td id=t3>cell</td></tr></table><div id=t4>b</div>");
        InteractivePage p = InteractivePage.Create(md, Options());
        var random = new Random(css.Length + 1);
        string[] classes = ["", "own", "big", "pc", "fc"];
        for (int step = 0; step < 60; step++)
        {
            MutableNode n = Find(md, "t" + random.Next(5));
            if (n.IsNull)
            {
                continue;
            }

            if (random.Next(3) == 0 && !n.FirstChild.IsNull)
            {
                n.RemoveChild(n.FirstChild);
            }
            else if (random.Next(3) == 0)
            {
                n.AppendChild(md.CreateTextNode("more words"));
            }
            else
            {
                n.SetAttribute("class", classes[random.Next(classes.Length)]);
            }

            AssertSameAsFresh(p, md, "step " + step);
        }
    }

    [Theory]
    // HTML rendering section: an empty fieldset keeps its margin, which does not collapse through it.
    [InlineData("<fieldset style='margin-bottom:20px;border:0;padding:0'></fieldset><div id=a>y</div>", 28)]
    [InlineData("<!doctype html><fieldset style='margin-bottom:20px;border:0;padding:0'></fieldset><div id=a>y</div>", 28)]
    // Flexbox section 8.5: an inline-block takes the baseline of the item its flex row aligns on the last baseline.
    [InlineData("<!doctype html><style>p{margin:0}</style><span id=a>x</span><div style='display:inline-block'><div style='display:flex'><div>a</div><div style='align-self:last baseline'><p>p</p><p>q</p></div></div></div>", 30)]
    public void FieldsetsAndBaselines(string body, double y) => Assert.Equal(y, Of(Page(body), "a").Y);
}
