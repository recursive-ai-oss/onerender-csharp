using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The target ranges of beforeinput (Input Events Level 2 §4, getTargetRanges), the analogous-component table colour interpolation
/// shares with the colour library (CSS Color 4 §12.2), and letting go of a mutable document.
/// </summary>
public class EditingFollowUpTests
{
    private const string Doc =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}#ed{width:300px;white-space:pre-wrap}</style></head>" +
        "<body><div id=ed contenteditable=true>abc</div><input id=f value=field><textarea id=t>text</textarea></body></html>";

    private sealed class Clip : ITextClipboard
    {
        public string? Text;

        public string? GetText() => Text;

        public void SetText(string text) => Text = text;
    }

    private static (MutableDocument Doc, InteractivePage Page) Make(string html = Doc)
    {
        MutableDocument md = MutableDocument.Parse(html);
        return (md, InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden }));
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

    private static void Type(InteractivePage p, string text)
    {
        foreach (char c in text)
        {
            p.HandleKey(Ix.Key(c.ToString()));
            p.HandleKey(Ix.Key(c.ToString(), down: false));
        }
    }

    private static void Press(InteractivePage p, string key, KeyModifiers m = KeyModifiers.None) => p.HandleKey(Ix.Key(key, true, m));

    // Records "inputType start-end" of each beforeinput's range, "-" when it has none, as the listener sees it.
    private static List<string> Record(InteractivePage p, Node target, MutableNode textNode)
    {
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(target), "beforeinput", e =>
        {
            var ie = (InputEvent)e;
            IReadOnlyList<StaticRange> r = ie.GetTargetRanges();
            if (r.Count == 0)
            {
                log.Add(ie.InputType + " -");
                return;
            }

            StaticRange s = r[0];
            Assert.Single(r);
            Assert.True(s.StartContainer == textNode && s.EndContainer == textNode, ie.InputType + " in the text node");
            log.Add(ie.InputType + " " + s.StartOffset + "-" + s.EndOffset);
        }, new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(target), "input", e => Assert.Empty(((InputEvent)e).GetTargetRanges()), new EventListenerOptions());
        return log;
    }

    private static (MutableDocument Doc, InteractivePage Page, MutableNode Ed, List<string> Log) Started(int offset)
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode ed = Find(md, "ed");
        p.Focus(ed, FocusReason.Script);
        p.CollapseSelection(ed.FirstChild, offset);
        return (md, p, ed, Record(p, p.NodeOf(ed), ed.FirstChild));
    }

    private static void Select(InteractivePage p, MutableNode text, int from, int to) =>
        Assert.True(p.SetBaseAndExtent(p.NodeOf(text), from, p.NodeOf(text), to));

    [Fact]
    public void TypingReportsTheCaretAndAReplacedSelectionAsTheTargetRange()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed, List<string> log) = Started(1);
        Type(p, "X");
        Assert.Equal("aXbc", ed.TextContent);
        Select(p, ed.FirstChild, 1, 3);
        Type(p, "Y");
        Assert.Equal(["insertText 1-1", "insertText 1-3"], log);
    }

    [Fact]
    public void DeletionsReportWhatOneStepOrTheSelectionRemoves()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed, List<string> log) = Started(2);
        Press(p, "Backspace");
        Press(p, "Delete");
        Assert.Equal("a", ed.TextContent);
        Assert.Equal(["deleteContentBackward 1-2", "deleteContentForward 1-2"], log);
        Press(p, "Backspace", KeyModifiers.Control);
        Assert.Equal(["deleteContentBackward 1-2", "deleteContentForward 1-2", "deleteWordBackward 0-1"], log);
    }

    [Fact]
    public void PasteAndCutReportTheSelectionAndUndoReportsTheCaret()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed, List<string> log) = Started(1);
        p.Clipboard = new Clip { Text = "12" };
        Press(p, "v", KeyModifiers.Control);
        Assert.Equal("a12bc", ed.TextContent);
        Select(p, ed.FirstChild, 0, 2);
        Press(p, "x", KeyModifiers.Control);
        Press(p, "z", KeyModifiers.Control);
        Assert.Equal(["insertFromPaste 1-1", "deleteByCut 0-2", "historyUndo 0-0"], log);
    }

    [Fact]
    public void ACompositionAndATextFieldCarryNoRanges()
    {
        (MutableDocument md, InteractivePage p, MutableNode ed, List<string> log) = Started(1);
        p.CompositionStart(10);
        p.CompositionUpdate("ni", -1, -1, -1, 20);
        p.CompositionEnd("\u4F60", 40);
        Assert.NotEmpty(log);
        Assert.All(log, l => Assert.EndsWith(" -", l));

        // A text field and a text area hold their value outside the DOM: the table in Input Events 2 §4 gives them an empty list.
        foreach (string id in new[] { "f", "t" })
        {
            MutableNode field = Find(md, id);
            p.Focus(field, FocusReason.Script);
            var seen = new List<int>();
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(field)), "beforeinput", e =>
            {
                Assert.True(e.Cancelable);
                seen.Add(((InputEvent)e).GetTargetRanges().Count);
            }, new EventListenerOptions());
            Type(p, "Z");
            Press(p, "Backspace");
            Assert.Equal([0, 0], seen);
        }

        _ = ed;
    }

    // ------------------------------------------------------------------ colour interpolation

    [Fact]
    public void MissingComponentsCarryToTheirAnalogues()
    {
        // CSS Color 4 §12.2: lightness to lightness, chroma and saturation to colourfulness, hue to hue, x/y/z to red/green/blue.
        Assert.Equal(1, ColorInterpolation.Carry(ColorSpace.Lab, 1, ColorSpace.Oklch));
        Assert.Equal(2, ColorInterpolation.Carry(ColorSpace.Hsl, 2, ColorSpace.Lch));
        Assert.Equal(4, ColorInterpolation.Carry(ColorSpace.Hsl, 1, ColorSpace.Oklch));
        Assert.Equal(4 | 8, ColorInterpolation.Carry(ColorSpace.Hsl, 1 | 8, ColorSpace.Oklch));
        Assert.Equal(1, ColorInterpolation.Carry(ColorSpace.Srgb, 1, ColorSpace.XyzD65));
        Assert.Equal(4, ColorInterpolation.Carry(ColorSpace.XyzD50, 4, ColorSpace.DisplayP3));
        Assert.Equal(0, ColorInterpolation.Carry(ColorSpace.Lab, 2, ColorSpace.Srgb));
        Assert.Equal(0, ColorInterpolation.Carry(ColorSpace.Hwb, 2 | 4, ColorSpace.Hsl));
        Assert.Equal(1, ColorInterpolation.Carry(ColorSpace.Hwb, 1, ColorSpace.Hsl));
        Assert.Equal(2 | 4, ColorInterpolation.Carry(ColorSpace.Oklab, 2 | 4, ColorSpace.Lab));
    }

    // ------------------------------------------------------------------ dispose

    private const string Two =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}#a{width:50%;height:40px;background:#f00}i{display:block;width:10px;height:5px}#c:checked+i{width:30px}</style></head>" +
        "<body><div id=a></div><input id=c type=checkbox><i></i></body></html>";

    [Fact]
    public void DisposingOnePageLeavesTheOtherFollowingTheDocument()
    {
        MutableDocument md = MutableDocument.Parse(Two);
        var opts = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };
        InteractivePage first = InteractivePage.Create(md, opts), second = InteractivePage.Create(md, opts);
        int firstCalls = 0, secondCalls = 0;
        Node a1 = first.NodeOf(Find(md, "a")), a2 = second.NodeOf(Find(md, "a"));
        first.Events.AddEventListener(EventTarget.Of(a1), "custom", _ => firstCalls++, new EventListenerOptions());
        second.Events.AddEventListener(EventTarget.Of(a2), "custom", _ => secondCalls++, new EventListenerOptions());
        _ = first.EventDocument;
        Assert.NotNull(md.EventHooks);

        first.Dispose();
        first.Dispose();
        Assert.True(first.IsDisposed);
        Assert.Null(md.EventHooks);

        second.Events.Dispatch(new DomEvent("custom", true, false), EventTarget.Of(a2));
        Assert.Equal(0, firstCalls);
        Assert.Equal(1, secondCalls);

        // Edits and form state still reach the second page, which takes them from the shared feed.
        md.SetFormState(Find(md, "c"), FormStateKind.Checked, true);
        Find(md, "a").SetAttribute("style", "height:80px");
        Assert.NotEqual(InputOutcome.None, second.Flush());
        Assert.Equal(80, second.GetBoundingClientRect(Find(md, "a")).Height, 3);
        Assert.Equal(30, second.GetBoundingClientRect(Find(md, "c").NextSibling).Width, 3);
        Assert.Equal(InputOutcome.None, first.Flush());
        Assert.NotNull(second.EventDocument.EventHooks);
    }

    [Fact]
    public void ADisposedPageIsNotKeptAliveByTheDocument()
    {
        MutableDocument md = MutableDocument.Parse(Two);
        WeakReference weak = Create(md);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(weak.IsAlive);
        GC.KeepAlive(md);

        static WeakReference Create(MutableDocument d)
        {
            InteractivePage p = InteractivePage.Create(d, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(d, "a"))), "click", _ => { }, new EventListenerOptions());
            _ = p.EventDocument;
            p.Dispose();
            return new WeakReference(p);
        }
    }
}

