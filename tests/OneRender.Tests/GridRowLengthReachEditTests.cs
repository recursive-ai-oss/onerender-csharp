using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A stretched grid item keeps the content sizes of what its row length cannot reach; what it can reach (a percentage height that a ratio turns
/// into a width) follows the row, and edits leave the page as a build of the same document makes it.
/// </summary>
public class GridRowLengthReachEditTests
{
    private const string Html = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Liberation Sans}"
        + ".grid{display:grid;grid-template-columns:max-content max-content;width:600px}.ratio{height:100%;aspect-ratio:1}"
        + ".deep{height:50%}.ib{display:inline-block}</style></head><body><div class=grid><div>"
        + "<div id=plain><div><span id=a>untouched words in a box of their own</span></div></div>"
        + "<div class=deep><div class=deep id=deep><div class=ratio id=ratio></div></div></div>"
        + "<div id=wrap><div id=inner style='height:100%'><div class=ratio></div></div></div>"
        + "</div><div id=side style='width:100px'>one</div></div></body></html>";

    // The flex item's basis is the width its content makes of the row's height, so it is measured again once the rows are sized; the box beside it,
    // which no height reaches, keeps what was measured. The same must hold after the row grows and shrinks.
    [Fact]
    public void AFlexItemBelowAStretchedGridItemIsMeasuredAtTheRowsLength()
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Liberation Sans}</style></head><body>"
            + "<div style='display:grid;grid-template-columns:300px 100px'><div><div style='display:flex;height:100%'>"
            + "<div id=fi><div style='height:100%;aspect-ratio:1'></div></div><div id=rest><div><span>x</span></div></div></div></div>"
            + "<div id=side style='height:60px'></div></div></body></html>");
        InteractivePage page = InteractivePage.Create(md, Options());
        foreach (int height in new[] { 60, 90, 40 })
        {
            Find(md, "side").SetAttribute("style", "height:" + height + "px");
            AssertSameAsFresh(page, md, "row " + height);
            Assert.Equal(height, page.GetBoundingClientRect(Find(md, "fi")).Width, 6);
        }
    }

    [Fact]
    public void WhatTheRowLengthReachesFollowsItAndTheRestKeepsItsSize()
    {
        var md = MutableDocument.Parse(Html);
        InteractivePage page = InteractivePage.Create(md, Options());
        AssertSameAsFresh(page, md, "load");
        string[] texts = ["one two three four five six seven eight nine ten eleven twelve", "one", "one two three four five six", "one"];
        foreach (string text in texts)
        {
            Find(md, "side").FirstChild.SetData(text);
            AssertSameAsFresh(page, md, "side " + text.Length);
        }

        Find(md, "a").FirstChild.SetData("other words, and rather more of them than there were before this edit");
        AssertSameAsFresh(page, md, "plain");
        Find(md, "plain").SetAttribute("style", "height:40%");
        AssertSameAsFresh(page, md, "plain box now takes a share of the row");
        Find(md, "side").FirstChild.SetData(texts[0]);
        AssertSameAsFresh(page, md, "a longer row");

        // A box that begins to pass the row length on: what is below it was measured when it did not reach there.
        foreach (string height in new[] { "height:100%", "height:auto", "height:50px", "height:100%" })
        {
            Find(md, "wrap").SetAttribute("style", height);
            AssertSameAsFresh(page, md, "wrap " + height);
            Find(md, "side").FirstChild.SetData(texts[height.Length % texts.Length]);
            AssertSameAsFresh(page, md, "side after wrap " + height);
        }
    }

    // Nothing in the item uses a block size at first, so nothing in it is dropped with the row's length; a box that starts to, by its style or by
    // being put in, is measured at the row's length from then on.
    [Fact]
    public void AUseOfTheBlockSizeThatAnEditBringsIsFound()
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Liberation Sans}.r{aspect-ratio:1;height:10px}"
            + ".grid{display:grid;grid-template-columns:max-content 100px;width:600px}</style></head><body><div class=grid><div id=item><div id=box><div id=r class=r></div></div>"
            + "<div id=host></div></div><div id=side style='height:60px'></div></div></body></html>");
        InteractivePage page = InteractivePage.Create(md, Options());
        AssertSameAsFresh(page, md, "load");
        Find(md, "box").SetAttribute("style", "height:100%");
        Find(md, "r").SetAttribute("style", "height:100%");
        AssertSameAsFresh(page, md, "by style");
        foreach (int height in new[] { 90, 40 })
        {
            Find(md, "side").SetAttribute("style", "height:" + height + "px");
            AssertSameAsFresh(page, md, "row " + height);
        }

        Find(md, "box").RemoveAttribute("style");
        Find(md, "r").RemoveAttribute("style");
        AssertSameAsFresh(page, md, "gone");
        MutableNode added = md.CreateElement("div");
        added.SetAttribute("style", "height:100%;aspect-ratio:1");
        Find(md, "host").SetAttribute("style", "height:100%");
        Find(md, "host").AppendChild(added);
        AssertSameAsFresh(page, md, "by insertion");
        foreach (int height in new[] { 30, 80 })
        {
            Find(md, "side").SetAttribute("style", "height:" + height + "px");
            AssertSameAsFresh(page, md, "row after insertion " + height);
        }
    }
}
