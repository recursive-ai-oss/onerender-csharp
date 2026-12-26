using System.Text;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A script shows a hidden menu, asks its size and hides it again. Showing the menu makes the overflow of the box around it larger; the boxes above have to
/// follow, without a layout of the page, and the page, with every scroll range, is as a build of the same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class MenuShowHideTests
{
    private const string Sheet = "html,body{margin:0}body{font:14px/18px Liberation Sans}.hid{display:none}.row{height:18px}.keep{position:absolute;top:2px;left:300px}"
        + ".fixed{position:fixed;top:0;right:0}.menu{position:absolute;top:100%;left:0;width:200px;height:300px}";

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
        }
    }
}
