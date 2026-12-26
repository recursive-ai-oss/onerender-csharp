using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A positioned box that makes its scrolling container need scrollbars is placed in the room those scrollbars leave (CSS Overflow 3 section 3), on a fresh
/// page and after an edit that lays the page out with the scrollbars already there. The content in flow fits without them, so only the positioned box
/// says that they are needed, after the container has closed.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class PositionedBesideScrollbarsTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Liberation Sans}.scroll{position:relative;overflow:auto;height:44px}"
        + ".mid{position:absolute;left:0;right:0;top:0;margin:auto;width:150px;height:60px}.side{position:absolute;left:90%;top:-6px;width:60px;height:72px}"
        + ".deep{position:absolute;top:100%;left:0;width:80px;height:30px}.push{transform:translateX(1px)}.big{font-size:20px}</style></head><body>";

    // left: 500 wide less the 15 of the bar at the side; top: 44 high less the 15 of the bar at the bottom, which .side and .push call for.
    [Theory]
    [InlineData("mid", "", 167.5, 0.0, 1)]
    [InlineData("side", "", 436.5, -6.0, 3)]
    [InlineData("deep", "push", 0.0, 29.0, 3)]
    public void APositionedBoxStandsInTheRoomTheScrollbarsLeave(string position, string flow, double left, double top, int bars)
    {
        var md = MutableDocument.Parse(Head + $"<p id=before>before</p><div class=scroll id=s><div class='{flow}' id=flow>text</div><div class={position} id=box>box</div></div></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        Check(p, md, "load");
        foreach (string size in (string[])["big", "", "big"])
        {
            // Everything is laid out again, with the scrollbars the layout before left.
            Find(md, "before").SetAttribute("class", size);
            Check(p, md, $"before '{size}'");
            Find(md, "box").SetAttribute("class", size + " " + position);
            Check(p, md, $"box '{size}'");
        }

        void Check(InteractivePage page, MutableDocument document, string where)
        {
            AssertSameAsFresh(page, document, where);
            int scroller = page.Page.Boxes.PrincipalBox(page.Page.Styled.FindBySource(page.Page.Document.GetElementById("s").Index)).Index;
            int box = page.Page.Boxes.PrincipalBox(page.Page.Styled.FindBySource(page.Page.Document.GetElementById("box").Index)).Index;
            Rect at = page.Page.Fragments.BorderBoxOf(page.Page.Fragments.FirstFragmentOfBox(box));
            Assert.True(bars == page.Page.Boxes.BarsOf(scroller) && left == at.X && top == at.Y, $"{where}: bars {page.Page.Boxes.BarsOf(scroller)}, box at {at}");
        }
    }
}
