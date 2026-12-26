using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>The log of layout changes names every box that moved and every node that came into sight between two reads.</summary>
public class LayoutChangeLogTests
{
    private const string Head = "<!DOCTYPE html><style>body{margin:0;font:12px Liberation Sans}p,div{margin:0}</style>";

    private static HtmlPageOptions Options(IImageSource? images = null) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Images = images };

    private sealed class View
    {
        internal View(string body, IImageSource? images = null)
        {
            Doc = MutableDocument.Parse(Head + body);
            Page = InteractivePage.Create(Doc, Options(images));
            Log = Page.TrackLayoutChanges();
        }

        internal MutableDocument Doc { get; }

        internal InteractivePage Page { get; }

        internal InteractivePage.LayoutChangeLog Log { get; }

        internal List<MutableNode> Moved { get; } = [];

        internal List<MutableNode> Painted { get; } = [];

        internal MutableNode Id(string id) => Doc.GetElementById(id);

        internal View Read()
        {
            Assert.True(Log.Read(Moved, Painted));
            return this;
        }

        internal static string Names(List<MutableNode> nodes) => string.Join(",", nodes.Select(Name).Order(StringComparer.Ordinal));

        private static string Name(MutableNode n) => n.GetAttribute("id") ?? "-";
    }

    private static void Style(MutableNode n, string value) => n.SetAttribute("style", value);

    [Fact]
    public void OneBoxThatMovesAmongThousandsIsTheOnlyOneNamed()
    {
        var body = new StringBuilder();
        for (int i = 0; i < 3000; i++)
        {
            body.Append("<div style='height:2px'></div>");
        }

        body.Append("<div id=mover style='width:10px;height:2px'></div>");
        var v = new View(body.ToString());
        Assert.Empty(v.Read().Moved);
        Assert.Empty(v.Painted);
        for (int frame = 1; frame < 4; frame++)
        {
            Style(v.Id("mover"), "width:10px;height:2px;margin-left:" + frame + "px");
            v.Page.Flush();
            Assert.Equal("mover", View.Names(v.Read().Moved));
            Assert.Empty(v.Painted);
        }
    }

    [Fact]
    public void ChangesAddUpOverForcedFlushesAndAChangeTakenBackIsNotNamed()
    {
        var v = new View("<div id=a style='height:10px'></div><div id=b style='height:10px'></div><div id=c style='height:10px'></div>");
        Style(v.Id("a"), "height:20px");
        v.Page.GetBoundingClientRect(v.Id("c"));
        Style(v.Id("c"), "height:30px");
        Assert.Equal(20, v.Page.GetBoundingClientRect(v.Id("b")).Y);
        Assert.Contains("a,", View.Names(v.Read().Moved) + ",", StringComparison.Ordinal);
        Assert.Contains(v.Id("b"), v.Moved);
        Assert.Contains(v.Id("c"), v.Moved);

        Style(v.Id("a"), "height:40px");
        v.Page.Flush();
        Style(v.Id("a"), "height:20px");
        Assert.Empty(v.Read().Moved);
    }

    [Theory]
    [InlineData("opacity:0", "opacity:.5")]
    [InlineData("visibility:hidden", "")]
    [InlineData("display:none", "")]
    [InlineData("transform:scale(0)", "")]
    [InlineData("height:0;overflow:hidden", "height:auto;overflow:hidden")]
    [InlineData("content-visibility:hidden", "")]
    public void ContentThatComesIntoSightIsNamed(string hidden, string shown)
    {
        var v = new View("<div id=w style='" + hidden + "'><p id=in>inside</p></div>");
        Assert.Empty(v.Read().Painted);
        Style(v.Id("w"), shown);
        v.Read();
        Assert.Contains(v.Id("in"), v.Painted);
        Assert.Contains(v.Id("in").FirstChild, v.Painted);
        Assert.Empty(v.Read().Painted);
    }

    [Fact]
    public void NewTextAndNewGeneratedContentAreNamed()
    {
        var v = new View("<style>.on::before{content:'x';display:block}</style><p id=a>one</p><p id=b>two</p>");
        v.Id("a").FirstChild.SetData("other");
        Assert.Equal([v.Id("a").FirstChild], v.Read().Painted);
        v.Id("b").SetAttribute("class", "on");
        Assert.Contains(v.Id("b"), v.Read().Painted);
    }

    [Fact]
    public void ARemovedElementIsNamedAsMoved()
    {
        var v = new View("<div id=a style='height:10px'></div><div id=b style='height:10px'></div>");
        MutableNode a = v.Id("a");
        a.Remove();
        v.Read();
        Assert.Contains(a, v.Moved);
        Assert.Contains(v.Id("b"), v.Moved);
    }

    [Fact]
    public void ABoxMovedInFromOutsideTheViewportIsPaintedAndOneMovedWithinItIsNot()
    {
        var v = new View("<div id=a style='height:600px'></div><div id=b style='height:10px'></div>");
        Style(v.Id("a"), "height:100px");
        Assert.Contains(v.Id("b"), v.Read().Painted);
        Style(v.Id("a"), "height:50px");
        Assert.DoesNotContain(v.Id("b"), v.Read().Painted);
        Assert.Contains(v.Id("b"), v.Moved);
    }

    private sealed class Late : IImageSource
    {
        internal bool Here { get; set; }

        public bool TryGetImage(string address, out ImageInfo image)
        {
            image = new ImageInfo(new ImageHandle(1), 8, 8);
            return Here;
        }
    }

    [Fact]
    public void APictureThatArrivesNamesItsElement()
    {
        var images = new Late();
        var v = new View("<img id=i src=a.png width=20 height=20 alt=''><div id=g style='height:9px;background:url(b.png)'></div><p id=p>x</p>", images);
        Assert.Empty(v.Read().Painted);
        images.Here = true;
        v.Page.ImageAvailable();
        v.Read();
        Assert.Contains(v.Id("i"), v.Painted);
        Assert.Contains(v.Id("g"), v.Painted);
        Assert.DoesNotContain(v.Id("p"), v.Painted);
    }

    // Whether the styles leave an element to be seen: no opacity of nothing around it and no hidden visibility that it keeps.
    private static bool Seen(MutableNode n)
    {
        bool? visibility = null;
        for (; !n.IsNull && n.Kind == NodeKind.Element; n = n.Parent)
        {
            string style = n.GetAttribute("style") ?? "";
            if (style == "opacity:0")
            {
                return false;
            }

            if (style.StartsWith("visibility:", StringComparison.Ordinal))
            {
                visibility ??= style == "visibility:visible";
            }
        }

        return visibility ?? true;
    }

    private static string Text(Layout.Rect r) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[{r.X:F3}, {r.Y:F3}, {r.Width:F3} x {r.Height:F3}];");

    // What a host would find by asking for every box.
    private static Dictionary<MutableNode, (string Box, string Pieces, bool Visible)> Walk(View v)
    {
        var found = new Dictionary<MutableNode, (string, string, bool)>();
        LayoutQueries queries = v.Page.Layout;
        Span<Layout.Rect> rects = stackalloc Layout.Rect[16];
        var stack = new Stack<MutableNode>();
        stack.Push(v.Doc.GetElementById("root"));
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == NodeKind.Element)
                {
                    stack.Push(c);
                }
                else if (c.Kind == NodeKind.Text)
                {
                    // A text node has no box of its own to ask for: its words show where its element shows.
                    MutableNode holder = n;
                    while (holder.GetAttribute("style") == "display:contents")
                    {
                        holder = holder.Parent;
                    }

                    bool shows = queries.GetClientRects(holder, rects) > 0 && Seen(holder);
                    found[c] = ("", c.Data, shows);
                }
            }

            Layout.Rect bounds = v.Page.GetBoundingClientRect(n);
            int count = queries.GetClientRects(n, rects);
            var pieces = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                pieces.Append(Text(rects[i]));
            }

            bool visible = count > 0 && Seen(n);
            found[n] = (count > 0 ? Text(bounds) : "", pieces.ToString(), visible);
        }

        return found;
    }

    private static readonly string[] Styles =
    [
        "", "height:20px", "height:0;overflow:hidden", "margin-left:7px", "margin-top:-5px", "padding:3px", "display:none", "display:inline",
        "display:inline-block;width:40px", "visibility:hidden", "visibility:visible", "opacity:0", "position:relative;left:4px",
        "position:absolute;top:30px;left:100px", "float:left;width:50px", "display:flex;gap:4px", "width:60px", "border:2px solid", "display:contents",
        "overflow:hidden;height:15px", "overflow:auto;height:25px", "writing-mode:vertical-rl", "position:fixed;top:5px", "position:sticky;top:3px",
        "display:table", "display:table-cell", "display:grid", "columns:2",
    ];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(104)]
    [InlineData(107)]
    [InlineData(111)]
    [InlineData(152)]
    public void AfterRandomEditsNothingAWalkFindsIsLeftOut(int seed)
    {
        var rng = new Random(seed);
        var v = new View("<div id=root><div><p>alpha <span>beta <b>gamma</b></span></p><p></p></div><div><div>one</div><div><i>two</i></div></div>"
            + "<p>three <em></em></p><div><span>four<div>block</div>after</span></div></div>");
        for (int step = 0; step < 80; step++)
        {
            Dictionary<MutableNode, (string Box, string Pieces, bool Visible)> before = Walk(v);
            v.Read();
            List<MutableNode> nodes = [.. before.Keys.OrderBy(n => n.Key)];
            for (int edit = rng.Next(1, 4); edit > 0; edit--)
            {
                MutableNode n = nodes[rng.Next(nodes.Count)];
                if (n.Kind == NodeKind.Text)
                {
                    continue;
                }

                if (n.Parent.IsNull)
                {
                    continue;
                }

                switch (rng.Next(8))
                {
                    case 0:
                        MutableNode made = v.Doc.CreateElement(rng.Next(2) == 0 ? "div" : "span");
                        made.AppendChild(v.Doc.CreateTextNode("new " + step));
                        n.AppendChild(made);
                        break;
                    case 1 when n.GetAttribute("id") != "root":
                        n.Remove();
                        break;
                    case 2 when !n.FirstChild.IsNull && n.FirstChild.Kind != NodeKind.Element:
                        n.FirstChild.SetData("text " + rng.Next(100));
                        break;
                    default:
                        if (n.GetAttribute("id") != "root")
                        {
                            Style(n, Styles[rng.Next(Styles.Length)]);
                        }

                        break;
                }

                if (rng.Next(4) == 0)
                {
                    v.Page.Flush();
                }
            }

            v.Page.Flush();
            Dictionary<MutableNode, (string Box, string Pieces, bool Visible)> after = Walk(v);
            v.Read();
            var moved = v.Moved.ToHashSet();
            var painted = v.Painted.ToHashSet();
            foreach (MutableNode n in before.Keys.Union(after.Keys))
            {
                bool was = before.TryGetValue(n, out (string Box, string Pieces, bool Visible) a), now = after.TryGetValue(n, out (string Box, string Pieces, bool Visible) b);
                string where = n.Kind == NodeKind.Text ? $"seed {seed} step {step}: text '{n.Data}'" : $"seed {seed} step {step}: <{n.LocalName} style='{n.GetAttribute("style")}'>";
                if ((was ? a.Box : "") != (now ? b.Box : ""))
                {
                    Assert.True(moved.Contains(n), where + " moved: " + (was ? a.Box : "") + " to " + (now ? b.Box : ""));
                }

                if (now && b.Visible && (!(was && a.Visible) || (n.Kind == NodeKind.Text && a.Pieces != b.Pieces)))
                {
                    Assert.True(painted.Contains(n), where + " came into sight");
                }
            }

            // Nothing that stayed as it was is called moved. An inline box can be measured by what it holds, so its own box may change unseen.
            foreach (MutableNode n in moved)
            {
                if (before.TryGetValue(n, out (string Box, string Pieces, bool Visible) a) && after.TryGetValue(n, out (string Box, string Pieces, bool Visible) b) && a.Box == b.Box && a.Pieces == b.Pieces)
                {
                    Assert.True(n.LocalName is "span" or "b" or "i" or "em" || n.GetAttribute("style") is { } s && s.Contains("inline", StringComparison.Ordinal),
                        $"seed {seed} step {step}: <{n.LocalName}> named without a change at {a.Box}");
                }
            }
        }
    }

    [Fact]
    public void ReadingAllocatesNothingOnceWarm()
    {
        var body = new StringBuilder("<div id=mover style='height:10px'>text</div>");
        for (int i = 0; i < 200; i++)
        {
            body.Append("<p>row <b>").Append(i).Append("</b>");
        }

        var v = new View(body.ToString() + "<style>p:hover{opacity:0}p{background:linear-gradient(red,blue)}</style>");
        double y = 0;
        Allocation.AssertZero(
            () =>
            {
                // A scroll and a pointer move change what is read without any of the work of an edit.
                y = y == 0 ? 40 : 0;
                v.Page.Page.Scroll.SetViewportOffset(0, y);
                v.Log.Read(v.Moved, v.Painted);
            },
            "reading after a scroll");
        Allocation.AssertZero(() => v.Log.Read(v.Moved, v.Painted), "reading with nothing changed");

        var moved = new List<InteractivePage.LayoutChange>();
        var painted = new List<InteractivePage.LayoutChange>();
        Allocation.AssertZero(
            () =>
            {
                y = y == 0 ? 40 : 0;
                v.Page.Page.Scroll.SetViewportOffset(0, y);
                v.Log.Read(moved, painted);
            },
            "reading boxes after a scroll");
    }

    [Fact]
    public void EachChangeCarriesTheBoxBeforeAndAfter()
    {
        var v = new View("<div id=a style='height:10px'></div><div id=b style='height:10px'>text</div><div id=c style='height:5px'></div>");
        var full = v.Page.TrackLayoutChanges();
        var moved = new List<InteractivePage.LayoutChange>();
        var painted = new List<InteractivePage.LayoutChange>();
        MutableNode a = v.Id("a"), b = v.Id("b"), c = v.Id("c");
        Style(a, "height:30px");
        c.Remove();
        v.Read();
        Assert.True(full.Read(moved, painted));
        Assert.Equal(v.Moved, moved.Select(m => m.Node));
        Assert.Equal(v.Painted, painted.Select(m => m.Node));

        InteractivePage.LayoutChange down = moved.Single(m => m.Node == b);
        Assert.True(down is { HadBox: true, HasBox: true, Visible: true, MayShowElsewhere: false });
        Assert.Equal(new Rect(0, 10, 400, 10), down.Before);
        Assert.Equal(new Rect(0, 30, 400, 10), down.After);
        Assert.True(moved.Single(m => m.Node == c) is { HadBox: true, HasBox: false, Visible: false });

        Style(a, "height:30px;opacity:0");
        Style(b, "margin-top:1px");
        Assert.True(full.Read(moved, painted));
        Assert.True(moved.Single(m => m.Node == b) is { Visible: true, HiddenByOpacity: false });
        Style(a, "height:31px;opacity:0");
        Assert.True(full.Read(moved, painted));
        Assert.True(moved.Single(m => m.Node == a) is { Visible: false, HiddenByOpacity: true });
        Style(a, "height:32px;visibility:hidden");
        Assert.True(full.Read(moved, painted));
        Assert.True(moved.Single(m => m.Node == a) is { Visible: false, HiddenByOpacity: false });

        Style(a, "height:30px;transform:translateY(2px)");
        Style(b, "position:sticky;top:0");
        b.FirstChild.SetData("other");
        Assert.True(full.Read(moved, painted));
        Assert.True(painted.Single(m => m.Node == b.FirstChild).MayShowElsewhere);
    }

    [Fact]
    public void ADisposedPageHasNothingToSay()
    {
        var v = new View("<p>x");
        v.Page.Dispose();
        Assert.False(v.Log.Read(v.Moved, v.Painted));
        Assert.Empty(v.Moved);
    }
}
