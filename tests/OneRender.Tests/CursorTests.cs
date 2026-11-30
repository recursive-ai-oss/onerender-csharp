using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>The used <c>cursor</c> at a point (CSS UI 4 §5.1).</summary>
public class CursorTests
{
    // Each block is 30 px tall and starts at y = 30 * index, so a probe at (5, 30 * index + 15) lands in it.
    private static InteractivePage Rows(string css, params string[] rowAttributes)
    {
        var body = new System.Text.StringBuilder();
        foreach (string a in rowAttributes)
        {
            body.Append("<div ").Append(a).Append(" style='height:30px'></div>");
        }

        return Ix.Page(body.ToString(), 400, 300, css);
    }

    private static CursorInfo Row(InteractivePage p, int index) => p.GetCursor(5, (30 * index) + 15);

    public static TheoryData<int> Keywords()
    {
        var data = new TheoryData<int>();
        for (int i = 1; i < CursorWords.All.Length; i++)
        {
            data.Add(i);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Keywords))]
    public void EveryKeywordIsTheUsedCursor(int index)
    {
        var kind = (CursorKind)index;
        InteractivePage p = Rows("#a{cursor:" + CursorWords.All[index] + "}", "id=a");
        CursorInfo c = Row(p, 0);
        Assert.Equal(kind, c.Kind);
        Assert.Null(c.Url);
        Assert.False(c.HasHotspot);
    }

    [Fact]
    public void TheReproPageDeclarationsAreAccepted()
    {
        InteractivePage p = Ix.Page(
            "<button id=p style='position:absolute;left:0;top:0;width:100px;height:30px'>pointer</button>" +
            "<button id=w class=busy style='position:absolute;left:0;top:40px;width:100px;height:30px'>wait</button>" +
            "<button id=n class=no disabled style='position:absolute;left:0;top:80px;width:100px;height:30px'>no</button>" +
            "<span class=text style='position:absolute;left:0;top:120px'>text</span>",
            400, 300, "button{cursor:pointer}.busy{cursor:wait}.text{cursor:text}.no{cursor:not-allowed}");
        Assert.Equal(CursorKind.PointingHand, p.GetCursor(5, 15).Kind);
        Assert.Equal(CursorKind.Wait, p.GetCursor(5, 55).Kind);
        Assert.Equal(CursorKind.NotAllowed, p.GetCursor(5, 95).Kind);
        Assert.Equal(CursorKind.Text, p.GetCursor(3, 125).Kind);
        Assert.Empty(p.Page.Styled.Diagnostics.Items);
    }

    [Fact]
    public void CursorInheritsAndAChildCanOverrideIt()
    {
        InteractivePage p = Ix.Page(
            "<div id=a style='cursor:help;height:60px'><div id=b style='height:30px'></div><div id=c style='height:30px;cursor:move'></div></div>");
        Assert.Equal(CursorKind.Help, p.GetCursor(5, 15).Kind);
        Assert.Equal(CursorKind.Move, p.GetCursor(5, 45).Kind);
    }

    [Fact]
    public void AutoIsTextOverTextAndDefaultOverAnEmptyBlock()
    {
        InteractivePage p = Ix.Page("<p id=t style='margin:0;height:30px;font:16px sans-serif'>Hello world</p><div style='height:30px'></div>");
        Assert.Equal(CursorKind.Text, p.GetCursor(5, 10).Kind);
        // Inside the paragraph's box but past its text: the block itself, not text.
        Assert.Equal(CursorKind.Default, p.GetCursor(300, 10).Kind);
        Assert.Equal(CursorKind.Default, p.GetCursor(5, 45).Kind);
    }

    [Fact]
    public void PointsOutsideTheViewportOrOverNothingAreDefault()
    {
        InteractivePage p = Rows(string.Empty, "id=a");
        Assert.Equal(CursorKind.Default, p.GetCursor(-5, 10).Kind);
        Assert.Equal(CursorKind.Default, p.GetCursor(5, 5000).Kind);
        Assert.Equal(CursorKind.Default, p.GetCursor(double.NaN, 1).Kind);
        // Inside the viewport below all content: the canvas belongs to the root element.
        Assert.Equal(CursorKind.Default, p.GetCursor(200, 250).Kind);
        InteractivePage q = Ix.Page("<div style='height:30px'></div>", 400, 300, "html{cursor:crosshair}");
        Assert.Equal(CursorKind.Crosshair, q.GetCursor(200, 250).Kind);
    }

    [Fact]
    public void LinksGetPointerFromTheUserAgentSheetAndAnchorsWithoutHrefDoNot()
    {
        InteractivePage p = Ix.Page(
            "<a id=l href='x' style='display:block;height:30px'>link</a><a id=n style='display:block;height:30px'></a>" +
            "<div style='height:30px'><a href='y'>a link in text</a></div>");
        Assert.Equal(CursorKind.PointingHand, p.GetCursor(5, 15).Kind);
        Assert.Equal(CursorKind.Default, p.GetCursor(5, 45).Kind);
        Assert.Equal(CursorKind.PointingHand, p.GetCursor(5, 75).Kind);
    }

    [Fact]
    public void TextControlsAreTextAndButtonsAreTheArrow()
    {
        InteractivePage p = Ix.Page(
            "<input id=i style='position:absolute;left:0;top:0;width:100px;height:30px'>" +
            "<textarea id=t style='position:absolute;left:0;top:40px;width:100px;height:30px'></textarea>" +
            "<input id=d disabled style='position:absolute;left:0;top:80px;width:100px;height:30px'>" +
            "<button id=b style='position:absolute;left:0;top:120px;width:100px;height:30px'>Go</button>" +
            "<input id=c type=checkbox style='position:absolute;left:0;top:160px'>");
        Assert.Equal(CursorKind.Text, p.GetCursor(50, 15).Kind);
        Assert.Equal(CursorKind.Text, p.GetCursor(50, 55).Kind);
        Assert.Equal(CursorKind.Text, p.GetCursor(50, 95).Kind);
        Assert.Equal(CursorKind.Default, p.GetCursor(50, 135).Kind);
        Assert.Equal(CursorKind.Default, p.GetCursor(5, 166).Kind);
    }

    [Fact]
    public void AUrlCursorKeepsItsFirstImageHotspotAndFallbackKeyword()
    {
        InteractivePage p = Rows(
            "#a{cursor:url(a.png) 4 7, url('b.png') 1 1, grab}#b{cursor:url(\"c.png\"), pointer}#c{cursor:url(d.png)  -2.5   3, none}",
            "id=a", "id=b", "id=c");
        CursorInfo a = Row(p, 0);
        Assert.Equal(CursorKind.Grab, a.Kind);
        Assert.Equal("a.png", a.Url);
        Assert.True(a.HasHotspot);
        Assert.Equal(4f, a.HotspotX);
        Assert.Equal(7f, a.HotspotY);
        CursorInfo b = Row(p, 1);
        Assert.Equal(CursorKind.PointingHand, b.Kind);
        Assert.Equal("c.png", b.Url);
        Assert.False(b.HasHotspot);
        CursorInfo c = Row(p, 2);
        Assert.Equal(CursorKind.None, c.Kind);
        Assert.Equal(-2.5f, c.HotspotX);
    }

    [Theory]
    [InlineData("url(a.png)")]
    [InlineData("url(a.png),")]
    [InlineData("pointer,")]
    [InlineData("pointer wait")]
    [InlineData("url(a.png) 1, pointer")]
    [InlineData("url(a.png) 1 2 3, pointer")]
    [InlineData("bogus")]
    [InlineData("10px")]
    [InlineData("pointer, url(a.png)")]
    public void AnInvalidValueIsDroppedAndTheEarlierDeclarationStands(string value)
    {
        InteractivePage p = Rows("#a{cursor:help;cursor:" + value + "}", "id=a");
        Assert.Equal(CursorKind.Help, Row(p, 0).Kind);
        Assert.Empty(p.Page.Styled.Diagnostics.Items);
    }

    [Fact]
    public void HoverChangesTheCursor()
    {
        InteractivePage p = Rows("#a{cursor:default}#a:hover{cursor:grab}", "id=a");
        Assert.Equal(CursorKind.Default, Row(p, 0).Kind);
        p.HandlePointer(Ix.Move(5, 15, 1));
        Assert.Equal(CursorKind.Grab, Row(p, 0).Kind);
        p.HandlePointer(Ix.Move(5, 200, 2));
        Assert.Equal(CursorKind.Default, p.GetCursor(5, 15).Kind);
    }

    [Fact]
    public void AClassChangeOnAMutableDocumentChangesTheCursor()
    {
        MutableDocument md = MutableDocument.Parse(
            Ix.Head.Replace("</style>", ".go{cursor:pointer}.busy{cursor:wait}</style>", StringComparison.Ordinal) +
            "<div id=a style='height:30px'></div></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        Assert.Equal(CursorKind.Default, p.GetCursor(5, 15).Kind);
        MutableNode a = Find(md.Root, "a");
        a.SetAttribute("class", "go");
        Assert.Equal(CursorKind.PointingHand, p.GetCursor(5, 15).Kind);
        a.SetAttribute("class", "busy");
        Assert.Equal(CursorKind.Wait, p.GetCursor(5, 15).Kind);
        a.RemoveAttribute("class");
        Assert.Equal(CursorKind.Default, p.GetCursor(5, 15).Kind);
    }

    private static MutableNode Find(MutableNode root, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return default;
    }

    [Fact]
    public void ReadingTheCursorAllocatesNothing()
    {
        InteractivePage p = Rows("#a{cursor:pointer}#b{cursor:url(x.png) 1 2, wait}", "id=a", "id=b", "id=c");
        CursorKind sink = default;
        void Body()
        {
            sink = p.GetCursor(5, 15).Kind;
            sink = p.GetCursor(5, 45).Kind;
            sink = p.GetCursor(5, 75).Kind;
            sink = p.GetCursor(-1, 75).Kind;
        }

        for (int i = 0; i < 500; i++)
        {
            Body();
        }

        long best = long.MaxValue;
        for (int pass = 0; pass < 3 && best != 0; pass++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++)
            {
                Body();
            }

            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.Equal(0, best);
        Assert.Equal(CursorKind.Default, sink);
    }
}
