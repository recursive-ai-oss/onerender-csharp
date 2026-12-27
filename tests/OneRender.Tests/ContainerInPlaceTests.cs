using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>New container sizes are taken in place where possible; the page shown equals one built again from the start for each pass.</summary>
public class ContainerInPlaceTests
{
    private const string Base =
        "html,body{margin:0}body{font:10px/12px Liberation Sans}.ct{container-type:inline-size}.w1{width:90px}.w2{width:240px}.w3{width:60%}" +
        "@container (min-width:150px){wbr{display:none}.q{text-indent:7px;color:red}.q>.q{width:44px}.h{display:none}}" +
        "@container (max-width:149px){.q{letter-spacing:1px}.s{display:block}}";

    private const string Body =
        "<div id=a class='ct w2'><p id=b class='ct q'>one<wbr>two</p><ol><li id=c class=ct>three<wbr>four<li id=d class='q s'>five<li id=e class='ct w1'><span id=f class='q s'>six</span></ol>" +
        "<ul><li id=g class='ct q'>seven<wbr>eight</li></ul></div><div id=h class='ct w3'><p id=i class=q>nine <b id=j class='s h'>ten</b> eleven</p></div>";

    private static readonly string[] Ids = ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"];

    private static readonly string[] Classes = ["ct", "w1", "w2", "w3", "q", "s", "h", "n"];

