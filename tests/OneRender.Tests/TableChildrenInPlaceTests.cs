using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Rows, row groups, cells, captions and columns that come, go and move in a table leave the page as building it does, without building
/// it again, in the document and in a shadow tree.
/// </summary>
public class TableChildrenInPlaceTests
{
    private const string Css = "body{margin:0;font:13px Liberation Sans}table{width:380px}#a{border-collapse:collapse}#a td,#a th{border:2px solid #777}" +
        "#a caption{caption-side:bottom}#c{table-layout:fixed}col.w{width:90px}col.h{background:#dde}.row{display:table-row}.cell{display:table-cell}" +
        ".tb{display:table;border-spacing:3px}tr:nth-child(odd){background:#eee}td:first-child{color:#036}";

    private const string Tables =
        "<p>before</p>" +
        "<table id=a><caption>cap</caption><colgroup><col class=w><col></colgroup><thead><tr><th>h1</th><th>h2</th></tr></thead>" +
        "<tbody><tr><td rowspan=2>one</td><td>two</td></tr><tr><td>three</td></tr></tbody><tfoot><tr><td colspan=2>foot</td></tr></tfoot></table>" +
        "<table id=b cellpadding=6 border=1><tr><td>b1</td><td>b2</td></tr></table>" +
        "<table id=c></table>" +
        "<div class=tb id=d><div class=row><div class=cell>d1</div><div class=cell>d2</div></div></div>" +
        "<p>after</p>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 500 };

    private static MutableNode Make(MutableDocument md, Random random, int step, int depth)
    {
        MutableNode E(string tag, params MutableNode[] children)
        {
            MutableNode e = md.CreateElement(tag);
            foreach (MutableNode c in children)
            {
                e.AppendChild(c);
            }

            return e;
        }

        MutableNode T(string text) => md.CreateTextNode(text);
        MutableNode Cell()
        {
            MutableNode td = E(random.Next(5) == 0 ? "th" : "td", T(random.Next(4) == 0 ? "a longer cell text that wraps " + step : "c" + step));
            if (random.Next(8) == 0)
            {
                td.SetAttribute(random.Next(2) == 0 ? "colspan" : "rowspan", "2");
            }

            return td;
        }

        MutableNode Row() => random.Next(2) == 0 ? E("tr", Cell()) : E("tr", Cell(), Cell());
        switch (random.Next(14))
        {
            case 0:
            case 1:
                return Row();
            case 2:
            case 3:
                return Cell();
            case 4:
                return E(random.Next(3) switch { 0 => "thead", 1 => "tfoot", _ => "tbody" }, Row());
            case 5:
                return E("caption", T("caption " + step));
            case 6:
            {
                MutableNode col = E("col");
                col.SetAttribute("class", random.Next(2) == 0 ? "w" : "h");
                if (random.Next(4) == 0)
                {
                    col.SetAttribute("span", "2");
                }

                return random.Next(2) == 0 ? col : E("colgroup", col);
            }

            case 7:
                return T(random.Next(3) == 0 ? " " : "loose " + step);
            case 8:
                return E(random.Next(2) == 0 ? "div" : "span", T("box " + step));
            case 9:
            {
                MutableNode e = E("div", T("as " + step));
                e.SetAttribute("class", random.Next(2) == 0 ? "row" : "cell");
                return e;
            }

            case 10 when depth == 0:
            {
                MutableNode t = E("table", Row());
                if (random.Next(2) == 0)
                {
                    t.SetAttribute("cellpadding", "4");
                    t.SetAttribute("border", random.Next(2) == 0 ? "0" : "2");
                }

                return t;
            }

            case 11:
                return E("slot");
            case 12:
                return E("colgroup");
            default:
                return Row();
        }
    }

