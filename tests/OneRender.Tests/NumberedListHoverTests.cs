using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A wheel turn moves content under a pointer that stays still, so <c>:hover</c> moves with every step. A page that shows list numbers takes
/// that in place too, unless the hover reaches the numbering itself; either way it shows what a page built again shows.
/// </summary>
public class NumberedListHoverTests
{
    private const string Base = "body{margin:0;font:16px/20px sans-serif}p,ol{margin:0}li{height:40px}.fill{height:2000px}";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    private static string Html(string css) =>
        "<!DOCTYPE html><style>" + Base + css + "</style><body><ol>" +
        string.Concat(Enumerable.Range(0, 30).Select(i => "<li class=c" + (i % 3) + "><a href=#>item " + i + "</a> text<ol><li style=height:auto>inner</ol></li>")) +
        "</ol><div class=fill></div>";

    private static void Wheel(InteractivePage page, double dy, double time) =>
        page.HandleWheel(new WheelInput { X = 40, Y = 90, DeltaY = dy, Time = time });

    // Scrolls down and back over both a page that restyles in place and one that is built again at every change.
    private static int Run(string css)
    {
        InteractivePage page = InteractivePage.Create(Html(css), Options());
        InteractivePage built = InteractivePage.Create(Html(css), Options());
        built.DisableInPlaceRestyle = true;
        foreach (InteractivePage p in (InteractivePage[])[page, built])
        {
            p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 40, Y = 90, Time = 1, PointerId = 1 });
        }

        int rebuilds = 0;
        for (int i = 0; i < 12; i++)
        {
            double dy = i < 8 ? 50 : -90;
            HtmlPage before = page.Page;
            Wheel(page, dy, 10 + i);
            Wheel(built, dy, 10 + i);
            rebuilds += ReferenceEquals(before, page.Page) ? 0 : 1;
            Assert.Equal(StructuralEditEqualityTests.Describe(built), StructuralEditEqualityTests.Describe(page));
            var a = new DisplayList();
            var b = new DisplayList();
            page.Page.Paint(a);
            built.Page.Paint(b);
            Assert.Equal(b.Count, a.Count);
            for (int k = 0; k < a.Count; k++)
            {
                Assert.True(a[k].Kind == b[k].Kind && a[k].ContentHash == b[k].ContentHash && a[k].RootBounds == b[k].RootBounds, $"step {i}, item {k}: {a[k].Kind}");
            }
        }

        return rebuilds;
    }

    [Theory]
    [InlineData("a:hover{text-decoration:underline}")]
    [InlineData("li:hover{color:green}")]
    [InlineData("ol:hover{color:green}::marker{color:red}")]
    [InlineData("li:hover{font-size:20px}")]
    [InlineData("li:hover a{display:block}")]
    public void AHoverThatLeavesTheNumbersAloneIsTakenInPlace(string css) => Assert.Equal(0, Run(css));

    [Theory]
    [InlineData("li:hover{counter-increment:list-item 5}")]
    [InlineData("li:hover{list-style-type:upper-roman}")]
    [InlineData("li:hover::marker{content:'* '}")]
    [InlineData("li:hover::marker{color:red}")]
    [InlineData("li:hover{display:block}")]
    [InlineData("li:hover ol{display:none}")]
    [InlineData("a:hover{counter-reset:list-item 7}")]
    public void AHoverThatReachesTheNumbersShowsWhatABuildShows(string css) => Run(css);

    private const string Sheet =
        "body{margin:0;font:12px/16px sans-serif}ol,ul{margin:0;padding-left:30px}li{min-height:16px}" +
        "a:hover{text-decoration:underline}li:hover{color:#060}a:focus{color:red}li:focus-within{background:#eee}ol:hover>li::marker{color:#909}" +
        ".a{color:blue}.b{font-weight:bold}.c{counter-increment:list-item 3}.d{counter-reset:list-item 9}.e{list-style-type:upper-roman}" +
        ".f{display:block}.g{display:none}.h{display:list-item}.i:hover{counter-increment:list-item 2}.j:focus{counter-reset:list-item 4}" +
        ".k:hover{list-style-type:lower-alpha}.l:hover ol{display:none}.n{counter-reset:n}.n li{counter-increment:n}.n li a::after{content:' ' counters(n,'.')}" +
        ".m:hover{color:maroon;font-size:14px}";

    private static readonly string[] s_classes = ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "n"];

    private static void AddList(System.Text.StringBuilder sb, Random r, int depth)
    {
        sb.Append("<ol").Append(r.Next(4) == 0 ? " start=" + r.Next(-2, 20) : "").Append(r.Next(5) == 0 ? " reversed" : "").Append('>');
        for (int i = 2 + r.Next(3); i > 0; i--)
        {
            sb.Append("<li").Append(r.Next(6) == 0 ? " value=" + r.Next(30) : "").Append(r.Next(3) == 0 ? " class=" + "ijklm"[r.Next(5)] : "").Append('>').Append(r.Next(5) == 0 ? "<div><p>" : "").Append("<a href=#>x").Append(i).Append("</a> y");
            if (depth < 2 && r.Next(3) == 0)
            {
                AddList(sb, r, depth + 1);
            }
        }

        sb.Append("</ol>");
    }

    private static List<MutableNode> Elements(MutableDocument md)
    {
        var found = new List<MutableNode>();
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == RecursiveAI.OneHtml.NodeKind.Element && n.LocalName is "ol" or "li" or "a" or "div" or "p")
            {
                found.Add(n);
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return found;
    }

    private static string Items(InteractivePage page)
    {
        var list = new DisplayList();
        page.Page.Paint(list);
        var sb = new System.Text.StringBuilder();
        for (int k = 0; k < list.Count; k++)
        {
            sb.Append(list[k].Kind).Append(' ').Append(list[k].ContentHash).Append(' ').Append(list[k].ContextHash).Append(' ').Append(list[k].RootBounds).Append('\n');
        }

        return sb.ToString();
    }

    [Fact]
    public void RandomHoverFocusAndEditsOnListsShowWhatABuildShows()
    {
        int inPlace = 0;
        for (int seed = 0; seed < 60; seed++)
        {
            var r = new Random(seed);
            var sb = new System.Text.StringBuilder("<!DOCTYPE html><style>" + Sheet + "</style><body>");
            AddList(sb, r, 0);
            sb.Append("<ul><li>u<li><a href=#>v</a></ul>");
            AddList(sb, r, 0);
            string html = sb.ToString();
            MutableDocument md = MutableDocument.Parse(html), twinDoc = MutableDocument.Parse(html);
            InteractivePage page = InteractivePage.Create(md, Options()), built = InteractivePage.Create(twinDoc, Options());
            built.DisableInPlaceRestyle = true;
            for (int step = 0; step < 40; step++)
            {
                int op = r.Next(10), x = r.Next(5, 150), y = r.Next(0, 300), pick = r.Next(1 << 20), cls = r.Next(s_classes.Length);
                HtmlPage before = page.Page;
                foreach ((InteractivePage p, MutableDocument d) in new[] { (page, md), (built, twinDoc) })
                {
                    List<MutableNode> all = Elements(d);
                    MutableNode n = all[pick % all.Count];
                    switch (op)
                    {
                        case < 3:
                            p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x, Y = y, Time = step, PointerId = 1 });
                            break;
                        case 3:
                            p.HandleWheel(new WheelInput { X = x, Y = y, DeltaY = y - 150, Time = step });
                            break;
                        case 4:
                            p.Focus(n, FocusReason.Keyboard);
                            break;
                        case 5:
                            p.Blur();
                            break;
                        case 6 or 7:
                            string now = n.GetAttribute("class") ?? "";
                            n.SetAttribute("class", now.Contains(s_classes[cls]) ? now.Replace(s_classes[cls], "") : now + " " + s_classes[cls]);
                            break;
                        case 8 when n.LocalName == "li":
                            n.SetAttribute("value", (pick % 40).ToString());
                            break;
                        case 8 when n.LocalName == "ol":
                            n.SetAttribute("start", (pick % 40).ToString());
                            break;
                        case 9 when n.LocalName == "ol":
                            if (n.GetAttribute("reversed") is null)
                            {
                                n.SetAttribute("reversed", "");
                            }
                            else
                            {
                                n.RemoveAttribute("reversed");
                            }

                            break;
                    }

                    p.Flush();
                }

                string where = $"seed {seed}, step {step}, op {op}";
                string a = StructuralEditEqualityTests.Describe(page), b = StructuralEditEqualityTests.Describe(built);
                Assert.True(a == b, where + ": trees differ\n" + string.Join("\n", a.Split('\n').Zip(b.Split('\n')).Where(l => l.First != l.Second).Take(6).Select(l => "page  " + l.First + "\nbuilt " + l.Second)) + "\n" + page.LastMutationRebuildReason + " " + page.MutationRebuildCount + "\n" + html);
                Assert.True(Items(page) == Items(built), where + ": painted items differ");
                inPlace += ReferenceEquals(before, page.Page) ? 1 : 0;
            }
        }

        Assert.True(inPlace > 1200, inPlace.ToString());
    }

    // The marker of an item that starts with a block sits in that block's first line, which a change below the item must not lose.
    [Theory]
    [InlineData("<ol><li><ol><li><a id=t href=#>x</a> y</li></ol></li></ol>")]
    [InlineData("<ol><li><div><p><a id=t href=#>x</a> y</p></div></li></ol>")]
    [InlineData("<ol><li><div id=t></div><div>y</div></li></ol>")]
    [InlineData("<ol><li><div><a id=t href=#>x</a></div><div>y</div></li></ol>")]
    public void AChangeBelowAnItemKeepsItsMarker(string body)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>.g{display:none}</style><body>" + body);
        InteractivePage page = InteractivePage.Create(md, Options());
        StructuralEditEqualityTests.Find(md, "t").SetAttribute("class", "g");
        page.Flush();
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "hidden", Options());
        StructuralEditEqualityTests.Find(md, "t").SetAttribute("class", "");
        page.Flush();
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "shown", Options());
    }

    // A block with a minimum height that its content passes lets its last child's margin through, also when only part of it is laid out again.
    [Theory]
    [InlineData("#o{min-height:16px}")]
    [InlineData("#i{min-height:16px}")]
    [InlineData(".m{min-height:16px}")]
    public void ARestyleBelowAMinimumHeightLaysOutAsABuildDoes(string css)
    {
        const string Body = "<div class=m id=o><div class=m id=i><a href=#>x</a><div><div class=m><p>y</p></div></div></div></div><p>z</p>";
        InteractivePage page = InteractivePage.Create("<!DOCTYPE html><style>a:focus{outline:1px solid}" + css + "</style><body>" + Body, Options());
        double before = page.Page.Fragments.Root.BorderBox.Height;
        page.HandleKey(new KeyInput { Key = "Tab", Down = true, Time = 1 });
        Assert.Equal(before, page.Page.Fragments.Root.BorderBox.Height);
    }
}
