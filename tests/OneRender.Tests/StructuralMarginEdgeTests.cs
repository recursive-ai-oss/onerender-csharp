using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// Margins collapse through a row without height (CSS2 section 8.3.1), so rows added or dropped beside one can give or take the margin of a
// row further on at the edge of the list.
public class StructuralMarginEdgeTests
{
    private const string Solid = "<div class=r>s</div>", Empty = "<div></div>", Spaced = "<div><p>m</p></div>", Flex = "<div style='display:flex'><p>f</p></div>";

    private static string Filler => string.Concat(System.Linq.Enumerable.Repeat(Solid, 30));

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 600 };

    private static List<string> Picture(HtmlPage page)
    {
        var result = new List<string>();
        var stack = new Stack<Fragment>();
        stack.Push(page.Fragments.Root);
        while (stack.Count > 0)
        {
            Fragment f = stack.Pop();
            result.Add(f.Kind + " " + f.BorderBox);
            for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }

        return result;
    }

    // `drop` is the row taken out; -1 puts a solid row in before the first one instead, -2 after the last one.
    [Theory]
    [InlineData(Solid + Empty + Spaced + "*", 0)]
    [InlineData(Flex + Empty + Spaced + "*", 0)]
    [InlineData("*" + Spaced + Empty + Solid, 32)]
    [InlineData(Empty + Spaced + "*", -1)]
    [InlineData(Solid + Empty + Empty + Spaced + "*", 0)]
    [InlineData(Spaced + "*", 0)]
    [InlineData("*" + Spaced, 30)]
    [InlineData("*" + Spaced, -2)]
    [InlineData("*" + Spaced + Empty, -2)]
    [InlineData(Spaced + "*", -1)]
    [InlineData(Spaced, -2)]
    [InlineData(Spaced, -1)]
    public void TheListEqualsOneBuiltAgain(string rows, int drop)
    {
        MutableDocument md = MutableDocument.Parse(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:10px/12px Liberation Sans}</style></head><body><div id=list>" +
            rows.Replace("*", Filler, StringComparison.Ordinal) + "</div></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode list = md.GetElementById("list");
        if (drop >= 0)
        {
            MutableNode row = list.FirstChild;
            for (int i = 0; i < drop; i++)
            {
                row = row.NextSibling;
            }

            list.RemoveChild(row);
        }
        else
        {
            MutableNode row = md.CreateElement("div");
            row.SetInnerHtml("s");
            if (drop == -1)
            {
                list.InsertBefore(row, list.FirstChild);
            }
            else
            {
                list.AppendChild(row);
            }
        }

        p.Flush();
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
        Assert.Equal(Picture(fresh.Page), Picture(p.Page));
    }
}