/// <summary>Deleting by word, pasting and joining lines in an editing host.</summary>
public class EditingWordAndJoinTests
{
    private static (MutableDocument Doc, InteractivePage Page, MutableNode Host) Make(string html, string style = "")
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>.k{white-space:nowrap}</style><div id=ed contenteditable style=\"" + style + "\">" + html + "</div>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        MutableNode ed = md.GetElementById("ed");
        p.Focus(ed, FocusReason.Script);
        return (md, p, ed);
    }

    private static void Caret(InteractivePage p, MutableNode n, int offset) => p.SetBaseAndExtent(p.NodeOf(n), offset, p.NodeOf(n), offset);

    // A word deletion takes the same text whether or not an inline element divides it.
    [Theory]
    [InlineData("Backspace", 2, 0, "abc &nbsp;ghi")]
    [InlineData("Backspace", 2, 3, "abc <span>def</span> i")]
    [InlineData("Delete", 0, 3, "abc<span></span> ghi")]
    [InlineData("Delete", 0, 4, "abc <span></span>&nbsp;ghi")]
    public void AWordRunsOnThroughInlineElements(string key, int text, int offset, string expected)
    {
        (_, InteractivePage p, MutableNode ed) = Make("abc <span>def</span> ghi");
        MutableNode[] texts = [ed.FirstChild, ed.FirstChild.NextSibling.FirstChild, ed.LastChild];
        Caret(p, texts[text], offset);
        p.HandleKey(Ix.Key(key, true, KeyModifiers.Control));
        Assert.Equal(expected, ed.GetHtml());
    }

    [Fact]
    public void SpacesAWordDeletionBringsTogetherFromTwoNodesStayVisible()
    {
        (_, InteractivePage p, MutableNode ed) = Make("abc <span>def</span> ghi");
        Caret(p, ed.LastChild, 0);
        p.HandleKey(Ix.Key("Backspace", true, KeyModifiers.Control));
        Assert.Equal("abc  ghi", ed.TextContent.Replace('\u00A0', ' '));
        Assert.Contains("&nbsp;", ed.GetHtml(), StringComparison.Ordinal);
    }

    private sealed class Clip : ITextClipboard
    {
        public string? GetText() => "abc\ndef";

        public void SetText(string text)
        {
        }
    }

    [Theory]
    [InlineData("white-space: pre-line", "<p>abc\ndef</p>")]
    [InlineData("", "<p>abc</p><p>def</p>")]
    public void LineFeedsPastedAsPlainTextStayInTheTextWhereTheyShow(string style, string expected)
    {
        (_, InteractivePage p, MutableNode ed) = Make("<p><br></p>", style);
        p.Clipboard = new Clip();
        Caret(p, ed.FirstChild, 0);
        p.HandleKey(Ix.Key("v", true, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift));
        Assert.Equal(expected, ed.GetHtml());
    }

    // An element whose class sets white-space says so itself once it joins a block that says otherwise (execCommand draft, joining nodes).
    [Fact]
    public void AnElementStyledByItsClassKeepsItsWhiteSpaceWhenItJoinsALine()
    {
        (_, InteractivePage p, MutableNode ed) = Make("<div>abc</div><span class=k>def</span>");
        Caret(p, ed.LastChild.FirstChild, 0);
        p.HandleKey(Ix.Key("Backspace", true));
        Assert.Equal("<div>abc<span class=\"k\" style=\"white-space: nowrap;\">def</span></div>", ed.GetHtml());
    }

    // A script may give the same caret between elements.
    [Theory]
    [InlineData("<a href=x>abc</a><span>def</span>", false)]
    [InlineData("<a href=x>abc</a><span>def</span>", true)]
    public void TypingAtACaretBetweenElementsBesideALinkLeavesIt(string html, bool inSpan)
    {
        (_, InteractivePage p, MutableNode ed) = Make(html);
        MutableNode n = inSpan ? ed.LastChild : ed.FirstChild;
        p.SetBaseAndExtent(p.NodeOf(n), inSpan ? 0 : 1, p.NodeOf(n), inSpan ? 0 : 1);
        p.HandleKey(Ix.Key("X"));
        Assert.Equal("<a href=\"x\">abc</a>X<span>def</span>", ed.GetHtml());
    }

    // Typing at a link's start or end goes outside it, typing over its text stays inside, and typing goes on where it just was.
    [Theory]
    [InlineData("<a href=x>abc</a>", 0, 3, 3, "<a href=\"x\">abc</a>XY")]
    [InlineData("<a href=x>abc</a>", 0, 0, 0, "XY<a href=\"x\">abc</a>")]
    [InlineData("<a href=x>abc</a>", 0, 2, 2, "<a href=\"x\">abXYc</a>")]
    [InlineData("<a href=x>abc</a>", 0, 0, 3, "<a href=\"x\">XY</a>")]
    [InlineData("<a href=x>abc</a><span>def</span>", 1, 0, 0, "<a href=\"x\">abc</a>XY<span>def</span>")]
    public void TypingAtTheEdgeOfALinkLeavesIt(string html, int child, int start, int end, string expected)
    {
        (_, InteractivePage p, MutableNode ed) = Make(html);
        MutableNode text = child == 0 ? ed.FirstChild.FirstChild : ed.LastChild.FirstChild;
        p.SetBaseAndExtent(p.NodeOf(text), start, p.NodeOf(text), end);
        p.HandleKey(Ix.Key("X"));
        p.HandleKey(Ix.Key("Y"));
        Assert.Equal(expected, ed.GetHtml());
    }
}

