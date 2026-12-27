using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Opening, closing and removing dialogs, popovers and full screen elements leaves the page as building it again does, without building it
/// again.
/// </summary>
public class TopLayerInPlaceTests
{
    private const string Html = "<!DOCTYPE html><html lang=en><head><style>body{margin:0;font:14px Liberation Sans}" +
        "dialog,[popover]{margin:0;padding:4px;width:120px;height:90px;left:auto;top:auto}" +
        "#d1{left:20px;top:40px}#d2{left:60px;top:80px}#d3{left:120px;top:60px}#d4{left:30px;top:150px}#p1{left:100px;top:160px}#p2{left:150px;top:120px}" +
        "dialog::backdrop{background:rgba(0,0,0,.2)}dialog:modal{border-color:red}#d2::backdrop{background:rgba(255,0,0,.3)}" +
        "[popover]::backdrop{background:rgba(0,255,0,.1)}[popover]:popover-open{border-color:blue}" +
        ".t{transform:translate(10px,5px);width:200px;height:60px}.s{overflow:auto;height:50px;width:200px}</style></head><body>" +
        "<p>Before <a href=x>link</a></p><div class=t id=t><dialog id=d1><p>one <input id=i1></p><dialog id=d2>nested <button id=b2>b</button></dialog></dialog>in transform</div>" +
        "<div class=s id=s><p>tall</p><p>tall</p><p>tall</p><p>tall</p><dialog id=d3>in scroller</dialog></div>" +
        "<div id=w><dialog id=d4><ul><li>a</li><li>b</li></ul></dialog></div><div id=p1 popover=manual>popover <b>one</b></div><div id=p2 popover=manual>two</div>" +
        "<p>After <input id=after></p></body></html>";

