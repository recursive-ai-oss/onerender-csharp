using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Query containers inside query containers whose own query changes their display (CSS Conditional 5 section 5): a box that cannot have size
/// containment (CSS Containment 2 section 3.1) is still the nearest container, and size queries against it are unknown.
/// </summary>
public class NestedContainerTests
{
    private static readonly string[] Displays = ["inline", "contents", "table-cell", "table"];

    // Each of the four displays with each choice of which of the three rules waits for the class on the body.
    private static string Page()
    {
        var html = new StringBuilder("<!DOCTYPE html><html><head><style>body{margin:8px;font:16px/20px Liberation Sans}body>section{contain:strict;width:500px}</style>");
        var body = new StringBuilder("</head><body>");
        for (int i = 0; i < 32; i++)
        {
            string When(int bit) => (i % 8 & (4 >> bit)) != 0 ? "body.run" : "body";
            html.Append($"<style>:where({When(0)})>#t{i}{{container-type:size;container-name:name}}")
                .Append($":where({When(1)})>#t{i} div{{container-type:size;container-name:name;border:solid;border-width:1px}}")
                .Append($"@container name (width >= 0){{:where({When(2)})>#t{i} div{{display:{Displays[i / 8]};border-style:dotted}}}}</style>");
            body.Append($"<section id=t{i}><div><div><div><div><div><div></div></div></div></div></div></div></section>");
        }

        return html.Append(body).Append("</body></html>").ToString();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryLevelAnswersFromItsNearestContainer(bool stylesFirst)
    {
        MutableDocument md = MutableDocument.Parse(Page());
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        p.Flush();
        StructuralEditEqualityTests.Find(md, "t0").Parent.SetAttribute("class", "run");
        var wrong = new List<string>();
        if (!stylesFirst)
        {
            p.Flush();
        }

        for (int i = 0; i < 32; i++)
        {
            MutableNode e = StructuralEditEqualityTests.Find(md, "t" + i).FirstChild;
            for (int depth = 1; !e.IsNull; e = e.FirstChild, depth++)
            {
                bool odd = depth % 2 == 1;
                string display = Displays[i / 8];
                DocumentStyles styles = p.FlushStyles();
                ComputedStyle style = styles.GetStyle(md.Snapshot().ToNode(e));
                double width = display is "inline" or "contents" ? (odd ? 0 : 500 - depth) : display == "table-cell" ? (odd ? 2 : 0) : (odd ? 4 : 0);
                double height = display is "inline" or "contents" ? 0 : width;
                string got = $"{style.GetComputedValue("display")} {style.GetComputedValue("border-top-style")} {p.Layout.ClientWidth(e)}x{p.Layout.ClientHeight(e)}";
                string want = $"{(odd ? display : "block")} {(odd ? "dotted" : "solid")} {width}x{height}";
                if (got != want)
                {
                    wrong.Add($"t{i} depth {depth}: {got}, not {want}");
                }
            }
        }

        Assert.True(wrong.Count == 0, wrong.Count + " wrong\n" + string.Join('\n', wrong.Take(30)));
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "nested", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
    }
}
