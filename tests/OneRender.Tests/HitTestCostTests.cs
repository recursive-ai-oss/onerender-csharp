using System.Linq;
using System.Text;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>A hit test after a small change reads what changed and what lies under the point, not the whole page, and answers as a fresh page does.</summary>
[Collection("ContainedLayoutSwitch")]
public class HitTestCostTests
{
    private static string Markup(int rows = 1000)
    {
        var html = new StringBuilder("<!DOCTYPE html><html><head><style>body{margin:0;font:12px Liberation Sans}p,div{margin:0;height:14px}.d{display:inline-block;width:30px}"
            + ".up{position:relative;z-index:2;background:#ddd}.down{position:relative;z-index:-1}.off{pointer-events:none}.shift{transform:translate(0,14px)}</style></head><body>"
            + "<div id=head><span class=d id=a>00</span><span class=d id=b>00</span></div><div id=x>x</div><div id=y style='margin-top:-14px'>y</div>");
        for (int i = 0; i < rows; i++)
        {
            html.Append("<div><span>row ").Append(i).Append("</span></div>");
        }

        return html.Append("</body></html>").ToString();
    }

    private static string Under(InteractivePage p, double x, double y)
    {
        var found = new RecursiveAI.OneHtml.Node[64];
        int n = p.ElementsFromPoint(x, y, found);
        return string.Join(' ', found.Take(n).Select(e => e.LocalName + "#" + e.GetAttribute("id") + "." + e.GetAttribute("class")));
    }

    private static void Put(MutableDocument md, MutableNode element, string text)
    {
        element.RemoveChild(element.FirstChild);
        element.AppendChild(md.CreateTextNode(text));
    }

    [Theory]
    [InlineData("00")]
    [InlineData("01")]
    public void ReplacedTextDoesNotIndexThePageAgain(string text)
    {
        var md = MutableDocument.Parse(Markup());
        InteractivePage p = InteractivePage.Create(md, Options());
        string before = Under(p, 5, 5);
        // The first change after a load may store the fragments in another order.
        Put(md, Find(md, "a"), "11");
        Assert.Equal(before, Under(p, 5, 5));
        int walks = p.Hits.FullWalks;
        for (int i = 0; i < 5; i++)
        {
            Put(md, Find(md, "a"), i % 2 == 0 ? "00" : text);
            Assert.Equal(before, Under(p, 5, 5));
        }

        Assert.Equal(walks, p.Hits.FullWalks);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AnswersAfterRandomChangesEqualAFreshPage(int seed)
    {
        var md = MutableDocument.Parse(Markup(200));
        InteractivePage p = InteractivePage.Create(md, Options());
        var random = new Random(seed);
        string[] ids = ["head", "a", "b", "x", "y"], classes = ["", "up", "down", "off", "shift", "d"];
        var done = new StringBuilder();
        for (int step = 0; step < 40; step++)
        {
            string id = ids[random.Next(ids.Length)];
            MutableNode element = Find(md, id);
            int what = random.Next(3);
            string value = what == 0 ? classes[random.Next(classes.Length)] : random.Next(3) == 0 ? "a much longer text" : random.Next(2) == 0 ? "00" : "11";
            done.Append(' ').Append(id).Append(what == 0 ? '.' : '=').Append(value);
            if (what == 0)
            {
                element.SetAttribute("class", value);
            }
            else if (id != "head")
            {
                if (what == 1)
                {
                    Put(md, element, value);
                }
                else
                {
                    element.FirstChild.SetData(value);
                }
            }

            // The flush commits the edits: a snapshot shows only committed state.
            p.Flush();
            InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
            for (int k = 0; k < 6; k++)
            {
                double x = random.Next(70), y = random.Next(48);
                Assert.True(Under(fresh, x, y) == Under(p, x, y), $"at {x},{y} after{done}: {Under(p, x, y)} against {Under(fresh, x, y)}");
            }
        }
    }
}
