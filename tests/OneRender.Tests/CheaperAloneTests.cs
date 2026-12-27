using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A change is laid out from the changed box up to the lowest box that hands its parent the same as before, unless that box holds so much of the
/// page that laying it out alone costs more than laying out the page: then the change is left to the page's own layout, and the reason says so.
/// Either way the page comes out as a layout of the whole page makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class CheaperAloneTests
{
    private const int W = 600, H = 400;

    private static string Rows(string prefix, int n)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Append("<div class=row><span id=").Append(prefix).Append(i).Append(">Row ").Append(i).Append("</span> and the words after it</div>");
        }

        return sb.ToString();
    }

    // A list that is its own formatting context, rows around it, and a small box of the same kind.
    private static InteractivePage Make(int inList, int around, out MutableDocument md)
    {
        string html = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}.row{height:20px}.list,.small{overflow:hidden}"
            + ".wide{letter-spacing:1px}</style></head><body>" + Rows("a", around) + "<div class=small><div class=row><span id=s>Small</span> and the words after it</div></div>"
            + "<div class=list>" + Rows("l", inList) + "</div></body></html>";
        md = MutableDocument.Parse(html);
        return InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H });
    }

    private static void AssertSameAsFullLayout(InteractivePage p, string what)
    {
        HtmlPage hp = p.Page;
        var fresh = new FragmentTree(hp.Boxes);
        new BlockLayoutEngine().Layout(hp.Boxes, new LayoutInput(W, H, hp.Options.Fonts) { Scrollbars = hp.Options.EffectiveScrollbars }, fresh);
        string? difference = fresh.FirstDifferenceByWalk(hp.Fragments);
        Assert.True(difference is null, what + ": " + difference);
    }

    // Toggles the spacing of one span `steps` times and returns how often the layout from the change was refused as dearer than the page, and how
    // often it laid the change out. After a refusal the page's own layout takes the change, and the smaller layouts it has keep no record of what the
    // boxes were asked, so the next change there finds no box to start at.
    private static (int Dearer, int Alone) Toggle(InteractivePage p, MutableDocument md, string id, int steps)
    {
        MutableNode span = md.Root.QuerySelector("#" + id);
        _ = p.Page.Fragments;
        int dearer = 0, alone = 0;
        double t = 1000;
        for (int i = 0; i < steps; i++)
        {
            int before = p.Page.Updater!.ContainedLayouts;
            span.SetAttribute("class", i % 2 == 0 ? "wide" : string.Empty);
            p.Advance(t += 16);
            _ = p.Page.Fragments;
            BlockLayoutEngine.Why why = p.Page.Updater!.FromChangeRefusal;
            Assert.True(why is BlockLayoutEngine.Why.None or BlockLayoutEngine.Why.Dearer || (dearer > 0 && why == BlockLayoutEngine.Why.NoStopBox),
                $"step {i} in {id}: refused as {why} ({p.Page.Updater!.ContainedRefusal})");
            dearer += why == BlockLayoutEngine.Why.Dearer ? 1 : 0;
            alone += why == BlockLayoutEngine.Why.None && p.Page.Updater!.ContainedLayouts > before ? 1 : 0;
            AssertSameAsFullLayout(p, $"step {i} in {id}");
        }

        return (dearer, alone);
    }

    [Fact]
    public void AListThatIsMostOfThePageIsNotLaidOutAlone()
    {
        InteractivePage p = Make(inList: 300, around: 10, out MutableDocument md);
        (int dearer, int alone) = Toggle(p, md, "l150", 8);
        Assert.True(dearer > 0 && alone == 0, $"refused as dearer {dearer} times, laid out alone {alone} times");
    }

    [Fact]
    public void TheSameListInAPageFourTimesItsSizeIsLaidOutAlone()
    {
        InteractivePage p = Make(inList: 300, around: 1200, out MutableDocument md);
        Assert.Equal((0, 8), Toggle(p, md, "l150", 8));
    }

    [Fact]
    public void ASmallBoxIsLaidOutAloneWhateverThePageHolds()
    {
        InteractivePage p = Make(inList: 300, around: 10, out MutableDocument md);
        Assert.Equal((0, 8), Toggle(p, md, "s", 8));

        // Also where it is all there is.
        p = Make(inList: 0, around: 0, out md);
        Assert.Equal((0, 8), Toggle(p, md, "s", 8));
    }
}
