using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using Xunit;

namespace OneRender.Tests;

/// <summary>Two interactive pages made from one mutable document keep their own styles, layout and paint, and both follow its edits.</summary>
public class TwoPagesOnOneDocumentTests
{
    private const string Html =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}div{box-sizing:border-box}" +
        "#a{width:50%;height:40px;background:#f00;--c:#00f}#b{width:60px;height:20px;background:var(--c)}" +
        ".wide{width:90%!important}#a:hover{height:80px}@media (min-width:500px){#b{width:120px}}</style></head>" +
        "<body><div id=a><div id=b></div></div><div id=c style='height:10px'>text</div></body></html>";

    private static InteractivePage Open(MutableDocument doc, int width) =>
        InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = width, ViewportHeight = 300 });

    private static MutableNode Find(MutableDocument doc, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(doc.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }

        throw new InvalidOperationException(id);
    }

    private static Rect Box(InteractivePage p, MutableNode n) => p.GetBoundingClientRect(n);

    private static (int Count, ulong Hash) Paint(InteractivePage p, int width = 400)
    {
        var list = new DisplayList();
        new Painter().Paint(p.Page.Fragments, list, new PaintOptions(width, 300));
        ulong h = 14695981039346656037;
        for (int i = 0; i < list.Count; i++)
        {
            h = (h ^ list[i].ContentHash) * 1099511628211;
        }

        return (list.Count, h);
    }

    private static (int Count, ulong Hash) FreshPaint(MutableDocument doc, int width)
    {
        InteractivePage fresh = Open(MutableDocument.Create(doc.Snapshot().Document), width);
        return Paint(fresh, width);
    }

    [Fact]
    public void ASecondPageDoesNotChangeTheFirstPagesStyleLayoutOrPaint()
    {
        MutableDocument doc = MutableDocument.Parse(Html);
        InteractivePage first = Open(doc, 400);
        MutableNode a = Find(doc, "a"), b = Find(doc, "b");
        Rect before = Box(first, a);
        (int, ulong) paintBefore = Paint(first);
        Assert.Equal(200, before.Width, 3);
        Assert.Equal(60, Box(first, b).Width, 3);

        InteractivePage second = Open(doc, 800);
        Assert.Equal(400, Box(second, a).Width, 3);
        Assert.Equal(120, Box(second, b).Width, 3);

        // The first page is as it was: same boxes, same media query result, same paint, and its own viewport.
        Assert.Equal(before, Box(first, a));
        Assert.Equal(60, Box(first, b).Width, 3);
        Assert.Equal(paintBefore, Paint(first, 400));
        Assert.Equal("rgb(0, 0, 255)", first.GetResolvedValue(b, "background-color"));
        Assert.Equal("rgb(0, 0, 255)", second.GetResolvedValue(b, "background-color"));
    }

    [Fact]
    public void EditsToTheSharedDocumentReachBothPagesAndEqualFreshPages()
    {
        MutableDocument doc = MutableDocument.Parse(Html);
        InteractivePage first = Open(doc, 400);
        InteractivePage second = Open(doc, 800);
        MutableNode a = Find(doc, "a"), c = Find(doc, "c");

        a.SetAttribute("class", "wide");
        a.SetAttribute("style", "--c:#0f0");
        c.FirstChild.SetData("changed text");
        MutableNode extra = doc.CreateElement("div");
        extra.SetAttribute("style", "height:25px;background:#123");
        c.Parent.AppendChild(extra);

        Assert.Equal(360, Box(first, a).Width, 3);
        Assert.Equal(720, Box(second, a).Width, 3);
        Assert.Equal("rgb(0, 255, 0)", first.GetResolvedValue(Find(doc, "b"), "background-color"));
        Assert.Equal("rgb(0, 255, 0)", second.GetResolvedValue(Find(doc, "b"), "background-color"));
        Assert.Equal(FreshPaint(doc, 400), Paint(first));
        Assert.Equal(FreshPaint(doc, 800), Paint(second, 800));

        // An edit made while only the second page has looked at the document still reaches the first one afterwards.
        a.SetAttribute("class", string.Empty);
        Assert.Equal(400, Box(second, a).Width, 3);
        Assert.Equal(200, Box(first, a).Width, 3);
        Assert.Equal(FreshPaint(doc, 400), Paint(first));
    }

    [Fact]
    public void HoverOnOnePageDoesNotRestyleTheOther()
    {
        MutableDocument doc = MutableDocument.Parse(Html);
        InteractivePage first = Open(doc, 400);
        InteractivePage second = Open(doc, 400);
        MutableNode a = Find(doc, "a");
        first.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 5, Y = 5, Time = 10, PointerId = 1 });
        Assert.Equal(80, Box(first, a).Height, 3);
        Assert.Equal(40, Box(second, a).Height, 3);
        second.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 300, Y = 250, Time = 20, PointerId = 1 });
        Assert.Equal(80, Box(first, a).Height, 3);
    }

    [Fact]
    public void DroppingEitherPageLeavesTheOtherCorrect()
    {
        MutableDocument doc = MutableDocument.Parse(Html);
        InteractivePage keep = Open(doc, 400);
        MutableNode a = Find(doc, "a");
        WeakReference dropped = Drop(doc);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(dropped.IsAlive);
        a.SetAttribute("class", "wide");
        Assert.Equal(360, Box(keep, a).Width, 3);
        Assert.Equal(FreshPaint(doc, 400), Paint(keep));

        // The first of two pages is the one dropped.
        MutableDocument doc2 = MutableDocument.Parse(Html);
        WeakReference first = Drop(doc2);
        InteractivePage second = Open(doc2, 400);
        MutableNode a2 = Find(doc2, "a");
        a2.SetAttribute("class", "wide");
        Assert.Equal(360, Box(second, a2).Width, 3);
        GC.KeepAlive(first);
    }

    private const string FormHtml =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}input{box-sizing:border-box;appearance:none;display:block;width:10px;height:10px;border:0;padding:0}" +
        "#i:checked{width:77px}#c:checked{width:55px}</style></head><body><input id=i type=checkbox><input id=c type=checkbox></body></html>";

    [Fact]
    public void FormStateReachesEveryPageWhicheverFlushesFirst()
    {
        MutableDocument doc = MutableDocument.Parse(FormHtml);
        InteractivePage first = Open(doc, 400);
        InteractivePage second = Open(doc, 400);
        MutableNode i = Find(doc, "i"), c = Find(doc, "c");
        doc.SetCheckedOverride(i, true);
        doc.SetCheckedOverride(c, true);

        // The second page flushes first, the first page afterwards: both show both states.
        Assert.Equal(77, Box(second, i).Width, 3);
        Assert.Equal(55, Box(second, c).Width, 3);
        Assert.Equal(77, Box(first, i).Width, 3);
        Assert.Equal(55, Box(first, c).Width, 3);

        doc.SetCheckedOverride(i, false);
        Assert.Equal(10, Box(first, i).Width, 3);
        Assert.Equal(10, Box(second, i).Width, 3);
    }

    [Fact]
    public void APageMadeLaterStartsWithTheFormStateTheDocumentAlreadyHolds()
    {
        MutableDocument doc = MutableDocument.Parse(FormHtml);
        InteractivePage first = Open(doc, 400);
        MutableNode i = Find(doc, "i"), c = Find(doc, "c");
        doc.SetCheckedOverride(i, true);
        doc.SetCheckedOverride(c, true);
        Assert.Equal(77, Box(first, i).Width, 3);
        InteractivePage second = Open(doc, 400);
        Assert.Equal(77, Box(second, i).Width, 3);
        Assert.Equal(55, Box(second, c).Width, 3);
        Assert.Equal(77, Box(first, i).Width, 3);
    }

    [Fact]
    public void ARemovedModalLeavesTheTopLayerOfEveryPage()
    {
        MutableDocument doc = MutableDocument.Parse(
            "<!DOCTYPE html><html><head><style>html,body{margin:0}dialog{border:0;padding:0;margin:0;width:50px;height:50px;position:fixed;left:100px;top:100px}" +
            "#i{width:400px;height:300px}</style></head><body><div id=i></div><dialog id=a></dialog></body></html>");
        InteractivePage first = Open(doc, 400);
        InteractivePage second = Open(doc, 400);
        MutableNode dialog = Find(doc, "a"), i = Find(doc, "i");
        dialog.SetAttribute("open", "");
        doc.SetFormState(dialog, FormStateKind.Modal, true);

        // The modal makes what is outside it inert in both pages.
        Assert.NotEqual(first.NodeOf(i), first.ElementFromPoint(20, 20));
        Assert.NotEqual(second.NodeOf(i), second.ElementFromPoint(20, 20));

        dialog.Remove();
        Assert.Equal(second.NodeOf(i), second.ElementFromPoint(20, 20));
        Assert.Equal(first.NodeOf(i), first.ElementFromPoint(20, 20));
    }

    [Theory]
    [InlineData("a-disabled", "b-checked")]
    [InlineData("a-checked", "b-disabled")]
    public void ACheckednessAndAHostStateSetTogetherBothShow(string first, string second)
    {
        MutableDocument doc = MutableDocument.Parse(
            "<!DOCTYPE html><html><head><style>html,body{margin:0}input{appearance:none;margin:0;display:block;width:10px;height:10px;border:0;padding:0}" +
            "input:checked{width:77px}input:disabled{height:22px}</style></head><body><input type=checkbox id=a><input type=checkbox id=b></body></html>");
        InteractivePage page = Open(doc, 400);
        Box(page, Find(doc, "a"));
        foreach (string change in new[] { first, second })
        {
            MutableNode box = Find(doc, change[..1]);
            if (change.EndsWith("checked", StringComparison.Ordinal))
            {
                doc.SetCheckedOverride(box, true);
            }
            else
            {
                doc.SetFormState(box, FormStateKind.Disabled, true);
            }
        }

        InteractivePage fresh = Open(doc, 400);
        foreach (string id in new[] { "a", "b" })
        {
            Assert.Equal(Box(fresh, Find(doc, id)), Box(page, Find(doc, id)));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RandomFormStateAndModalEditsGiveBothPagesWhatANewPageShows(int seed)
    {
        MutableDocument doc = MutableDocument.Parse(
            "<!DOCTYPE html><html><head><style>html,body{margin:0}input{appearance:none;margin:0;display:block;width:10px;height:10px;background:#111}" +
            "input:checked{width:77px}input:disabled{height:22px}dialog{border:0;padding:0;margin:0;width:50px;height:50px;background:#0f0}" +
            "dialog:modal{width:90px}</style></head><body><div id=w><input type=checkbox id=a><input type=checkbox id=b></div><dialog id=d></dialog></body></html>");
        var pages = new List<InteractivePage> { Open(doc, 400), Open(doc, 400) };
        MutableNode a = Find(doc, "a"), b = Find(doc, "b"), d = Find(doc, "d"), body = d.Parent;
        d.SetAttribute("open", "");
        var random = new Random(seed);
        for (int step = 0; step < 60; step++)
        {
            MutableNode box = random.Next(2) == 0 ? a : b;
            switch (random.Next(6))
            {
                case 0:
                    doc.SetCheckedOverride(box, random.Next(2) == 0);
                    break;
                case 1:
                    doc.SetFormState(box, FormStateKind.Disabled, random.Next(2) == 0 ? true : null);
                    break;
                case 2 when !d.Parent.IsNull:
                    doc.SetFormState(d, FormStateKind.Modal, random.Next(2) == 0 ? true : null);
                    break;
                case 3 when !d.Parent.IsNull:
                    d.Remove();
                    break;
                case 4 when d.Parent.IsNull:
                    body.AppendChild(d);
                    break;
            }

            // One page looks now and then, so each falls behind the other by several edits.
            if (random.Next(3) == 0)
            {
                Box(pages[random.Next(2)], a);
            }

            if (step % 7 == 6)
            {
                InteractivePage fresh = Open(doc, 400);
                Box(fresh, a);
                foreach (InteractivePage page in pages)
                {
                    Box(page, a);
                    Assert.Equal(Paint(fresh), Paint(page));
                }

                fresh.Dispose();
            }
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Drop(MutableDocument doc)
    {
        InteractivePage p = Open(doc, 600);
        Assert.Equal(300, Box(p, Find(doc, "a")).Width, 3);
        return new WeakReference(p);
    }
}
