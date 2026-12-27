using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A change that reaches what counts leaves a page with counters and quotes showing the numbers a build from the same document shows, without
/// building the page again.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class CounterRecountTests
{
    private const string Head = "<!DOCTYPE html><html lang=en><head><style>body{margin:0;font:14px Liberation Sans;counter-reset:s}" +
        "h3{counter-reset:p;counter-increment:s}h3::before{content:counter(s) '. '}p{counter-increment:p}p::before{content:counter(s) '.' counter(p,lower-alpha) ' '}" +
        ".x{counter-increment:p 5}.h{display:none}ol.r{counter-reset:ref;list-style:none}ol.r li{counter-increment:ref}ol.r li::before{content:'[' counter(ref) ']'}" +
        "ul.n{counter-reset:n}ul.n li{counter-increment:n}ul.n li::before{content:counters(n,'.') ' '}ol.m li::marker{content:counter(list-item) ') '}" +
        "li.i::before{content:'*';display:list-item}.total::after{content:'total ' counter(s)}.wide{width:120px}</style></head><body>";

    private const string Body =
        "<div id=box><h3>First</h3><p>one</p><p id=p2>two</p><h3 id=h2>Second</h3><p>three <q>quoted <q id=q>inner</q></q></p></div>" +
        "<ol class=r id=refs><li>a</li><li id=r2>b</li><li>c</li></ol><ul class=n id=n><li>x<ul class=n><li>y</li></ul></li><li id=n2>z</li></ul>" +
        "<ol class=m id=m><li>m1</li><li id=m2>m2</li></ol><ol id=plain><li>p1</li><li id=pl2>p2</li></ol><div class=total id=total></div><div id=other>other <q>q</q></div></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 700 };

    private static (MutableDocument, InteractivePage) Make()
    {
        MutableDocument md = MutableDocument.Parse(Head + Body);
        return (md, InteractivePage.Create(md, Options()));
    }

    private static void Same(InteractivePage p, MutableDocument md, string where) => StructuralEditEqualityTests.AssertSameAsFresh(p, md, where, Options());

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void RandomEditsRenumberInPlace(int seed)
    {
        var random = new Random(seed);
        (MutableDocument md, InteractivePage p) = Make();
        var kept = new FontFaceInPlaceTests.Kept(p);
        kept.Same(md, Options(), "start");
        string[] lists = ["box", "refs", "n", "m", "plain"];
        for (int step = 0; step < 40; step++)
        {
            MutableNode list = md.GetElementById(lists[random.Next(lists.Length)]);
            var items = new List<MutableNode>();
            for (MutableNode c = list.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                items.Add(c);
            }

            string id = list.GetAttribute("id")!;
            int what = random.Next(6);
            if (what == 0 || items.Count == 0)
            {
                MutableNode item = md.CreateElement(id == "box" ? (random.Next(3) == 0 ? "h3" : "p") : "li");
                item.SetTextContent("new " + step);
                if (items.Count > 0 && random.Next(2) == 0)
                {
                    list.InsertBefore(item, items[random.Next(items.Count)]);
                }
                else
                {
                    list.AppendChild(item);
                }
            }
            else if (what == 1)
            {
                list.RemoveChild(items[random.Next(items.Count)]);
            }
            else if (what == 2)
            {
                string[] classes = ["h", "x", "i", "wide", ""];
                items[random.Next(items.Count)].SetAttribute("class", classes[random.Next(classes.Length)]);
            }
            else if (what == 3)
            {
                list.InsertBefore(items[random.Next(items.Count)], items[0]);
            }
            else if (what == 4)
            {
                items[random.Next(items.Count)].SetTextContent("text " + step);
            }
            else
            {
                md.GetElementById("total").SetAttribute("class", random.Next(2) == 0 ? "total" : "total wide");
                md.GetElementById("other").SetAttribute("lang", random.Next(2) == 0 ? "fr" : "en");
            }

            kept.Same(md, Options(), $"seed {seed} step {step} {id} {what}");
            Same(p, md, $"seed {seed} step {step} {id} {what}");
        }

        Assert.True(p.MutationRebuildCount == 0, p.MutationRebuildCount + " " + p.LastMutationRebuildReason);
    }

    [Theory]
    [InlineData("@media (max-width:400px){p::before{content:counter(p) ') '}p{counter-increment:p 2}}")]
    [InlineData("@media (max-width:400px){ol.r li{counter-increment:ref 3}.total::after{content:'sum ' counter(s)}}")]
    [InlineData("@media (max-width:400px){#box{width:200px}}")]
    [InlineData("@media (max-width:400px){ol.m li::marker{content:counter(list-item) '. '}#plain{color:red}}")]
    public void ResizingAcrossAMediaQueryNumbersAgain(string rule)
    {
        MutableDocument md = MutableDocument.Parse(Head.Replace("</style>", rule + "</style>", StringComparison.Ordinal) + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        foreach (int width in new[] { 320, 390, 500, 360 })
        {
            p.Resize(width, 700);
            var at = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = width, ViewportHeight = 700 };
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "width " + width, at);
            md.GetElementById("r2").SetAttribute("class", width % 20 == 0 ? "x" : "wide");
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "an edit at " + width, at);
        }

        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    // Where no rule starts or stops to apply, a resize keeps a page that numbers its lists and counts.
    [Fact]
    public void ResizingUnderTheSameRulesKeepsANumberedPage()
    {
        (MutableDocument md, InteractivePage p) = Make();
        HtmlPage page = p.Page;
        foreach (int width in new[] { 320, 390, 500, 360 })
        {
            p.Resize(width, 700);
            var at = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = width, ViewportHeight = 700 };
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "width " + width, at);
        }

        Assert.Same(page, p.Page);
    }

    [Fact]
    public void ACheckedBoxThatCountsRenumbersInPlace()
    {
        const string Html = "<!DOCTYPE html><style>body{counter-reset:c}p{counter-increment:c}p::before{content:counter(c) ' '}input:checked+p{counter-increment:c 10}</style>" +
            "<input type=checkbox id=b><p>one</p><p>two</p>";
        InteractivePage p = InteractivePage.Create(Html, Options());
        InteractivePage fresh = InteractivePage.Create(Html.Replace("id=b", "id=b checked", StringComparison.Ordinal), Options());
        HtmlPage page = p.Page;
        p.SetChecked(page.Document.GetElementById("b"), true);
        Assert.Same(page, p.Page);
        Assert.Equal(fresh.Page.Fragments.Dump(), p.Page.Fragments.Dump());
    }

    // The list's bottom margin escaped the block that held it; the empty block after moves up when the list goes.
    [Fact]
    public void ARemovedListLeavesNoMarginBehind()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0;font:14px Liberation Sans}li{display:block}</style><body><div id=o><p style=margin:0>x</p><ul><li>c</li></ul></div><div></div><p>after</p>");
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode block = md.GetElementById("o");
        block.RemoveChild(block.LastChild);
        Same(p, md, "removed");
    }
}
