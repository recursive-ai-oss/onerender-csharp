using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using H = RecursiveAI.OneHtml.Events;

namespace OneRender.Tests;

/// <summary>
/// The top layer (HTML §6.12.1, CSS Position 4), the focus update steps (HTML §6.6.4) as script sees them, the host's <c>:focus-visible</c>
/// state, and the containing block of fixed boxes (CSS Position 3 §3).
/// </summary>
public class TopLayerFocusTests
{
    private static HtmlPageOptions Options(int w = 300, int h = 300) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden };

    private static MutableNode Find(MutableNode from, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(from);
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

        return default;
    }

    private static byte[] Pixel(InteractivePage p, int x, int y, int w = 300, int h = 300)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        byte[] px = DisplayListRasterizer.Render(list, w, h).Pixels;
        return [px[((y * w) + x) * 4], px[(((y * w) + x) * 4) + 1], px[(((y * w) + x) * 4) + 2]];
    }

    private const string Scrim = "<style>dialog{border:0;padding:0;margin:0;width:100px;height:100px;background:#00ff00;position:fixed;left:50px;top:50px}" +
        ".scrim{position:fixed;inset:0;background:#000;z-index:1}dialog::backdrop{background:none}</style><div class=scrim></div><dialog id=d open></dialog>";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AModalDialogPaintsAndHitsAboveAPositionedSiblingWithAZIndex(bool inShadowRoot)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}</style></head><body>" + (inShadowRoot ? "<div id=h></div>" : Scrim) + "</body></html>");
        MutableNode scope = md.Root;
        if (inShadowRoot)
        {
            scope = Find(md.Root, "h").AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
            scope.SetInnerHtml(Scrim);
        }

        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode dialog = Find(scope, "d");
        Assert.Equal([0, 0, 0], Pixel(p, 100, 100));
        Assert.NotEqual(InputOutcome.None, p.SetModal(p.NodeOf(dialog), true));

        Assert.Equal([0, 255, 0], Pixel(p, 100, 100));
        Assert.Equal([0, 0, 0], Pixel(p, 10, 10));
        // From the document the dialog in a shadow tree is seen as its host (DOM §4.2.2 retargeting).
        Assert.Equal(inShadowRoot ? "h" : "d", Ix.IdOf(p.ElementFromPoint(100, 100)));

        // Closing it puts the scrim back on top.
        p.SetModal(p.NodeOf(dialog), false);
        Assert.Equal([0, 0, 0], Pixel(p, 100, 100));
    }

    [Fact]
    public void TheBackdropPaintsBelowTheDialogAboveThePageAndTargetsTheDialog()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}dialog{border:0;padding:0;margin:0;width:100px;height:100px;background:#00ff00;position:fixed;left:50px;top:50px}" +
            "dialog::backdrop{background:#0000ff}.page{position:relative;z-index:5;width:300px;height:300px;background:#ff0000}</style></head><body><div class=page></div><dialog id=d open></dialog></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.SetModal(p.NodeOf(Find(md.Root, "d")), true);

        Assert.Equal([0, 255, 0], Pixel(p, 100, 100));
        Assert.Equal([0, 0, 255], Pixel(p, 10, 10));
        Assert.Equal("d", Ix.IdOf(p.ElementFromPoint(10, 10)));
    }

    [Fact]
    public void ALaterTopLayerElementCoversAnEarlierOne()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}dialog{border:0;padding:0;margin:0;width:100px;height:100px;position:fixed;left:50px;top:50px}" +
            "#a{background:#ff0000}#b{background:#00ff00;z-index:-3}dialog::backdrop{background:none}</style></head><body><dialog id=b open></dialog><dialog id=a open></dialog></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.SetModal(p.NodeOf(Find(md.Root, "a")), true);
        p.SetModal(p.NodeOf(Find(md.Root, "b")), true);
        Assert.Equal([0, 255, 0], Pixel(p, 100, 100));
        p.SetModal(p.NodeOf(Find(md.Root, "b")), false);
        Assert.Equal([255, 0, 0], Pixel(p, 100, 100));
    }

    private static List<string> FocusLog(out InteractivePage page, out MutableDocument md, bool moveByKey)
    {
        md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}input{position:absolute;left:10px;width:60px;height:20px}</style></head><body>" +
            "<input id=a style='top:10px'><input id=b style='top:50px'></body></html>");
        page = InteractivePage.Create(md, Options());
        var log = new List<string>();
        MutableDocument doc = md;
        MutableNode a = Find(md.Root, "a");
        foreach (string t in new[] { "blur", "focusout" })
        {
            page.Events.AddEventListener(EventTarget.Of(page.NodeOf(a)), t, _ => log.Add(t + ":" + a.Matches(":focus") + ":" + (H.Focus.FocusedElement(doc) == a)));
        }

        page.Focus(page.NodeOf(a));
        log.Clear();
        if (moveByKey)
        {
            page.HandleKey(Ix.Key("Tab"));
        }
        else
        {
            page.Focus(page.NodeOf(Find(md.Root, "b")));
        }

        return log;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DuringBlurAndFocusoutTheOldElementNoLongerMatchesFocus(bool byKey)
    {
        List<string> log = FocusLog(out InteractivePage p, out MutableDocument md, byKey);
        Assert.Equal(["blur:False:False", "focusout:False:False"], log);
        Assert.Equal("b", H.Focus.FocusedElement(md).GetAttribute("id"));
        Assert.Equal("b", Ix.IdOf(p.FocusedElement));
    }

    [Fact]
    public void FocusEventsStillRunInOrderWithRelatedTargets()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><body><button id=a>a</button><button id=b>b</button></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        var log = new List<string>();
        foreach (string id in new[] { "a", "b" })
        {
            foreach (string t in new[] { "blur", "focusout", "focus", "focusin" })
            {
                p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md.Root, id))), t, e => log.Add(t + "@" + id + "<" + (((FocusEvent)e).RelatedTarget.IsNull ? "-" : Ix.IdOf(((FocusEvent)e).RelatedTarget.Node))));
            }
        }

        p.Focus(p.NodeOf(Find(md.Root, "a")));
        log.Clear();
        p.Focus(p.NodeOf(Find(md.Root, "b")));
        Assert.Equal(["blur@a<b", "focusout@a<b", "focus@b<a", "focusin@b<a"], log);
    }

    [Fact]
    public void TheDocumentsFocusVisibleStateFollowsTheHeuristicBeforeTheEventsRun()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}button{position:absolute;left:10px;width:80px;height:30px}</style></head><body>" +
            "<button id=a style='top:10px'>a</button><button id=b style='top:60px'>b</button><button id=c style='top:110px'>c</button></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode a = Find(md.Root, "a"), b = Find(md.Root, "b"), c = Find(md.Root, "c");
        var seen = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(b)), "focus", _ => seen.Add("b focus:" + b.Matches(":focus-visible") + ":" + md.FocusVisible));
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(c)), "focus", _ => seen.Add("c focus:" + c.Matches(":focus-visible") + ":" + md.FocusVisible));

        // A press on a button focuses it without the ring; script focus after it shows none either.
        p.HandlePointer(Ix.Down(20, 20, 1));
        p.HandlePointer(Ix.Up(20, 20, 2));
        Assert.False(md.FocusVisible);
        Assert.False(a.Matches(":focus-visible"));
        p.Focus(p.NodeOf(b));
        Assert.Equal(["b focus:False:False"], seen);

        // After a key, focus shows the ring.
        p.HandleKey(Ix.Key("Tab"));
        Assert.True(md.FocusVisible);
        Assert.True(c.Matches(":focus-visible"));
        Assert.Equal("c focus:True:True", seen[^1]);
    }

    [Theory]
    [InlineData("position:relative;z-index:0")]
    [InlineData("position:relative")]
    public void AFixedChildOfAnItemInAScrollingContainerIsNotClippedByIt(string item)
    {
        string html = "<div style='display:flex;flex-direction:column;overflow:auto;position:relative;width:200px;height:49px'><div style='display:flex;height:100%;overflow:inherit;width:100%'>" +
            "<div style='" + item + ";display:inline-flex;width:60px;height:40px'><div id=f style='position:fixed;left:100px;top:100px;width:50px;height:50px;background:#00ff00'></div></div></div></div>";
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0;background:#fff}</style></head><body>" + html + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        Assert.Equal([0, 255, 0], Pixel(p, 120, 120));
        Assert.Equal("f", Ix.IdOf(p.ElementFromPoint(120, 120)));
    }

    [Fact]
    public void AFixedChildStaysClippedWhenAnAncestorFormsItsContainingBlock()
    {
        string html = "<div style='overflow:auto;position:relative;width:200px;height:49px'><div style='position:relative;z-index:0;transform:translate(0,0);width:60px;height:40px'>" +
            "<div style='position:fixed;left:100px;top:100px;width:50px;height:50px;background:#00ff00'></div></div></div>";
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0;background:#fff}</style></head><body>" + html + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        Assert.Equal([255, 255, 255], Pixel(p, 120, 120));
    }
}