    private static readonly string[] Dialogs = ["d1", "d2", "d3", "d4"];

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 320, ViewportHeight = 320 };

    private sealed class Pair
    {
        public readonly MutableDocument Document = MutableDocument.Parse(Html);
        public readonly InteractivePage Page, Full;
        private readonly Painter _painter = new();
        private readonly RetainedDisplayList _kept = new();
        private readonly HtmlPage _first;

        public Pair()
        {
            Page = InteractivePage.Create(Document, Options());
            // Builds the whole page for every change, from the same reports of the document.
            Full = InteractivePage.Create(Document, Options());
            Full.DisableInPlaceRestyle = true;
            Full.Flush();
            Page.Flush();
            _first = Page.Page;
        }

        public Node Node(string id) => Page.NodeOf(Document.GetElementById(id));

        public void Same(string where)
        {
            // The other page hears of the document's states, not of focus, so neither shows a focus ring while they are compared.
            Page.Blur();
            Page.Flush();
            Full.Flush();
            Assert.Null(Page.Page.Boxes.CheckLinks());
            Assert.True(ReferenceEquals(_first, Page.Page), where + ": the page was built again: " + Page.LastMutationRebuildReason);
            string[] a = StructuralEditEqualityTests.Describe(Page).Split('\n'), b = StructuralEditEqualityTests.Describe(Full).Split('\n');
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                Assert.True(i < a.Length && i < b.Length && a[i] == b[i], $"{where}: line {i}\n in place: {(i < a.Length ? a[i] : "(end)")}\n built:    {(i < b.Length ? b[i] : "(end)")}");
            }

            var paint = new PaintOptions(320, 320) { Fonts = FontProviders.CreateDefault(), Scroll = Page.Page.Scroll };
            Page.Repaint(_painter, _kept, in paint);
            var expected = new DisplayList();
            Full.Page.Paint(expected);
            var actual = new DisplayList();
            Page.Page.Paint(actual);
            Assert.True(actual.Count == expected.Count && _kept.Current.Count == expected.Count, $"{where}: items {actual.Count}, kept {_kept.Current.Count}, built {expected.Count}");
            for (int k = 0; k < expected.Count; k++)
            {
                Assert.True(actual[k].ContentHash == expected[k].ContentHash && actual[k].ContextHash == expected[k].ContextHash && actual[k].RootBounds == expected[k].RootBounds,
                    $"{where}: item {k} {actual[k].Kind} {actual[k].RootBounds} vs {expected[k].RootBounds}");
                Assert.True(_kept.Current[k].ContentHash == expected[k].ContentHash && _kept.Current[k].RootBounds == expected[k].RootBounds, $"{where}: kept item {k}");
            }

            // What is hit, and so what is inert.
            for (int y = 5; y < 320; y += 15)
            {
                for (int x = 5; x < 320; x += 25)
                {
                    Assert.True(Name(Page.ElementFromPoint(x, y)) == Name(Full.ElementFromPoint(x, y)),
                        $"{where}: hit at {x},{y}: {Name(Page.ElementFromPoint(x, y))} vs {Name(Full.ElementFromPoint(x, y))}");
                }
            }

            foreach (string id in new[] { "i1", "b2", "after" })
            {
                if (Document.GetElementById(id) is { IsNull: false } e)
                {
                    Assert.True(FocusRules.IsFocusable(Page.NodeOf(e), Page.Page.Styled) == FocusRules.IsFocusable(Full.NodeOf(e), Full.Page.Styled), $"{where}: focusable {id}");
                }
            }
        }

        private static string Name(Node n) => n.IsNull ? "-" : n.LocalName + "#" + n.GetAttribute("id");
    }

    [Fact]
    public void AModalOpensAndClosesInPlaceWithFocus()
    {
        var p = new Pair();
        p.Page.Focus(p.Node("after"));
        p.Page.ShowModal(p.Node("d1"));
        Assert.Equal("i1", Ix.IdOf(p.Page.FocusedElement));
        p.Same("modal");
        p.Page.ShowModal(p.Node("d2"));
        Assert.Equal("b2", Ix.IdOf(p.Page.FocusedElement));
        p.Same("nested modal");
        p.Page.ShowPopover(p.Node("p1"));
        p.Same("popover over modals");
        p.Page.CloseDialog(p.Node("d1"));
        p.Same("the outer one closed first");
        p.Page.CloseDialog(p.Node("d2"));
        p.Same("all closed");
        p.Page.HidePopover(p.Node("p1"));
        p.Same("popover hidden");
    }

    [Fact]
    public void ChangesUnderAnOpenModalAllocateNothingInSteadyState()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0;font:14px Liberation Sans}dialog::backdrop{background:#0003}" +
            "input:checked+span{color:red}</style><body><p>behind</p><dialog id=d><input id=c type=checkbox><span>label</span></dialog>");
        InteractivePage p = InteractivePage.Create(md, Options());
        Node Id(string id) => p.NodeOf(md.GetElementById(id));
        p.ShowModal(Id("d"));
        p.Flush();
        Node box = Id("c");
        int n = 0;
        OneRender.TestSupport.Allocation.AssertZero(() => p.SetChecked(box, (n++ & 1) == 0), "a state change in an open modal dialog", warmup: 300, iterations: 100);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void RandomTopLayerChangesEqualABuild(int seed)
    {
        var random = new Random(seed);
        var p = new Pair();
        p.Same("start");
        var removed = new Dictionary<string, (MutableNode Node, MutableNode Parent)>();
        var log = new List<string>();
        for (int step = 0; step < 40; step++)
        {
            string id = Dialogs[random.Next(Dialogs.Length)], pop = random.Next(2) == 0 ? "p1" : "p2";
            int what = random.Next(9);
            MutableNode d = p.Document.GetElementById(id);
            MutableNode q = p.Document.GetElementById(pop);
            bool shown = !d.IsNull && d.GetAttribute("open") is not null;
            log.Add($"{step}:{what} {(what is 4 or 5 ? pop : id)}");
            if (what <= 1 && !d.IsNull && !shown)
            {
                p.Page.ShowModal(p.Page.NodeOf(d));
            }
            else if (what == 2 && !d.IsNull && !shown)
            {
                p.Page.ShowDialog(p.Page.NodeOf(d));
            }
            else if (what == 3 && shown)
            {
                p.Page.CloseDialog(p.Page.NodeOf(d));
            }
            else if (what == 4 && !q.IsNull)
            {
                p.Page.TogglePopover(p.Page.NodeOf(q));
            }
            else if (what == 5 && !q.IsNull)
            {
                p.Page.SetFullscreen(p.Page.NodeOf(q), !p.Page.NodeOf(q).IsNull && random.Next(2) == 0);
            }
            else if (what == 6 && !d.IsNull)
            {
                removed[id] = (d, d.Parent);
                d.Parent.RemoveChild(d);
            }
            else if (what == 7 && d.IsNull && removed.TryGetValue(id, out (MutableNode Node, MutableNode Parent) r))
            {
                r.Parent.AppendChild(r.Node);
            }
            else if (what == 8 && !d.IsNull)
            {
                d.SetAttribute("style", random.Next(3) == 0 ? "display:none" : "height:" + (60 + random.Next(60)) + "px");
            }

            p.Same(string.Join(", ", log));
        }
    }
}
