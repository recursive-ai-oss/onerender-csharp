using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Asking for one element's style lays out only when a query container above it could change the answer.</summary>
public class StyleFlushForElementTests
{
    private const string Html = "<!DOCTYPE html><html><head><style>body{font:10px/12px Liberation Sans}.ct{container-type:inline-size}#wrap{width:50px}#wrap.wide{width:300px}"
        + "@container (min-width:100px){.q{color:rgb(255, 0, 0)}}</style></head><body><p id=out class=q>one</p><div id=wrap><div class=ct><p id=in class=q>two</p></div></div></body></html>";

    [Fact]
    public void OnlyAnElementInAContainerLaysThePageOut()
    {
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        page.Flush();
        MutableNode outside = md.GetElementById("out"), inside = md.GetElementById("in"), wrap = md.GetElementById("wrap");
        // Held from before the edits: the property itself brings the page up to date.
        HtmlPage held = page.Page;
        string before = held.Fragments.Dump();

        wrap.SetAttribute("class", "wide");
        Assert.NotNull(ColorOf(page.FlushStylesFor(outside), md, outside));
        Assert.Equal(before, held.Fragments.Dump());

        // A second ask finds the same styles and still owes the layout to an element inside.
        Assert.Equal("rgb(255, 0, 0)", ColorOf(page.FlushStylesFor(inside), md, inside));
        Assert.NotEqual(before, held.Fragments.Dump());

        wrap.RemoveAttribute("class");
        page.FlushStylesFor(outside);
        Assert.NotEqual("rgb(255, 0, 0)", ColorOf(page.FlushStyles(), md, inside));
    }

