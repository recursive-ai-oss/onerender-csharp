using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A change is laid out from the changed box up to the lowest box that hands its parent the same as before; the boxes above take only a changed
/// overflow and baseline. Each page here is a small one on which something a box hands upward is easily missed. After the edit the page is as a
/// build of the same document makes it, with its scrollable overflow and what it can be scrolled to.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class LayoutFromChangeTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:14px/18px Liberation Sans}"
        + ".rel{position:relative}.fx{display:flex}.gr{display:grid}.fc{display:flow-root}.ib{display:inline-block}.fl{float:left}"
        + ".abs{position:absolute}.fix{position:fixed}.fit{position:absolute;left:10px;top:10px}.h{height:40px}.hid{display:none}"
        + ".far{transform:translateX(700px)}.tf{transform:translateX(1px)}.clip{overflow:hidden}.scroll{overflow:auto}.nw{white-space:nowrap}"
        + "</style></head><body>";

    private static InteractivePage Load(string body, out MutableDocument md, ScrollbarMode bars = ScrollbarMode.Hidden)
    {
        md = MutableDocument.Parse(Head + body + "</body></html>");
        InteractivePage page = InteractivePage.Create(md, Options(bars));
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "load", Options(bars));
        return page;
    }

    private static HtmlPageOptions Options(ScrollbarMode bars) => new(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 300, Scrollbars = bars };

    private static void SetClass(MutableDocument md, string id, string value) => StructuralEditEqualityTests.Find(md, id).SetAttribute("class", value);

    private static void SetText(MutableDocument md, string id, string value) => StructuralEditEqualityTests.Find(md, id).FirstChild.SetData(value);

    // A box of each kind that is laid out alone, with something after it that must stay where it is.
    [Theory]
    [InlineData("<div class='fc h'><p id=t>one</p></div><p>after</p>")]
    [InlineData("<div class='fx h'><div class='fc clip' style='width:200px;height:30px'><span id=t>one</span></div></div><p>after</p>")]
    [InlineData("<div class=rel><div class='abs h clip' style='width:200px'><p id=t>one</p></div></div><p>after</p>")]
    [InlineData("<p>a line with <span class='ib clip h' style='width:200px'><span id=t>one</span></span> in it</p><p>after</p>")]
    public void AChangeIsLaidOutFromTheBoxItIsIn(string body)
    {
        InteractivePage page = Load(body, out MutableDocument md);
        foreach (string text in (string[])["two", "a longer text", "x", "a text that is long enough to run on to a second line where the box is narrow"])
        {
            int before = page.Page.Updater!.ContainedLayouts;
            SetText(md, "t", text);
            StructuralEditEqualityTests.AssertSameAsFresh(page, md, text, Options(ScrollbarMode.Hidden));
            Assert.Equal(BlockLayoutEngine.Why.None, page.Page.Updater!.FromChangeRefusal);
            Assert.True(page.Page.Updater!.ContainedLayouts > before, text + ": the whole page was laid out");
        }
    }

    // An absolutely positioned box adds to what the page can be scrolled to and a fixed one does not; both have the viewport's rectangle.
    [Fact]
    public void ABoxThatBecomesFixedTakesItsOverflowBack()
    {
        InteractivePage page = Load("<div class=fc>text<div id=m class=abs style='top:650px;left:10px;width:40px;height:10px'>menu</div></div><p>after</p>", out MutableDocument md);
        SetClass(md, "m", "fix");
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "fixed", Options(ScrollbarMode.Hidden));
        SetClass(md, "m", "abs");
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "absolute again", Options(ScrollbarMode.Hidden));
    }

    // An inline-block stands on its line by its last line that counts: not by one in a box that clips.
    [Fact]
    public void AnInlineBlockWhoseLastLineIsClippedMovesOnItsLine()
    {
        InteractivePage page = Load("<div>before <div class=ib><div>one</div><div id=t>two</div></div> after</div><p>next</p>", out MutableDocument md);
        SetClass(md, "t", "clip");
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "clipped", Options(ScrollbarMode.Hidden));
        SetClass(md, "t", string.Empty);
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "not clipped", Options(ScrollbarMode.Hidden));
    }

    // What a positioned box added to its containing block it added where its transform had moved it.
    [Theory]
    [InlineData("<div class='rel h'><div class=fc>x<div id=m class='abs far' style='top:0;left:0'>menu</div></div></div><p>after</p>")]
    [InlineData("<div class='rel h'><div class=fx>x<div id=m class='abs far' style='top:0;left:0'>menu</div></div></div><p>after</p>")]
    public void ABoxThatLosesItsTransformTakesItsOverflowBack(string body)
    {
        foreach (string then in (string[])["abs nw", "hid"])
        {
            InteractivePage page = Load(body, out MutableDocument md);
            SetClass(md, "m", then);
            SetText(md, "m", "menu of words");
            StructuralEditEqualityTests.AssertSameAsFresh(page, md, then, Options(ScrollbarMode.Hidden));
        }
    }

    // A box that fills a positioned box has the same rectangle, and is not the containing block of what stands out of the flow in it.
    [Theory]
    [InlineData("scroll")]
    [InlineData("fc")]
    [InlineData("fx")]
    public void AMenuInABoxThatFillsItsContainingBlockTakesItsOverflowBack(string filler)
    {
        InteractivePage page = Load("<div class=rel><div class='h " + filler + "'>in<div id=m class=abs style='top:100%;left:0;width:260px;height:320px'>menu</div></div></div><p>after</p>", out MutableDocument md);
        SetClass(md, "m", "hid");
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "hidden", Options(ScrollbarMode.Hidden));
        SetClass(md, "m", "abs");
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "shown", Options(ScrollbarMode.Hidden));
    }

    // A transform moves what a box holds, and not what a fixed box in it adds to it.
    [Theory]
    [InlineData("fx")]
    [InlineData("fc")]
    public void AFixedBoxShownInATransformedBoxGivesTheOverflowOfAFreshPage(string kind)
    {
        InteractivePage page = Load("<div class='tf " + kind + "'>moved<div id=m class='fix hid' style='bottom:-40px;right:-30px;width:40px;height:10px'>tip</div></div><p>after</p>", out MutableDocument md);
        SetClass(md, "m", "fix");
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "shown", Options(ScrollbarMode.Hidden));
        SetClass(md, "m", "fix hid");
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "hidden", Options(ScrollbarMode.Hidden));
    }

    // A fixed box in a transformed box stands against that box, which takes the overflow of the fixed box.
    [Theory]
    [InlineData("fx")]
    [InlineData("fc")]
    public void TheTextOfAFixedBoxInATransformedBoxChangesThatBoxsOverflow(string kind)
    {
        InteractivePage page = Load("<div class='tf " + kind + "'>moved<div id=m class='fix nw' style='bottom:-40px;right:-30px;width:40px;height:10px'>a text far wider than the box</div></div><p>after</p>", out MutableDocument md);
        foreach (string text in (string[])["x", "a text wider than the box is"])
        {
            SetText(md, "m", text);
            StructuralEditEqualityTests.AssertSameAsFresh(page, md, text, Options(ScrollbarMode.Hidden));
        }
    }

    // A float reaches out of the block it stands in without being in that block's overflow. When the box beside that block gives its overflow back, what is
    // left of the parent's overflow is the float's.
    [Fact]
    public void AFloatBesideAShrinkingBoxStaysInTheOverflow()
    {
        InteractivePage page = Load("<div class=rel><div class=h style='overflow:visible;display:flow-root;height:20px'><div id=t style='width:30px'>one two three four five six seven eight nine ten eleven twelve</div></div>"
            + "<div><div class=fl style='width:10px;height:120px'></div></div></div>", out MutableDocument md);
        foreach (string text in (string[])["one", "one two three four five six seven eight nine ten eleven twelve"])
        {
            SetText(md, "t", text);
            StructuralEditEqualityTests.AssertSameAsFresh(page, md, text, Options(ScrollbarMode.Hidden));
        }
    }

    // The bars of the page appear with an edit, and the page is laid out a second time with them. The boxes that were sized by their content in the
    // first of the two are still known to be: an edit after it changes their width.
    [Fact]
    public void ABoxSizedByItsContentIsSizedAgainAfterTheBarsAppeared()
    {
        InteractivePage page = Load("<div class=rel style='width:300px;height:250px'>top<div class=fit><div class='fc nw h clip'><span id=t>words</span></div></div></div><p id=b>below</p>", out MutableDocument md, ScrollbarMode.Classic);
        MutableNode more = md.CreateElement("div");
        more.SetAttribute("style", "height:200px");
        MutableNode b = StructuralEditEqualityTests.Find(md, "b");
        b.Parent.InsertBefore(more, b);
        SetText(md, "t", "some more words");
        StructuralEditEqualityTests.AssertSameAsFresh(page, md, "bars", Options(ScrollbarMode.Classic));
        foreach (string text in (string[])["some more words than before", "few"])
        {
            SetText(md, "t", text);
            StructuralEditEqualityTests.AssertSameAsFresh(page, md, text, Options(ScrollbarMode.Classic));
        }
    }
}