    private static void Collect(MutableNode node, List<MutableNode> into)
    {
        into.Add(node);
        for (MutableNode c = node.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Element && c.LocalName != "slot")
            {
                Collect(c, into);
            }
        }
    }

    private static List<MutableNode> Children(MutableNode node)
    {
        var children = new List<MutableNode>();
        for (MutableNode c = node.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            children.Add(c);
        }

        return children;
    }

    private static bool Inside(MutableNode node, MutableNode ancestor)
    {
        for (MutableNode a = node; !a.IsNull; a = a.Parent)
        {
            if (a.Equals(ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static (MutableDocument, MutableNode Root) Parse(bool shadow)
    {
        MutableDocument md = MutableDocument.Parse($"<!DOCTYPE html><html lang=en><head><style>{Css}</style></head><body><div id=host><b>light </b>content</div></body></html>");
        MutableNode host = md.GetElementById("host");
        if (!shadow)
        {
            host.SetInnerHtml("<div>" + Tables + "</div>");
            return (md, host.FirstChild);
        }

        MutableNode root = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        root.SetInnerHtml($"<style>{Css}</style><div>{Tables}</div>");
        return (md, root.LastChild);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(7, false)]
    [InlineData(8, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(7, true)]
    [InlineData(8, true)]
    public void RandomEditsInTablesEqualABuild(int seed, bool shadow)
    {
        var random = new Random(seed);
        (MutableDocument md, MutableNode root) = Parse(shadow);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        HtmlPage page = p.Page;
        var log = new List<string>();
        for (int step = 0; step < 50; step++)
        {
            var all = new List<MutableNode>();
            Collect(root, all);
            var parents = all.FindAll(n => n.LocalName is "table" or "tbody" or "thead" or "tfoot" or "tr" or "colgroup" || n.GetAttribute("class") is "tb" or "row");
            if (parents.Count == 0)
            {
                break;
            }

            MutableNode at = parents[random.Next(parents.Count)];
            List<MutableNode> children = Children(at);
            int what = random.Next(10);
            log.Add($"{step}: {at.LocalName} #{parents.IndexOf(at)} of {children.Count} op {what}");
            if (what <= 3 || children.Count == 0)
            {
                MutableNode made = Make(md, random, step, 0);
                at.InsertBefore(made, children.Count == 0 || random.Next(2) == 0 ? default : children[random.Next(children.Count)]);
                log[^1] += " " + (made.Kind == NodeKind.Element ? made.LocalName : "text");
            }
            else if (what == 4 && children.Count > 0)
            {
                children[random.Next(children.Count)].Remove();
            }
            else if (what == 5)
            {
                foreach (MutableNode c in children)
                {
                    c.Remove();
                }

                at.AppendChild(Make(md, random, step, 0));
                at.AppendChild(Make(md, random, step, 0));
            }
            else if (what == 6 && children.Count > 1)
            {
                at.InsertBefore(children[^1], children[0]);
            }
            else if (what == 7)
            {
                MutableNode other = all[random.Next(all.Count)];
                MutableNode to = parents[random.Next(parents.Count)];
                if (!other.Equals(root) && !Inside(to, other))
                {
                    to.AppendChild(other);
                    log[^1] += " moved " + other.LocalName + " into " + to.LocalName;
                }
            }
            else if (what == 8 && children.FindIndex(c => c.Kind == NodeKind.Text) is >= 0 and int t)
            {
                children[t].SetData(random.Next(3) switch { 0 => "", 1 => "  ", _ => "changed " + step });
            }
            else
            {
                at.SetAttribute("style", random.Next(2) == 0 ? "color:#900" : "height:40px");
            }

            StructuralEditEqualityTests.AssertSameAsFresh(p, md, string.Join(", ", log), Options());
            Assert.True(ReferenceEquals(page, p.Page), string.Join(", ", log) + ": " + p.LastMutationRebuildReason);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplacingTheRowsKeepsThePage(bool shadow)
    {
        (MutableDocument md, MutableNode root) = Parse(shadow);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        HtmlPage page = p.Page;
        var all = new List<MutableNode>();
        Collect(root, all);
        MutableNode table = all.Find(n => n.GetAttribute("id") == "c");
        for (int step = 0; step < 5; step++)
        {
            foreach (MutableNode c in Children(table))
            {
                c.Remove();
            }

            for (int i = 0; i < 2; i++)
            {
                MutableNode tr = md.CreateElement("tr"), td = md.CreateElement("td");
                td.AppendChild(md.CreateTextNode("cell " + step));
                tr.AppendChild(td);
                table.AppendChild(tr);
            }

            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "step " + step, Options());
            Assert.True(ReferenceEquals(page, p.Page), p.LastMutationRebuildReason);
        }
    }

    [Fact]
    public void ARowMovedBetweenTablesTakesTheCellPaddingOfItsNewTable()
    {
        (MutableDocument md, MutableNode root) = Parse(false);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        HtmlPage page = p.Page;
        var all = new List<MutableNode>();
        Collect(root, all);
        MutableNode padded = all.Find(n => n.GetAttribute("id") == "b"), plain = all.Find(n => n.GetAttribute("id") == "c");
        MutableNode row = padded.FirstChild.FirstChild;
        plain.AppendChild(row);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "out of the padded table", Options());
        padded.FirstChild.AppendChild(row);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "back", Options());
        padded.Remove();
        plain.AppendChild(md.CreateElement("tr"));
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "table removed", Options());
        Assert.True(ReferenceEquals(page, p.Page), p.LastMutationRebuildReason);
    }

    // A color changes nothing in a layout but the collapsed borders, which take theirs from the parts of the table.
    [Theory]
    [InlineData("td")]
    [InlineData("tr")]
    [InlineData("tbody")]
    [InlineData("col")]
    [InlineData("table")]
    public void AColorChangeReachesCollapsedBorders(string tag)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0}table{border-collapse:collapse;border:1px solid}td,tr,tbody,col{border:2px solid}</style>"
            + "<table><colgroup><col><col></colgroup><tbody><tr><td>one</td><td>two</td></tr><tr><td>three</td></tr></tbody></table>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        md.Root.QuerySelector(tag).SetAttribute("style", "color:#900");
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, tag, Options());
    }

    [Fact]
    public void FocusAndScrollingStayWhenRowsAreAdded()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><table id=t><tr id=r><td><div id=s style=height:30px;overflow:auto><p>a</p><p>b</p><p>c</p></div></td><td><input id=i></td></tr></table>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        p.Focus(Ix.Id(p, "i"));
        Assert.True(p.ScrollElementTo(Ix.Id(p, "s"), 0, 20));
        HtmlPage page = p.Page;
        MutableNode row = md.CreateElement("tr"), cell = md.CreateElement("td");
        cell.AppendChild(md.CreateTextNode("new"));
        row.AppendChild(cell);
        md.GetElementById("r").Parent.InsertBefore(row, md.GetElementById("r"));
        md.GetElementById("r").AppendChild(md.CreateElement("td"));
        p.Flush();
        Assert.True(ReferenceEquals(page, p.Page), p.LastMutationRebuildReason);
        Assert.Equal("i", Ix.IdOf(p.FocusedElement));
        Assert.Equal(20, p.Layout.ScrollTop(Ix.Id(p, "s")));
    }
}
