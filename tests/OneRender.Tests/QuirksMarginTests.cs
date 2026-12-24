using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// The margin collapsing quirks of a page without a doctype (HTML rendering section), with the positions Chrome 156 gives the same markup.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class QuirksMarginTests
{
    private static InteractivePage Quirks(string body) =>
        InteractivePage.Create(body, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });

    private static Layout.Rect Of(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id));

    [Theory]
    // The first default margin in the body is dropped, through any box that does not separate it from the body's start.
    [InlineData("<p id=a>x</p>", 8)]
    [InlineData("<div><p id=a>x</p></div>", 8)]
    [InlineData("<div></div><h1 id=a>x</h1>", 8)]
    [InlineData("<ul id=a><li>x</ul>", 8)]
    [InlineData("<body style='border:1px solid'><p id=a>x</p>", 9)]
    [InlineData("<div style='margin-top:30px'><p id=a>x</p></div>", 30)]
    [InlineData("<p></p><p id=a>x</p>", 8)]
    [InlineData("<p style='margin-bottom:20px'></p><div id=a>y</div>", 8)]
    [InlineData("<form><input type=hidden></form><div id=a>y</div>", 8)]
    [InlineData("<p id=a style='margin:revert'>x</p>", 8)]
    // Kept: after content, behind a border or a formatting context of its own, when the author gave it, and outside quirks mode.
    [InlineData("t<p id=a>x</p>", 42)]
    [InlineData("<div style='border-top:1px solid'><p id=a>x</p></div>", 25)]
    [InlineData("<div style='overflow:hidden'><p id=a>x</p></div>", 24)]
    [InlineData("<style>p{margin:1em 0}</style><p id=a>x</p>", 16)]
    [InlineData("<div style='margin-bottom:20px'></div><div id=a>y</div>", 20)]
    [InlineData("<p id=a style='display:inline-block'>x</p>", 24)]
    [InlineData("<body style='display:flex'><p id=a>x</p>", 24)]
    [InlineData("<!doctype html><p id=a>x</p>", 16)]
    public void TheStartMarginOfABodyOrCell(string body, double y) => Assert.Equal(y, Of(Quirks(body), "a").Y);

    [Theory]
    // The height of a cell (1px padding around 18px lines).
    [InlineData("<p>x</p>", 20)]
    [InlineData("<p>x</p><p>y</p>", 54)]
    [InlineData("<div><p>x</p></div>", 20)]
    [InlineData("t<p></p>", 20)]
    [InlineData("t<h2></h2>", 20)]
    [InlineData("t<form></form>", 20)]
    [InlineData("t<ul><li>x</ul>", 70)]
    [InlineData("<div style='margin-bottom:5px'><p>x</p></div>", 25)]
    [InlineData("<p style='margin-bottom:9px'>x</p>", 29)]
    public void TheMarginsInACell(string cell, double height) => Assert.Equal(height, Of(Quirks("<table><tr><td id=c>" + cell + "</td></tr></table>"), "c").Height);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void EditsInAQuirksPageEqualAFreshPage(int seed)
    {
        var md = MutableDocument.Parse(
            "<style>.fc{display:flow-root;height:40px}.box{height:50px}.clip{overflow:hidden}.own{margin:12px 0}</style>"
            + "<div id=t0><p id=t1></p></div><p id=t2>beta</p><div class=box id=t3><p id=t4>gamma</p></div><div class=fc id=t5><h2 id=t6>d</h2></div>"
            + "<table><tr><td id=t7><p id=t8>cell</p></td><td><div id=t9></div><ul id=t10><li>x</ul></td></tr></table><form id=t11></form><p>after</p>");
        InteractivePage p = InteractivePage.Create(md, Options());
        var random = new Random(seed);
        string[] texts = ["", "", "a", "alpha", "a much longer run of words that has to wrap onto more lines somewhere in a narrow page of five hundred pixels"];
        string[] classes = ["", "own", "box", "clip", "fc"];
        for (int step = 0; step < 80; step++)
        {
            MutableNode n = Find(md, "t" + random.Next(12));
            if (n.IsNull)
            {
                continue;
            }

            int what = random.Next(10);
            MutableNode text = n.FirstChild;
            if (what < 5 && !text.IsNull && text.Kind == RecursiveAI.OneHtml.NodeKind.Text)
            {
                text.SetData(texts[random.Next(texts.Length)]);
            }
            else if (what < 6)
            {
                n.AppendChild(md.CreateTextNode(texts[random.Next(texts.Length)]));
            }
            else if (what < 7)
            {
                MutableNode made = md.CreateElement("p");
                made.AppendChild(md.CreateTextNode(texts[random.Next(texts.Length)]));
                n.InsertBefore(made, n.FirstChild);
            }
            else if (what < 8 && !n.FirstChild.IsNull)
            {
                n.RemoveChild(n.FirstChild);
            }
            else
            {
                n.SetAttribute("class", classes[random.Next(classes.Length)]);
            }

            AssertSameAsFresh(p, md, "seed " + seed + " step " + step);
        }
    }

    [Fact]
    public void AHoverChangeOnADefaultMarginInAQuirksPageAllocatesNothing()
    {
        InteractivePage p = Quirks("<style>p:hover,h2:hover{padding-left:4px;background:#def}</style><p id=a>one</p><table><tr><td><h2 id=b>two</h2></td></tr></table>");
        Layout.Rect a = Of(p, "a"), b = Of(p, "b");
        double time = 0;
        Allocation.AssertZero(() =>
        {
            p.HandlePointer(Ix.Move(a.X + 2, a.Y + 2, time += 1));
            p.HandlePointer(Ix.Move(b.X + 2, b.Y + 2, time += 1));
        }, "hover changes on a quirks page", warmup: 300, iterations: 100);
    }
}
