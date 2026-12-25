using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A change that is laid out on one box alone is laid out into a spare fragment tree, which the engine keeps for the next such change. A page that is
/// never changed has none, and a page whose memory is trimmed lets go of them and makes them again when a change needs one.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class SpareTreeTests
{
    private const int W = 600, H = 400;

    private static InteractivePage Make(string body)
    {
        string html = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}</style></head><body>" + body + "</body></html>";
        return InteractivePage.Create(MutableDocument.Parse(html), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H });
    }

    private static string Rows(int n)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Append("<div style='height:20px'>Row ").Append(i).Append("</div>");
        }

        return sb.ToString();
    }

    private static int Spares(InteractivePage p) => p.Page.Updater!.SpareTrees;

    private static void AssertSameAsFullLayout(InteractivePage p, string what)
    {
        HtmlPage hp = p.Page;
        var fresh = new FragmentTree(hp.Boxes);
        new BlockLayoutEngine().Layout(hp.Boxes, new LayoutInput(W, H, hp.Options.Fonts) { Scrollbars = hp.Options.EffectiveScrollbars }, fresh);
        Assert.True(null == fresh.FirstDifferenceByWalk(hp.Fragments), what + ": " + fresh.FirstDifferenceByWalk(hp.Fragments));
    }

    [Fact]
    public void APageThatIsLaidOutOnceAndNeverChangedHasNoSpareTree()
    {
        InteractivePage p = Make("<div style='display:flex'><div style='width:200px'>one</div><div>two</div></div><textarea id=f style='width:200px;height:60px;display:block'>one</textarea>" + Rows(200));
        _ = p.Page.Fragments;
        p.Advance(16);
        _ = p.Page.Fragments;
        Assert.Equal(0, Spares(p));
    }

    [Fact]
    public void TrimmingThePagesMemoryLetsGoOfTheSpareTreesAndALaterChangeMakesThemAgain()
    {
        InteractivePage p = Make("<textarea id=f style='width:200px;height:60px;display:block'>one</textarea>" + Rows(200));
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 0, 0);
        _ = p.Page.Fragments;
        Assert.Equal(0, Spares(p));

        double t = 1000;
        p.InsertText("a", t += 16);
        _ = p.Page.Fragments;
        int alone = p.Page.Updater!.ContainedLayouts;
        Assert.True(alone > 0, "the edit was not laid out on the field alone: " + p.Page.Updater.ContainedRefusal);
        Assert.True(Spares(p) > 0, "a box was laid out alone without a spare tree");

        p.TrimMemory();
        Assert.Equal(0, Spares(p));

        // The layout after the trim is of the whole page; the one after it is of the field alone again, into a new spare tree.
        p.InsertText("b", t += 16);
        _ = p.Page.Fragments;
        AssertSameAsFullLayout(p, "the edit after the trim");
        p.InsertText("c", t += 16);
        _ = p.Page.Fragments;
        Assert.True(p.Page.Updater.ContainedLayouts > alone, "no edit was laid out on the field alone after the trim: " + p.Page.Updater.ContainedRefusal);
        Assert.True(Spares(p) > 0, "the spare tree was not made again");
        AssertSameAsFullLayout(p, "the second edit after the trim");
    }
}
