using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Edits inside grids on a page with classic scrollbars leave the page that is built again from the same document: what each box can be
/// scrolled to, and where every box stands.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class ScrollRangeEditTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Liberation Sans}"
        + ".two{display:grid;grid-template-columns:1fr 1fr}.auto{display:grid;grid-template-columns:repeat(auto-fill,minmax(180px,1fr))}"
        + ".scroll{overflow:auto;max-height:60px}.side{overflow:auto;width:120px}.pad{padding:3px;border:1px solid}.tall{height:200px}"
        + ".ph{height:100%}.pc{width:50%}.ib{display:inline-block}.fl{float:left}.wide{white-space:pre;overflow:auto}</style></head><body>";

    private const string Words = "one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen";

    private static HtmlPageOptions Options() =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 640, ViewportHeight = 300, Scrollbars = ScrollbarMode.Classic };

    // The edit is made at the element with the id t: its last child removed, or a block with the given content put in as its first child.
    private static void EditAndCompare(string body, string? added)
    {
        MutableDocument md = MutableDocument.Parse(Head + body);
        HtmlPageOptions options = Options();
        InteractivePage page = InteractivePage.Create(md, options);
        MutableNode at = md.GetElementById("t");
        if (added is null)
        {
            at.RemoveChild(at.LastChild);
        }
        else
        {
            MutableNode made = md.CreateElement("div");
            made.SetInnerHtml(added);
            at.InsertBefore(made, at.FirstChild);
        }

        StructuralEditEqualityTests.AssertSameAsFresh(page, md, body, options);
    }

    // A grid takes all that an item can be scrolled to into what it can be scrolled to itself, an item that scrolls included. So when the
    // content of such an item grows or shrinks, the grid and the boxes above it follow, although the item keeps its size.
    [Theory]
    [InlineData("<div class=auto><div class=scroll><div id=t class=pad>a first line in its own style, long enough to run on to a second line and a third one</div></div></div>", "x")]
    [InlineData("<div class=tall><div class=auto><div class=scroll><div id=t class=pad>a first line in its own style, long enough to run on to a second line and a third one</div></div></div></div>", "x")]
    [InlineData("<div></div><div class=two><div class=scroll><div><div><div class=fl><div>" + Words + "one line that is cut off with an ellipsis where the column ends<div id=t class=ph></div></div></div></div></div><div class=pc><div></div></div></div></div>", "x")]
    [InlineData("<div class=auto><div class=scroll><pre id=t class=wide>a preformatted line that is far too long for t</pre></div></div>", "<div style='white-space:nowrap;overflow:hidden;text-overflow:ellipsis;text-box:trim-both cap alphabetic'>x</div>")]
    [InlineData("<div class='two tall'><div class=side><div class=auto><div>float</div>x<span id=t class=ib>x</span> and text</div>" + Words + "moved link</div></div>", null)]
    public void AnItemThatScrollsHandsItsGridWhatItCanBeScrolledTo(string body, string? added)
    {
        EditAndCompare(body, added);
    }

    // The layout of one box alone that moves the boxes around it does not write over a fragment beside which a grid keeps its track sizes.
    // On these pages margins collapse through the box that changes, and a grid stands in or beside it: they come out as the page built again.
    [Theory]
    [InlineData("<div class=ph><pre></pre></div><div class=ph><span id=t class=ib>x</span><div class=two><div>g</div></div></div>")]
    [InlineData("<div class=ph><pre></pre></div><div class=ph><div class=two><div>g</div></div><span id=t class=ib>x</span></div>")]
    [InlineData("<div class=ph><pre></pre><div class=two><div>g</div></div></div><div class=ph><span id=t class=ib>x</span></div>")]
    [InlineData("<div class=ph><pre></pre></div><div class=ph><span id=t class=ib><div class=two><div>g</div></div>x</span></div>")]
    public void ABoxThatHoldsAGridIsNotWrittenOverWhenItsSizeChanges(string body)
    {
        EditAndCompare(body, null);
    }
}
