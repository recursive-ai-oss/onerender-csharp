using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Caret placement and movement in editing hosts, and the caret and selection the painter draws, against what a browser shows.</summary>
public class ContentEditableCaretTests
{
    private const string Css = "body{margin:0;font:16px/20px 'Liberation Sans'}.e{margin:10px;width:300px;outline:none}p,ul{margin:0}";

    private static (MutableDocument Doc, InteractivePage Page, MutableNode Host) Make(string body, string extraCss = "", string attrs = "contenteditable", int width = 400, int height = 300)
    {
        string html = "<!DOCTYPE html><html><head><style>" + Css + extraCss + "</style></head><body>" + $"<div class=e {attrs}>{body}</div></body></html>";
        MutableDocument md = MutableDocument.Parse(html);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = width, ViewportHeight = height, Scrollbars = ScrollbarMode.Hidden });
        MutableNode host = default;
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("class") == "e")
            {
                host = n;
                break;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return (md, p, host);
    }

    private static void Press(InteractivePage p, string key, KeyModifiers m = KeyModifiers.None)
    {
        p.HandleKey(Ix.Key(key, true, m));
        p.HandleKey(Ix.Key(key, false, m));
    }

    private static void Click(InteractivePage p, double x, double y, double t = 0)
    {
        p.HandlePointer(Ix.Move(x, y));
        p.HandlePointer(Ix.Down(x, y, t + 10));
        p.HandlePointer(Ix.Up(x, y, t + 20));
        p.Flush();
    }

    private const string Wrapping = "The quick brown fox jumps over the lazy dog and keeps running far away";

    private static (byte R, byte G, byte B) PixelOf(InteractivePage p, int width, int height, int x, int y) => PixelsOf(p, width, height)(x, y);

    private static Func<int, int, (byte R, byte G, byte B)> PixelsOf(InteractivePage p, int width, int height)
    {
        p.Flush();
        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(width, height) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll });
        RgbaImage img = DisplayListRasterizer.Render(list.Current, width, height, new RasterOptions { Background = PaintColor.White });
        return (x, y) =>
        {
            int o = ((y * width) + x) * 4;
            return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
        };
    }

    private static string Offset(InteractivePage p)
    {
        Assert.True(p.TryGetSelectionRange(out _, out int so, out _, out int eo));
        return so == eo ? so.ToString() : so + "-" + eo;
    }

    private static Rect CollapsedRect(InteractivePage p)
    {
        PageSelection s = p.DocumentSelection;
        var rects = new Rect[4];
        Assert.True(p.Layout.GetRangeClientRects(s.AnchorNode, s.AnchorOffset, s.AnchorNode, s.AnchorOffset, rects) > 0);
        return rects[0];
    }

    [Fact]
    public void CaretInEmptyLineStandsAfterTheHalfLeadingWithTheFontsHeight()
    {
        // A 20px line of a 16px font: the caret is 17px (rounded ascent plus descent) and starts one pixel below the line's top, as in a browser.
        (_, InteractivePage p, MutableNode host) = Make("<br>", ".e{height:20px;width:100px;caret-color:#f00}", width: 200, height: 80);
        p.Focus(host, FocusReason.Script);
        var px = PixelsOf(p, 200, 80);
        Assert.NotEqual((255, 0, 0), px(10, 10));
        Assert.Equal((255, 0, 0), px(10, 11));
        Assert.Equal((255, 0, 0), px(10, 27));
        Assert.NotEqual((255, 0, 0), px(10, 28));
    }

    [Fact]
    public void CaretBesideAnInlineBlockStandsOnTheLinesBaseline()
    {
        // The 16px box sits on the baseline; the caret keeps the font's height around that baseline instead of taking the box's height.
        (_, InteractivePage p, MutableNode host) = Make("<span style='display:inline-block;width:40px;height:16px;background:#cde'></span>", ".e{width:100px;caret-color:#f00}", width: 200, height: 80);
        p.Focus(host, FocusReason.Script);
        var px = PixelsOf(p, 200, 80);
        Assert.Equal((255, 0, 0), px(10, 12));
        Assert.Equal((255, 0, 0), px(10, 28));
        Assert.NotEqual((255, 0, 0), px(10, 29));
        Assert.NotEqual((255, 0, 0), px(10, 11));
    }

    [Fact]
    public void SelectionInAHostIsDrawnWithTheBrowsersHighlightAndWhiteText()
    {
        (_, InteractivePage p, MutableNode host) = Make("hello world", ".e{width:150px}", width: 200, height: 80);
        p.Focus(host, FocusReason.Script);
        Click(p, 10, 20);
        for (int i = 0; i < 5; i++)
        {
            Press(p, "ArrowRight", KeyModifiers.Shift);
        }

        var px = PixelsOf(p, 200, 80);
        Assert.Equal((51, 103, 209), px(11, 11));
        Assert.Equal((255, 255, 255), px(100, 11));
    }

    [Fact]
    public void SelectionInAHostFollowsItsSelectionRule()
    {
        (_, InteractivePage p, MutableNode host) = Make("hello world", ".e{width:150px}.e::selection{background:#fc0;color:#006}", width: 200, height: 80);
        p.Focus(host, FocusReason.Script);
        Click(p, 10, 20);
        for (int i = 0; i < 5; i++)
        {
            Press(p, "ArrowRight", KeyModifiers.Shift);
        }

        Assert.Equal((255, 204, 0), PixelOf(p, 200, 80, 11, 11));
    }

    [Fact]
    public void EndOfAWrappedLineIsAfterItsHangingSpaceAndHomeStaysOnThatLine()
    {
        (_, InteractivePage p, _) = Make(Wrapping);
        Click(p, 70, 20);
        Assert.Equal("8", Offset(p));
        Press(p, "End");
        Assert.Equal("40", Offset(p));
        // A browser reports the collapsed range at that offset at the start of the next line, but the caret stays on the line it ended.
        Rect r = CollapsedRect(p);
        Assert.Equal(10, r.X, 1);
        Assert.Equal(31, r.Y, 1);
        Press(p, "Home");
        Assert.Equal("0", Offset(p));
    }

    [Fact]
    public void CollapsedRangeBetweenTwoRunsOfDifferentDirectionIsAtTheEndOfTheFirst()
    {
        (_, InteractivePage p, MutableNode host) = Make("abc \u05D0\u05D1\u05D2 def", attrs: "contenteditable dir=auto");
        p.Focus(host, FocusReason.Script);
        p.CollapseSelection(host.FirstChild, 4);
        Rect r = CollapsedRect(p);
        // After "abc " (35.8 + one space), not at the start of the Hebrew run, which is on its right.
        Assert.InRange(r.X, 40.1, 40.4);
    }

    [Fact]
    public void PageDownAndPageUpMoveTheCaretByAPageOrToTheEndOfTheText()
    {
        (_, InteractivePage p, _) = Make(Wrapping);
        Click(p, 70, 20);
        Press(p, "PageDown");
        Assert.Equal("70", Offset(p));
        Press(p, "PageUp");
        Assert.Equal("0", Offset(p));
    }

    [Fact]
    public void PressBelowTheTextOfAHostPutsTheCaretAtItsEnd()
    {
        (_, InteractivePage p, _) = Make("hello world", ".e{height:100px}");
        Click(p, 30, 90);
        Assert.Equal("11", Offset(p));
        Click(p, 30, 15);
        Assert.Equal("3", Offset(p));
    }

    [Fact]
    public void TabIntoATextControlFiresSelectAfterKeyupAndTheDocumentSelectionIsTheControl()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><body><input id=a value=x><div contenteditable>hello</div></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 100 });
        var log = new List<string>();
        foreach (string t in new[] { "keydown", "focus", "keyup", "select" })
        {
            string type = t;
            p.Events.AddEventListener(EventTarget.Window, type, _ => log.Add(type), new EventListenerOptions { Capture = true });
        }

        p.HandleKey(Ix.Key("Tab"));
        Assert.Equal(["keydown", "focus"], log);
        p.HandleKey(Ix.Key("Tab", down: false));
        Assert.Equal(["keydown", "focus", "keyup", "select"], log);
        PageSelection s = p.DocumentSelection;
        Assert.Equal(SelectionType.Range, s.Type);
        Assert.Equal("x", p.GetDocumentSelectionText());
    }

    [Fact]
    public void TheSelectOfAFocusedTextControlRunsWhenTheHostHasFinishedTheKeyDown()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><body><input id=a value=x></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 100 });
        var log = new List<string>();
        foreach (string type in new[] { "keyup", "select" })
        {
            p.Events.AddEventListener(EventTarget.Window, type, _ => log.Add(type), new EventListenerOptions { Capture = true });
        }

        p.HandleKey(Ix.Key("Tab"));
        p.DispatchQueuedEvents();
        Assert.Equal(["select"], log);
        p.HandleKey(Ix.Key("Tab", down: false));
        p.DispatchQueuedEvents();
        Assert.Equal(["select", "keyup"], log);
    }
}
