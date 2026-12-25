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

/// <summary>
/// Inserting, removing and moving elements, showing and hiding them, and opening a details element, leave a page that follows a mutable
/// document exactly as a page built from the same document is: styles, boxes, layout, painted items and what hit testing answers. The
/// selectors that reach siblings (adjacent and general sibling, :nth-child, :first/last-child, :only-child, :empty, :has) are in the sheet.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class StructuralEditEqualityTests
{
    internal const string Head =
        "<!DOCTYPE html><html><head><style>" +
        "html,body{margin:0}*{box-sizing:border-box}body{font:14px Liberation Sans}.h{display:none}.up{list-style-type:upper-roman}.alpha{list-style-type:lower-alpha}.c{display:contents}" +
        "ul{margin:0;padding-left:20px}li{height:18px}li:nth-child(odd){background:#eef}li:first-child{font-weight:bold}li+li{color:#335}li:last-child{border-bottom:1px solid #000}li:only-child{color:#a00}li~li:nth-last-child(2){background:#fed}" +
        "#flex{display:flex;gap:6px}#flex>div{flex:1 1 30%;height:24px;background:#9c9}#flex>div:nth-child(3n+1){flex-grow:2}" +
        "#grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(90px,1fr));gap:4px}#grid>div{height:20px;background:#99c}#grid>div:last-child{background:#c99}" +
        "#nest div{padding:2px 4px;border:1px solid #888}#nest div:empty{height:8px;background:#fcc}#nest div:has(> .on){background:#ffd}.on{outline:1px solid #a0a}" +
        "#rows>div{height:16px;margin:1px 0}#rows>div:first-child{margin-top:9px}#rows>div+div{border-top:1px solid #ccc}" +
        "#stack{height:80px;overflow:auto}.z{position:relative;z-index:2;margin-top:-6px;background:#ffc;opacity:.8}#stack>div.t{transform:translateY(3px);margin-top:3px;background:#cff}" +
        "details{margin:3px 0}details>summary{height:20px}details p{margin:2px;height:18px;background:#dfe}" +
        "table{border-collapse:collapse}td,th{border:1px solid #666;padding:2px 6px}tr:nth-child(even) td{background:#eee}" +
        "</style></head><body>";

    internal const string Body =
        "<ul id=list><li>one</li><li>two</li><li>three</li><li>four</li><li>five</li></ul>" +
        "<ol id=ol><li>a</li><li>b</li><li>c</li><li>d</li></ol>" +
        "<div id=flex><div>a</div><div>b</div><div>c</div><div>d</div></div>" +
        "<div id=grid><div>1</div><div>2</div><div>3</div><div>4</div><div>5</div></div>" +
        "<div id=nest><div id=n1><div id=n2>x</div><div id=n3></div></div><div id=n4>y<div class=on>z</div></div></div>" +
        "<div id=rows><div>r1</div><div>r2</div><div>r3</div><div>r4</div></div>" +
        "<div id=stack><div class=z>z1</div><div class=z>z2</div><div>plain</div></div>" +
        "<details id=d1><summary>First</summary><p>one</p><p>two</p></details>" +
        "<details id=d2 open><summary>Second</summary><p>three</p></details>" +
        "<table id=tab><tbody><tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr><tr><td>e</td><td>f</td></tr></tbody></table>" +
        "<div id=tail>tail</div></body></html>";

    internal static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 700 };

    internal static MutableNode Find(MutableDocument md, string id)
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

    internal static string Describe(InteractivePage p) => p.Page.Styled.Dump() + "\n--\n" + p.Page.Boxes.Dump() + "\n--\n" + p.Page.Fragments.Dump() + "\n--\n" + Overflows(p.Page.Fragments);

    // The dump leaves out what scrolls: each fragment's scrollable overflow, in tree order.
    private static string Overflows(FragmentTree tree)
    {
        var sb = new System.Text.StringBuilder();
        var next = new Stack<int>();
        if (tree.Count > 0)
        {
            next.Push(0);
        }

        while (next.Count > 0)
        {
            int f = next.Pop();
            sb.Append(tree.OverflowOf(f).ToString()).Append('\n');
            for (int c = tree.FirstChildOf(f); c >= 0; c = tree.NextSiblingOf(c))
            {
                next.Push(c);
            }
        }

        return sb.ToString();
    }

    internal static void AssertSameAsFresh(InteractivePage p, MutableDocument md, string where, HtmlPageOptions? options = null, Action<InteractivePage>? settle = null, InteractivePage? fresh = null)
    {
        p.Flush();
        Assert.Null(p.Page.Boxes.CheckLinks());
        options ??= Options();
        fresh ??= InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), options);
        settle?.Invoke(p);
        settle?.Invoke(fresh);
        string a = Describe(p), b = Describe(fresh);
        if (!string.Equals(a, b, StringComparison.Ordinal))
        {
            string[] x = a.Split('\n'), y = b.Split('\n');
            int n = 0;
            while (n < x.Length && n < y.Length && x[n] == y[n])
            {
                n++;
            }

            Assert.Fail($"{where}: first difference at line {n}\n incremental: {(n < x.Length ? x[n] : "(end)")}\n fresh:       {(n < y.Length ? y[n] : "(end)")}");
        }

        ScrollRangeEquality.AssertSame(p.Page, fresh.Page, options.ViewportWidth, options.ViewportHeight, where);
        var la = new DisplayList();
        var lb = new DisplayList();
        p.Page.Paint(la);
        fresh.Page.Paint(lb);
        Assert.True(la.Count == lb.Count, where + ": display list length " + la.Count + " vs " + lb.Count);
        for (int k = 0; k < la.Count; k++)
        {
            Assert.True(la[k].Kind == lb[k].Kind && la[k].ContentHash == lb[k].ContentHash && la[k].ContextHash == lb[k].ContextHash && la[k].RootBounds == lb[k].RootBounds,
                where + ": item " + k + " " + la[k].Kind + " " + la[k].RootBounds + " vs " + lb[k].RootBounds);
        }

        for (double y = 3; y < 700; y += 17)
        {
            for (double x = 5; x < 500; x += 61)
            {
                bool ha = p.Hits.HitTest(x, y, out HitResult ra), hb = fresh.Hits.HitTest(x, y, out HitResult rb);
                Assert.True(ha == hb && (!ha || ra.Node.Index == rb.Node.Index), $"{where}: hit test at {x},{y}");
            }
        }
    }

    private static int Count(MutableNode n)
    {
        int k = 0;
        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            k++;
        }

        return k;
    }

    private static MutableNode Nth(MutableNode n, int i)
    {
        MutableNode c = n.FirstChild;
        while (i-- > 0 && !c.IsNull)
        {
            c = c.NextSibling;
        }

        return c;
    }

    private static bool HasId(MutableNode n) => n.Kind == NodeKind.Element && n.GetAttribute("id") is not null;

    private static bool IsInside(MutableNode container, MutableNode moved)
    {
        for (MutableNode a = container; !a.IsNull; a = a.Parent)
        {
            if (a.Equals(moved))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly string[] Lists = ["list", "ol", "flex", "grid", "n1", "nest", "rows", "stack"];

    internal static void Edit(MutableDocument md, Random rng, bool includeDetails)
    {
        MutableNode c = Find(md, Lists[rng.Next(Lists.Length)]);
        switch (rng.Next(includeDetails ? 9 : 7))
        {
            case 0:
            case 1:
            {
                MutableNode n = md.CreateElement(c.LocalName is "ul" or "ol" ? "li" : "div");
                if (rng.Next(3) > 0)
                {
                    n.AppendChild(md.CreateTextNode("t" + rng.Next(100)));
                }

                if (rng.Next(4) == 0)
                {
                    n.SetAttribute("class", rng.Next(3) switch { 0 => "on", 1 => "h", _ => c.LocalName == "div" && c.GetAttribute("id") == "stack" ? (rng.Next(2) == 0 ? "z" : "t") : "on" });
                }

                c.InsertBefore(n, Nth(c, rng.Next(Count(c) + 1)));
                break;
            }

            case 2:
                if (Count(c) > 0 && Nth(c, rng.Next(Count(c))) is { } victim && !HasId(victim))
                {
                    c.RemoveChild(victim);
                }

                break;
            case 3:
            {
                MutableNode to = Find(md, Lists[rng.Next(Lists.Length)]);
                if (Count(c) > 0)
                {
                    MutableNode m = Nth(c, rng.Next(Count(c)));
                    if (!IsInside(to, m) && !HasId(m))
                    {
                        to.InsertBefore(m, Nth(to, rng.Next(Count(to) + 1)));
                    }
                }

                break;
            }

            case 4:
            case 5:
                if (Count(c) > 0)
                {
                    // Show or hide a child, with a class, a style attribute or display: contents.
                    MutableNode k = Nth(c, rng.Next(Count(c)));
                    if (k.Kind == NodeKind.Element)
                    {
                        switch (rng.Next(4))
                        {
                            case 0: k.ToggleClass("h"); break;
                            case 1: k.SetAttribute("style", k.GetAttribute("style") is null or "" ? "display:none" : ""); break;
                            case 2: k.ToggleClass(rng.Next(3) switch { 0 => "c", 1 => "up", _ => "alpha" }); break;
                            default: k.SetAttribute("style", "display:" + (rng.Next(2) == 0 ? "block" : "flex")); break;
                        }
                    }
                }

                break;
            case 6:
                if (Count(c) > 0)
                {
                    MutableNode k = Nth(c, rng.Next(Count(c)));
                    if (k.Kind == NodeKind.Element)
                    {
                        k.ToggleClass("on");
                    }
                }

                break;
            default:
            {
                MutableNode d = Find(md, rng.Next(2) == 0 ? "d1" : "d2");
                if (d.HasAttribute("open"))
                {
                    d.RemoveAttribute("open");
                }
                else
                {
                    d.SetAttribute("open", "");
                }

                break;
            }
        }
    }

    [Fact]
    public void ShowingAndHidingAnElementAndOpeningDetailsAreShownInPlace()
    {
        MutableDocument md = MutableDocument.Parse(Head + Body);
        var p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "start");
        MutableNode rows = Find(md, "rows");
        rows.FirstChild.SetAttribute("style", "display:none");
        AssertSameAsFresh(p, md, "hide first");
        rows.FirstChild.SetAttribute("style", "");
        AssertSameAsFresh(p, md, "show first");
        Nth(rows, 2).ToggleClass("h");
        AssertSameAsFresh(p, md, "hide third by class");
        Find(md, "n1").ToggleClass("h");
        AssertSameAsFresh(p, md, "hide a subtree");
        Find(md, "n1").ToggleClass("h");
        AssertSameAsFresh(p, md, "show a subtree");
        Find(md, "n1").ToggleClass("c");
        AssertSameAsFresh(p, md, "display: contents");
        Find(md, "d1").SetAttribute("open", "");
        AssertSameAsFresh(p, md, "open details");
        Find(md, "d2").RemoveAttribute("open");
        AssertSameAsFresh(p, md, "close details");
        Assert.Equal(0, p.MutationRebuildCount);
    }

    [Fact]
    public void InsertingAndMovingListItemsInAnOrderedListRenumbersInPlaceAndMarkersEqualAFreshPage()
    {
        MutableDocument md = MutableDocument.Parse(Head + Body);
        var p = InteractivePage.Create(md, Options());
        MutableNode ol = Find(md, "ol");
        MutableNode li = md.CreateElement("li");
        li.AppendChild(md.CreateTextNode("new"));
        ol.InsertBefore(li, ol.FirstChild.NextSibling);
        AssertSameAsFresh(p, md, "insert li");
        ol.AppendChild(ol.FirstChild);
        AssertSameAsFresh(p, md, "move li to the end");
        MutableNode list = Find(md, "list");
        list.InsertBefore(ol.FirstChild, list.FirstChild);
        AssertSameAsFresh(p, md, "move li to another list");
        ol.RemoveChild(ol.LastChild);
        AssertSameAsFresh(p, md, "remove li");
        ol.FirstChild.ToggleClass("up");
        AssertSameAsFresh(p, md, "restyle li");
        Assert.Equal(0, p.MutationRebuildCount);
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
    public void SeededRandomStructuralEditsEqualAFreshPage(int seed) => RunRandom(seed, 50);

    // As many more seeds as ONERENDER_EDIT_SEEDS asks for.
    [Theory]
    [MemberData(nameof(EditSeeds.More), MemberType = typeof(EditSeeds))]
    public void MoreSeededRandomStructuralEditsEqualAFreshPage(int seed) => RunRandom(seed, 50);

    /// <summary>Random structural edits (list, flex, grid, nested, ordered list, stacking, details, display toggles) on a page that follows a mutable document, each step compared with a fresh page.</summary>
    internal static void RunRandom(int seed, int steps)
    {
        MutableDocument md = MutableDocument.Parse(Head + Body);
        var p = InteractivePage.Create(md, Options());
        var rng = new Random(seed);
        var styles = new Random(~seed);
        var reasons = new SortedSet<string>();
        for (int step = 0; step < steps; step++)
        {
            int edits = rng.Next(1, 4);
            for (int k = 0; k < edits; k++)
            {
                Edit(md, rng, includeDetails: true);
                StyleFlushTests.MaybeFlushStyles(p, md, styles, Options(), $"seed {seed} step {step} edit {k}");
            }

            int before = p.MutationRebuildCount;
            AssertSameAsFresh(p, md, $"seed {seed} step {step}");
            if (p.MutationRebuildCount != before)
            {
                reasons.Add(p.LastMutationRebuildReason ?? "?");
            }
        }

        Assert.True(p.MutationRebuildCount == 0, "built again: " + string.Join("; ", reasons));
    }

    // Groups with more rows than a margin scan of the whole group would allow: edits inside one are laid out on the group alone, the groups after it moved.
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    public void EditsInLongGroupsAreLaidOutOnTheGroupAndEqualAFreshPage(int seed, int sheet)
    {
        string[] sheets =
        [
            ".g{margin:0}.r{margin:0;height:18px}",
            ".g{margin:0}.r{margin:0;height:18px}.r:nth-child(even){background:#eee}.r+.r{border-top:1px solid #ccc}.r:last-child{color:#c00}.r:first-child{margin-top:0}.r~.r:nth-last-child(2){color:#06c}",
        ];
        var sb = new StringBuilder("<!DOCTYPE html><style>html,body{margin:0}body{font:12px Liberation Sans}.h{display:none}" + sheets[sheet] + "</style><body>");
        for (int g = 0; g < 2; g++)
        {
            sb.Append("<div class=g id=g").Append(g).Append('>');
            for (int i = 0; i < 1100; i++)
            {
                sb.Append("<div class=r>Row ").Append(g).Append('.').Append(i).Append("</div>");
            }

            sb.Append("</div>");
        }

        sb.Append("<div id=tail>tail</div></body>");
        MutableDocument md = MutableDocument.Parse(sb.ToString());
        var p = InteractivePage.Create(md, Options());
        var rng = new Random(seed);
        for (int step = 0; step < 24; step++)
        {
            MutableNode g = Find(md, rng.Next(2) == 0 ? "g0" : "g1");
            int count = Count(g);
            switch (rng.Next(5))
            {
                case 0:
                case 1:
                {
                    MutableNode n = md.CreateElement("div");
                    n.SetAttribute("class", "r");
                    n.AppendChild(md.CreateTextNode("new " + step));
                    g.InsertBefore(n, Nth(g, rng.Next(count + 1)));
                    break;
                }

                case 2:
                    g.RemoveChild(Nth(g, rng.Next(count)));
                    break;
                case 3:
                    g.InsertBefore(Nth(g, rng.Next(count)), Nth(g, rng.Next(count + 1)));
                    break;
                default:
                    Nth(g, rng.Next(count)).ToggleClass("h");
                    break;
            }

            AssertSameAsFresh(p, md, $"seed {seed} sheet {sheet} step {step}");
        }

        Assert.Equal(0, p.MutationRebuildCount);
        Assert.True(p.Page.Updater!.ContainedLayouts > 0, "no edit was laid out on the group alone");
    }

    // Text and inline elements that come, go and change inside a line of text beside blocks: only the inline element's boxes are made again.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void InlineContentEditsInALineOfTextEqualAFreshPage(int seed)
    {
        const string page = "<!DOCTYPE html><style>html,body{margin:0}body{font:14px/20px Liberation Sans}.r{height:18px;margin:0}b{color:#a00}.big{font-size:20px}</style><body>" +
            "<button id=bt>go</button> <label id=lb for=f>Name</label><input id=f value=hello style='width:120px'> <span id=sp>one <b id=bb>two</b> three</span>" +
            "<div id=ed>block</div><div class=r>a</div><div class=r>b</div><p id=after>tail text</p></body>";
        MutableDocument md = MutableDocument.Parse(page);
        var p = InteractivePage.Create(md, Options());
        var rng = new Random(seed);
        string[] words = ["Name", "A longer label that may wrap onto a second line when the page is narrow enough to need it", "x", " lead", "trail ", "  ", "", "ü ñ"];
        for (int step = 0; step < 40; step++)
        {
            MutableNode target = Find(md, rng.Next(3) switch { 0 => "lb", 1 => "bb", _ => "sp" });
            if (target.IsNull)
            {
                continue;
            }

            switch (rng.Next(4))
            {
                case 0:
                    target.SetTextContent(words[rng.Next(words.Length)]);
                    break;
                case 1:
                    target.AppendChild(md.CreateTextNode(words[rng.Next(words.Length)]));
                    break;
                case 2:
                {
                    MutableNode e = md.CreateElement(rng.Next(2) == 0 ? "i" : "div");
                    e.AppendChild(md.CreateTextNode("n" + step));
                    target.AppendChild(e);
                    break;
                }

                default:
                    if (!target.FirstChild.IsNull)
                    {
                        target.RemoveChild(target.FirstChild);
                    }

                    break;
            }

            AssertSameAsFresh(p, md, $"seed {seed} step {step}");
        }
    }

    /// <summary>Items added to, removed from and moved in numbered lists (plain, start, reversed, upper-roman, nested) renumber where they stand and equal a fresh page.</summary>
    [Theory]
    [InlineData("<ol id=o>")]
    [InlineData("<ol id=o start=7>")]
    [InlineData("<ol id=o class=up>")]
    [InlineData("<ol id=o style='list-style-type:lower-alpha'>")]
    public void NumberedListsRenumberInPlace(string open)
    {
        var sb = new StringBuilder(Head).Append(open);
        for (int i = 0; i < 24; i++)
        {
            sb.Append(i == 12 ? "<li>n<ol><li>x</li><li>y</li></ol></li>" : "<li>item " + i + "</li>");
        }

        sb.Append("</ol><div id=tail>t</div></body></html>");
        MutableDocument md = MutableDocument.Parse(sb.ToString());
        var p = InteractivePage.Create(md, Options());
        MutableNode ol = Find(md, "o");
        var rng = new Random(5);
        for (int step = 0; step < 30; step++)
        {
            switch (rng.Next(4))
            {
                case 0:
                    MutableNode li = md.CreateElement("li");
                    li.AppendChild(md.CreateTextNode("new " + step));
                    ol.InsertBefore(li, Nth(ol, rng.Next(Count(ol) + 1)));
                    break;
                case 1:
                    if (Count(ol) > 3)
                    {
                        Nth(ol, rng.Next(Count(ol))).Remove();
                    }

                    break;
                case 2:
                    MutableNode a = Nth(ol, rng.Next(Count(ol)));
                    ol.InsertBefore(a, Nth(ol, rng.Next(Count(ol))));
                    break;
                default:
                    // Another item takes the place of one removed.
                    MutableNode b = Nth(ol, rng.Next(Count(ol)));
                    ol.InsertBefore(b, default);
                    break;
            }

            int before = p.MutationRebuildCount;
            AssertSameAsFresh(p, md, $"{open} step {step}");
            Assert.True(before == p.MutationRebuildCount, $"{open} step {step} built again: {p.LastMutationRebuildReason}");
        }
    }
}
