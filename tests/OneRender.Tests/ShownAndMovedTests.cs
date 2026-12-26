using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>A class change that shows or hides elements, with a move, removal or edit of one of them before the next flush.</summary>
public class ShownAndMovedTests
{
    private const string Head = "<!DOCTYPE html><html class=n><style>.n b{display:none}.h i{display:none}.g #d{display:none}body{margin:0}p{margin:0}</style><body>";
    private const string Body = "<div id=d><b id=b><span id=s>hello</span></b> <i id=i><span>there</span></i></div><div id=e><p id=p>one</p></div>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    public static TheoryData<string> Edits => new()
    {
        "same parent", "other parent", "before sibling", "moved first", "removed and inserted", "taken out and put back before the flush", "text", "attribute",
        "child added", "wrapper moved", "inner moved", "moved out and in",
    };

    [Theory]
    [MemberData(nameof(Edits))]
    public void EqualsAFreshPage(string edit)
    {
        foreach (string cls in new[] { "", "h", "n h", "g" })
        {
            foreach (bool classFirst in new[] { true, false })
            {
                MutableDocument md = MutableDocument.Parse(Head + Body);
                using InteractivePage p = InteractivePage.Create(md, Options());
                p.Flush();

                // And back: what was shown is hidden again, and moved again.
                foreach (string to in new[] { cls, "n", cls })
                {
                    if (classFirst)
                    {
                        md.DocumentElement.SetAttribute("class", to);
                    }

                    Apply(md, edit);
                    md.DocumentElement.SetAttribute("class", to);
                    p.Flush();
                    AssertFresh(p, md, $"{edit}, class '{to}', class first {classFirst}");
                }
            }
        }
    }

