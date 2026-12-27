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
/// What a grid measured of an item that has not changed since is taken from the layout before, also when the grid keeps the one answer in two places: it asks
/// before and after the item's row has a length. The item is not measured again.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class KeptMeasurementTests
{
    private const int W = 600, H = 400;

    private static string Rows(int n)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Append("<div class=row>Row ").Append(i).Append(" and the words after it</div>");
        }

        return sb.ToString();
    }

    [Theory]
    [InlineData("a grid with a height", ".app{display:grid;grid-template-columns:200px 1fr;height:300px}", "<nav>{0}</nav><main>{0}</main>")]
    [InlineData("a grid in a grid", ".app,.in{display:grid;grid-template-columns:200px 1fr}.app{height:300px}", "<nav>{0}</nav><main class=in><nav>{0}</nav><p>{0}</p></main>")]
    public void AnItemThatDidNotChangeIsNotMeasuredAgain(string what, string css, string app)
    {
        string html = "<!DOCTYPE html><html><head><style>html,body,p{margin:0}body{font:16px Liberation Sans}.row{height:20px}.b{padding-top:3px}" + css
            + "</style></head><body>" + Rows(3) + "<div id=app class=app>" + app.Replace("{0}", Rows(12), StringComparison.Ordinal) + "</div>" + Rows(3) + "</body></html>";
        MutableDocument md = MutableDocument.Parse(html);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H });
        MutableNode box = md.Root.QuerySelector("#app");
        _ = p.Page.Fragments;
        double t = 1000;
        int first = 0;
        for (int i = 0; i < 10; i++)
        {
            box.SetAttribute("class", i % 2 == 0 ? "app b" : "app");
            p.Advance(t += 16);
            HtmlPage hp = p.Page;
            _ = hp.Fragments;
            var fresh = new FragmentTree(hp.Boxes);
            new BlockLayoutEngine().Layout(hp.Boxes, new LayoutInput(W, H, hp.Options.Fonts) { Scrollbars = hp.Options.EffectiveScrollbars }, fresh);
            string? difference = fresh.FirstDifferenceByWalk(hp.Fragments);
            Assert.True(difference is null, $"{what}, step {i}: {difference}");
            if (i == 1)
            {
                first = hp.Updater!.MeasuredAgain;
            }
        }

        Assert.Equal(first, p.Page.Updater!.MeasuredAgain);
    }
}
