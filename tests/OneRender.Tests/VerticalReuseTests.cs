using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Content of a vertical writing mode is turned into the page's axes once, however often it is laid out: a scroll bar on the page lays it
/// out twice, and an edit lays it out again.
/// </summary>
public class VerticalReuseTests
{
    private const string Ids = "cb block lines long abs fixed turned";

    private static string Page(string writing, int after)
    {
        var text = new StringBuilder();
        for (int i = 0; i < 80; i++)
        {
            text.Append("line ").Append(i).Append('\n');
        }

        return "<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}#cb{position:relative;width:300px;height:200px;padding:8px 16px;writing-mode:" + writing + "}"
            + "#block{width:90px;height:150px;overflow:hidden}#long{white-space:pre;height:120px}#abs{position:absolute;top:10%;left:25%;bottom:50%;right:5%}"
            + "#turned{transform:scale(1);width:80px;height:60px}#fixed{position:fixed;left:3px;top:4px;width:20px;height:30px}</style></head><body>"
            + "<div id=before style='height:10px'></div><div id=cb><div id=block><div id=lines>words that wrap over several lines of a narrow box, and then some more</div></div>"
            + "<div id=long>" + text + "</div><div id=turned><div id=fixed></div></div><div id=abs></div></div><div style='height:" + after + "px'></div></body></html>";
    }

    private static InteractivePage Make(MutableDocument md) =>
        InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 640, ViewportHeight = 360 });

    private static MutableNode Element(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        throw new InvalidOperationException(id);
    }

    private static string Read(MutableDocument md, InteractivePage p)
    {
        var sb = new StringBuilder();
        LayoutQueries q = p.Layout;
        var rects = new Rect[128];
        foreach (string id in Ids.Split(' '))
        {
            Node n = p.NodeOf(Element(md, id));
            int count = q.GetClientRects(n, rects);
            sb.Append(id).Append(' ').Append(q.GetBoundingClientRect(n)).Append(' ').Append(string.Join(';', rects[..count]))
                .Append(' ').Append(q.ScrollWidth(n)).Append('x').Append(q.ScrollHeight(n))
                .Append(' ').Append(p.GetResolvedValue(n, "top")).Append(' ').Append(p.GetResolvedValue(n, "left")).Append('\n');
        }

        return sb.ToString();
    }

    [Theory]
    [InlineData("vertical-rl")]
    [InlineData("vertical-lr")]
    [InlineData("sideways-lr")]
    public void AScrollBarOnThePageMovesNothingInAVerticalBox(string writing)
    {
        var plain = MutableDocument.Parse(Page(writing, 0));
        var scrolls = MutableDocument.Parse(Page(writing, 2000));
        Assert.Equal(Read(plain, Make(plain)), Read(scrolls, Make(scrolls)));
    }

    [Theory]
    [InlineData("vertical-rl", 0)]
    [InlineData("vertical-lr", 0)]
    [InlineData("sideways-lr", 0)]
    [InlineData("vertical-rl", 2000)]
    [InlineData("vertical-lr", 2000)]
    public void AnEditedVerticalBoxEqualsAFreshOne(string writing, int after)
    {
        var md = MutableDocument.Parse(Page(writing, after));
        InteractivePage p = Make(md);
        Read(md, p);
        (string Id, string Style)[] edits =
        [
            ("before", "height:20px"),
            ("abs", "top:20%"),
            ("turned", "width:70px"),
            ("block", "height:140px"),
            ("before", "height:5px"),
        ];
        var made = new List<(string, string)>();
        foreach ((string id, string style) in edits)
        {
            Element(md, id).SetAttribute("style", style);
            made.Add((id, style));
            var other = MutableDocument.Parse(Page(writing, after));
            foreach ((string i, string s) in made)
            {
                Element(other, i).SetAttribute("style", s);
            }

            Assert.Equal(Read(other, Make(other)), Read(md, p));
        }
    }

    // A positioned box placed from outside a subtree that is copied is queued again: with vertical content around it, inside it, or both.
    private static string Loose(string writing) =>
        "<!DOCTYPE html><style>body{margin:0;font:14px Liberation Sans;position:relative}.a{position:absolute;width:10px;height:12px}</style><body>"
        + "<div id=before style='height:10px'></div>"
        + "<div id=outer style='width:500px'><div id=wrap><div id=v style='writing-mode:" + writing + ";width:200px;height:100px'><div>words <div id=a class=a></div>here</div></div></div><p id=s1>s</p></div>"
        + "<div id=cb style='position:relative;width:300px;height:140px;writing-mode:" + writing + "'><div id=h style='writing-mode:horizontal-tb;width:90px;height:60px'>"
        + "<div id=in><div>text <div id=b class=a></div>more</div></div><p id=s2>s</p></div><div><div id=c class=a></div>turned</div></div>"
        + "<div id=wrap2><div id=h2 style='width:200px'><div id=v2 style='writing-mode:" + writing + ";height:80px'><div id=d class=a></div>turned words</div></div></div></body>";

    [Theory]
    [InlineData("vertical-rl")]
    [InlineData("vertical-lr")]
    [InlineData("sideways-lr")]
    public void PositionedBoxesPlacedFromOutsideVerticalContentSurviveEdits(string writing)
    {
        var md = MutableDocument.Parse(Loose(writing));
        InteractivePage p = Make(md);
        string Boxes(MutableDocument d, InteractivePage page)
        {
            var sb = new StringBuilder();
            foreach (string id in "outer wrap v a cb h in b c wrap2 h2 v2 d".Split(' '))
            {
                sb.Append(id).Append(' ').Append(page.Layout.GetBoundingClientRect(page.NodeOf(Element(d, id)))).Append('\n');
            }

            return sb.ToString();
        }

        Boxes(md, p);
        (string Id, string Style)[] edits = [("s1", "height:30px"), ("before", "height:20px"), ("s2", "height:25px"), ("s1", "height:11px"), ("before", "height:4px")];
        var made = new Dictionary<string, string>();
        foreach ((string id, string style) in edits)
        {
            Element(md, id).SetAttribute("style", style);
            made[id] = style;
            var other = MutableDocument.Parse(Loose(writing));
            foreach ((string i, string s) in made)
            {
                Element(other, i).SetAttribute("style", s);
            }

            Assert.Equal(Boxes(other, Make(other)), Boxes(md, p));
        }
    }
}
