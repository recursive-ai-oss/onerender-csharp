using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// Script-style changes on pages that count (CSS Lists 3 section 4) leave the page as a build of the same document makes it, and a page that
/// only spells "counter" or "list-item" in names follows its changes in place.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class CounterMutationTests
{
    private static (InteractivePage Page, MutableDocument Document) Load(string css, string body)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}" + css + "</style></head><body>" + body + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        return (p, md);
    }

    private static MutableNode Element(MutableDocument md, string tag, string text, params (string Name, string Value)[] attributes)
    {
        MutableNode n = md.CreateElement(tag);
        foreach ((string name, string value) in attributes)
        {
            n.SetAttribute(name, value);
        }

        n.AppendChild(md.CreateTextNode(text));
        return n;
    }

    // Inserts, removes and moves list children, comparing after each step.
    private static void Shuffle(InteractivePage p, MutableDocument md, string itemTag)
    {
        MutableNode list = Find(md, "list"), other = Find(md, "other");
        list.InsertBefore(Element(md, itemTag, "first"), list.FirstChild);
        AssertSameAsFresh(p, md, "insert first");
        list.AppendChild(Element(md, itemTag, "last"));
        AssertSameAsFresh(p, md, "insert last");
        list.RemoveChild(list.FirstChild.NextSibling);
        AssertSameAsFresh(p, md, "remove");
        list.InsertBefore(list.LastChild, list.FirstChild.NextSibling);
        AssertSameAsFresh(p, md, "move within");
        other.AppendChild(list.FirstChild);
        AssertSameAsFresh(p, md, "move to another container");
        list.InsertBefore(other.FirstChild, list.FirstChild);
        AssertSameAsFresh(p, md, "move back");
    }

    private const string Items = "<div id=list><p>a</p><p>b</p><p>c</p><p id=d>d</p></div><div id=other><p>x</p></div><p id=total></p>";

    [Theory]
    [InlineData("p::before{content:counter(n) '. '}")]
    [InlineData("p::before{content:counters(n,'.') ' '}")]
    public void CountedElementsFollowInsertRemoveAndMove(string content)
    {
        (InteractivePage p, MutableDocument md) = Load("body{counter-reset:n}div{counter-reset:n}p{counter-increment:n}#total::after{content:'of ' counter(n)}" + content, Items);
        Shuffle(p, md, "p");
    }

    [Theory]
    [InlineData(".k{counter-reset:n 10}")]
    [InlineData(".k{counter-increment:n 5}")]
    [InlineData(".k{counter-set:n 20}")]
    [InlineData(".k::before{content:'[' counter(n) ']'}")]
    [InlineData(".k::after{content:'[' counters(n,'.') ']'}")]
    [InlineData(".k{--c:counter(n)}.k::before{content:var(--c)}")]
    public void AClassThatStartsOrStopsCountingIsFollowed(string rule)
    {
        (InteractivePage p, MutableDocument md) = Load("p{counter-increment:n}#total::after{content:counter(n)}" + rule, Items);
        MutableNode target = Find(md, "d");
        target.SetAttribute("class", "k");
        AssertSameAsFresh(p, md, "class on");
        Find(md, "list").AppendChild(Element(md, "p", "more", ("class", "k")));
        AssertSameAsFresh(p, md, "insert with class");
        target.RemoveAttribute("class");
        AssertSameAsFresh(p, md, "class off");
    }

    [Fact]
    public void AStyleAttributeAloneTurnsTheCountersOn()
    {
        (InteractivePage p, MutableDocument md) = Load(string.Empty, "<ol id=list><li>a</li><li id=b>b</li><li>c</li></ol><ol id=other><li>x</li></ol>");
        Find(md, "b").SetAttribute("style", "counter-increment:list-item 5");
        AssertSameAsFresh(p, md, "inline increment added");
        Shuffle(p, md, "li");
        Find(md, "b").RemoveAttribute("style");
        AssertSameAsFresh(p, md, "inline increment removed");
    }

    [Fact]
    public void AnInsertedElementWithACountingStyleAttributeIsNumberedAsABuildDoes()
    {
        (InteractivePage p, MutableDocument md) = Load(string.Empty, "<ol id=list><li>a</li><li>b</li></ol>");
        MutableNode wrapper = md.CreateElement("div");
        MutableNode inner = md.CreateElement("ol");
        inner.AppendChild(Element(md, "li", "set", ("style", "counter-set:list-item 40")));
        inner.AppendChild(Element(md, "li", "next"));
        wrapper.AppendChild(inner);
        Find(md, "list").AppendChild(wrapper);
        AssertSameAsFresh(p, md, "inserted inline counter-set");
    }

    [Fact]
    public void ASheetAddedLaterCounts()
    {
        (InteractivePage p, MutableDocument md) = Load(string.Empty, Items);
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode("p{counter-increment:n}p::before{content:counter(n) ' '}"));
        Find(md, "other").AppendChild(style);
        AssertSameAsFresh(p, md, "sheet added");
        Shuffle(p, md, "p");
    }

    [Theory]
    [InlineData("<ol id=list start=5><li>a</li><li>b</li><li>c</li></ol>")]
    [InlineData("<ol id=list><li>a</li><li value=9>b</li><li>c</li></ol>")]
    [InlineData("<ol id=list reversed><li>a</li><li>b</li><li>c</li></ol>")]
    [InlineData("<ol id=list reversed start=30><li>a</li><li hidden>b</li><li>c</li></ol>")]
    [InlineData("<ol id=list><li>a</li><li>b</li><li>c</li></ol>")]
    public void OrderedListsFollowChangesWhenTheSheetSaysListItem(string list)
    {
        (InteractivePage p, MutableDocument md) = Load("li{display:list-item}", list + "<ol id=other><li>x</li></ol>");
        Shuffle(p, md, "li");
        MutableNode ol = Find(md, "list");
        ol.SetAttribute("start", "100");
        AssertSameAsFresh(p, md, "start");
        ol.FirstChild.SetAttribute("value", "7");
        AssertSameAsFresh(p, md, "value");
        ol.SetAttribute("reversed", string.Empty);
        AssertSameAsFresh(p, md, "reversed");
        ol.RemoveAttribute("reversed");
        AssertSameAsFresh(p, md, "not reversed");
    }

    [Fact]
    public void ListItemsOutsideAPlainListAreNumberedByTheCounters()
    {
        // An item wrapped inside its list, then items that are not li elements at all, at two depths.
        (InteractivePage p, MutableDocument md) = Load("li,.i{display:list-item;list-style-type:decimal;margin-left:30px}", "<ol id=list><li>a</li><li>b</li></ol><div id=other></div>");
        MutableNode list = Find(md, "list");
        MutableNode wrapper = md.CreateElement("div");
        wrapper.AppendChild(Element(md, "li", "wrapped"));
        list.AppendChild(wrapper);
        AssertSameAsFresh(p, md, "item inside a wrapper");
        list.AppendChild(Element(md, "li", "after"));
        AssertSameAsFresh(p, md, "item after the wrapper");
        MutableNode outer = Element(md, "div", "outer", ("class", "i"));
        outer.AppendChild(Element(md, "div", "inner", ("class", "i")));
        Find(md, "other").AppendChild(outer);
        Find(md, "other").AppendChild(Element(md, "div", "sibling", ("class", "i")));
        AssertSameAsFresh(p, md, "nested non-li items");
        Find(md, "other").AppendChild(list.FirstChild);
        AssertSameAsFresh(p, md, "item moved out of its list");
    }

    [Theory]
    [InlineData("<ol><li>a</li><div><li>b</li></div><li>c</li></ol>")]
    [InlineData("<div><div class=i>a<div class=i>b</div></div><div class=i>c</div></div>")]
    public void ItemsThatPlainNumberingCannotNumberAreCounted(string body)
    {
        const string css = "li,.i{display:list-item;list-style-type:decimal;margin-left:30px}";
        (InteractivePage p, _) = Load(css, body);

        // A counter property on the sheet turns the counters on: the reference for what the numbers are.
        (InteractivePage counted, _) = Load("body{counter-reset:unused}" + css, body);
        Assert.Equal(Painted(counted), Painted(p));
    }

    private static List<ulong> Painted(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        var hashes = new List<ulong>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            hashes.Add((ulong)list[i].ContentHash);
        }

        return hashes;
    }

    [Fact]
    public void AClassThatMakesAGeneratedListItemIsFollowed()
    {
        (InteractivePage p, MutableDocument md) = Load(".k::before{content:'b';display:list-item;list-style-type:decimal;margin-left:30px}", Items);
        Find(md, "d").SetAttribute("class", "k");
        AssertSameAsFresh(p, md, "generated item");
        Find(md, "list").AppendChild(Element(md, "p", "more", ("class", "k")));
        AssertSameAsFresh(p, md, "second generated item");
    }

    // A counting page with menus and notes that do not count: changes to those stay in place.
    private const string Counted = "p{counter-increment:n}p::before{content:counter(n) '. '}.hot{color:red}.wide{padding:4px}.gone{display:none}"
        + ".row{display:flex}q::before{content:open-quote}q::after{content:close-quote}";

    private const string CountedBody = "<div id=list><p>a</p><p id=d>b</p></div><div id=menu class=gone><span id=item>item</span></div><div id=other><em id=e>x</em></div><div id=said><q>q</q></div><p>c</p>";

    [Fact]
    public void ChangesThatLeaveTheCountingAloneStayInPlace()
    {
        (InteractivePage p, MutableDocument md) = Load(Counted, CountedBody);
        void Step(string what)
        {
            AssertSameAsFresh(p, md, what);
            Assert.True(p.MutationRebuildCount == 0, what + ": " + p.LastMutationRebuildReason);
        }

        Find(md, "d").SetAttribute("class", "hot");
        Step("restyle a counted element");
        Find(md, "list").SetAttribute("class", "wide");
        Step("restyle around counted elements");
        Find(md, "menu").RemoveAttribute("class");
        Step("show");
        Find(md, "menu").SetAttribute("class", "gone");
        Step("hide");
        Find(md, "item").SetAttribute("class", "hot row");
        Find(md, "other").AppendChild(Element(md, "span", "new", ("class", "wide")));
        Step("insert");
        Find(md, "other").AppendChild(Find(md, "e"));
        Step("move");
        Find(md, "other").RemoveChild(Find(md, "e"));
        Step("remove");
        Find(md, "d").FirstChild.ReplaceData(0, 1, "other words");
        Step("text");
    }

    [Theory]
    [InlineData("remove a counted element")]
    [InlineData("insert a counted element")]
    [InlineData("move a counted element")]
    [InlineData("hide a counted element")]
    [InlineData("hide around counted elements")]
    [InlineData("insert around counted elements")]
    [InlineData("insert a quotation")]
    [InlineData("remove a quotation")]
    [InlineData("change the language of a quotation")]
    [InlineData("count by a custom property from above")]
    public void ChangesThatReachTheCountingAreNumberedAsABuildDoes(string change)
    {
        (InteractivePage p, MutableDocument md) = Load(Counted + ".by{--step:5}p{counter-increment:n var(--step,1)}", CountedBody);
        MutableNode list = Find(md, "list"), other = Find(md, "other"), d = Find(md, "d");
        switch (change)
        {
            case "remove a counted element": list.RemoveChild(d); break;
            case "insert a counted element": list.InsertBefore(Element(md, "p", "new"), list.FirstChild); break;
            case "move a counted element": other.AppendChild(list.FirstChild); break;
            case "hide a counted element": d.SetAttribute("class", "gone"); break;
            case "hide around counted elements": list.SetAttribute("class", "gone"); break;
            case "insert around counted elements":
                MutableNode box = md.CreateElement("div");
                box.AppendChild(Element(md, "p", "deep"));
                other.AppendChild(box);
                break;
            case "insert a quotation": other.AppendChild(Element(md, "q", "new")); break;
            case "remove a quotation": Find(md, "said").RemoveChild(Find(md, "said").FirstChild); break;
            case "change the language of a quotation": Find(md, "said").SetAttribute("lang", "de"); break;
            default: list.SetAttribute("class", "by"); break;
        }

        AssertSameAsFresh(p, md, change);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomChangesOnACountingPageAreNumberedAsABuildDoes(int seed)
    {
        (InteractivePage p, MutableDocument md) = Load(Counted + ".reset{counter-reset:n 3}.inc{counter-increment:n 2}.by{--step:5}p{counter-increment:n var(--step,1)}li{display:list-item}ol{margin:0}",
            CountedBody + "<ol id=ol><li>a</li><li>b</li></ol>");
        var random = new Random(seed);
        string[] containers = ["list", "menu", "other", "said", "ol"], tags = ["p", "span", "div", "q", "li", "ol"], classes = ["hot", "wide", "gone", "row", "reset", "inc", "by", ""];
        for (int step = 0; step < 120; step++)
        {
            MutableNode box = Find(md, containers[random.Next(containers.Length)]);
            var children = new List<MutableNode>();
            for (MutableNode c = box.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                children.Add(c);
            }

            MutableNode child = children.Count == 0 ? default : children[random.Next(children.Count)];
            int what = random.Next(5);
            if (what == 0 || children.Count == 0)
            {
                MutableNode made = Element(md, tags[random.Next(tags.Length)], "n" + step, ("class", classes[random.Next(classes.Length)]));
                box.InsertBefore(made, child);
            }
            else if (what == 1)
            {
                box.RemoveChild(child);
            }
            else if (what == 2)
            {
                MutableNode to = Find(md, containers[random.Next(containers.Length)]);
                if (child.GetAttribute("id") is null && !to.Equals(box))
                {
                    to.AppendChild(child);
                }
            }
            else
            {
                MutableNode target = what == 3 && child.Kind == NodeKind.Element ? child : box;
                target.SetAttribute("class", classes[random.Next(classes.Length)]);
            }

            AssertSameAsFresh(p, md, "seed " + seed + " step " + step);
        }
    }

    // A menu of plain items on a page that numbers its headings: nothing shows the items' count.
    private const string Unshown = "h2{counter-increment:h}h2::before{content:counter(h) '. '}ul{list-style:none}.n::before{content:counter(list-item)}"
        + ".q::before{content:open-quote}.num{list-style:decimal}";

    [Fact]
    public void ACountThatNothingShowsChangesInPlace()
    {
        (InteractivePage p, MutableDocument md) = Load(Unshown, "<h2>a</h2><ul id=list><li>a</li><li id=b>b</li></ul><div id=other></div><h2 id=last>b</h2>");
        MutableNode list = Find(md, "list"), other = Find(md, "other");
        list.InsertBefore(Element(md, "li", "first"), list.FirstChild);
        AssertSameAsFresh(p, md, "insert first");
        MutableNode menu = md.CreateElement("ul");
        menu.AppendChild(Element(md, "li", "x"));
        menu.AppendChild(Element(md, "li", "y"));
        other.AppendChild(menu);
        AssertSameAsFresh(p, md, "insert a list");
        other.RemoveChild(menu);
        AssertSameAsFresh(p, md, "remove the list");
        list.RemoveChild(list.FirstChild);
        AssertSameAsFresh(p, md, "remove an item");
        list.InsertBefore(list.LastChild, list.FirstChild);
        AssertSameAsFresh(p, md, "move");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);

        // Once something shows the count, it is right.
        Find(md, "b").SetAttribute("class", "n");
        AssertSameAsFresh(p, md, "shown");
        list.InsertBefore(Element(md, "li", "again"), list.FirstChild);
        AssertSameAsFresh(p, md, "insert before the shown item");
        list.RemoveChild(list.FirstChild);
        AssertSameAsFresh(p, md, "remove before the shown item");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomEditsOfUnshownAndShownCountsEqualAFreshPage(int seed)
    {
        (InteractivePage p, MutableDocument md) = Load(Unshown, "<h2>a</h2><ul id=list><li>a</li><li>b</li></ul><div id=other><ul><li>c</li></ul></div><div id=box></div><h2>b</h2>");
        var random = new Random(seed);
        string[] tags = ["li", "li", "ul", "ol", "div", "h2"], classes = ["", "", "", "n", "q", "num"], containers = ["list", "other", "box"];
        for (int step = 0; step < 40; step++)
        {
            MutableNode box = Find(md, containers[random.Next(containers.Length)]);
            var children = new List<MutableNode>();
            for (MutableNode c = box.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                children.Add(c);
            }

            int what = random.Next(5);
            if (what < 2 || children.Count == 0)
            {
                string tag = tags[random.Next(tags.Length)];
                MutableNode made = tag is "ul" or "ol" ? md.CreateElement(tag) : Element(md, tag, "n" + step, ("class", classes[random.Next(classes.Length)]));
                if (tag is "ul" or "ol")
                {
                    made.AppendChild(Element(md, "li", "i" + step, ("class", classes[random.Next(classes.Length)])));
                }

                box.InsertBefore(made, children.Count == 0 ? default : children[random.Next(children.Count)]);
            }
            else if (what == 2)
            {
                box.RemoveChild(children[random.Next(children.Count)]);
            }
            else if (what == 3)
            {
                MutableNode child = children[random.Next(children.Count)];
                MutableNode to = Find(md, containers[random.Next(containers.Length)]);
                if (child.GetAttribute("id") is null && !to.Equals(box))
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

    [Fact]
    public void NamesThatOnlySpellCountingWordsStayInPlace()
    {
        (InteractivePage p, MutableDocument md) = Load(
            "/* counter-reset: n */.counter{color:red}.list-item{display:list-item}li{display:list-item}.block-quote{margin:2px}.target-area{padding:1px}.string-settings{color:blue}[data-counter]{color:green}",
            "<ul id=list><li>a</li><li>b</li></ul><ol id=ol><li>c</li></ol><div id=other class='counter block-quote'><p>x</p></div>");
        Find(md, "list").AppendChild(Element(md, "li", "new"));
        AssertSameAsFresh(p, md, "insert");
        Find(md, "ol").InsertBefore(Element(md, "li", "new"), Find(md, "ol").FirstChild);
        AssertSameAsFresh(p, md, "insert numbered");
        Find(md, "other").AppendChild(Element(md, "div", "box", ("class", "counter")));
        AssertSameAsFresh(p, md, "insert div");
        Find(md, "list").RemoveChild(Find(md, "list").FirstChild);
        AssertSameAsFresh(p, md, "remove");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    // Sheets that reset every property say string-set: none, which sets no string (CSS Generated Content for Paged Media 3 section 1.1).
    [Theory]
    [InlineData("none")]
    [InlineData("initial")]
    public void AResetOfStringSetDoesNotKeepCountersFromBeingRecounted(string value)
    {
        (InteractivePage p, MutableDocument md) = Load(
            "*{string-set:" + value + "}#list{counter-reset:k}li::before{counter-increment:k;content:counter(k) ' '}.hide{display:none}",
            "<ul id=list><li id=a>a</li><li id=b>b</li><li>c</li></ul><div id=other><p>x</p></div>");
        Find(md, "list").AppendChild(Element(md, "li", "new"));
        AssertSameAsFresh(p, md, "insert");
        Find(md, "a").SetAttribute("class", "hide");
        AssertSameAsFresh(p, md, "hide");
        Find(md, "a").SetAttribute("class", "");
        AssertSameAsFresh(p, md, "show");
        Find(md, "list").RemoveChild(Find(md, "b"));
        AssertSameAsFresh(p, md, "remove");
        Find(md, "other").AppendChild(Element(md, "div", "box"));
        AssertSameAsFresh(p, md, "elsewhere");
        Assert.True(p.PageRebuildCount == 0, p.LastPageRebuildReason);
    }
}
