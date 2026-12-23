using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Image;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Attaching a root, assigning nodes to slots and switching to fallback content are shown in place, equal to a fresh page.</summary>
public class ShadowIncrementalTests
{
    private const string Head =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}*{box-sizing:border-box}body{font:14px Liberation Sans}" +
        ".k{display:block;height:10px;background:#9c9}.p{padding:3px;background:#ccf}</style></head><body>";

    private const string Body =
        "<div id=h1><span id=a slot=x class=k>a</span><span id=b class=k>b</span><span id=c slot=x class=k>c</span></div>" +
        "<div id=h2><template shadowrootmode=open><div class=p><slot name=x><i id=fb class=k>fallback</i></slot><slot></slot></div></template>" +
        "<span id=d slot=x class=k>d</span><span id=e class=k>e</span></div><p id=tail>tail</p></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 400 };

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

            if (n.Kind == NodeKind.Element && !n.ShadowRoot.IsNull)
            {
                stack.Push(n.ShadowRoot);
            }
        }

        return default;
    }

    private static string Describe(InteractivePage p) => p.Page.Styled.Dump() + "\n--\n" + p.Page.Boxes.Dump() + "\n--\n" + p.Page.Fragments.Dump();

    private static void AssertSameAsFresh(InteractivePage p, MutableDocument md, string where)
    {
        p.Flush();
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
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

        var la = new DisplayList();
        var lb = new DisplayList();
        p.Page.Paint(la);
        fresh.Page.Paint(lb);
        Assert.True(la.Count == lb.Count, where + ": display list length " + la.Count + " vs " + lb.Count);
        for (int k = 0; k < la.Count; k++)
        {
            Assert.True(la[k].Kind == lb[k].Kind && la[k].ContentHash == lb[k].ContentHash && la[k].RootBounds == lb[k].RootBounds, where + ": item " + k);
        }
    }

    private static (MutableDocument, InteractivePage) Make()
    {
        MutableDocument md = MutableDocument.Parse(Head + Body);
        return (md, InteractivePage.Create(md, Options()));
    }

    [Fact]
    public void AttachingARootAndRenamingASlotAreShownInPlace()
    {
        (MutableDocument md, InteractivePage p) = Make();
        AssertSameAsFresh(p, md, "start");

        MutableNode root = Find(md, "h1").AttachShadow(new ShadowRootInit(ShadowRootMode.Closed));
        MutableNode wrap = md.CreateElement("div");
        wrap.SetAttribute("class", "p");
        MutableNode slot = md.CreateElement("slot");
        slot.SetAttribute("name", "x");
        wrap.AppendChild(slot);
        root.AppendChild(wrap);
        AssertSameAsFresh(p, md, "attach");
        Assert.Null(p.Page.MutationFallbackReason);

        slot.SetAttribute("name", "none");
        AssertSameAsFresh(p, md, "rename slot to nothing: fallback or empty");
        Assert.Null(p.Page.MutationFallbackReason);

        Find(md, "d").SetAttribute("slot", "gone");
        AssertSameAsFresh(p, md, "unassign");
        Assert.Null(p.Page.MutationFallbackReason);
        Find(md, "e").SetAttribute("slot", "x");
        AssertSameAsFresh(p, md, "assign");
    }

    [Fact]
    public void RandomSlotEditsEqualAFreshPage()
    {
        string[] ids = ["a", "b", "c", "d", "e"];
        string[] names = ["x", "y", "", "none"];
        for (int seed = 1; seed <= 6; seed++)
        {
            var rng = new Random(seed);
            (MutableDocument md, InteractivePage p) = Make();
            bool attached = false;
            MutableNode extraSlot = default;
            for (int step = 0; step < 14; step++)
            {
                string what;
                switch (rng.Next(5))
                {
                    case 0:
                    case 1:
                        string id = ids[rng.Next(ids.Length)];
                        string name = names[rng.Next(names.Length)];
                        Find(md, id).SetAttribute("slot", name);
                        what = "slot=" + name + " on " + id;
                        break;
                    case 2:
                        if (!attached)
                        {
                            MutableNode root = Find(md, "h1").AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
                            extraSlot = md.CreateElement("slot");
                            extraSlot.SetAttribute("name", "x");
                            MutableNode fb = md.CreateElement("b");
                            fb.SetAttribute("class", "k");
                            extraSlot.AppendChild(fb);
                            root.AppendChild(extraSlot);
                            attached = true;
                            what = "attach";
                        }
                        else
                        {
                            string n2 = names[rng.Next(names.Length)];
                            extraSlot.SetAttribute("name", n2);
                            what = "rename slot to " + n2;
                        }

                        break;
                    case 3:
                        MutableNode h2slot = Find(md, "fb").Parent;
                        h2slot.SetAttribute("name", names[rng.Next(names.Length)]);
                        what = "rename the slot of h2";
                        break;
                    default:
                        Find(md, ids[rng.Next(ids.Length)]).SetAttribute("class", rng.Next(2) == 0 ? "k" : "k p");
                        what = "class";
                        break;
                }

                AssertSameAsFresh(p, md, "seed " + seed + " step " + step + " " + what);
            }
        }
    }

    // A page that counts, with a host whose shadow tree a script fills and refills, and buttons whose content comes and goes.
    private const string Controls =
        "<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}h2{counter-increment:h}h2::before{content:counter(h) ' '}"
        + "ul{list-style:none}.n{display:list-item;list-style-type:decimal}.f{display:flex}.wide{width:200px;height:40px}i{display:inline-block;width:8px;height:8px;background:#c33}</style></head>"
        + "<body><h2>a</h2><x-t id=t><template shadowrootmode=open><span id=s>then</span></template><em>light</em></x-t> after"
        + "<button id=b1 class=wide>one</button><button id=b2 class='wide f'><i></i></button><ul id=list><li>a</li></ul><h2>b</h2></body></html>";

    private static (MutableDocument, InteractivePage) Make(string html)
    {
        MutableDocument md = MutableDocument.Parse(html);
        return (md, InteractivePage.Create(md, Options()));
    }

    [Fact]
    public void TextAndElementsInAShadowTreeAndInButtonsAreShownInPlace()
    {
        (MutableDocument md, InteractivePage p) = Make(Controls);
        MutableNode host = Find(md, "t"), root = host.ShadowRoot, span = root.FirstChild;
        void Same(string where)
        {
            AssertSameAsFresh(p, md, where);
            Assert.True(p.MutationRebuildCount == 0, where + ": " + p.LastMutationRebuildReason);
        }

        span.RemoveChild(span.FirstChild);
        span.AppendChild(md.CreateTextNode("2 days ago"));
        Same("text replaced");
        span.RemoveChild(span.FirstChild);
        Same("text gone");
        span.AppendChild(md.CreateTextNode("now"));
        Same("text back");
        root.AppendChild(md.CreateElement("i"));
        Same("element in the root");
        root.RemoveChild(span);
        Same("span gone");
        root.AppendChild(md.CreateElement("slot"));
        Same("slot added");
        host.AppendChild(md.CreateElement("i"));
        Same("light child added");
        host.RemoveChild(host.FirstChild);
        Same("light child removed");

        MutableNode b1 = Find(md, "b1"), b2 = Find(md, "b2");
        MutableNode icon = md.CreateElement("i");
        b1.InsertBefore(icon, b1.FirstChild);
        Same("element into a text button");
        b1.RemoveChild(icon);
        Same("element out again");
        b2.AppendChild(md.CreateElement("i"));
        Same("element into a flex button");
        b2.AppendChild(md.CreateTextNode("go"));
        Same("text into a flex button");
        b2.RemoveChild(b2.FirstChild);
        Same("element out of a flex button");
        b2.AppendChild(host);
        AssertSameAsFresh(p, md, "host into a button");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void RandomEditsOfShadowTreesAndButtonsEqualAFreshPage(int seed)
    {
        (MutableDocument md, InteractivePage p) = Make(Controls);
        MutableNode host = Find(md, "t"), root = host.ShadowRoot;
        var random = new Random(seed);
        string[] tags = ["i", "span", "div", "slot", "button", "li", "#"], classes = ["", "", "n", "f", "wide"];
        for (int step = 0; step < 30; step++)
        {
            var parents = new List<MutableNode> { root, host, Find(md, "b1"), Find(md, "b2"), Find(md, "list") };
            for (MutableNode c = root.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == NodeKind.Element)
                {
                    parents.Add(c);
                }
            }

            MutableNode parent = parents[random.Next(parents.Count)];
            var children = new List<MutableNode>();
            for (MutableNode c = parent.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                children.Add(c);
            }

            int what = random.Next(6);
            if (what < 2 || children.Count == 0)
            {
                string tag = tags[random.Next(tags.Length)];
                MutableNode made = tag == "#" ? md.CreateTextNode("t" + step + " ") : md.CreateElement(tag);
                if (tag != "#")
                {
                    made.SetAttribute("class", classes[random.Next(classes.Length)]);
                    made.AppendChild(md.CreateTextNode("e" + step));
                }

                parent.InsertBefore(made, children.Count == 0 ? default : children[random.Next(children.Count)]);
            }
            else if (what == 2)
            {
                parent.RemoveChild(children[random.Next(children.Count)]);
            }
            else if (what == 3)
            {
                MutableNode child = children[random.Next(children.Count)];
                MutableNode to = parents[random.Next(5)];
                if (!to.Equals(parent) && !child.Equals(host) && child.GetAttribute("id") is null)
                {
                    to.AppendChild(child);
                }
            }
            else if (children[random.Next(children.Count)] is { Kind: NodeKind.Element } target)
            {
                target.SetAttribute("class", classes[random.Next(classes.Length)]);
            }

            AssertSameAsFresh(p, md, "seed " + seed + " step " + step);
        }
    }
}
