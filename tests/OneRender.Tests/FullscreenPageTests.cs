using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Elements a host puts in full screen (Fullscreen Standard): on top with a <c>::backdrop</c>, hit first, the rest of the document inert,
/// and the scroll position back when the last one leaves. The expected answers are those of Chrome for Testing 156.
/// </summary>
public class FullscreenPageTests
{
    private const string Page = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{height:2000px}" +
        "#o{position:fixed;left:0;top:0;width:50px;height:50px;z-index:2147483647}#w{transform:translate(20px,20px);overflow:hidden;width:120px;height:120px;opacity:.5}" +
        "#f{width:100px;height:100px;background:lime}#f2{width:60px;height:60px;background:blue}input{width:40px}" +
        "#po{margin:0;left:200px;top:200px;width:50px;height:50px}#dd{margin:0;left:100px;top:100px;width:80px;height:80px}" +
        "</style></head><body><button id=o>o</button><input id=oi><div id=w><div id=f><input id=fi><div id=in popover style='margin:0;left:60px;top:60px;width:30px;height:30px'></div>" +
        "<dialog id=dd><input id=ddi></dialog></div></div><div id=f2><input id=f2i></div><div id=po popover><input id=poi></div></body></html>";

    private static HtmlPageOptions Options() =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden };

    private static (MutableDocument, InteractivePage) Open(string html = Page)
    {
        MutableDocument md = MutableDocument.Parse(html);
        return (md, InteractivePage.Create(md, Options()));
    }

    private static MutableNode Find(MutableDocument md, string id)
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

        return default;
    }

    private static MutableNode Html(MutableDocument md)
    {
        MutableNode n = md.Root.FirstChild;
        while (n.Kind != NodeKind.Element)
        {
            n = n.NextSibling;
        }

        return n;
    }

    private static double ScrollY(MutableDocument md, InteractivePage p) => p.Layout.ScrollTop(p.NodeOf(Html(md)));

    private static void Enter(MutableDocument md, InteractivePage p, string id)
    {
        md.SetFormState(Find(md, id), FormStateKind.Fullscreen, true);
        p.Flush();
    }

    private static void Leave(MutableDocument md, InteractivePage p, string id)
    {
        md.SetFormState(Find(md, id), FormStateKind.Fullscreen, null);
        p.Flush();
    }

    private static string? Hit(InteractivePage p, double x, double y) => Ix.IdOf(p.ElementFromPoint(x, y));

    private static bool CanFocus(MutableDocument md, InteractivePage p, string id)
    {
        p.Focus(p.NodeOf(Find(md, id)), scrollIntoView: false);
        return p.FocusedMutableNode == Find(md, id);
    }

    private static byte[] Pixels(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        return DisplayListRasterizer.Render(list, 300, 300, new RasterOptions { Background = PaintColor.White }).Pixels;
    }

    private static (byte R, byte G, byte B) At(byte[] pixels, int x, int y) => (pixels[(y * 300 + x) * 4], pixels[(y * 300 + x) * 4 + 1], pixels[(y * 300 + x) * 4 + 2]);

    [Fact]
    public void AFullscreenElementFillsTheViewportAboveEverythingAndTheRestIsInert()
    {
        (MutableDocument md, InteractivePage p) = Open();
        byte[] before = Pixels(p);
        p.Focus(p.NodeOf(Find(md, "oi")));
        Assert.Equal("o", Hit(p, 5, 5));

        Enter(md, p, "f");

        // Above a z-index, out of a transformed, clipping, translucent ancestor, over the whole viewport.
        Assert.Equal("fi", Hit(p, 5, 5));
        Assert.Equal("f", Hit(p, 295, 295));
        Assert.Equal(((byte)0, (byte)255, (byte)0), At(Pixels(p), 295, 295));
        Assert.True(p.FocusedMutableNode.IsNull);
        Assert.False(CanFocus(md, p, "o"));
        Assert.False(CanFocus(md, p, "oi"));
        Assert.True(CanFocus(md, p, "fi"));

        Leave(md, p, "f");
        Assert.Equal("o", Hit(p, 5, 5));
        Assert.True(CanFocus(md, p, "oi"));
        p.Focus(default(Node));
        Assert.Equal(before, Pixels(p));
    }

    [Fact]
    public void TheLastToEnterIsOnTopAndTheOtherComesBack()
    {
        (MutableDocument md, InteractivePage p) = Open();
        Enter(md, p, "f");
        Enter(md, p, "f2");
        Assert.Equal("f2i", Hit(p, 5, 5));
        Assert.False(CanFocus(md, p, "fi"));
        Assert.True(CanFocus(md, p, "f2i"));
        Leave(md, p, "f2");
        Assert.Equal("fi", Hit(p, 5, 5));
        Assert.True(CanFocus(md, p, "fi"));
    }

    [Theory]
    [InlineData("w", "f", "f")]
    [InlineData("f", "w", "w")]
    public void ElementsThatEnterBeforeOneFlushStackInTheOrderTheyEntered(string first, string second, string shown)
    {
        (MutableDocument md, InteractivePage p) = Open();
        for (int round = 0; round < 2; round++)
        {
            md.SetFormState(Find(md, first), FormStateKind.Fullscreen, true);
            md.SetFormState(Find(md, second), FormStateKind.Fullscreen, true);
            p.Flush();
            Assert.Equal(shown, Hit(p, 295, 295));
            md.SetFormState(Find(md, "w"), FormStateKind.Fullscreen, null);
            md.SetFormState(Find(md, "f"), FormStateKind.Fullscreen, null);
            p.Flush();
            Assert.Equal("o", Hit(p, 5, 5));
        }
    }

    [Fact]
    public void APopoverOrDialogOpenedFromAFullscreenElementShowsAboveIt()
    {
        (MutableDocument md, InteractivePage p) = Open();
        Enter(md, p, "f");
        p.SetPopoverOpen(p.NodeOf(Find(md, "in")), true);
        Assert.Equal("in", Hit(p, 65, 65));
        p.SetPopoverOpen(p.NodeOf(Find(md, "in")), false);
        p.ShowModal(p.NodeOf(Find(md, "dd")));
        Assert.Equal("ddi", p.FocusedMutableNode.GetAttribute("id"));
        Assert.Equal("dd", Hit(p, 295, 295));
        Assert.False(CanFocus(md, p, "fi"));
    }

    [Fact]
    public void APopoverOutsideTheFullscreenElementIsInertAlsoWhenOpenedLater()
    {
        (MutableDocument md, InteractivePage p) = Open();
        Enter(md, p, "f");
        p.SetPopoverOpen(p.NodeOf(Find(md, "po")), true);
        Assert.Equal("f", Hit(p, 202, 202));
        Assert.False(CanFocus(md, p, "poi"));
    }

    [Fact]
    public void AModalDialogOpenedBeforeKeepsBlockingTheFullscreenElementAboveIt()
    {
        (MutableDocument md, InteractivePage p) = Open();
        MutableNode dialog = md.CreateElement("dialog");
        dialog.SetAttribute("id", "m");
        dialog.SetInnerHtml("<input id=mi>");
        Find(md, "o").Parent.AppendChild(dialog);
        p.ShowModal(p.NodeOf(dialog));
        Enter(md, p, "f");
        Assert.Equal(((byte)0, (byte)255, (byte)0), At(Pixels(p), 295, 295));
        Assert.Equal("m", Hit(p, 295, 295));
        Assert.False(CanFocus(md, p, "fi"));
        Assert.True(CanFocus(md, p, "mi"));
    }

    [Theory]
    [InlineData("<div id=v></div>")]
    [InlineData("<canvas id=v></canvas>")]
    [InlineData("<video id=v></video>")]
    [InlineData("<img id=v>")]
    [InlineData("<input id=v type=image>")]
    [InlineData("<iframe id=v></iframe>")]
    [InlineData("<object id=v></object>")]
    [InlineData("<embed id=v src=movie.bin type=video/x-none>")]
    [InlineData("<svg id=v></svg>")]
    public void TheBackdropOfAnyFullscreenElementHidesThePage(string element)
    {
        (MutableDocument md, InteractivePage p) = Open("<!DOCTYPE html><html><body style='margin:0;background:red'>" + element +
            "<div style='width:400px;height:400px;background:lime'></div></body></html>");

        Enter(md, p, "v");
        Assert.Equal(((byte)0, (byte)0, (byte)0), At(Pixels(p), 20, 299));

        Leave(md, p, "v");
        Assert.Equal(((byte)0, (byte)255, (byte)0), At(Pixels(p), 20, 299));
    }

    [Fact]
    public void TheBackdropOfAModalDialogCoversReplacedContent()
    {
        (MutableDocument md, InteractivePage p) = Open("<!DOCTYPE html><html><head><style>::backdrop{background:black}</style></head><body style='margin:0'>" +
            "<canvas style='width:300px;height:300px;background:lime'></canvas><dialog id=m>d</dialog></body></html>");

        p.ShowModal(p.NodeOf(Find(md, "m")));
        Assert.Equal(((byte)0, (byte)0, (byte)0), At(Pixels(p), 20, 20));
    }

    [Fact]
    public void TheRootElementMatchesAndBlocksNothing()
    {
        (MutableDocument md, InteractivePage p) = Open();
        p.ScrollViewportTo(0, 300);
        byte[] before = Pixels(p);
        md.SetFormState(Html(md), FormStateKind.Fullscreen, true);
        p.Flush();
        Assert.Equal("o", Hit(p, 5, 5));
        Assert.True(CanFocus(md, p, "oi"));
        p.Focus(default(Node));
        Assert.Equal(before, Pixels(p));
        Assert.Equal(300, ScrollY(md, p));
    }

    [Theory]
    [InlineData("leave")]
    [InlineData("remove")]
    [InlineData("move")]
    public void TheViewportScrollComesBackWhenTheLastElementLeaves(string how)
    {
        (MutableDocument md, InteractivePage p) = Open("<!DOCTYPE html><body style=margin:0><div style=height:100px></div><div id=f style=height:2000px></div><div id=g></div>");
        p.ScrollViewportTo(0, 1500);
        Enter(md, p, "f");

        // The element left the flow: there is less to scroll.
        Assert.True(ScrollY(md, p) < 1500);
        if (how == "leave")
        {
            Leave(md, p, "f");
            Assert.Equal(1500, ScrollY(md, p));
        }
        else
        {
            if (how == "remove")
            {
                Find(md, "f").Remove();
            }
            else
            {
                Find(md, "g").AppendChild(Find(md, "f"));
            }

            p.Flush();
            Assert.Equal(how == "move" ? 1500 : 0, ScrollY(md, p));
        }

        Assert.NotEqual("f", how == "remove" ? Hit(p, 5, 5) : "");
    }

    // The order docs/fullscreen.md gives a host: the state before the viewport grows, and cleared after it has shrunk back.
    [Fact]
    public void TheScrollComesBackAlsoWhenTheHostResizesTheViewport()
    {
        (MutableDocument md, InteractivePage p) = Open("<!DOCTYPE html><body style=margin:0><div style=height:2000px></div><div id=f></div>");
        p.ScrollViewportTo(0, 1700);
        Enter(md, p, "f");
        p.Resize(800, 900);
        p.Resize(300, 300);
        Leave(md, p, "f");
        Assert.Equal(1700, ScrollY(md, p));
    }

    [Fact]
    public void AStatePreservingMoveStaysFullscreen()
    {
        (MutableDocument md, InteractivePage p) = Open();
        Enter(md, p, "f");
        Assert.True(CanFocus(md, p, "fi"));
        Find(md, "f2").MoveBefore(Find(md, "f"), default);
        p.Flush();
        Assert.Equal("fi", Hit(p, 5, 5));
        Assert.Equal("fi", p.FocusedMutableNode.GetAttribute("id"));
        Assert.False(CanFocus(md, p, "o"));
    }

    [Theory]
    [InlineData("elsewhere", true)]
    [InlineData("in place", true)]
    [InlineData("moveBefore", false)]
    public void FocusGoesToTheBodyWhenTheFocusedElementIsMovedByRemovingIt(string how, bool lost)
    {
        (MutableDocument md, InteractivePage p) = Open("<!DOCTYPE html><body><div id=a><input id=i></div><div id=b></div>");
        Assert.True(CanFocus(md, p, "i"));
        MutableNode i = Find(md, "i");
        switch (how)
        {
            case "elsewhere":
                Find(md, "b").AppendChild(i);
                break;
            case "in place":
                Find(md, "a").AppendChild(i);
                break;
            default:
                Find(md, "b").MoveBefore(i, default);
                break;
        }

        p.Flush();
        Assert.Equal(lost, p.FocusedMutableNode.IsNull);
        Assert.Equal(lost, RecursiveAI.OneHtml.Events.Focus.FocusedElement(md).IsNull);
    }

    [Fact]
    public void AFullscreenVideoKeepsItsControlsAndAnIframeLosesItsBorder()
    {
        (MutableDocument md, InteractivePage p) = Open("<!DOCTYPE html><body style=margin:0><p>text</p><video id=v controls width=100 height=60></video><iframe id=fr width=50 height=50></iframe>");
        Enter(md, p, "v");
        Assert.Equal("v", Hit(p, 150, 280));
        Assert.Equal(300, p.GetBoundingClientRect(Find(md, "v")).Height);
        Assert.NotEmpty(p.GetMediaControls(p.NodeOf(Find(md, "v"))));
        Leave(md, p, "v");
        Enter(md, p, "fr");
        Assert.Equal("fr", Hit(p, 299, 299));
        Assert.Equal(300, p.GetBoundingClientRect(Find(md, "fr")).Width);
    }

    [Fact]
    public void ThePageMethodEntersAndLeaves()
    {
        (MutableDocument md, InteractivePage p) = Open();
        Assert.NotEqual(InputOutcome.None, p.SetFullscreen(p.NodeOf(Find(md, "f2")), true));
        Assert.Equal("f2i", Hit(p, 5, 5));
        Assert.True(md.GetFormState(Find(md, "f2"), FormStateKind.Fullscreen));
        p.SetFullscreen(p.NodeOf(Find(md, "f2")), false);
        Assert.Equal("o", Hit(p, 5, 5));
        Assert.Null(md.GetFormState(Find(md, "f2"), FormStateKind.Fullscreen));
    }
}
