using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Editing hosts (HTML §6.8): focus and caret, typing with Input Events Level 2, deleting, Enter, IME composition and the selection scripts read.</summary>
public class ContentEditableTests
{
    private const string Doc =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}" +
        "#ed{width:300px;white-space:pre-wrap;padding:0}p,div{margin:0}</style></head><body>" +
        "<div id=ed contenteditable=true>abc</div><div id=plain>xyz</div><input id=f value=field></body></html>";

    private sealed class MemoryClipboard : ITextClipboard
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

    // Focuses the host and puts the caret at an offset of its first text.
    private static (MutableDocument Doc, InteractivePage Page, MutableNode Ed) Started(int offset, string html = Doc)
    {
        (MutableDocument md, InteractivePage p) = Make(html);
        MutableNode ed = Find(md, "ed");
        p.Focus(ed, FocusReason.Script);
        p.CollapseSelection(ed.FirstChild, offset);
        return (md, p, ed);
    }

    private static string Caret(InteractivePage p)
    {
        PageSelection s = p.DocumentSelection;
        return s.RangeCount == 0 ? "(none)" : p.MutableNodeOf(s.FocusNode).Kind + "@" + s.FocusOffset;
    }

    // ------------------------------------------------------------------ the host

    [Fact]
    public void AnElementWithContentEditableIsAnEditingHostAndReadWrite()
    {
        (MutableDocument md, InteractivePage p) = Make("<!DOCTYPE html><html><body><div id=a contenteditable>x<span id=s>y</span><b id=i contenteditable=false>z<i id=j contenteditable=true>w</i></b></div><div id=n>q</div></body></html>");
        Node a = p.NodeOf(Find(md, "a"));
        Assert.Equal(a, p.GetEditingHost(p.NodeOf(Find(md, "s"))));
        Assert.Equal(a, p.GetEditingHost(a));
        Assert.True(p.GetEditingHost(p.NodeOf(Find(md, "i"))).IsNull);
        Assert.Equal(p.NodeOf(Find(md, "j")), p.GetEditingHost(p.NodeOf(Find(md, "j"))));
        Assert.True(p.GetEditingHost(p.NodeOf(Find(md, "n"))).IsNull);
        Assert.True(p.IsContentEditable(p.NodeOf(Find(md, "s"))));
        Assert.False(p.IsContentEditable(p.NodeOf(Find(md, "n"))));
        p.DesignMode = true;
        Assert.True(p.IsContentEditable(p.NodeOf(Find(md, "n"))));
        Assert.False(p.IsContentEditable(p.NodeOf(Find(md, "i"))));
    }

    [Fact]
    public void TheHostIsFocusableAndMatchesReadWrite()
    {
        (MutableDocument md, InteractivePage p) = Make(Doc.Replace("p,div{margin:0}", "p,div{margin:0}#ed:read-write{margin-left:30px}#plain:read-only{margin-left:20px}", StringComparison.Ordinal));
        p.HandleKey(Ix.Key("Tab"));
        Assert.Equal("ed", Ix.IdOf(p.FocusedElement));
        Assert.Equal(30, p.GetBoundingClientRect(Find(md, "ed")).X);
        Assert.Equal(20, p.GetBoundingClientRect(Find(md, "plain")).X);
    }

    // ------------------------------------------------------------------ caret

    [Fact]
    public void AClickPlacesTheCaretInTheTextUnderThePoint()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode ed = Find(md, "ed");
        p.HandlePointer(Ix.Move(290, 8));
        p.HandlePointer(Ix.Down(290, 8, 10));
        p.HandlePointer(Ix.Up(290, 8, 20));
        Assert.Equal("ed", Ix.IdOf(p.FocusedElement));
        PageSelection s = p.DocumentSelection;
        Assert.Equal(SelectionType.Caret, s.Type);
        Assert.Equal(ed.FirstChild, p.MutableNodeOf(s.FocusNode));
        Assert.Equal(3, s.FocusOffset);
        p.HandlePointer(Ix.Down(1, 8, 500));
        p.HandlePointer(Ix.Up(1, 8, 510));
        Assert.Equal(0, p.DocumentSelection.FocusOffset);
    }

    [Fact]
    public void TheCaretIsDrawnBlinksOnTheHostClockAndFollowsCaretColor()
    {
        (MutableDocument _, InteractivePage p, MutableNode _) = Started(1, Doc.Replace("#ed{", "#ed{caret-color:#f00;", StringComparison.Ordinal));
        p.HandleKey(Ix.Key("ArrowRight") with { Time = 1000 });
        Assert.True(p.IsCaretVisible);
        Assert.True(HasRedCaret(p));
        p.Advance(1400);
        Assert.True(p.IsCaretVisible);
        Assert.NotEqual(InputOutcome.None, p.Advance(1600) & InputOutcome.EditChanged);
        Assert.False(p.IsCaretVisible);
        Assert.False(HasRedCaret(p));
        Assert.Equal(1500, p.NextCaretBlinkTime(1000), 0.01);
        p.Advance(2100);
        Assert.True(p.IsCaretVisible);
        Assert.True(p.TryGetCaretRect(out OneRender.Layout.Rect r));
        Assert.InRange(r.X, 1, 40);
    }

    [Fact]
    public void RestartingTheBlinkShowsTheCaretOfAnEditingHostAndNothingElse()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(1, Doc.Replace("#ed{", "#ed{caret-color:#f00;", StringComparison.Ordinal));
        p.HandleKey(Ix.Key("ArrowRight") with { Time = 1000 });
        p.Advance(1600);
        Assert.False(HasRedCaret(p));
        int events = 0;
        foreach (string type in new[] { "selectionchange", "focus", "blur", "input", "scroll" })
        {
            p.Events.AddEventListener(EventTarget.Of(p.FocusedElement), type, _ => events++);
        }

        PageSelection before = p.DocumentSelection;
        long version = p.VisualVersion;
        p.RestartCaretBlink();
        Assert.True(p.IsCaretVisible);
        Assert.NotEqual(version, p.VisualVersion);
        Assert.Equal(2100, p.NextCaretBlinkTime(1600), 0.01);
        Assert.True(HasRedCaret(p));
        Assert.Equal(before.FocusOffset, p.DocumentSelection.FocusOffset);
        Assert.Equal(0, events);
        p.Advance(2000);
        Assert.True(p.IsCaretVisible);
        p.Advance(2200);
        Assert.False(p.IsCaretVisible);
    }

    private static bool HasRedCaret(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && it.Paint.Color.R > 0.9f && it.Paint.Color.G < 0.1f && it.RootBounds.Width <= 1.01f)
            {
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void TheCaretOfAnEmptyHostIsDrawn()
    {
        (MutableDocument md, InteractivePage p) = Make(Doc.Replace(">abc</div><div id=plain", "><br></div><div id=plain", StringComparison.Ordinal).Replace("#ed{", "#ed{caret-color:#f00;", StringComparison.Ordinal));
        p.Focus(Find(md, "ed"), FocusReason.Script);
        Assert.True(HasRedCaret(p));
    }

    [Fact]
    public void ArrowsHomeAndEndMoveTheCaretAndShiftExtendsTheSelection()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(1);
        Press(p, "ArrowRight");
        Assert.Equal(2, p.DocumentSelection.FocusOffset);
        Press(p, "ArrowLeft");
        Press(p, "ArrowLeft");
        Assert.Equal(0, p.DocumentSelection.FocusOffset);
        Press(p, "End");
        Assert.Equal(3, p.DocumentSelection.FocusOffset);
        Press(p, "Home", KeyModifiers.Shift);
        PageSelection s = p.DocumentSelection;
        Assert.Equal((3, 0), (s.AnchorOffset, s.FocusOffset));
        Assert.True(s.IsBackward);
        Assert.Equal("abc", p.GetDocumentSelectionText());
        Press(p, "ArrowRight");
        Assert.Equal((3, 3), (p.DocumentSelection.AnchorOffset, p.DocumentSelection.FocusOffset));
        Press(p, "ArrowLeft", KeyModifiers.Control);
        Assert.Equal(0, p.DocumentSelection.FocusOffset);
        Assert.Equal("abc", ed.TextContent);
    }

    [Fact]
    public void UpAndDownMoveBetweenLinesAndKeepTheColumn()
    {
        (MutableDocument md, InteractivePage p) = Make(Doc.Replace(">abc</div><div id=plain", "><div id=l1>hello</div><div id=l2>hi</div><div id=l3>world</div></div><div id=plain", StringComparison.Ordinal));
        p.Focus(Find(md, "ed"), FocusReason.Script);
        p.CollapseSelection(Find(md, "l1").FirstChild, 4);
        Press(p, "ArrowDown");
        Assert.Equal(p.NodeOf(Find(md, "l2").FirstChild), p.DocumentSelection.FocusNode);
        Assert.Equal(2, p.DocumentSelection.FocusOffset);
        Press(p, "ArrowDown");
        Assert.Equal(p.NodeOf(Find(md, "l3").FirstChild), p.DocumentSelection.FocusNode);
        Assert.InRange(p.DocumentSelection.FocusOffset, 3, 4);
        Press(p, "ArrowUp");
        Press(p, "ArrowUp");
        Assert.Equal(p.NodeOf(Find(md, "l1").FirstChild), p.DocumentSelection.FocusNode);
    }

    // ------------------------------------------------------------------ typing

    [Fact]
    public void TypingFiresKeydownKeypressBeforeinputEditsTheTextThenFiresInput()
    {
        (MutableDocument md, InteractivePage p, MutableNode ed) = Started(1);
        var log = new List<string>();
        Node host = p.NodeOf(ed);
        foreach (string type in new[] { "keydown", "keypress", "beforeinput", "input", "keyup" })
        {
            string t = type;
            p.Events.AddEventListener(EventTarget.Of(host), t, e => log.Add(t + (e is InputEvent ie ? " " + ie.InputType + ":" + ie.Data + (e.Cancelable ? " cancelable" : "") + " text=" + ed.TextContent : string.Empty)), new EventListenerOptions());
        }

        Type(p, "X");
        Assert.Equal(["keydown", "keypress", "beforeinput insertText:X cancelable text=abc", "input insertText:X text=aXbc", "keyup"], log);
        Assert.Equal("aXbc", ed.TextContent);
        Assert.Equal(2, p.DocumentSelection.FocusOffset);
        Type(p, "YZ");
        Assert.Equal("aXYZbc", ed.TextContent);
        Assert.Equal(4, p.DocumentSelection.FocusOffset);
        // Typing patches the text in place; the page never rebuilt.
        Assert.Equal(0, p.MutationRebuildCount);
        _ = md;
    }

    [Fact]
    public void ACanceledBeforeinputChangesNothingAndTheListenerEditsItself()
    {
        (MutableDocument md, InteractivePage p, MutableNode ed) = Started(3);
        Node host = p.NodeOf(ed);
        var inputs = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(host), "beforeinput", e =>
        {
            e.PreventDefault();
            // An editor with its own model makes the edit itself.
            ed.FirstChild.AppendData("!");
        }, new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(host), "input", e => inputs.Add(e.Type), new EventListenerOptions());
        InputOutcome o = p.HandleKey(Ix.Key("Z"));
        Assert.True((o & InputOutcome.DefaultPrevented) != 0);
        Assert.Equal("abc!", ed.TextContent);
        Assert.Empty(inputs);
        _ = md;
    }

    [Fact]
    public void TypingReplacesASelectionAndSpacesKeepTheirPlace()
    {
        (MutableDocument md, InteractivePage p, MutableNode ed) = Started(0, Doc.Replace("white-space:pre-wrap;", string.Empty, StringComparison.Ordinal));
        p.SetBaseAndExtent(ed.FirstChild, 1, ed.FirstChild, 3);
        Type(p, "-");
        Assert.Equal("a-", ed.TextContent);
        Type(p, " b");
        Assert.Equal("a- b", ed.TextContent);
        Type(p, "  c");
        Assert.Equal("a- b\u00A0 c", ed.TextContent);
        _ = md;
    }

    [Fact]
    public void TypingIntoAnEmptyLineGivesItsPlaceholderBreakUp()
    {
        (MutableDocument md, InteractivePage p) = Make(Doc.Replace(">abc</div><div id=plain", "><br></div><div id=plain", StringComparison.Ordinal));
        MutableNode ed = Find(md, "ed");
        p.Focus(ed, FocusReason.Script);
        Type(p, "hi");
        Assert.Equal("hi", ed.TextContent);
        Assert.Equal(1, HostDomCount(ed));
    }

    private static int HostDomCount(MutableNode n)
    {
        int c = 0;
        for (MutableNode x = n.FirstChild; !x.IsNull; x = x.NextSibling)
        {
            c++;
        }

        return c;
    }

    [Fact]
    public void TextOutsideAnEditingHostIsNotEdited()
    {
        (MutableDocument md, InteractivePage p, MutableNode _) = Started(1);
        MutableNode plain = Find(md, "plain");
        p.CollapseSelection(plain.FirstChild, 1);
        Type(p, "Q");
        Assert.Equal("xyz", plain.TextContent);
        Assert.Equal("abc", Find(md, "ed").TextContent);
    }

    [Fact]
    public void AContentEditableFalseIslandIsNotEditedAndItsFieldKeepsItsOwnSession()
    {
        (MutableDocument md, InteractivePage p) = Make("<!DOCTYPE html><html><body style='margin:0;font:16px Liberation Sans'><div id=ed contenteditable=true>a<span id=isl contenteditable=false>XY</span>b</div><input id=f value=k></body></html>");
        MutableNode ed = Find(md, "ed");
        p.Focus(ed, FocusReason.Script);
        p.CollapseSelection(Find(md, "isl").FirstChild, 1);
        Type(p, "Q");
        Assert.Equal("aXYb", ed.TextContent);
        p.Focus(Find(md, "f"), FocusReason.Script);
        Type(p, "!");
        Assert.Equal("aXYb", ed.TextContent);
        Assert.Equal("!k", p.GetValue(p.NodeOf(Find(md, "f"))));
    }

    // ------------------------------------------------------------------ deleting and Enter

    [Fact]
    public void BackspaceAndDeleteRemoveACharacterOrTheSelectionAndWordKeysAWord()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(2, Doc.Replace(">abc<", ">abc \U0001F600 def<", StringComparison.Ordinal));
        var types = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e => types.Add(((InputEvent)e).InputType), new EventListenerOptions());
        Press(p, "Backspace");
        Assert.Equal("ac \U0001F600 def", ed.TextContent);
        Press(p, "Delete");
        Assert.Equal("a \U0001F600 def", ed.TextContent);
        p.CollapseSelection(ed.FirstChild, 4);
        Press(p, "Backspace");
        Assert.Equal("a  def", ed.TextContent);
        Press(p, "Backspace", KeyModifiers.Control);
        Assert.Equal(" def", ed.TextContent);
        Assert.Equal(["deleteContentBackward", "deleteContentForward", "deleteContentBackward", "deleteWordBackward"], types);
        p.SelectAll();
        Press(p, "Delete");
        Assert.Equal(string.Empty, ed.TextContent);
        Assert.Equal(1, HostDomCount(ed));
        Type(p, "n");
        Assert.Equal("n", ed.TextContent);
    }

    [Fact]
    public void BackspaceAtTheStartOfAHostDoesNothing()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(0);
        InputOutcome o = p.HandleKey(Ix.Key("Backspace"));
        Assert.Equal("abc", ed.TextContent);
        Assert.Equal(0, p.DocumentSelection.FocusOffset);
        _ = o;
    }

    [Fact]
    public void EnterSplitsTheLineAndBackspaceJoinsItAgain()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(2);
        var types = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e => types.Add(((InputEvent)e).InputType), new EventListenerOptions());
        Press(p, "Enter");
        Assert.Equal("ab", ed.FirstChild.Data);
        Assert.Equal("div", ed.LastChild.LocalName);
        Assert.Equal("c", ed.LastChild.TextContent);
        PageSelection s = p.DocumentSelection;
        Assert.Equal(p.NodeOf(ed.LastChild.FirstChild), s.FocusNode);
        Assert.Equal(0, s.FocusOffset);
        Type(p, "X");
        Assert.Equal("Xc", ed.LastChild.TextContent);
        Press(p, "Backspace");
        Press(p, "Backspace");
        Assert.Equal("abc", ed.TextContent);
        Assert.Equal(["insertParagraph", "insertText", "deleteContentBackward", "deleteContentBackward"], types);
    }

    [Fact]
    public void EnterAtTheEndMakesAnEmptyLineAndShiftEnterInsertsABreak()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(3);
        Press(p, "Enter");
        Assert.Equal("abc", ed.FirstChild.Data);
        MutableNode line = ed.LastChild;
        Assert.Equal("div", line.LocalName);
        Assert.Equal("br", line.FirstChild.LocalName);
        Type(p, "d");
        Assert.Equal("d", line.TextContent);
        Assert.Equal(["#text"], HostChildNames(line));
        Press(p, "Enter", KeyModifiers.Shift);
        Type(p, "e");
        // The host preserves line feeds: the break is one, and a second one holds the new line while it is empty.
        Assert.Equal("d\ne\n", line.TextContent);
    }

    private static List<string> HostChildNames(MutableNode n)
    {
        var l = new List<string>();
        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            l.Add(c.Kind == NodeKind.Text ? "#text" : c.LocalName);
        }

        return l;
    }

    [Fact]
    public void BackspaceAtTheStartOfABlockMergesItIntoThePreviousOne()
    {
        (MutableDocument md, InteractivePage p) = Make(Doc.Replace(">abc</div><div id=plain", "><div id=a>one</div><div id=b>two</div></div><div id=plain", StringComparison.Ordinal));
        p.Focus(Find(md, "ed"), FocusReason.Script);
        p.CollapseSelection(Find(md, "b").FirstChild, 0);
        Press(p, "Backspace");
        Assert.Equal("onetwo", Find(md, "a").TextContent);
        Assert.True(Find(md, "b").IsNull || Find(md, "b").Parent.IsNull);
        Assert.Equal(3, p.DocumentSelection.FocusOffset);
    }

    [Fact]
    public void AnEditAcrossBlocksDeletesTheRangeAndJoinsTheEnds()
    {
        (MutableDocument md, InteractivePage p) = Make(Doc.Replace(">abc</div><div id=plain", "><div id=a>one</div><div id=m>mid</div><div id=b>two</div></div><div id=plain", StringComparison.Ordinal));
        p.Focus(Find(md, "ed"), FocusReason.Script);
        p.SetBaseAndExtent(Find(md, "a").FirstChild, 1, Find(md, "b").FirstChild, 1);
        Type(p, "X");
        Assert.Equal("oXwo", Find(md, "ed").TextContent);
        Assert.Equal(1, HostDomCount(Find(md, "ed")));
    }

    [Fact]
    public void PasteAndCutUseTheClipboardAndFireTheirEvents()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(1);
        var clip = new MemoryClipboard { Text = "12\n34" };
        p.Clipboard = clip;
        var log = new List<string>();
        Node host = p.NodeOf(ed);
        foreach (string t in new[] { "paste", "beforeinput", "input", "cut" })
        {
            string type = t;
            p.Events.AddEventListener(EventTarget.Of(host), type, e => log.Add(type + (e is InputEvent ie ? ":" + ie.InputType : string.Empty)), new EventListenerOptions());
        }

        Press(p, "v", KeyModifiers.Control);
        Assert.Equal(["paste", "beforeinput:insertFromPaste", "input:insertFromPaste"], log);
        Assert.Equal("a12", ed.FirstChild.Data);
        Assert.Equal("34bc", ed.LastChild.TextContent);
        p.SelectAll();
        Press(p, "x", KeyModifiers.Control);
        Assert.Equal(string.Empty, ed.TextContent);
        Assert.Equal("a1234bc".Length, clip.Text!.Replace("\n", string.Empty, StringComparison.Ordinal).Length);
    }

    // ------------------------------------------------------------------ composition

    [Fact]
    public void ACompositionWritesThePreeditIntoTheDocumentAndCommitsIt()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(1);
        var log = new List<string>();
        Node host = p.NodeOf(ed);
        foreach (string t in new[] { "compositionstart", "compositionupdate", "compositionend", "beforeinput", "input" })
        {
            string type = t;
            p.Events.AddEventListener(EventTarget.Of(host), type, e => log.Add(type + (e is InputEvent ie ? ":" + ie.InputType + ":" + ie.IsComposing + ":" + e.Cancelable : string.Empty)), new EventListenerOptions());
        }

        p.CompositionStart(10);
        Assert.True(p.IsComposing);
        p.CompositionUpdate("ni", -1, -1, -1, 20);
        Assert.Equal("anibc", ed.TextContent);
        Assert.Equal(3, p.DocumentSelection.FocusOffset);
        p.CompositionUpdate("\u4F60", -1, -1, -1, 30);
        Assert.Equal("a\u4F60bc", ed.TextContent);
        p.CompositionEnd("\u4F60\u597D", 40);
        Assert.False(p.IsComposing);
        Assert.Equal("a\u4F60\u597Dbc", ed.TextContent);
        Assert.Equal(3, p.DocumentSelection.FocusOffset);
        Assert.Equal(
            [
                "compositionstart",
                "compositionupdate", "beforeinput:insertCompositionText:True:False", "input:insertCompositionText:True:False",
                "compositionupdate", "beforeinput:insertCompositionText:True:False", "input:insertCompositionText:True:False",
                "compositionupdate", "beforeinput:insertCompositionText:True:False", "input:insertCompositionText:True:False", "compositionend",
            ],
            log);
    }

    [Fact]
    public void ACompositionCanBeCanceledAndReplacesASelection()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(0);
        p.SetBaseAndExtent(ed.FirstChild, 1, ed.FirstChild, 2);
        p.CompositionUpdate("x", -1, -1, -1, 5);
        Assert.Equal("axc", ed.TextContent);
        p.CompositionEnd(string.Empty, 6);
        Assert.Equal("ac", ed.TextContent);
        Assert.False(p.IsComposing);
    }

    // ------------------------------------------------------------------ selection and design mode

    [Fact]
    public void TheSelectionScriptsReadIsTheEditingSelectionAndSelectAllCoversTheHost()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(1);
        var changes = 0;
        p.SelectionChanged += _ => changes++;
        Press(p, "ArrowRight", KeyModifiers.Shift);
        PageSelection s = p.DocumentSelection;
        Assert.Equal(SelectionType.Range, s.Type);
        Assert.Equal((1, 2), (s.AnchorOffset, s.FocusOffset));
        Assert.Equal("b", p.GetDocumentSelectionText());
        Assert.True(changes > 0);
        Press(p, "a", KeyModifiers.Control);
        Assert.Equal("abc", p.GetDocumentSelectionText());
        // Select all puts both ends in the host's text, as browsers report it.
        Assert.True(p.TryGetMutableSelection(out MutableNode an, out int ao, out MutableNode fn, out int fo));
        Assert.Equal(ed.FirstChild, an);
        Assert.Equal(ed.FirstChild, fn);
        Assert.Equal((0, 3), (ao, fo));
    }

    [Fact]
    public void ASelectionIsHighlightedBehindItsText()
    {
        (MutableDocument _, InteractivePage p, MutableNode _) = Started(0);
        p.HandleKey(Ix.Key("ArrowRight", true, KeyModifiers.Shift));
        var list = new DisplayList();
        p.Page.Paint(list);
        int fill = -1, glyph = -1;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && it.Paint.Color.B > 0.8f && it.Paint.Color.R < 0.3f)
            {
                fill = i;
            }

            if (it.Kind == ItemKind.GlyphRun && fill >= 0 && glyph < 0)
            {
                glyph = i;
            }
        }

        Assert.True(fill >= 0 && glyph > fill);
    }

    [Fact]
    public void DesignModeMakesTheWholeDocumentEditable()
    {
        (MutableDocument md, InteractivePage p) = Make();
        p.DesignMode = true;
        MutableNode plain = Find(md, "plain");
        p.CollapseSelection(plain.FirstChild, 1);
        Type(p, "Q");
        Assert.Equal("xQyz", plain.TextContent);
        Assert.Equal(2, p.DocumentSelection.FocusOffset);
    }

    [Fact]
    public void AClickSelectsAWordOnDoubleClickAndDragExtends()
    {
        (MutableDocument md, InteractivePage p) = Make(Doc.Replace(">abc<", ">hello big world<", StringComparison.Ordinal));
        MutableNode ed = Find(md, "ed");
        p.HandlePointer(Ix.Down(50, 8, 10) with { ClickCount = 1 });
        p.HandlePointer(Ix.Up(50, 8, 20));
        p.HandlePointer(Ix.Down(50, 8, 30) with { ClickCount = 2 });
        Assert.Equal("big", p.GetDocumentSelectionText().Trim());
        p.HandlePointer(Ix.Up(50, 8, 40));
        p.HandlePointer(Ix.Down(2, 8, 1000) with { ClickCount = 1 });
        p.HandlePointer(Ix.Move(60, 8, 1010, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(60, 8, 1020));
        string text = p.GetDocumentSelectionText();
        Assert.StartsWith("hello", text, StringComparison.Ordinal);
        Assert.True(text.Length >= 8);
        _ = ed;
    }

    // A blink, a typed letter and a caret move inside one line rewrite the retained list in place; whatever the page does, the list must
    // equal one painted from scratch.
    [Fact]
    public void TheCaretBlinksAndTypesInPlaceAndTheListEqualsAFreshPaint()
    {
        var sb = new System.Text.StringBuilder("<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}#ed{width:300px;height:200px;overflow:auto}p{margin:6px 0}</style></head><body><div id=ed contenteditable=true>");
        for (int i = 0; i < 40; i++)
        {
            sb.Append("<p>Paragraph ").Append(i).Append(" with some words in it that wrap in a narrow column.</p>");
        }

        (MutableDocument md, InteractivePage p, MutableNode ed) = Started(0, sb.Append("</div></body></html>").ToString());
        MutableNode first = ed.FirstChild.FirstChild;
        p.CollapseSelection(first, 3);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, options);
        double t = 100;
        int patchedAtStart = painter.PatchedPaints;
        string[] steps = ["blink", "type", "blink", "left", "type", "right", "blink", "back", "type", "down", "blink", "type", "enter", "type", "blink"];
        foreach (string step in steps)
        {
            switch (step)
            {
                case "blink":
                    t += 600;
                    p.Advance(t);
                    break;
                case "type":
                    Type(p, "q");
                    break;
                case "left":
                    Press(p, "ArrowLeft");
                    break;
                case "right":
                    Press(p, "ArrowRight");
                    break;
                case "back":
                    Press(p, "Backspace");
                    break;
                case "down":
                    Press(p, "ArrowDown");
                    break;
                case "enter":
                    Press(p, "Enter");
                    break;
            }

            p.Repaint(painter, retained, options);
            var full = new DisplayList();
            PaintOptions framed = options with { Form = p.Page.Form, Editing = p.Page.Form.ActiveView, HostEditing = p.Page.Form.HostView, Frames = p.Page.NestedFrames };
            new Painter().Paint(p.Page.Fragments, full, framed);
            DisplayList mine = retained.Current;
            Assert.Equal(full.Count, mine.Count);
            for (int k = 0; k < full.Count; k++)
            {
                Assert.True(full[k].Id == mine[k].Id && full[k].ContentHash == mine[k].ContentHash && full[k].RootBounds == mine[k].RootBounds, "step " + step + " item " + k);
            }
        }

        Assert.True(painter.PatchedPaints - patchedAtStart >= 5, "patched " + (painter.PatchedPaints - patchedAtStart) + " of " + steps.Length + " steps");
    }
}