/// <summary>Commands and pastes that meet a focused text control or a listener of their own events.</summary>
public class EditingCommandEdgeTests
{
    private static (MutableDocument Doc, InteractivePage Page) Make(string html)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html>" + html);
        return (md, InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 }));
    }

    [Fact]
    public void InsertTextEditsAFocusedTextControlMarkedEditable()
    {
        (MutableDocument md, InteractivePage p) = Make("<textarea id=t contenteditable></textarea>");
        p.Focus(md.GetElementById("t"), FocusReason.Script);
        Assert.True(p.ExecCommand("insertText", "abc"));
        Assert.Equal("abc", p.GetValue(p.NodeOf(md.GetElementById("t"))));
    }

    [Fact]
    public void ACommandRunByAListenerOfACommandDoesNothing()
    {
        (MutableDocument md, InteractivePage p) = Make("<div id=ed contenteditable></div>");
        MutableNode ed = md.GetElementById("ed");
        p.Focus(ed, FocusReason.Script);
        p.SetBaseAndExtent(p.NodeOf(ed), 0, p.NodeOf(ed), 0);
        bool? nested = null;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "input", _ => nested ??= p.ExecCommand("insertText", "1"), new EventListenerOptions());
        Assert.True(p.ExecCommand("insertText", "0"));
        Assert.False(nested);
        Assert.Equal("0", ed.TextContent);
    }

    private sealed class Clip : ITextClipboard
    {
        public string Text = "one";

        public string? GetText() => Text;

        public void SetText(string text) => Text = text;
    }

    [Theory]
    [InlineData("<div id=t contenteditable></div>", "paste")]
    [InlineData("<div id=t contenteditable></div>", "beforeinput")]
    [InlineData("<textarea id=t></textarea>", "paste")]
    public void AClipboardChangedDuringAPasteIsNotPasted(string html, string during)
    {
        (MutableDocument md, InteractivePage p) = Make(html);
        MutableNode t = md.GetElementById("t");
        var clip = new Clip();
        p.Clipboard = clip;
        p.Focus(t, FocusReason.Script);
        if (t.LocalName == "div")
        {
            p.SetBaseAndExtent(p.NodeOf(t), 0, p.NodeOf(t), 0);
        }

        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(t)), during, _ => clip.Text = "two", new EventListenerOptions());
        p.Paste();
        Assert.Equal(string.Empty, t.LocalName == "div" ? t.TextContent : p.GetValue(p.NodeOf(t)));
    }

    [Fact]
    public void DeletingASelectionOfTheWholeDocumentKeepsTheBody()
    {
        (MutableDocument md, InteractivePage p) = Make("<html contenteditable><head></head><body>abc</body></html>");
        Node root = p.NodeOf(md.DocumentElement);
        p.SetBaseAndExtent(root, 0, root, 2);
        Assert.True(p.ExecCommand("delete"));
        Assert.Equal("<head></head><body><br></body>", md.DocumentElement.GetHtml());
    }

    [Fact]
    public void DeleteRunsWithNothingToDeleteAndAnInlineHostGetsNoBreak()
    {
        (MutableDocument md, InteractivePage p) = Make("<div><span id=ed contenteditable>D</span></div>");
        MutableNode ed = md.GetElementById("ed");
        p.SetBaseAndExtent(p.NodeOf(ed), 1, p.NodeOf(ed), 1);
        Assert.True(p.ExecCommand("delete"));
        Assert.Equal(string.Empty, ed.GetHtml());
        Assert.True(p.ExecCommand("delete"));
    }

    [Fact]
    public void FocusPutsTheCaretInsideTheFirstLine()
    {
        (MutableDocument md, InteractivePage p) = Make("<div id=ed contenteditable><div><br></div></div>");
        MutableNode ed = md.GetElementById("ed");
        p.Focus(ed, FocusReason.Script);
        p.ExecCommand("insertText", "a");
        Assert.Equal("<div>a</div>", ed.GetHtml());
    }

    [Theory]
    [InlineData("insertImage", "x.png")]
    [InlineData("insertHTML", "<img src=\"x.png\">")]
    public void AnImageInARunOfSpacesLeavesWhatFollowsIt(string command, string value)
    {
        (MutableDocument md, InteractivePage p) = Make("<div id=ed contenteditable>a&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;b</div>");
        MutableNode ed = md.GetElementById("ed");
        p.Focus(ed, FocusReason.Script);
        p.SetBaseAndExtent(p.NodeOf(ed.FirstChild), 4, p.NodeOf(ed.FirstChild), 4);
        p.ExecCommand(command, value);
        Assert.Equal("a&nbsp; &nbsp;<img src=\"x.png\">&nbsp;&nbsp;&nbsp;b", ed.GetHtml());
    }

    [Theory]
    [InlineData("<p> a</p>", 0, 2, "Backspace", "<p><br></p>")]
    [InlineData("<div>a</div><div>&nbsp;&nbsp;&nbsp;b</div>", 1, 0, "Backspace", "<div>a&nbsp; &nbsp;b</div>")]
    public void SpacesLeftByADeletionReadAsBefore(string html, int block, int offset, string key, string expected)
    {
        (MutableDocument md, InteractivePage p) = Make("<div id=ed contenteditable>" + html + "</div>");
        MutableNode ed = md.GetElementById("ed");
        p.Focus(ed, FocusReason.Script);
        MutableNode text = block == 0 ? ed.FirstChild.FirstChild : ed.LastChild.FirstChild;
        p.SetBaseAndExtent(p.NodeOf(text), offset, p.NodeOf(text), offset);
        p.HandleKey(Ix.Key(key));
        Assert.Equal(expected, ed.GetHtml());
    }

    [Fact]
    public void CtrlCCopiesASelectionThatIsNotEditable()
    {
        (MutableDocument md, InteractivePage p) = Make("<pre id=s>abc\ndef</pre>");
        var clip = new Clip();
        p.Clipboard = clip;
        Node pre = p.NodeOf(md.GetElementById("s"));
        p.SetBaseAndExtent(pre, 0, pre, 1);
        p.HandleKey(Ix.Key("c", true, KeyModifiers.Control));
        Assert.Equal("abc\ndef", clip.Text);
    }
}
