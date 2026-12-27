using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// An element keeps its scroll position while it stays where it is in the document, however the page is built again around it, and also
/// while it has no box. One that is moved or removed starts at 0 again.
/// </summary>
public class KeptScrollTests
{
    private const string Style =
        "*{overflow-anchor:none}html,body{margin:0}body{font:14px Liberation Sans}.s{width:200px;height:100px;overflow:auto}.in{width:1000px;height:800px}" +
        ".outer{width:300px;height:150px;overflow:auto}.tall{height:600px}.hide{display:none}.flex{display:flex}.big .in{width:1200px}";

    private static readonly string Body =
        "<select id=sel><option>one<option>two</select><div id=before></div>" +
        "<div id=p><div class=outer id=o><div class=s id=s><div class=in id=in></div></div><div class=tall></div></div></div>" +
        "<div id=other></div><div id=host></div>";

    private static (MutableDocument Document, InteractivePage Page) Make()
    {
        var md = MutableDocument.Parse($"<!DOCTYPE html><style>{Style}</style><body>{Body}");
        return (md, InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 640, ViewportHeight = 480 }));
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

        throw new InvalidOperationException("no element " + id);
    }

    private static MutableNode Child(MutableDocument md, string name)
    {
        MutableNode html = md.Root.LastChild;
        for (MutableNode c = html.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Element && c.LocalName == name)
            {
                return c;
            }
        }

        throw new InvalidOperationException("no " + name);
    }

    private static (double X, double Y) Offset(InteractivePage p, MutableNode element) =>
        (p.Layout.ScrollLeft(p.NodeOf(element)), p.Layout.ScrollTop(p.NodeOf(element)));

    private static void Add(MutableDocument md, MutableNode parent, MutableNode before, int count)
    {
        for (int i = 0; i < count; i++)
        {
            MutableNode d = md.CreateElement("div");
            d.AppendChild(md.CreateElement("span")).AppendChild(md.CreateTextNode("added " + i));
            parent.InsertBefore(d, before);
        }
    }

    // Opening a drop-down list builds the whole page again.
    private static void OpenList(MutableDocument md, InteractivePage p)
    {
        var r = p.Layout.GetBoundingClientRect(p.NodeOf(Find(md.Root, "sel")));
        foreach (PointerAction action in new[] { PointerAction.Down, PointerAction.Up })
        {
            p.HandlePointer(new PointerInput { Action = action, X = r.X + 3, Y = r.Y + 3, Button = 0 });
        }
    }

    public static TheoryData<string, bool> Kept()
    {
        var data = new TheoryData<string, bool>();
        foreach (string name in new[]
        {
            "list opened", "added before", "removed before", "added inside", "added after", "parent none", "own none", "parent flex",
            "class on body", "sheet added", "sibling moved", "list opened while hidden", "added while hidden", "outer none",
        })
        {
            data.Add(name, false);
            data.Add(name, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Kept))]
    public void KeepsItsPosition(string change, bool buildAgain)
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode s = Find(md.Root, "s"), o = Find(md.Root, "o"), parent = Find(md.Root, "p"), body = Child(md, "body");
        MutableNode before = Find(md.Root, "before");
        Add(md, before, default, 3);
        p.ScrollTo(o, new ScrollToOptions { Top = 20 });
        p.ScrollTo(s, new ScrollToOptions { Left = 300, Top = 200 });
        p.DisableInPlaceRestyle = buildAgain;
        // Nodes added in place are numbered after those that were there, unlike in a page built from the start.
        Add(md, before, before.FirstChild, 7);
        Assert.Equal((300, 200), Offset(p, s));

        switch (change)
        {
            case "list opened": OpenList(md, p); break;
            case "added before": Add(md, parent, o, 4); OpenList(md, p); break;
            case "removed before": before.FirstChild.Remove(); before.FirstChild.Remove(); OpenList(md, p); break;
            case "added inside": Add(md, s, s.FirstChild, 2); OpenList(md, p); break;
            case "added after": Add(md, parent, default, 4); OpenList(md, p); break;
            case "parent none":
                parent.SetAttribute("class", "hide");
                Assert.Equal((0, 0), Offset(p, s));
                parent.SetAttribute("class", "");
                break;
            case "own none":
                s.SetAttribute("class", "s hide");
                Assert.Equal((0, 0), Offset(p, s));
                s.SetAttribute("class", "s");
                break;
            case "parent flex": o.SetAttribute("class", "outer flex"); break;
            case "class on body": body.SetAttribute("class", "big"); break;
            case "sheet added": Child(md, "head").AppendChild(md.CreateElement("style")).AppendChild(md.CreateTextNode(".in{height:801px}")); break;
            case "sibling moved": body.AppendChild(before); break;
            case "list opened while hidden":
                parent.SetAttribute("class", "hide");
                p.Layout.ScrollTop(p.NodeOf(s));
                OpenList(md, p);
                parent.SetAttribute("class", "");
                break;
            case "added while hidden":
                parent.SetAttribute("class", "hide");
                p.Layout.ScrollTop(p.NodeOf(s));
                Add(md, before, before.FirstChild, 5);
                p.Layout.ScrollTop(p.NodeOf(s));
                parent.SetAttribute("class", "");
                break;
            case "outer none":
                o.SetAttribute("class", "outer hide");
                p.Layout.ScrollTop(p.NodeOf(s));
                o.SetAttribute("class", "outer");
                break;
        }

        Assert.Equal((300, 200), Offset(p, s));
        Assert.Equal(20, Offset(p, o).Y);
    }

    [Theory]
    [InlineData("moved itself", false)]
    [InlineData("parent moved", false)]
    [InlineData("removed and inserted", false)]
    [InlineData("moved while hidden", false)]
    [InlineData("removed, then inserted", false)]
    [InlineData("moved itself", true)]
    [InlineData("parent moved", true)]
    [InlineData("moved while hidden", true)]
    public void StartsAgainAfterAMove(string change, bool buildAgain)
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode s = Find(md.Root, "s"), o = Find(md.Root, "o"), parent = Find(md.Root, "p");
        p.ScrollTo(s, new ScrollToOptions { Left = 300, Top = 200 });
        p.DisableInPlaceRestyle = buildAgain;

        switch (change)
        {
            case "moved itself": o.AppendChild(s); break;
            case "parent moved": Child(md, "body").AppendChild(parent); break;
            case "removed and inserted":
                s.Remove();
                o.InsertBefore(s, o.FirstChild);
                break;
            case "removed, then inserted":
                s.Remove();
                p.Layout.ScrollTop(p.NodeOf(o));
                o.InsertBefore(s, o.FirstChild);
                break;
            case "moved while hidden":
                parent.SetAttribute("class", "hide");
                p.Layout.ScrollTop(p.NodeOf(o));
                o.AppendChild(s);
                p.Layout.ScrollTop(p.NodeOf(o));
                parent.SetAttribute("class", "");
                break;
        }

        Assert.Equal((0, 0), Offset(p, s));
        OpenList(md, p);
        Assert.Equal((0, 0), Offset(p, s));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeepsThePositionOfAnElementInAShadowTree(bool buildAgain)
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode host = Find(md.Root, "host");
        MutableNode shadow = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        MutableNode s = shadow.AppendChild(md.CreateElement("div"));
        s.SetAttribute("style", "width:200px;height:100px;overflow:auto");
        s.AppendChild(md.CreateElement("div")).SetAttribute("style", "width:1000px;height:800px");
        p.ScrollTo(s, new ScrollToOptions { Left = 300, Top = 200 });
        p.DisableInPlaceRestyle = buildAgain;

        Add(md, Find(md.Root, "before"), default, 4);
        Add(md, shadow, s, 3);
        OpenList(md, p);
        Assert.Equal((300, 200), Offset(p, s));
        host.SetAttribute("class", "hide");
        Assert.Equal((0, 0), Offset(p, s));
        host.SetAttribute("class", "");
        Assert.Equal((300, 200), Offset(p, s));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeepsThePositionsInAFramesDocument(bool buildAgain)
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode frame = md.CreateElement("iframe");
        frame.SetAttribute("srcdoc", "<body style='margin:0;height:900px'><div id=d style='width:100px;height:50px;overflow:auto'><div style='height:500px'></div></div>");
        Find(md.Root, "other").AppendChild(frame);
        InteractivePage Framed()
        {
            p.Page.Paint(new DisplayList());
            Assert.True(p.TryGetFramePage(p.NodeOf(frame), out InteractivePage? inner));
            return inner!;
        }

        InteractivePage inner = Framed();
        inner.ScrollViewportTo(0, 30);
        Assert.True(inner.ScrollTo(Ix.Id(inner, "d"), new ScrollToOptions { Top = 40 }));
        Assert.Equal(30, inner.Page.Scroll.ViewportY);
        Assert.Equal(40, inner.Layout.ScrollTop(Ix.Id(inner, "d")));
        p.DisableInPlaceRestyle = buildAgain;
        Add(md, Find(md.Root, "before"), default, 4);
        OpenList(md, p);
        Find(md.Root, "other").SetAttribute("class", "hide");
        Assert.False(p.Layout.GetBoundingClientRect(p.NodeOf(frame)).Width > 0);
        OpenList(md, p);
        Find(md.Root, "other").SetAttribute("class", "");

        inner = Framed();
        Assert.Equal(30, inner.Page.Scroll.ViewportY);
        Assert.Equal(40, inner.Layout.ScrollTop(Ix.Id(inner, "d")));

        // Moving the frame's element loads its document again.
        Child(md, "body").AppendChild(frame);
        Assert.Equal(0, Framed().Page.Scroll.ViewportY);
    }

    [Fact]
    public void RandomEditsLeaveEveryPositionWhereItWas()
    {
        for (int seed = 0; seed < 30; seed++)
        {
            var random = new Random(seed);
            (MutableDocument md, InteractivePage p) = Make();
            MutableNode before = Find(md.Root, "before"), parent = Find(md.Root, "p"), other = Find(md.Root, "other");
            var scrollers = new List<MutableNode> { Find(md.Root, "s"), Find(md.Root, "o") };
            for (int i = 0; i < 3; i++)
            {
                MutableNode s = other.AppendChild(md.CreateElement("div"));
                s.SetAttribute("class", "s");
                s.AppendChild(md.CreateElement("div")).SetAttribute("class", "in");
                scrollers.Add(s);
            }

            var expected = new (double X, double Y)[scrollers.Count];
            for (int i = 0; i < scrollers.Count; i++)
            {
                p.ScrollTo(scrollers[i], new ScrollToOptions { Left = 5 * i, Top = 10 + i });
                expected[i] = Offset(p, scrollers[i]);
                Assert.Equal(10 + i, expected[i].Y);
            }

            var trail = new List<string>();
            for (int step = 0; step < 40; step++)
            {
                int op = random.Next(8);
                trail.Add(op.ToString(System.Globalization.CultureInfo.InvariantCulture));
                MutableNode target = random.Next(3) switch { 0 => parent, 1 => other, _ => scrollers[random.Next(scrollers.Count)] };
                switch (op)
                {
                    case 0: Add(md, before, before.FirstChild, 1 + random.Next(3)); break;
                    case 1:
                        if (!before.FirstChild.IsNull)
                        {
                            before.FirstChild.Remove();
                        }

                        break;
                    case 2: Add(md, parent, parent.FirstChild, 1); break;
                    case 3: target.SetAttribute("data-hidden", ""); target.SetAttribute("style", "display:none"); break;
                    case 4: target.SetAttribute("style", ""); break;
                    case 5: Child(md, "body").SetAttribute("class", random.Next(2) == 0 ? "big" : ""); break;
                    case 6: OpenList(md, p); break;
                    default: p.DisableInPlaceRestyle = !p.DisableInPlaceRestyle; break;
                }

                if (random.Next(3) == 0)
                {
                    continue; // several changes in one flush
                }

                for (int i = 0; i < scrollers.Count; i++)
                {
                    bool shown = p.Layout.GetBoundingClientRect(p.NodeOf(scrollers[i])).Width > 0;
                    (double, double) want = shown ? expected[i] : (0, 0);
                    Assert.True(want == Offset(p, scrollers[i]), $"seed {seed}, scroller {i}, changes {string.Join(' ', trail)}: {Offset(p, scrollers[i])}, not {want}");
                }
            }
        }
    }
}
