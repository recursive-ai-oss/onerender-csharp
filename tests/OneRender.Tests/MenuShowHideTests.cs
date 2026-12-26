using System.Text;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A script shows a hidden menu, asks its size and hides it again, many times over (a shop's page does it 25 times in a row). Showing the menu makes the
/// overflow of the box around it larger, and that is carried into the boxes above; hiding it gives the boxes above what they had before the menu was shown.
/// Both layouts are of the box around the menu alone, and after each the page, with every scroll range, is as a build of the same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class MenuShowHideTests
{
    private const string Sheet = "html,body{margin:0}body{font:14px/18px Liberation Sans}.hid{display:none}.row{height:18px}.keep{position:absolute;top:2px;left:300px}"
        + ".fixed{position:fixed;top:0;right:0}.menu{position:absolute;top:100%;left:0;width:200px;height:300px}";

    // The anchor is a flex container that is not positioned; it holds a box placed against a block further out and a fixed box, and the menu's containing
    // block is the item it stands in. `left` moves something out of the bar on the left by a fraction, so that the bar's overflow does not start at 0.
    private static string Page(string left, int rows)
    {
        var sb = new StringBuilder("<!DOCTYPE html><html><head><style>").Append(Sheet).Append("</style></head><body>")
            .Append("<div id=bar style='height:40px'><div style='margin-left:").Append(left).Append(";height:1px'></div>")
            .Append("<div id=anchor style='display:flex'><span>label</span><div class=keep>kept</div><div class=fixed>fixed</div>")
            .Append("<div style='position:relative'>item<div id=menu class='menu hid'>menu <b>item</b></div></div></div></div><div id=t>t</div>");
        for (int i = 0; i < rows; i++)
        {
            sb.Append("<div class=row>row ").Append(i).Append("</div>");
        }

        return sb.Append("</body></html>").ToString();
    }

    [Theory]
    [InlineData("0", 60)]
    [InlineData("-7.3px", 60)]
    [InlineData("-9999.3px", 60)]
    [InlineData("-33.7px", 40)]
    public void ShowingAndHidingAMenuIsLaidOutFromTheBoxAroundItBothTimes(string left, int rows)
    {
        var md = MutableDocument.Parse(Page(left, rows));
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        MutableNode menu = Find(md, "menu");
        for (int round = 0; round < 25; round++)
        {
            menu.SetAttribute("class", "menu");
            AssertSameAsFresh(p, md, $"round {round} shown");
            Assert.True(ChangeLayoutCounts.Stops(p) > 0, $"round {round} shown: {ChangeLayoutCounts.Why(p)}");
            menu.SetAttribute("class", "menu hid");
            AssertSameAsFresh(p, md, $"round {round} hidden");
            Assert.True(ChangeLayoutCounts.Stops(p) > 0, $"round {round} hidden: {ChangeLayoutCounts.Why(p)}");
            Assert.True(ChangeLayoutCounts.TookBack(p), $"round {round} hidden: the boxes above were worked out, not given back what they had");
        }
    }

    // Something on the page stands a million pixels to the left and above (text kept for screen readers): the overflow of the root is a rectangle of that size,
    // whose right and bottom edges are rounded and no longer the very numbers its content adds. The menu hangs out of the bar on the left only.
    private static string FarPage(string menuLeft)
    {
        var sb = new StringBuilder("<!DOCTYPE html><html><head><style>").Append(Sheet).Append(".row{height:18.31px}</style></head><body>")
            .Append("<div style='position:absolute;left:-1000000px;top:-1000000px'>far</div><div id=head style='display:flex;flex-direction:column'>")
            .Append("<div style='display:flex;height:39px'><div class=keep>kept</div></div>")
            .Append("<div id=anchor style='display:flex;position:relative;height:0'><div id=menu class='menu hid' style='left:").Append(menuLeft).Append("'>menu</div></div></div>")
            .Append("<div id=t>t</div>");
        for (int i = 0; i < 60; i++)
        {
            sb.Append("<div class=row>row ").Append(i).Append("</div>");
        }

        return sb.Append("</body></html>").ToString();
    }

    [Theory]
    [InlineData("-9px")]
    [InlineData("-11.3px")]
    [InlineData("4px")]
    public void ABoxFarOutsideThePageDoesNotStopTheMenuFromBeingLaidOutAlone(string menuLeft)
    {
        var md = MutableDocument.Parse(FarPage(menuLeft));
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        MutableNode menu = Find(md, "menu");
        for (int round = 0; round < 5; round++)
        {
            menu.SetAttribute("class", "menu");
            AssertSameAsFresh(p, md, $"round {round} shown");
            Assert.True(ChangeLayoutCounts.Stops(p) > 0, $"round {round} shown: {ChangeLayoutCounts.Why(p)}");
            menu.SetAttribute("class", "menu hid");
            AssertSameAsFresh(p, md, $"round {round} hidden");
            Assert.True(ChangeLayoutCounts.Stops(p) > 0, $"round {round} hidden: {ChangeLayoutCounts.Why(p)}");
        }
    }

    // On a page shorter than the menu reaches, showing it changes what the viewport can be scrolled to, and the page's scroll bars may follow: that is
    // left to a layout of the page. The page still equals a build of the same document after every step.
    [Theory]
    [InlineData("0")]
    [InlineData("-33.7px")]
    public void OnAShortPageShowingAndHidingAMenuEqualsAFreshPage(string left)
    {
        var md = MutableDocument.Parse(Page(left, 3));
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        MutableNode menu = Find(md, "menu");
        for (int round = 0; round < 25; round++)
        {
            menu.SetAttribute("class", "menu");
            AssertSameAsFresh(p, md, $"round {round} shown");
            menu.SetAttribute("class", "menu hid");
            AssertSameAsFresh(p, md, $"round {round} hidden");
        }
    }

    // What was remembered when the menu was shown holds for the very next layout only: a change elsewhere in between, and the boxes above are worked out again.
    [Fact]
    public void AChangeElsewhereBetweenShowingAndHidingIsNotUndone()
    {
        var md = MutableDocument.Parse(Page("0", 3));
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        MutableNode menu = Find(md, "menu"), t = Find(md, "t");
        for (int round = 0; round < 4; round++)
        {
            menu.SetAttribute("class", "menu");
            AssertSameAsFresh(p, md, $"round {round} shown");
            // Another box grows below the bar, as far down as the menu reaches or further.
            t.SetAttribute("style", round % 2 == 0 ? "height:500px" : "height:120px");
            AssertSameAsFresh(p, md, $"round {round} another box changed");
            menu.SetAttribute("class", "menu hid");
            AssertSameAsFresh(p, md, $"round {round} hidden");
            t.SetAttribute("style", string.Empty);
            AssertSameAsFresh(p, md, $"round {round} the other box back");
        }
    }
}
