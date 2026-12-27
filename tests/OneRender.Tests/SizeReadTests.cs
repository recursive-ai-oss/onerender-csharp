using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A size read after a change reads the element and its ancestors, not the page: it answers what a walk of the whole tree answers, and the
/// walk and the index by place are made when a hit test asks for them.
/// </summary>
public class SizeReadTests
{
    private const string Style =
        "html,body{margin:0}body{font:14px Liberation Sans;width:600px}.m{display:none}input:checked~.m{display:flex;gap:3px}" +
        ".s{height:80px;width:220px;overflow:auto;position:relative;border:3px solid;padding:4px}.s>div{height:200px}" +
        ".k{position:sticky;top:2px;background:#ccc}.a{position:absolute;left:11px;top:7px}.f{position:fixed;right:4px;bottom:4px}" +
        ".t{transform:translate(9px,4px) scale(1.1)}.w{width:333px}.z{position:relative;z-index:2;left:5px}.c{overflow:hidden;width:90px}" +
        "table{border-collapse:collapse}td{border:1px solid;padding:2px}.n{scroll-snap-type:y mandatory}.s p{scroll-snap-align:start}";

    private const string Body =
        "<input type=checkbox id=b><p class=m><span>one</span><span>two</span></p>" +
        "<div class=s id=sc><p class=k>sticks</p><span class=a>abs <b>bold</b></span><div>tall <a href=#>link</a></div></div>" +
        "<div class=t><div class=z><span class=c>clipped words that run on</span></div><div class=f>fixed <i>in a transform</i></div></div>" +
        "<div class=f>really fixed</div><table><tr><td>cell</td><td><span class=t>turned</span></td></tr></table>" +
        "<p>Words that wrap over <em>several lines so that an inline box has more than one rectangle to report to its caller</em>, at least two.</p>";