    // Rules that each need the page built again where a query changes them.
    private static readonly string[] Extra =
    [
        "",
        ".q::before{content:'b';font-size:3cqw}",
        "@container (min-width:150px){.q::before{content:'wide '}}",
        "@container (min-width:150px){.q::after{color:blue}}.q::after{content:'z'}",
        "@container (min-width:150px){li.q::marker{color:blue}}",
        ".q::before{content:var(--t,'n ')}@container (min-width:150px){.q{--t:'w '}}",
        "ol{counter-reset:k}li::before{counter-increment:k;content:counter(k) ' '}@container (min-width:150px){.q{counter-increment:k 5}}",
        "ol{counter-reset:k}.s{counter-increment:k}li::before{content:counter(k) ' '}@container (min-width:150px){.s{display:none}}",
        "@container (min-width:150px){li.q{list-style-type:upper-roman}.s{list-style-type:lower-alpha}}",
        "@container (min-width:150px){.s{display:list-item}}",
        "@container (min-width:150px){.q{transition:color 1s;color:green}}",
        "@container (min-width:150px){li{direction:rtl}}",
        ".q{transition:color 1s,width 1s}@container (min-width:150px){.q{color:green;width:50px}}",
        "@keyframes k{from{width:10px}to{width:30px}}@container (max-width:149px){.s{animation:k 1s both}}",
        ".h{animation:k 1s both}@keyframes k{from{margin-left:3px}to{margin-left:9px}}",
        "@container (min-width:150px){p span::before{content:'p'}.ct .s::after{content:'s';display:block}}",
        "@container (max-width:149px){li::marker{content:'> '}.q::before{content:'n';float:left}}",
        "b.s::before{content:'x'}@container (min-width:150px){b.s:before{content:none}.ct::after{content:'end';color:red}}",
    ];

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 600 };

    private static string Html(int extra, string body) => "<!DOCTYPE html><html><head><style>" + Base + Extra[extra] + "</style></head><body>" + body + "</body></html>";

    private static List<string> Picture(HtmlPage page)
    {
        var result = new List<string>();
        var stack = new Stack<Fragment>();
        stack.Push(page.Fragments.Root);
        while (stack.Count > 0)
        {
            Fragment f = stack.Pop();
            result.Add(f.Kind + " " + f.BorderBox);
            for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }

        var list = new DisplayList();
        page.Paint(list);
        for (int k = 0; k < list.Count; k++)
        {
            result.Add(list[k].Kind + " " + list[k].ContentHash + " " + list[k].ContextHash + " " + list[k].RootBounds);
        }

        return result;
    }

    // The reference is built again for every pass over new container sizes.
    private static void AssertSameAsBuiltAgain(InteractivePage p, MutableDocument md, string where)
    {
        p.Flush();
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 600, BuildAgainForContainers = true };
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), options);
        fresh.Advance(p.AnimationTime);
        HtmlPage built = fresh.Page;
        Assert.Equal(0, built.ContainerPassesInPlace);
        List<string> a = Picture(p.Page), b = Picture(built);
        int n = 0;
        while (n < a.Count && n < b.Count && a[n] == b[n])
        {
            n++;
        }

        Assert.True(n == a.Count && n == b.Count, $"{where}: line {n} of {a.Count}/{b.Count}: {(n < a.Count ? a[n] : "(end)")} vs {(n < b.Count ? b[n] : "(end)")}");
    }

    [Fact]
    public void TheFirstLoadTakesContainerSizesInPlaceOnAPageWithNumberedItems()
    {
        MutableDocument md = MutableDocument.Parse(Html(0, Body));
        InteractivePage p = InteractivePage.Create(md, Options());
        Assert.True(p.Page.ContainerPassesInPlace > 0);
        AssertSameAsBuiltAgain(p, md, "first load");
    }

    // A query that brings, changes or takes a generated box builds the element that has it, not the page.
    [Theory]
    [InlineData(2)]
    [InlineData(15)]
    [InlineData(17)]
    public void AGeneratedBoxAQueryBringsOrTakesKeepsThePage(int extra)
    {
        MutableDocument md = MutableDocument.Parse(Html(extra, "<div id=a class='ct w2'><p class=q>one <span class=s>two</span> <b class=s>three</b></p><p class=q>four</p></div>"));
        InteractivePage p = InteractivePage.Create(md, Options());
        HtmlPage page = p.Page;
        foreach (string width in new[] { "ct w1", "ct w2", "ct w1" })
        {
            StructuralEditEqualityTests.Find(md, "a").SetAttribute("class", width);
            AssertSameAsBuiltAgain(p, md, width);
            Assert.Same(page, p.Page);
        }
    }

    // CSS Conditional 5 section 5: nothing reads the block size of an inline-size container, so its wrapping anew restyles nothing.
    [Fact]
    public void ABlockSizeChangeOfAnInlineSizeContainerGivesTheCascadeNothingNew()
    {
        MutableDocument md = MutableDocument.Parse(Html(0, "<div id=a class='ct w1'>one two three four five</div>"));
        InteractivePage p = InteractivePage.Create(md, Options());
        int before = p.ContainerRestyleCount;
        StructuralEditEqualityTests.Find(md, "a").FirstChild.AppendData(" six seven eight nine ten eleven twelve");
        p.Flush();
        Assert.Equal(before, p.ContainerRestyleCount);
        AssertSameAsBuiltAgain(p, md, "after the text grew");
    }

    // Transitions are declared on many pages; before the page is shown there is nothing for one to start from.
    [Theory]
    [InlineData(10)]
    [InlineData(12)]
    public void TheFirstLoadIsTakenInPlaceWithTransitionsDeclaredAndStartsNone(int extra)
    {
        MutableDocument md = MutableDocument.Parse(Html(extra, Body));
        InteractivePage p = InteractivePage.Create(md, Options());
        Assert.True(p.Page.ContainerPassesInPlace > 0);
        AssertSameAsBuiltAgain(p, md, "first load");
        p.Advance(500);
        AssertSameAsBuiltAgain(p, md, "half way through a transition that must not run");
    }

    [Theory]
    [InlineData(0)]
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
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    public void RandomChangesEqualAPageBuiltAgain(int extra)
    {
        var rng = new Random(1000 + extra);
        for (int round = 0; round < 3; round++)
        {
            MutableDocument md = MutableDocument.Parse(Html(extra, Body));
            if (round > 0)
            {
                for (int k = 0; k < 8; k++)
                {
                    Toggle(StructuralEditEqualityTests.Find(md, Ids[rng.Next(Ids.Length)]), Classes[rng.Next(Classes.Length)]);
                }
            }

            InteractivePage p = InteractivePage.Create(md, Options());
            var log = new List<string>();
            AssertSameAsBuiltAgain(p, md, "rules " + extra + " load " + round);
            for (int step = 0; step < 15; step++)
            {
                string id = Ids[rng.Next(Ids.Length)], name = Classes[rng.Next(Classes.Length)];
                Toggle(StructuralEditEqualityTests.Find(md, id), name);
                log.Add(id + " " + name);

                // A transition a change starts is still running on the page and not on a new one.
                if (extra is not (10 or 12 or 13 or 14))
                {
                    AssertSameAsBuiltAgain(p, md, "rules " + extra + " round " + round + " after " + string.Join(", ", log));
                }
            }
        }
    }

    // Removals and insertions beside nested, named containers that answer size queries, style queries and container units.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RandomRemovalsAndInsertionsEqualAPageBuiltAgain(int seed)
    {
        const string Sheet =
            "html,body{margin:0}body{font:10px/12px Liberation Sans}.box{container:box/inline-size;width:220px}.in{container:in/inline-size;width:60%}" +
            "#grow{container-type:inline-size;width:fit-content;min-width:40px}.all{container-type:size;width:150px;height:60px}" +
            ".u{width:30cqw;font-size:4cqw}@container box (min-width:150px){.q{color:red}}@container in (max-width:140px){.q{text-indent:6px}}" +
            "@container style(--mode: on){.q{letter-spacing:1px}}.m{--mode:on}@container (min-height:40px){.q{text-decoration:underline}}";
        const string Start =
            "<div id=a class=box><div id=b class=in><p class=q>one two <span class=u>three</span></p></div><div id=c class=m><p class=q>four</p></div></div>" +
            "<div id=d class=all><p class=q>five six</p></div><div id=grow><p class=q>seven</p></div>";
        string[] parents = ["a", "b", "c", "d", "grow"];
        string[] fragments = ["<p class=q>x <b class=u>y</b></p>", "<div class=in><p class=q>nested words here</p></div>", "<div class=m><i class=q>m</i></div>", "<span class=q>a much longer run of words</span>", "<i></i>"];
        var rng = new Random(seed);
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>" + Sheet + "</style></head><body>" + Start + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        var log = new List<string>();
        for (int step = 0; step < 40; step++)
        {
            string id = parents[rng.Next(parents.Length)];
            MutableNode parent = md.GetElementById(id);
            if (parent.IsNull)
            {
                continue;
            }

            int what = rng.Next(4);
            if (what == 0 && !parent.LastChild.IsNull)
            {
                parent.RemoveChild(parent.LastChild);
            }
            else if (what == 1 && !parent.FirstChild.IsNull)
            {
                parent.RemoveChild(parent.FirstChild);
            }
            else if (what == 2)
            {
                Toggle(parent, rng.Next(2) == 0 ? "m" : "box");
            }
            else
            {
                MutableNode holder = md.CreateElement("div");
                holder.SetInnerHtml(fragments[rng.Next(fragments.Length)]);
                parent.AppendChild(holder);
            }

            log.Add(id + " " + what);
            AssertSameAsBuiltAgain(p, md, string.Join(", ", log));
        }
    }

    // Elements with generated boxes that come and go are built again alone; what that leaves behind must not stale a later layout.
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void RandomClassChangesWithGeneratedBoxesEqualAFreshPage(int seed)
    {
        const string Sheet =
            "html,body{margin:0}body{font:10px/12px Liberation Sans}.w1{width:90px}.w2{width:240px}.w3{width:60%}.w2 .q{text-indent:7px;color:red}" +
            ".w2 .h{display:none}.w1 .q{letter-spacing:1px}.w1 .s{display:block}.w2 .q::before{content:'wide '}";
        var rng = new Random(seed);
        for (int round = 0; round < 6; round++)
        {
            MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>" + Sheet + "</style></head><body>" + Body + "</body></html>");
            InteractivePage p = InteractivePage.Create(md, Options());
            var log = new List<string>();
            for (int step = 0; step < 30; step++)
            {
                string id = Ids[rng.Next(Ids.Length)], name = Classes[rng.Next(Classes.Length)];
                Toggle(StructuralEditEqualityTests.Find(md, id), name);
                log.Add(id + " " + name);
                AssertSameAsBuiltAgain(p, md, string.Join(", ", log));
            }
        }
    }

    private static void Toggle(MutableNode n, string name)
    {
        List<string> classes = [.. (n.GetAttribute("class") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        if (!classes.Remove(name))
        {
            classes.Add(name);
        }

        n.SetAttribute("class", string.Join(' ', classes));
    }
}
