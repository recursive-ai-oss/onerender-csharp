using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Caret and selection in an editing host inside a shadow tree (DOM §4.8 shadow trees, Selection API, UI Events).</summary>
public class ShadowEditingSelectionTests
{
    private const string Style = "html,body{margin:0}body{font:16px Liberation Mono}div,p{margin:0;height:30px}*:focus-visible{outline:none}";
    private const string Editor = "<div id=ed contenteditable>hello world</div>";

    public static TheoryData<string> Trees => new() { "open", "closed", "nested" };

    private sealed class MemoryClipboard : ITextClipboard
    {
        public string? Text;

        public string? GetText() => Text;

        public void SetText(string text) => Text = text;
    }

    private static string Shadow(string mode, string content) =>
        "<div id=host><template shadowrootmode=" + mode + "><style>" + Style + "</style>" + content + "</template></div>";

    private static string Wrap(string tree, string content) =>
        tree == "nested" ? Shadow("open", Shadow("closed", content).Replace("id=host", "id=inner", StringComparison.Ordinal)) : Shadow(tree, content);

    private static (MutableDocument Doc, InteractivePage Page) Make(string body)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>" + Style + "</style></head><body>" + body + "</body></html>");
        return (md, InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 200, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden }));
    }

    // By id, through light and shadow trees.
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

            if (n.Kind == NodeKind.Element && !n.ShadowRoot.IsNull)
            {
                stack.Push(n.ShadowRoot);
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return default;
    }

    private static void Click(InteractivePage p, double x, double y, double t)
    {
        p.HandlePointer(Ix.Down(x, y, t));
        p.HandlePointer(Ix.Up(x, y, t + 10));
    }

    private static void Press(InteractivePage p, string key, KeyModifiers m = KeyModifiers.None)
    {
        p.HandleKey(Ix.Key(key, true, m));
        p.HandleKey(Ix.Key(key, false, m));
    }

    private static void AssertSelection(InteractivePage p, MutableNode text, int anchor, int focus)
    {
        PageSelection s = p.DocumentSelection;
        Assert.Equal((text, anchor, text, focus), (p.MutableNodeOf(s.AnchorNode), s.AnchorOffset, p.MutableNodeOf(s.FocusNode), s.FocusOffset));
    }

    [Theory]
    [MemberData(nameof(Trees))]
    public void ThePointerAndTheKeyboardPlaceAndMoveTheCaretAndSelect(string tree)
    {
        (MutableDocument md, InteractivePage p) = Make(Wrap(tree, Editor));
        MutableNode text = Find(md, "ed").FirstChild;

        Click(p, 300, 15, 0);
        AssertSelection(p, text, 11, 11);
        Press(p, "ArrowLeft");
        AssertSelection(p, text, 10, 10);
        Press(p, "Home");
        AssertSelection(p, text, 0, 0);
        Press(p, "ArrowRight");
        AssertSelection(p, text, 1, 1);
        Press(p, "End");
        AssertSelection(p, text, 11, 11);

        // A drag over the first five characters (9.6px each).
        p.HandlePointer(Ix.Down(1, 15, 2000));
        p.HandlePointer(Ix.Move(48, 15, 2010, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(48, 15, 2020));
        AssertSelection(p, text, 0, 5);
        Assert.Equal("hello", p.GetDocumentSelectionText());

        Click(p, 80, 15, 4000);
        Click(p, 80, 15, 4050);
        AssertSelection(p, text, 6, 11);
        Assert.Equal("world", p.GetDocumentSelectionText());
    }

    [Theory]
    [MemberData(nameof(Trees))]
    public void TypingDeletingAndTheClipboardActAtTheSelection(string tree)
    {
        (MutableDocument md, InteractivePage p) = Make(Wrap(tree, Editor));
        MutableNode ed = Find(md, "ed");
        var clip = new MemoryClipboard();
        p.Clipboard = clip;

        Click(p, 300, 15, 0);
        Press(p, "x");
        Assert.Equal("hello worldx", ed.TextContent);
        Press(p, "Backspace");
        Press(p, "Home");
        Press(p, "Delete");
        Assert.Equal("ello world", ed.TextContent);

        Assert.True(p.SetBaseAndExtent(ed.FirstChild, 0, ed.FirstChild, 4));
        Press(p, "c", KeyModifiers.Control);
        Assert.Equal("ello", clip.Text);
        Press(p, "x", KeyModifiers.Control);
        Assert.Equal("ello", clip.Text);
        Assert.Equal("\u00A0world", ed.TextContent);
        Press(p, "v", KeyModifiers.Control);
        Assert.Equal("ello world", ed.TextContent);
    }

    [Fact]
    public void ScriptPositionsAreAcceptedInAShadowTreeAndRefusedOnceItIsRemoved()
    {
        (MutableDocument md, InteractivePage p) = Make("<p id=out>out</p>" + Wrap("nested", Editor));
        MutableNode text = Find(md, "ed").FirstChild;

        Assert.True(p.SetBaseAndExtent(text, 1, text, 4));
        Assert.Equal("ell", p.GetDocumentSelectionText());
        Assert.True(p.SelectionContainsNode(p.NodeOf(text), allowPartial: true));
        Assert.False(p.SelectionContainsNode(p.NodeOf(Find(md, "out").FirstChild), allowPartial: true));

        // Ends in two trees are refused; extending into another tree puts the caret there.
        MutableNode outside = Find(md, "out").FirstChild;
        Assert.False(p.SetBaseAndExtent(outside, 0, text, 4));
        Assert.True(p.ExtendSelection(outside, 2));
        AssertSelection(p, outside, 2, 2);
        Assert.True(p.ExtendSelection(text, 3));
        AssertSelection(p, text, 3, 3);

        Find(md, "host").Remove();
        p.Flush();
        Assert.Equal(0, p.DocumentSelection.RangeCount);
        Assert.False(p.CollapseSelection(text, 0));
    }

    [Fact]
    public void DesignModeDoesNotMakeAShadowTreeEditable()
    {
        (MutableDocument md, InteractivePage p) = Make(Wrap("open", "<div id=ed>hello</div>"));
        MutableNode ed = Find(md, "ed");
        p.DesignMode = true;

        Assert.True(p.GetEditingHost(p.NodeOf(ed.FirstChild)).IsNull);
        Assert.True(p.CollapseSelection(ed.FirstChild, 2));
        Press(p, "x");
        Assert.Equal("hello", ed.TextContent);
    }

    private static RgbaImage Draw(InteractivePage p)
    {
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        p.Repaint(painter, retained, new PaintOptions(400, 200) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll });
        return DisplayListRasterizer.Render(retained.Current, 400, 200, new RasterOptions { Background = PaintColor.White });
    }

    // The same content in the document and in a shadow tree has to look the same, with light content after it in both.
    private static void AssertPaintedAlike(string content, Action<MutableDocument, InteractivePage> act)
    {
        const string after = "<p>after</p>";
        (MutableDocument lightDoc, InteractivePage light) = Make("<div id=host>" + content + "</div>" + after);
        (MutableDocument shadowDoc, InteractivePage shadow) = Make(Shadow("open", content) + after);
        byte[] before = Draw(shadow).Pixels;
        act(lightDoc, light);
        act(shadowDoc, shadow);
        byte[] painted = Draw(shadow).Pixels;
        Assert.False(before.AsSpan().SequenceEqual(painted), "nothing was painted for the selection");
        Assert.True(Draw(light).Pixels.AsSpan().SequenceEqual(painted), "painted differently in a shadow tree");
    }

    [Fact]
    public void TheCaretIsPaintedInAShadowTree() => AssertPaintedAlike(Editor, static (_, p) => Click(p, 40, 15, 0));

    [Fact]
    public void TheHighlightIsPaintedInAShadowEditor() => AssertPaintedAlike(Editor, static (_, p) =>
    {
        p.HandlePointer(Ix.Down(1, 15, 0));
        p.HandlePointer(Ix.Move(48, 15, 10, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(48, 15, 20));
    });

    [Fact]
    public void ASelectionToTheEndOfAShadowTreeDoesNotHighlightWhatFollowsIt() =>
        AssertPaintedAlike("<div id=ed><span>hello</span></div>", static (md, p) => Assert.True(p.SelectAllChildren(Find(md, "ed"))));

    [Fact]
    public void ADragSelectsTextThatIsNotEditableInAShadowTree()
    {
        (MutableDocument md, InteractivePage p) = Make(Wrap("open", "<div id=ed>hello world</div>"));
        p.PointerSelectsText = true;
        p.HandlePointer(Ix.Down(1, 15, 0));
        p.HandlePointer(Ix.Move(48, 15, 10, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(48, 15, 20));
        AssertSelection(p, Find(md, "ed").FirstChild, 0, 5);
    }
}