    private static InteractivePage Make(MutableDocument md) =>
        InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 640, ViewportHeight = 360 });

    private static List<MutableNode> Elements(MutableDocument md)
    {
        var all = new List<MutableNode>();
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element)
            {
                all.Add(n);
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return all;
    }

    private static string Read(InteractivePage p, MutableNode element)
    {
        Node n = p.NodeOf(element);
        LayoutQueries q = p.Layout;
        var rects = new Rect[32];
        int count = q.GetClientRects(n, rects);
        return $"{q.GetBoundingClientRect(n)} {string.Join(';', rects.Take(count))} {q.OffsetLeft(n)},{q.OffsetTop(n)} {q.OffsetWidth(n)}x{q.OffsetHeight(n)} "
            + $"{q.OffsetParent(n).Index} {q.ClientWidth(n)}x{q.ClientHeight(n)} {q.ScrollWidth(n)}x{q.ScrollHeight(n)} {q.ScrollLeft(n)},{q.ScrollTop(n)}";
    }

    private static MutableNode Change(Random random, MutableDocument md, InteractivePage p, List<MutableNode> elements)
    {
        MutableNode element = elements[random.Next(4, elements.Count)];
        switch (random.Next(7))
        {
            case 0:
                p.Click(p.NodeOf(elements.First(e => e.GetAttribute("id") == "b")), 0);
                break;
            case 1:
                element.SetAttribute("class", new[] { "w", "t", "z", "a", "k", "f", "c", "s n", string.Empty }[random.Next(9)]);
                break;
            case 2:
                element.SetAttribute("style", new[] { "margin-left:13px", "color:red", "transform:rotate(3deg)", "position:relative;top:6px", string.Empty }[random.Next(5)]);
                break;
            case 3:
                element.AppendChild(md.CreateTextNode(" more words"));
                break;
            case 4:
                MutableNode scroller = elements.First(e => e.GetAttribute("id") == "sc");
                p.ScrollElementTo(p.NodeOf(scroller), 0, random.Next(120));
                break;
            case 5:
                p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = random.Next(600), Y = random.Next(340) });
                break;
            default:
                element.SetAttribute("hidden", string.Empty);
                break;
        }

        return element;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void ReadsAfterChangesAnswerAsAWalkOfTheWholeTreeDoes(int seed)
    {
        var random = new Random(seed);
        MutableDocument md = MutableDocument.Parse($"<!DOCTYPE html><style>{Style}</style><body>{Body}");
        using InteractivePage p = Make(md);
        List<MutableNode> elements = Elements(md);
        for (int step = 0; step < 80; step++)
        {
            for (int changes = random.Next(1, 3); changes > 0; changes--)
            {
                Change(random, md, p, elements);
            }

            // Removed from view or not, every element answers; the order differs so that chains are read from either end.
            var read = new List<(MutableNode Element, string Answer)>();
            for (int reads = random.Next(1, 8); reads > 0; reads--)
            {
                MutableNode element = elements[random.Next(elements.Count)];
                read.Add((element, Read(p, element)));
            }

            p.Hits.Rebuild();
            foreach ((MutableNode element, string answer) in read)
            {
                Assert.Equal($"seed {seed} step {step}: {Read(p, element)}", $"seed {seed} step {step}: {answer}");
            }
        }
    }

    [Fact]
    public void AReadAfterAChangeWalksNoFurtherThanTheAncestors()
    {
        string cards = string.Concat(Enumerable.Range(0, 200).Select(i => $"<div><p>card {i}</p></div>"));
        MutableDocument md = MutableDocument.Parse($"<!DOCTYPE html><style>{Style}</style><body><input type=checkbox id=b><p class=m><span>menu</span></p>{cards}");
        using InteractivePage p = Make(md);
        List<MutableNode> elements = Elements(md);
        MutableNode box = elements.First(e => e.GetAttribute("id") == "b");
        MutableNode menu = elements.First(e => e.GetAttribute("class") == "m");
        for (int i = 0; i < 4; i++)
        {
            p.Click(p.NodeOf(box), i);
            int walks = p.Hits.FullWalks, visits = p.Hits.ChainVisits;
            Rect r = p.GetBoundingClientRect(menu);
            Assert.Equal(i % 2 == 0, r.Height > 0);
            Assert.Equal(walks, p.Hits.FullWalks);
            Assert.InRange(p.Hits.ChainVisits - visits, 0, 8);
        }

        // An edit of the document, too: the flush itself reads no more than it must.
        MutableNode card = elements.First(e => e.LocalName == "div");
        for (int i = 0; i < 3; i++)
        {
            card.SetAttribute("style", $"margin-left:{i}px");
            int walks = p.Hits.FullWalks, visits = p.Hits.ChainVisits;
            Assert.Equal(i, p.GetBoundingClientRect(card).X, 0.01);
            Assert.Equal(walks, p.Hits.FullWalks);
            Assert.InRange(p.Hits.ChainVisits - visits, 0, 8);
        }

        p.Click(p.NodeOf(box), 9);
        Rect shown = p.GetBoundingClientRect(menu);
        Assert.Equal(menu, p.MutableElementFromPoint(shown.Right - 1, shown.Y + 1));
    }

    [Fact]
    public void ARunningTransitionCarriesOnWhenAnotherPropertyStartsOne()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>p{transition:all 1s linear;width:100px;height:10px}.a{width:200px}.b{height:30px}</style><body><p>x</p><p>y</p>");
        using var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 640, ViewportHeight = 360 });
        List<MutableNode> elements = Elements(md);
        MutableNode first = elements.First(e => e.LocalName == "p");
        p.Advance(0);
        first.SetAttribute("class", "a");
        p.Flush();
        p.Advance(500);
        first.SetAttribute("class", "a b");
        p.Flush();
        p.Advance(750);
        Rect r = p.GetBoundingClientRect(first);
        Assert.Equal(175, r.Width, 0.5);
        Assert.Equal(15, r.Height, 0.5);
    }
}
