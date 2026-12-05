using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Classic scrollbars and the scroll container's client box (CSSOM View §6, CSS Overflow 3 §3): <c>clientWidth</c> and <c>clientHeight</c>
/// leave out the bars, and an edited page keeps the gutters a fresh page has. Expected values are those Chrome 156 gave for the same markup
/// (<c>tools/scrollbars/client-sizes.html</c>, bars shown).
/// </summary>
public class ScrollbarGutterTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>html,body{margin:0}*{box-sizing:border-box}body{font:14px Liberation Sans}</style><style>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 400, Scrollbars = ScrollbarMode.Classic };

    private static MutableNode Find(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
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

    private static (MutableDocument Doc, InteractivePage Page) OpenMutable(string css, string body)
    {
        MutableDocument md = MutableDocument.Parse(Head + css + "</style></head><body>" + body + "</body></html>");
        return (md, InteractivePage.Create(md, Options()));
    }

    private static string Describe(InteractivePage p) => p.Page.Boxes.Dump() + "\n--\n" + p.Page.Fragments.Dump();

    // The edited page must equal a fresh one made from the same snapshot, in fragments and in the display list.
    private static void AssertSameAsFresh(InteractivePage p, MutableDocument md, string where)
    {
        p.Flush();
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
        string[] x = Describe(p).Split('\n'), y = Describe(fresh).Split('\n');
        int n = 0;
        while (n < x.Length && n < y.Length && x[n] == y[n])
        {
            n++;
        }

        Assert.True(n == x.Length && n == y.Length, $"{where}: first difference at line {n}\n incremental: {(n < x.Length ? x[n] : "(end)")}\n fresh:       {(n < y.Length ? y[n] : "(end)")}");
        var la = new DisplayList();
        var lb = new DisplayList();
        p.Page.Paint(la);
        fresh.Page.Paint(lb);
        Assert.True(la.Count == lb.Count, where + ": display list length " + la.Count + " vs " + lb.Count);
        for (int k = 0; k < la.Count; k++)
        {
            Assert.True(la[k].Kind == lb[k].Kind && la[k].ContentHash == lb[k].ContentHash && la[k].RootBounds == lb[k].RootBounds, where + ": item " + k + " " + la[k].Kind);
        }
    }


    private const string ClientCss = ".b{position:absolute;left:0;width:150px;height:100px;overflow:auto}.b>div{width:400px;height:500px}" +
        "#v>div{width:100px}#h>div{height:50px}#s{overflow:scroll}#s>div{width:10px;height:10px}#thin{scrollbar-width:thin}#none{scrollbar-width:none}" +
        "#st{scrollbar-gutter:stable}#st>div{width:10px;height:10px}#stb{scrollbar-gutter:stable both-edges}#stb>div{width:10px;height:10px}" +
        "#sty{overflow:hidden;scrollbar-gutter:stable}#sty>div{width:10px;height:10px}#rtl{direction:rtl}#rtl>div{width:100px}" +
        "#bd{border:4px solid #888;padding:3px}#bd>div{width:100px}#fit>div{width:100px;height:50px}#hx{overflow-x:hidden}" +
        "#sx{overflow-x:scroll;overflow-y:hidden}#sx>div{width:10px;height:10px}" +
        ".w{position:absolute;left:300px;width:300px;display:flex;flex-direction:column}" +
        ".l{margin:0;padding:0;list-style:none;display:flex;flex-direction:column;max-height:100px;overflow-y:auto}" +
        ".l li{height:36px}.l button{display:block;width:100%;height:36px;border:0;padding:0}";

    private static string ClientBody()
    {
        var sb = new System.Text.StringBuilder();
        foreach (string id in new[] { "v", "h", "both", "s", "thin", "none", "st", "stb", "sty", "rtl", "bd", "fit", "hx", "sx" })
        {
            sb.Append("<div class=b id=").Append(id).Append("><div></div></div>");
        }

        foreach ((string id, int rows) in new[] { ("l8", 8), ("l2", 2) })
        {
            sb.Append("<div class=w id=w").Append(rows).Append("><ul class=l id=").Append(id).Append('>');
            for (int i = 0; i < rows; i++)
            {
                sb.Append("<li><button>x</button></li>");
            }

            sb.Append("</ul></div>");
        }

        return sb.ToString();
    }

    // The same facts the probe page prints for each box: client, scroll and offset sizes, the border box, the furthest scroll position and the first child's size.
    private static string Facts(InteractivePage p, MutableNode n)
    {
        LayoutQueries q = p.Layout;
        Node e = p.NodeOf(n);
        Rect r = q.GetBoundingClientRect(e);
        int cw = q.ClientWidth(e), ch = q.ClientHeight(e), sw = q.ScrollWidth(e), sh = q.ScrollHeight(e);
        p.ScrollElementTo(e, 1e6, 1e6);
        double sl = q.ScrollLeft(e), st = q.ScrollTop(e);
        p.ScrollElementTo(e, 0, 0);
        Rect fr = q.GetBoundingClientRect(p.NodeOf(n.FirstChild));
        return $"client {cw}x{ch} scroll {sw}x{sh} offset {q.OffsetWidth(e)}x{q.OffsetHeight(e)} rect {r.Width}x{r.Height} maxScroll {sl},{st} child {fr.Width}x{fr.Height}";
    }

    [Theory]
    [InlineData("v", "client 135x100 scroll 135x500 offset 150x100 rect 150x100 maxScroll 0,400 child 100x500")]
    [InlineData("h", "client 150x85 scroll 400x85 offset 150x100 rect 150x100 maxScroll 250,0 child 400x50")]
    [InlineData("both", "client 135x85 scroll 400x500 offset 150x100 rect 150x100 maxScroll 265,415 child 400x500")]
    [InlineData("s", "client 135x85 scroll 135x85 offset 150x100 rect 150x100 maxScroll 0,0 child 10x10")]
    [InlineData("thin", "client 140x90 scroll 400x500 offset 150x100 rect 150x100 maxScroll 260,410 child 400x500")]
    [InlineData("none", "client 150x100 scroll 400x500 offset 150x100 rect 150x100 maxScroll 250,400 child 400x500")]
    [InlineData("st", "client 135x100 scroll 135x100 offset 150x100 rect 150x100 maxScroll 0,0 child 10x10")]
    [InlineData("stb", "client 120x100 scroll 120x100 offset 150x100 rect 150x100 maxScroll 0,0 child 10x10")]
    [InlineData("sty", "client 135x100 scroll 135x100 offset 150x100 rect 150x100 maxScroll 0,0 child 10x10")]
    [InlineData("rtl", "client 135x100 scroll 135x500 offset 150x100 rect 150x100 maxScroll 0,400 child 100x500")]
    [InlineData("bd", "client 127x92 scroll 127x506 offset 150x100 rect 150x100 maxScroll 0,414 child 100x500")]
    [InlineData("fit", "client 150x100 scroll 150x100 offset 150x100 rect 150x100 maxScroll 0,0 child 100x50")]
    [InlineData("hx", "client 135x100 scroll 400x500 offset 150x100 rect 150x100 maxScroll 265,400 child 400x500")]
    [InlineData("sx", "client 150x85 scroll 150x85 offset 150x100 rect 150x100 maxScroll 0,0 child 10x10")]
    [InlineData("l8", "client 285x100 scroll 285x288 offset 300x100 rect 300x100 maxScroll 0,188 child 285x36")]
    [InlineData("l2", "client 300x72 scroll 300x72 offset 300x72 rect 300x72 maxScroll 0,0 child 300x36")]
    public void TheClientBoxOfAScrollContainerLeavesOutItsClassicScrollbars(string id, string chrome)
    {
        (MutableDocument md, InteractivePage p) = OpenMutable(ClientCss, ClientBody());
        Assert.Equal(chrome, Facts(p, Find(md, id)));
    }

    private const string ListCss = "#list{width:200px;height:90px;overflow:auto;background:#eee}.row{height:30px;background:#cde;border-bottom:1px solid #fff}" +
        "#hl{width:200px;height:150px;overflow:auto}#hl .row{white-space:nowrap;width:max-content;min-width:100%}" +
        "#out{display:flex;flex-direction:column;width:300px}#out .pal{margin:0;padding:0;display:flex;flex-direction:column;gap:2px;max-height:100px;overflow-y:auto}" +
        "#out .cmd{display:block;width:100%;height:36px;border:0;padding:0;background:#def}";

    private static MutableNode Row(MutableDocument md, string text, string cls = "row")
    {
        MutableNode r = md.CreateElement("div");
        r.SetAttribute("class", cls);
        r.AppendChild(md.CreateTextNode(text));
        return r;
    }

    private static MutableNode Item(MutableDocument md)
    {
        MutableNode li = md.CreateElement("li");
        MutableNode b = md.CreateElement("button");
        b.SetAttribute("class", "cmd");
        b.AppendChild(md.CreateTextNode("x"));
        li.AppendChild(b);
        return li;
    }

    private static double WidthOfFirstChild(InteractivePage p, MutableNode n) => p.GetBoundingClientRect(n.FirstChild).Width;

    [Fact]
    public void ARowListKeepsItsGutterAsRowsAppearAndDisappearAfterCommits()
    {
        (MutableDocument md, InteractivePage p) = OpenMutable(ListCss, "<div id=list><div class=row>a</div><div class=row>b</div></div>");
        MutableNode list = Find(md, "list");
        Assert.Equal(200, WidthOfFirstChild(p, list));
        AssertSameAsFresh(p, md, "start");
        for (int i = 0; i < 3; i++)
        {
            list.AppendChild(Row(md, "more"));
            AssertSameAsFresh(p, md, "append " + i);
        }

        // Four rows are 120 px in a 90 px box: the bar is there and the rows stop at it (200 - 15).
        Assert.Equal(185, WidthOfFirstChild(p, list));
        Assert.Equal(185, p.Layout.ClientWidth(p.NodeOf(list)));
        list.LastChild.FirstChild.SetData("edited text");
        AssertSameAsFresh(p, md, "text edit");
        list.LastChild.SetAttribute("class", "row sel");
        AssertSameAsFresh(p, md, "class edit");
        Assert.Equal(185, WidthOfFirstChild(p, list));
        list.RemoveChild(list.LastChild);
        list.RemoveChild(list.LastChild);
        AssertSameAsFresh(p, md, "remove two");
        list.RemoveChild(list.LastChild);
        AssertSameAsFresh(p, md, "remove three");
        Assert.Equal(200, WidthOfFirstChild(p, list));
        Assert.Equal(200, p.Layout.ClientWidth(p.NodeOf(list)));
    }

    [Fact]
    public void ARowListWithAWideRowKeepsItsHorizontalBarThroughCommits()
    {
        (MutableDocument md, InteractivePage p) = OpenMutable(ListCss, "<div id=hl><div class=row>a</div><div class=row>b</div></div>");
        MutableNode hl = Find(md, "hl");
        Assert.Equal(150, p.Layout.ClientHeight(p.NodeOf(hl)));
        MutableNode wide = Row(md, "wide");
        wide.SetAttribute("style", "width:400px");
        hl.AppendChild(wide);
        AssertSameAsFresh(p, md, "wide row appended");
        Assert.Equal(135, p.Layout.ClientHeight(p.NodeOf(hl)));
        Assert.Equal(200, p.Layout.ClientWidth(p.NodeOf(hl)));
        hl.AppendChild(Row(md, "c"));
        hl.AppendChild(Row(md, "d"));
        hl.AppendChild(Row(md, "e"));
        AssertSameAsFresh(p, md, "rows until both bars");
        Assert.Equal(185, p.Layout.ClientWidth(p.NodeOf(hl)));
        Assert.Equal(135, p.Layout.ClientHeight(p.NodeOf(hl)));
        hl.RemoveChild(hl.LastChild);
        hl.RemoveChild(hl.LastChild);
        hl.RemoveChild(hl.LastChild);
        AssertSameAsFresh(p, md, "back to the wide row only");
        hl.RemoveChild(wide);
        AssertSameAsFresh(p, md, "wide row removed");
        Assert.Equal(150, p.Layout.ClientHeight(p.NodeOf(hl)));
    }

    [Fact]
    public void AListInsideAFlexColumnKeepsItsRowsOffTheBarFromTheFirstFrameAndAfterCommits()
    {
        // Chrome 156: the rows of the 8-row list are 285 wide in a 300 wide column, the 2-row list's 300.
        (MutableDocument md, InteractivePage p) = OpenMutable(ListCss, "<div id=out><ul class=pal id=pal></ul></div>");
        MutableNode pal = Find(md, "pal");
        pal.AppendChild(Item(md));
        pal.AppendChild(Item(md));
        AssertSameAsFresh(p, md, "two rows");
        Assert.Equal(300, p.Layout.ClientWidth(p.NodeOf(pal)));
        for (int i = 0; i < 6; i++)
        {
            pal.AppendChild(Item(md));
            AssertSameAsFresh(p, md, "row " + (i + 3));
        }

        Assert.Equal(285, p.Layout.ClientWidth(p.NodeOf(pal)));
        Assert.Equal(285, p.GetBoundingClientRect(pal.FirstChild.FirstChild).Width);
        pal.LastChild.FirstChild.FirstChild.SetData("edited");
        AssertSameAsFresh(p, md, "text edit");
        pal.FirstChild.FirstChild.SetAttribute("class", "cmd active");
        AssertSameAsFresh(p, md, "class edit");
        Assert.Equal(285, p.GetBoundingClientRect(pal.FirstChild.FirstChild).Width);
        while (!pal.FirstChild.NextSibling.NextSibling.IsNull)
        {
            pal.RemoveChild(pal.LastChild);
        }

        AssertSameAsFresh(p, md, "back to two rows");
        Assert.Equal(300, p.GetBoundingClientRect(pal.FirstChild.FirstChild).Width);
    }

    [Fact]
    public void AListInsideAFlexColumnHasItsGutterOnTheFirstFrame()
    {
        (MutableDocument md, InteractivePage p) = OpenMutable(ListCss, "<div id=out><ul class=pal id=pal>" + string.Concat(System.Linq.Enumerable.Repeat("<li><button class=cmd>x</button></li>", 8)) + "</ul></div>");
        MutableNode pal = Find(md, "pal");
        Assert.Equal(285, p.Layout.ClientWidth(p.NodeOf(pal)));
        Assert.Equal(285, p.GetBoundingClientRect(pal.FirstChild.FirstChild).Width);
    }

    [Fact]
    public void ASeededRunOfEditsToListsInsideAndOutsideFlexColumnsEqualsAFreshPageEveryStep()
    {
        const string body = "<div id=out><ul class=pal id=pal></ul></div><div id=list></div><div id=hl></div>";
        (MutableDocument md, InteractivePage p) = OpenMutable(ListCss, body);
        MutableNode pal = Find(md, "pal"), list = Find(md, "list"), hl = Find(md, "hl");
        uint seed = 12345;
        uint Next(uint n)
        {
            seed = unchecked((seed * 1664525) + 1013904223);
            return (seed >> 8) % n;
        }

        for (int step = 0; step < 40; step++)
        {
            MutableNode target = Next(3) switch { 0 => pal, 1 => list, _ => hl };
            switch (Next(4))
            {
                case 0 or 1:
                    MutableNode add = target == pal ? Item(md) : Row(md, "row " + step);
                    if (target == hl && Next(3) == 0)
                    {
                        add.SetAttribute("style", "width:400px");
                    }

                    target.AppendChild(add);
                    break;
                case 2:
                    if (!target.LastChild.IsNull)
                    {
                        target.RemoveChild(target.LastChild);
                    }

                    break;
                default:
                    if (!target.FirstChild.IsNull)
                    {
                        MutableNode leaf = target == pal ? target.FirstChild.FirstChild.FirstChild : target.FirstChild.FirstChild;
                        leaf.SetData("edit " + step);
                    }

                    break;
            }

            AssertSameAsFresh(p, md, "step " + step);
        }
    }

    // Cases of a vertical scroll container with 10 (2 for J and K) rows of width:100%: which parent it sits in and how its width comes about.
    // Chrome 156 (tools/scrollbars/flex-item-gutter.html): the bar comes out of the content box, so a list 528 wide has rows 513 wide whatever
    // its parent, a width given in the style includes the bar, and a thin bar takes 10 px.
    private const string CaseCss = "body{margin:0}.case{width:528px;margin:0 0 12px 20px}" +
        ".list{margin:0;padding:0;list-style:none;gap:2px;max-height:120px;overflow-y:auto}" +
        ".cmd{display:block;width:100%;height:36px;border:0;padding:0;background:#dde}";

    private static string CaseBody()
    {
        var sb = new System.Text.StringBuilder();
        void Add(string id, string parent, string list, int rows = 10)
        {
            sb.Append("<div class=case id=c").Append(id).Append(" style=\"").Append(parent).Append("\"><ul class=list id=").Append(id).Append(" style=\"").Append(list).Append("\">");
            for (int i = 0; i < rows; i++)
            {
                sb.Append("<li><button class=cmd>Row ").Append(i).Append("</button></li>");
            }

            sb.Append("</ul></div>");
        }

        const string col = "display:flex;flex-direction:column";
        Add("A", col, "display:flex;flex-direction:column");
        Add("B", "", "display:flex;flex-direction:column");
        Add("C", col, "");
        Add("D", col, "align-self:flex-start;width:528px");
        Add("E", "display:grid", "");
        Add("F", "display:flex", "flex:1");
        Add("G", "", "width:528px");
        Add("H", "", "width:528px;box-sizing:border-box");
        Add("I", "display:flex", "width:300px;flex:none");
        Add("J", col, "overflow-y:scroll", 2);
        Add("K", col, "scrollbar-gutter:stable", 2);
        Add("L", col, "scrollbar-width:thin");
        return sb.ToString();
    }

    private static string ListFacts(InteractivePage p, MutableDocument md, string id)
    {
        MutableNode list = Find(md, id);
        Node e = p.NodeOf(list);
        return $"client {p.Layout.ClientWidth(e)} offset {p.Layout.OffsetWidth(e)} row {p.GetBoundingClientRect(list.FirstChild.FirstChild).Width}";
    }

    [Theory]
    [InlineData("A", "client 513 offset 528 row 513")]
    [InlineData("B", "client 513 offset 528 row 513")]
    [InlineData("C", "client 513 offset 528 row 513")]
    [InlineData("D", "client 513 offset 528 row 513")]
    [InlineData("E", "client 513 offset 528 row 513")]
    [InlineData("F", "client 513 offset 528 row 513")]
    [InlineData("G", "client 513 offset 528 row 513")]
    [InlineData("H", "client 513 offset 528 row 513")]
    [InlineData("I", "client 285 offset 300 row 285")]
    [InlineData("J", "client 513 offset 528 row 513")]
    [InlineData("K", "client 513 offset 528 row 513")]
    [InlineData("L", "client 518 offset 528 row 518")]
    public void AScrollContainerTakesItsBarOutOfItsContentBoxAsABlockChildFlexItemGridItemOrWithAWidth(string id, string chrome)
    {
        (MutableDocument md, InteractivePage p) = OpenMutable(CaseCss, CaseBody());
        Assert.Equal(chrome, ListFacts(p, md, id));
    }

    [Fact]
    public void MakingTheParentAFlexContainerAfterTheFirstFrameKeepsTheGutterAndEqualsAFreshPage()
    {
        (MutableDocument md, InteractivePage p) = OpenMutable(CaseCss, CaseBody());
        Assert.Equal("client 513 offset 528 row 513", ListFacts(p, md, "B"));
        Find(md, "cB").SetStyleProperty("display", "flex");
        Find(md, "cB").SetStyleProperty("flex-direction", "column");
        AssertSameAsFresh(p, md, "B made a flex column");
        Assert.Equal("client 513 offset 528 row 513", ListFacts(p, md, "B"));
        Find(md, "cB").SetStyleProperty("display", "grid");
        AssertSameAsFresh(p, md, "B made a grid");
        Assert.Equal("client 513 offset 528 row 513", ListFacts(p, md, "B"));
        Find(md, "cB").SetStyleProperty("display", "block");
        AssertSameAsFresh(p, md, "B back to block");
        Assert.Equal("client 513 offset 528 row 513", ListFacts(p, md, "B"));
        // Rows leave until no bar is needed, then return, in the stretched flex item of case A.
        MutableNode a = Find(md, "A");
        for (int i = 0; i < 7; i++)
        {
            a.RemoveChild(a.LastChild);
            AssertSameAsFresh(p, md, "A row removed " + i);
        }

        Assert.Equal("client 528 offset 528 row 528", ListFacts(p, md, "A"));
        for (int i = 0; i < 7; i++)
        {
            a.AppendChild(Item(md));
            AssertSameAsFresh(p, md, "A row added " + i);
        }

        Assert.Equal("client 513 offset 528 row 513", ListFacts(p, md, "A"));
    }

    [Fact]
    public void ARootWithStableBothEdgesGutterLeavesBothViewportEdgesFreeAlsoWhenItIsPositioned()
    {
        // CSS Overflow 4 §3: the root's scrollbar-gutter applies to the viewport, so the page starts after the start gutter and ends before the bar.
        foreach (string pos in new[] { "", "position:fixed;top:0;bottom:0;left:0;right:0;" })
        {
            HtmlPage page = HtmlPage.Create(Head + "html{scrollbar-gutter:stable both-edges;" + pos + "}</style></head><body><div id=d style='height:10px'></div></body></html>", Options());
            Assert.True(page.Fragments.TryGetBorderBox(page.Document.GetElementById("d"), out Rect r));
            Assert.Equal(15, r.X, 6);
        }
    }
}
