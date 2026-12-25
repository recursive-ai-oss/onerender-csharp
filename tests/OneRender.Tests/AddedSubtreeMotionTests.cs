using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Text;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// A subtree added with animations and transitions at several depths behaves as the same page built with it: each of its nodes is
// looked at once, after the one above it.
public class AddedSubtreeMotionTests
{
    private const string Sheet =
        "<style>body{margin:0;color:rgb(0,0,0)}@keyframes grow{from{width:100px}to{width:300px}}" +
        "@keyframes tint{from{color:rgb(100,0,0)}to{color:rgb(200,0,0)}}" +
        ".g{animation:grow 1s linear forwards}.c{animation:tint 1s linear forwards}.t{width:100px;transition:width 1s linear}" +
        ".t.wide{width:200px}.t::before{content:'b';display:block;width:10px;animation:grow 1s linear forwards}</style>";

    private const string Subtree =
        "<div id=a class=c><div id=b class=g><div id=e><div id=f class=t><div id=h class=g><span id=i>x</span></div></div></div></div>" +
        "<div id=j><div id=k class=t>y</div></div></div>";

    private static readonly string[] Ids = ["a", "b", "e", "f", "h", "i", "j", "k"];

    private static InteractivePage Make(string body, out MutableDocument doc)
    {
        InteractivePage p = InteractivePage.Create(MutableDocument.Parse("<!DOCTYPE html>" + Sheet + "<body><div id=d>" + body + "</div>"), new HtmlPageOptions(FontProviders.CreateDefault()));
        doc = p.MutableDocument!;
        return p;
    }

    private static string Describe(InteractivePage p, MutableDocument doc) =>
        string.Join('\n', Ids.Select(id => $"{id} {p.GetResolvedValue(doc.GetElementById(id), "width")} {p.GetResolvedValue(doc.GetElementById(id), "color")}"))
        + "\n" + p.Page.Fragments.Dump();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAddedSubtreeMovesAsOneBuiltWithThePage(bool nodeByNode)
    {
        InteractivePage built = Make(Subtree, out MutableDocument builtDoc);
        InteractivePage added = Make(string.Empty, out MutableDocument doc);
        built.Advance(0);
        added.Advance(0);
        MutableNode d = doc.GetElementById("d");
        if (nodeByNode)
        {
            // The children are put into their parents before the outermost goes into the page, and one after it.
            MutableNode scratch = doc.CreateElement("div");
            scratch.SetInnerHtml(Subtree);
            MutableNode a = scratch.FirstChild, j = a.LastChild;
            a.RemoveChild(j);
            d.AppendChild(a);
            a.AppendChild(j);
        }
        else
        {
            d.SetInnerHtml(Subtree);
        }

        for (double now = 0; now <= 500; now += 100)
        {
            built.Advance(now);
            added.Advance(now);
        }

        Assert.Equal("200px", added.GetResolvedValue(doc.GetElementById("h"), "width"));
        Assert.Equal("rgb(150, 0, 0)", added.GetResolvedValue(doc.GetElementById("i"), "color"));
        Assert.Equal(Describe(built, builtDoc), Describe(added, doc));

        builtDoc.GetElementById("f").SetAttribute("class", "t wide");
        builtDoc.GetElementById("k").SetAttribute("class", "t wide");
        doc.GetElementById("f").SetAttribute("class", "t wide");
        doc.GetElementById("k").SetAttribute("class", "t wide");
        for (double now = 500; now <= 1000; now += 100)
        {
            built.Advance(now);
            added.Advance(now);
        }

        Assert.Equal("150px", added.GetResolvedValue(doc.GetElementById("k"), "width"));
        Assert.Equal(Describe(built, builtDoc), Describe(added, doc));
    }
}