    [Fact]
    public void AnElementAndItsAncestorCanTradePlacesInOneFlush()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body><div id=a>a<div id=b>b<div id=c>c</div></div></div>");
        using InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode body = md.Root.QuerySelector("body"), a = md.Root.QuerySelector("#a"), c = md.Root.QuerySelector("#c");
        body.AppendChild(c);
        c.AppendChild(a);
        p.Flush();
        AssertFresh(p, md, "traded places");
    }

    // The span arrives in an element whose class change shows it as its children, and a child shown the same way then moves on.
    [Fact]
    public void AChildShownAsItsChildrenLeavesNoBoxWhereItWas()
    {
        MutableDocument md = MutableDocument.Parse(
            "<!DOCTYPE html><style>body{margin:0}.h b{display:none}.c b{display:contents}</style><html class=h><body><i><b id=o></b></i><span id=s><i id=t></i><b id=m>moved</b></span>");
        using InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        md.Root.QuerySelector("#o").AppendChild(md.Root.QuerySelector("#s"));
        md.DocumentElement.SetAttribute("class", "h c");
        p.Flush();
        AssertFresh(p, md, "moved in");
        md.Root.QuerySelector("#t").AppendChild(md.Root.QuerySelector("#m"));
        p.Flush();
        AssertFresh(p, md, "child moved on");
    }

    private const string Random =
        "<!DOCTYPE html><style>body{margin:0;font:12px Liberation Sans}p{margin:0}.h b{display:none}.i i{display:none}.g>div{display:none}.c b{display:contents}" +
        ".f span{display:flex}.w em{display:block}em{display:none}</style><body>";

    // Several edits before each flush: classes on ancestors decide what is displayed while the elements under them move, go and come.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(47)]
    public void RandomMovesUnderAncestorClassChangesEqualAFreshPage(int seed)
    {
        var rng = new System.Random(seed);
        var body = new System.Text.StringBuilder(Random);
        for (int k = 0; k < 3; k++)
        {
            body.Append($"<div id=d{k} class='h w'><section id=c{k}><b>bold <span>in</span></b> <i>it <em>deep</em></i><p>p {k}</p></section><b><span>b{k}</span></b></div>");
        }

        MutableDocument md = MutableDocument.Parse(body.ToString());
        using InteractivePage p = InteractivePage.Create(md, Options());
        string[] classes = ["h", "i", "g", "c", "f", "w"];
        for (int step = 0; step < 80; step++)
        {
            var log = new System.Text.StringBuilder();
            for (int edits = rng.Next(2, 6); edits > 0; edits--)
            {
                List<MutableNode> all = Elements(md);
                all.Add(md.Root.QuerySelector("body"));
                MutableNode x = all[rng.Next(all.Count)], y = all[rng.Next(all.Count)];
                int kind = rng.Next(6);
                if (kind <= 1)
                {
                    (rng.Next(3) == 0 ? md.DocumentElement : y).ToggleClass(classes[rng.Next(classes.Length)]);
                }
                else if (kind <= 3 && x.LocalName != "body" && !Holds(x, y))
                {
                    y.InsertBefore(x, rng.Next(2) == 0 ? y.FirstChild : default);
                }
                else if (kind == 4 && x.LocalName != "body" && all.Count > 12)
                {
                    x.Remove();
                }
                else
                {
                    MutableNode b = md.CreateElement(rng.Next(2) == 0 ? "b" : "i");
                    b.AppendChild(md.CreateTextNode("new"));
                    y.AppendChild(b);
                }

                log.Append(kind);
            }

            p.Flush();
            AssertFresh(p, md, $"seed {seed}, step {step}, edits {log}");
        }
    }

    private static bool Holds(MutableNode ancestor, MutableNode node)
    {
        for (; !node.IsNull; node = node.Parent)
        {
            if (node == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    // The elements under the body.
    private static List<MutableNode> Elements(MutableDocument md)
    {
        var found = new List<MutableNode>();
        var stack = new Stack<MutableNode>([md.Root.QuerySelector("body")]);
        while (stack.Count > 0)
        {
            for (MutableNode c = stack.Pop().FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == NodeKind.Element)
                {
                    found.Add(c);
                    stack.Push(c);
                }
            }
        }

        return found;
    }

    private static void Apply(MutableDocument md, string edit)
    {
        foreach (string id in new[] { "#b", "#i" })
        {
            MutableNode x = md.Root.QuerySelector(id), d = md.Root.QuerySelector("#d"), e = md.Root.QuerySelector("#e");
            MutableNode parent = x.Parent;
            switch (edit)
            {
                case "same parent": parent.AppendChild(x); break;
                case "other parent": (parent.GetAttribute("id") == "d" ? e : d).AppendChild(x); break;
                case "before sibling": e.InsertBefore(x, e.FirstChild); break;
                case "moved first": parent.InsertBefore(x, parent.FirstChild); break;
                case "removed and inserted": x.Remove(); parent.AppendChild(x); break;
                case "taken out and put back before the flush": MutableNode next = x.NextSibling; x.Remove(); parent.InsertBefore(x, next); break;
                case "text": MutableNode text = x.FirstChild.FirstChild; text.SetData(text.Data + " more"); break;
                case "attribute": x.FirstChild.SetAttribute("style", x.FirstChild.GetAttribute("style") is null ? "font-size:30px" : ""); break;
                case "child added": x.AppendChild(md.CreateTextNode(" new")); break;
                case "wrapper moved": md.Root.QuerySelector("body").AppendChild(parent); break;
                case "moved out and in": (x.Parent.GetAttribute("id") == "e" ? d : e).InsertBefore(x, (x.Parent.GetAttribute("id") == "e" ? d : e).FirstChild); break;
                case "inner moved": x.AppendChild(x.FirstChild); e.AppendChild(x); break;
            }
        }
    }

    private static void AssertFresh(InteractivePage p, MutableDocument md, string where)
    {
        using InteractivePage fresh = InteractivePage.Create(md, Options());
        string Drawn(InteractivePage page)
        {
            var list = new DisplayList();
            page.Page.Paint(list);
            var sb = new System.Text.StringBuilder(where).Append('\n').Append(page.Page.Fragments.Dump());
            for (int i = 0; i < list.Count; i++)
            {
                sb.Append(list[i].Kind).Append(' ').Append(list[i].RootBounds).Append('\n');
            }

            return sb.ToString();
        }

        Assert.Equal(Drawn(fresh), Drawn(p));
    }
}
