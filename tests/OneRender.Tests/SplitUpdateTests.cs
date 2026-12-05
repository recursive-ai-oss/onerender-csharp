using OneRender.Image;
using OneRender.Layout;
using System.Globalization;
using System.Text;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>The split update of a live page, layout and point queries on a mutable document, and focus options.</summary>
public class SplitUpdateTests
{
    private static LivePageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300 };

    private static (LivePage Page, StyledNode A, StyledNode B) Live(string aHeight = "40px", string bWidth = "100px")
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", new StyleDeclaration().Set("width", "300px").Set("height", "300px"));
        StyledNode a = tree.AddElement(root, "div", new StyleDeclaration().Set("display", "block").Set("height", aHeight).Set("background-color", "red"));
        StyledNode b = tree.AddElement(root, "div", new StyleDeclaration().Set("display", "block").Set("height", "20px").Set("width", bWidth).Set("background-color", "blue"));
        return (new LivePage(tree, Options()), a, b);
    }

    private static string Sig(LivePage p)
    {
        DisplayList l = p.Display.Current;
        var sb = new StringBuilder();
        for (int i = 0; i < l.Count; i++)
        {
            DisplayItem it = l[i];
            RectF r = it.RootBounds;
            sb.Append(it.Kind).Append(' ').Append(it.Id.Value.ToString(CultureInfo.InvariantCulture)).Append(' ')
                .Append(r.X.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(r.Y.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(r.Width.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(r.Height.ToString("R", CultureInfo.InvariantCulture)).Append(' ')
                .Append(it.ContentHash.ToString("x", CultureInfo.InvariantCulture)).Append('\n');
        }

        return sb.ToString();
    }

    [Fact]
    public void FlushLayoutLeavesTheDisplayListAndPaintCatchesUp()
    {
        (LivePage p, StyledNode a, _) = Live();
        string before = Sig(p);
        p.Styled.SetProperty(a, "height", "90px");
        FlushResult layout = p.FlushLayout();
        Assert.NotEqual(0, (int)(layout.Work & FlushWork.Relaid));
        Assert.False(layout.Repainted);
        Assert.True(p.NeedsPaint);
        Assert.Equal(before, Sig(p));
        Assert.Equal(90, p.Fragments.FragmentOf(p.Boxes.PrincipalBox(a)).BorderBox.Height);

        FlushResult painted = p.Paint();
        Assert.True(painted.Repainted);
        Assert.False(p.NeedsPaint);
        Assert.Equal(Sig(Live("90px").Page), Sig(p));
        Assert.Equal(FlushWork.None, p.Paint().Work);
    }

    [Fact]
    public void LayoutDirtiedAgainBetweenTheCallsConverges()
    {
        (LivePage p, StyledNode a, StyledNode b) = Live();
        p.Styled.SetProperty(a, "height", "70px");
        p.FlushLayout();
        // An observer callback edits again before the paint.
        p.Styled.SetProperty(b, "width", "160px");
        Assert.True(p.NeedsFlush);
        p.Paint();
        Assert.False(p.NeedsFlush);
        Assert.False(p.NeedsPaint);
        Assert.Equal(Sig(Live("70px", "160px").Page), Sig(p));
    }

    [Fact]
    public void TwoLayoutsBeforeOnePaintEqualAFreshPage()
    {
        (LivePage p, StyledNode a, StyledNode b) = Live();
        p.Styled.SetProperty(a, "height", "70px");
        p.FlushLayout();
        p.Styled.SetProperty(b, "width", "210px");
        p.FlushLayout();
        p.Paint();
        Assert.Equal(Sig(Live("70px", "210px").Page), Sig(p));
    }

    [Fact]
    public void FlushIsTheSplitUpdateInOneCall()
    {
        (LivePage one, StyledNode a1, _) = Live();
        (LivePage two, StyledNode a2, _) = Live();
        one.Styled.SetProperty(a1, "height", "55px");
        two.Styled.SetProperty(a2, "height", "55px");
        FlushResult f = one.Flush();
        two.FlushLayout();
        two.Paint();
        Assert.True(f.Repainted);
        Assert.Equal(Sig(one), Sig(two));
        Assert.Equal(one.Generation, two.Generation);
        Assert.Equal(FlushWork.None, one.Flush().Work);
    }

    [Fact]
    public void ASteadyStateSplitFrameAllocatesNothing()
    {
        (LivePage p, _, _) = Live();
        Allocation.AssertZero(() =>
        {
            p.FlushLayout();
            p.Paint();
        }, "an idle split frame", warmup: 4, iterations: 50);
    }

    // ------------------------------------------------------------------ mutable document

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

    private static HtmlPageOptions PageOptions() => new(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 };

    private const string Doc = "<!DOCTYPE html><html><head><style>html,body{margin:0}#a{height:30px;background:#ccc}#a:focus-visible{height:77px}" +
        "#low{margin-top:600px;height:20px}.l{position:absolute;left:0;top:0;width:100px;height:100px}</style></head><body>" +
        "<div id=a tabindex=0>a</div><div id=b style='height:10px'>b</div><div id=low tabindex=0>low</div>" +
        "<div id=p1 class=l style='z-index:1'></div><div id=p2 class=l style='z-index:2'></div></body></html>";

    [Fact]
    public void MutableNodeQueriesSeeAnUncommittedEdit()
    {
        var md = MutableDocument.Parse(Doc);
        InteractivePage p = InteractivePage.Create(md, PageOptions());
        MutableNode a = Find(md, "a"), b = Find(md, "b");
        LayoutQueries q = p.Layout;
        Assert.Equal(30, q.OffsetHeight(a));
        a.SetStyleProperty("height", "45px");
        Assert.Equal(45, q.OffsetHeight(a));
        Assert.Equal(45, q.GetBoundingClientRect(b).Y);
        Assert.Equal(45, q.OffsetTop(b));
        Assert.Equal(285, q.ClientWidth(a)); // the page scrolls, so a classic bar takes 15 px
        a.SetStyleProperty("height", "50.5px");
        Assert.Equal(50.5, q.GetBoundingClientRect(a).Height);
    }

    [Fact]
    public void MutableNodeQueriesAnswerNoBoxWhereThereIsNone()
    {
        var md = MutableDocument.Parse(Doc);
        InteractivePage p = InteractivePage.Create(md, PageOptions());
        MutableNode detached = md.CreateElement("div");
        Assert.Equal(0, p.Layout.OffsetWidth(detached));
        Assert.Equal(0, p.Layout.GetBoundingClientRect(detached).Width);
        Assert.True(p.Layout.OffsetParent(detached).IsNull);
        Assert.Equal(0, p.Layout.ScrollHeight(default(MutableNode)));

        // Another document's node: no page shows it.
        MutableNode foreign = Find(MutableDocument.Parse(Doc), "a");
        Assert.Equal(0, p.Layout.ClientHeight(foreign));

        // A page that follows no mutable document has no page for any mutable node.
        InteractivePage plain = InteractivePage.Create(Doc, PageOptions());
        Assert.Equal(0, plain.Layout.OffsetHeight(foreign));
        Assert.Equal(0, plain.Layout.GetClientRects(foreign, new Rect[2]));

        MutableNode hidden = Find(md, "b");
        hidden.SetStyleProperty("display", "none");
        Assert.Equal(0, p.Layout.OffsetHeight(hidden));
    }

    [Fact]
    public void ElementsFromPointListsTheStackingOrderOfAMutableDocument()
    {
        var md = MutableDocument.Parse(Doc);
        InteractivePage p = InteractivePage.Create(md, PageOptions());
        var found = new MutableNode[8];
        int n = p.MutableElementsFromPoint(10, 10, found);
        Assert.True(n >= 3);
        Assert.Equal("p2", found[0].GetAttribute("id"));
        Assert.Equal("p1", found[1].GetAttribute("id"));
        Assert.Equal("a", found[2].GetAttribute("id"));

        // An uncommitted edit that raises p1 above p2 is seen by the next query.
        Find(md, "p1").SetStyleProperty("z-index", "3");
        p.MutableElementsFromPoint(10, 10, found);
        Assert.Equal("p1", found[0].GetAttribute("id"));
        Assert.Equal("p2", found[1].GetAttribute("id"));

        // pointer-events:none and visibility:hidden drop out of the list.
        Find(md, "p1").SetStyleProperty("pointer-events", "none");
        Find(md, "p2").SetStyleProperty("visibility", "hidden");
        p.MutableElementsFromPoint(10, 10, found);
        Assert.Equal("a", found[0].GetAttribute("id"));
        Assert.Equal(found[0], p.MutableElementFromPoint(10, 10));
    }

    [Fact]
    public void ACaretPositionComesFromTheTextUnderThePoint()
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}p{margin:0;font:16px Liberation Sans}</style></head><body><p id=t>hello</p></body></html>");
        InteractivePage p = InteractivePage.Create(md, PageOptions());
        Assert.True(p.CaretPositionFromPoint(3, 8, out Node n, out int o));
        Assert.Equal(NodeKind.Text, n.Kind);
        Assert.InRange(o, 0, 1);
        Assert.True(p.MutableCaretPositionFromPoint(20, 8, out MutableNode m, out int o2));
        Assert.Equal(NodeKind.Text, m.Kind);
        Assert.InRange(o2, 1, 4);
        // CSSOM View §6 (caretPositionFromPoint): a point inside the viewport but off any text snaps to the nearest text (Chrome answers the
        // end of the only line for a point far below it); a point outside the viewport has no position.
        Assert.True(p.CaretPositionFromPoint(290, 190, out Node below, out int ob));
        Assert.Equal(NodeKind.Text, below.Kind);
        Assert.Equal(5, ob);
        Assert.False(p.CaretPositionFromPoint(-5, 5, out _, out _));
    }

    // ------------------------------------------------------------------ focus

    private static int Scrolled(InteractivePage p) => (int)p.Layout.ScrollTop(p.Page.Document.DocumentElement);

    [Fact]
    public void FocusScrollsUnlessPreventScrollIsSet()
    {
        var md = MutableDocument.Parse(Doc);
        InteractivePage p = InteractivePage.Create(md, PageOptions());
        MutableNode low = Find(md, "low");
        Assert.NotEqual(InputOutcome.None, p.Focus(low, preventScroll: true, focusVisible: null));
        Assert.Equal(low, p.FocusedMutableNode);
        Assert.Equal(0, Scrolled(p));
        p.Blur();
        Assert.NotEqual(InputOutcome.None, p.Focus(low, preventScroll: false, focusVisible: null));
        Assert.True(Scrolled(p) > 0);
    }

    [Fact]
    public void FocusVisibleFollowsTheOptionOrTheHeuristics()
    {
        var md = MutableDocument.Parse(Doc);
        InteractivePage p = InteractivePage.Create(md, PageOptions());
        MutableNode a = Find(md, "a");
        // No pointer input has happened, so a script's focus shows the ring.
        p.Focus(a, preventScroll: true, focusVisible: null);
        Assert.Equal(77, p.Layout.OffsetHeight(a));
        p.Blur();
        Assert.Equal(30, p.Layout.OffsetHeight(a));
        p.Focus(a, preventScroll: true, focusVisible: false);
        Assert.Equal(30, p.Layout.OffsetHeight(a));
        p.Blur();
        p.Focus(a, preventScroll: true, focusVisible: true);
        Assert.Equal(77, p.Layout.OffsetHeight(a));
    }
}
