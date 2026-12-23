using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A layout that runs again because scrollbars appeared keeps the measurements the new bars cannot change. The page is the one a layout
/// that measures everything again makes.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class ScrollbarPassReuseTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Liberation Sans}"
        + ".row{display:flex;gap:4px}.wrap{display:flex;flex-wrap:wrap}.col{display:flex;flex-direction:column}"
        + ".grid{display:grid;grid-template-columns:auto 1fr max-content}.two{display:grid;grid-template-columns:1fr 1fr}"
        + ".auto{display:grid;grid-template-columns:repeat(auto-fill,minmax(180px,1fr))}.tall{height:200px}.pc{width:50%}.ph{height:100%}"
        + ".scroll{overflow:auto;max-height:60px}.side{overflow:auto;width:120px}.wide{white-space:pre;overflow:auto}.pad{padding:3px;border:1px solid}"
        + ".ib{display:inline-block}.fl{float:left}.ratio{aspect-ratio:2;background:#ccc}img{height:100%}</style></head><body>";

    private static readonly string[] Containers = ["row", "wrap", "col", "grid", "two", "auto", "row tall", "two tall", "col tall", "scroll", "side", "pad", "pc", "ph", ""];

    private static readonly string[] Leaves =
    [
        "<p>a short line</p>", "<div>a much longer run of words that has to wrap onto several lines in any narrow column of the page</div>",
        "<pre class=wide>a preformatted line that is far too long for the column that holds it and so scrolls sideways</pre>",
        "<span class=ib>inline block</span> and text", "<div class=fl>float</div>text beside it", "<div class=ratio>r</div>",
        "<div class=scroll>one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen</div>",
    ];

    private static void Tree(StringBuilder html, Random random, int depth)
    {
        html.Append("<div class='").Append(Containers[random.Next(Containers.Length)]).Append("'>");
        for (int i = random.Next(1, 4); i > 0; i--)
        {
            if (depth < 4 && random.Next(3) != 0)
            {
                Tree(html, random, depth + 1);
            }
            else
            {
                html.Append(Leaves[random.Next(Leaves.Length)]);
            }
        }

        html.Append("</div>");
    }

    private static InteractivePage Build(string html, bool keep)
    {
        bool before = BlockLayoutEngine.KeepMeasuresAcrossPasses;
        BlockLayoutEngine.KeepMeasuresAcrossPasses = keep;
        try
        {
            return InteractivePage.Create(MutableDocument.Parse(html), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 640, ViewportHeight = 300, Scrollbars = ScrollbarMode.Classic });
        }
        finally
        {
            BlockLayoutEngine.KeepMeasuresAcrossPasses = before;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(200)]
    [InlineData(300)]
    public void KeptMeasurementsGiveTheSamePage(int from)
    {
        for (int seed = from; seed < from + 100; seed++)
        {
            var random = new Random(seed);
            var html = new StringBuilder(Head);
            for (int i = random.Next(2, 6); i > 0; i--)
            {
                Tree(html, random, 0);
            }

            InteractivePage kept = Build(html.ToString(), true), again = Build(html.ToString(), false);
            Assert.True(StructuralEditEqualityTests.Describe(again) == StructuralEditEqualityTests.Describe(kept), "seed " + seed);
        }
    }
}