    [Fact]
    public void AskingAgainLooksAtNoElementTwice()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>.ct{container-type:inline-size}.none{container-type:normal}.w{width:200px}"
            + "</style></head><body><div id=wrap><div class=none><div><div><span id=a>a</span><span id=b>b</span></div></div></div></div>"
            + "<div class=ct><p>c</p></div><div id=host><template shadowrootmode=open><style>:host{display:block}.in{container-type:size}</style>"
            + "<div class=in><slot></slot></div></template><em id=slotted>e</em></div></body></html>");
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        page.Flush();
        MutableNode a = md.GetElementById("a"), b = md.GetElementById("b"), slotted = md.GetElementById("slotted");
        md.GetElementById("wrap").SetAttribute("class", "w");

        DocumentStyles styles = page.FlushStylesFor(a);
        int first = page.ContainerLooks;
        Assert.True(page.HasPendingChanges);
        Assert.Same(styles, page.FlushStylesFor(a));
        Assert.Equal(first, page.ContainerLooks);
        // A sibling adds only itself.
        Assert.Same(styles, page.FlushStylesFor(b));
        Assert.Equal(first + 1, page.ContainerLooks);
        Assert.True(page.HasPendingChanges);

        // An element slotted into a container of a shadow tree is inside it.
        page.FlushStylesFor(slotted);
        Assert.False(page.HasPendingChanges);

        // The answers are dropped with the styles they were found in.
        md.GetElementById("wrap").SetAttribute("class", "ct");
        page.FlushStylesFor(a);
        Assert.False(page.HasPendingChanges);
    }

    private static string? ColorOf(DocumentStyles styles, MutableDocument md, MutableNode element) =>
        styles.GetStyle(md.Snapshot().ToNode(element))?.GetComputedValue("color");

    private const string Query = "@container (min-width:100px)";

    private static string Nested(string rules, string more = "") =>
        "<!DOCTYPE html><html><head><style>body{font:10px/12px Liberation Sans}.ct{container-type:inline-size}#wrap{width:50px}#wrap.wide{width:300px}"
        + more + rules + "</style></head><body><div id=wrap><div class=ct><div class=holder><span id=in class=q>two</span></div></div></div></body></html>";

    // The value a page loaded from the document as it is now gives.
    private static string? Fresh(string html, string property)
    {
        MutableDocument md = MutableDocument.Parse(html);
        md.GetElementById("wrap").SetAttribute("class", "wide");
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        page.Flush();
        return page.FlushStyles().GetStyle(md.Snapshot().ToNode(md.GetElementById("in")))?.GetComputedValue(property);
    }

    [Theory]
    // No rule under a query can reach the property of the element or of an ancestor: no layout.
    [InlineData("visibility", "{.q{color:red}}", "", false)]
    [InlineData("visibility", "{.other{visibility:hidden}.q.other{visibility:hidden}p span{color:red}p{visibility:hidden}}", "", false)]
    [InlineData("display", "{.holder > .other, #nothing{display:none}}", "", false)]
    [InlineData("direction", "{.q{display:none}}", "", false)]
    [InlineData("visibility", "{.holder{--v:hidden}}", "", false)]
    // One can: the page is laid out and the value is the new one.
    [InlineData("visibility", "{.q{visibility:hidden}}", "", true)]
    [InlineData("visibility", "{.holder{visibility:hidden}}", "", true)]
    [InlineData("visibility", "{div > *{visibility:hidden}}", "", true)]
    [InlineData("visibility", "{.a, .holder :not(p){visibility:hidden}}", "", true)]
    [InlineData("visibility", "{[class]{visibility:hidden}}", "", true)]
    [InlineData("visibility", "{SPAN#in:is(.q, p){visibility:hidden}}", "", true)]
    [InlineData("display", "{.q{float:left}}", "", true)]
    [InlineData("display", "{.holder{display:flex}}", "", true)]
    [InlineData("pointer-events", "{.holder{all:initial}}", ".holder{pointer-events:none}", true)]
    [InlineData("visibility", "{.holder{--v:hidden}}", ".q{visibility:var(--v)}", true)]
    // A property this cannot answer for lays out as before.
    [InlineData("color", "{.other{color:red}}", "", true)]
    public void OnePropertyLaysOutOnlyWhenAQueryCanReachIt(string property, string block, string outside, bool laysOut)
    {
        string html = Nested(Query + block, outside);
        MutableDocument md = MutableDocument.Parse(html);
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        page.Flush();
        MutableNode inside = md.GetElementById("in");
        HtmlPage held = page.Page;
        string before = held.Fragments.Dump();

        md.GetElementById("wrap").SetAttribute("class", "wide");
        DocumentStyles styles = page.FlushStylesFor(inside, property);
        Assert.Equal(laysOut, before != held.Fragments.Dump());
        Assert.Equal(Fresh(html, property), styles.GetStyle(md.Snapshot().ToNode(inside))?.GetComputedValue(property));

        // A later read of anything else of the element still gets the page laid out.
        styles = page.FlushStylesFor(inside);
        Assert.NotEqual(before, held.Fragments.Dump());
        Assert.Equal(Fresh(html, property), styles.GetStyle(md.Snapshot().ToNode(inside))?.GetComputedValue(property));
    }

    [Fact]
    public void ARuleNestedInAStyleRuleIsReached()
    {
        string html = Nested(".q{" + Query + "{visibility:hidden}}.holder{" + Query + "{& > .q{float:left}}}");
        foreach (string property in new[] { "visibility", "display" })
        {
            MutableDocument md = MutableDocument.Parse(html);
            InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
            page.Flush();
            md.GetElementById("wrap").SetAttribute("class", "wide");
            DocumentStyles styles = page.FlushStylesFor(md.GetElementById("in"), property);
            Assert.Equal(Fresh(html, property), styles.GetStyle(md.Snapshot().ToNode(md.GetElementById("in")))?.GetComputedValue(property));
            Assert.Equal(property == "display" ? "block" : "hidden", Fresh(html, property));
        }
    }

    [Fact]
    public void EveryNamedPropertyReadsAsOnAFreshPage()
    {
        string[] properties = ["display", "float", "position", "visibility", "direction", "pointer-events", "cursor"];
        string[] values = ["display:none", "display:flex", "display:inline", "float:left", "position:absolute", "visibility:hidden", "visibility:inherit",
            "direction:rtl", "pointer-events:none", "cursor:pointer", "--v:hidden", "visibility:var(--v)", "all:unset", "color:red"];
        string[] selectors = [".a", ".b", "div", "span", "#e1", ".a > .b", ".a .c", "div.c", "*", ".a, .d", ":not(.a)", ".b + .c", ".c::before"];
        string[] classes = ["a", "b", "c", "d"];
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };
        int left = 0;
        for (int seed = 0; seed < 300; seed++)
        {
            var rng = new Random(seed);
            string Pick(string[] from) => from[rng.Next(from.Length)];
            string Rule() => Pick(selectors) + "{" + Pick(values) + "}";
            string html = "<!DOCTYPE html><html><head><style>.ct{container-type:inline-size}#wrap{width:50px}#wrap.wide{width:300px}"
                + Rule() + Rule() + Query + "{" + Rule() + Rule() + "}</style></head><body><div id=wrap><div class=ct>"
                + $"<div id=e0 class={Pick(classes)}><div id=e1 class={Pick(classes)}><span id=e2 class={Pick(classes)}>x</span></div><p id=e3 class={Pick(classes)}>y</p></div>"
                + "</div></div></body></html>";
            MutableDocument md = MutableDocument.Parse(html), twin = MutableDocument.Parse(html);
            InteractivePage page = InteractivePage.Create(md, options);
            page.Flush();
            for (int step = 0; step < 6; step++)
            {
                string id = rng.Next(3) == 0 ? "wrap" : "e" + rng.Next(4);
                string value = id == "wrap" ? (rng.Next(2) == 0 ? "wide" : "") : Pick(classes);
                // Taken before the edit: the property brings the page up to date.
                HtmlPage held = page.Page;
                int version = held.Fragments.Version;
                md.GetElementById(id).SetAttribute("class", value);
                twin.GetElementById(id).SetAttribute("class", value);
                string asked = "e" + rng.Next(4), property = Pick(properties);
                string? got = page.FlushStylesFor(md.GetElementById(asked), property).GetStyle(md.Snapshot().ToNode(md.GetElementById(asked)))?.GetComputedValue(property);
                left += page.HasPendingChanges && version == held.Fragments.Version ? 1 : 0;
                InteractivePage fresh = InteractivePage.Create(twin, options);
                fresh.Flush();
                string? want = fresh.FlushStyles().GetStyle(twin.Snapshot().ToNode(twin.GetElementById(asked)))?.GetComputedValue(property);
                Assert.True(want == got, $"seed {seed} step {step} {asked} {property}: {got}, fresh {want}\n{html}");
            }
        }

        // The test means something only when many reads were answered without a layout.
        Assert.True(left > 200, $"answered without layout: {left}");
    }

    [Fact]
    public void AskingAgainAllocatesNothing()
    {
        MutableDocument md = MutableDocument.Parse(Nested(Query + "{.other{visibility:hidden}}"));
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        page.Flush();
        MutableNode inside = md.GetElementById("in");
        md.GetElementById("wrap").SetAttribute("class", "wide");
        for (int i = 0; i < 4; i++)
        {
            page.FlushStylesFor(inside, "visibility");
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        page.FlushStylesFor(inside, "visibility");
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
