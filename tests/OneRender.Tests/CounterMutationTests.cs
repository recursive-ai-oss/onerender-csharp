using OneRender.Interaction;
using OneRender.Painting;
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
}
