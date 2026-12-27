using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Editing hosts: undo and redo through Input Events Level 2, execCommand, Up and Down through a long scrolled host, and the caret between two elements.</summary>
public class ContentEditableHistoryTests
{
    private const string Doc =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}" +
        "#ed{width:300px;white-space:pre-wrap;padding:0;caret-color:#f00}p,div{margin:0}</style></head><body>" +
        "<div id=ed contenteditable=true>abc</div></body></html>";

    private static (MutableDocument Doc, InteractivePage Page, MutableNode Ed) Started(int offset, string html = Doc, int height = 300)
    {
        MutableDocument md = MutableDocument.Parse(html);
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = height, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        MutableNode ed = Find(md, "ed");
        p.Focus(ed, FocusReason.Script);
        p.CollapseSelection(ed.FirstChild, offset);
        return (md, p, ed);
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

    private static InputOutcome Press(InteractivePage p, string key, KeyModifiers m = KeyModifiers.None) => p.HandleKey(Ix.Key(key, true, m));

    [Fact]
    public void UndoAndRedoRestoreTheTextAndTheSelectionAfterAnUncanceledBeforeinput()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(3);
        Type(p, "XY");
        Press(p, "Enter");
        Type(p, "Z");
        Assert.Equal("abcXY|Z", Flat(ed));
        var log = new List<string>();
        foreach (string type in new[] { "beforeinput", "input" })
        {
            string t = type;
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), t, e => log.Add(t + " " + ((InputEvent)e).InputType + (e.Cancelable ? " cancelable" : "") + " " + Flat(ed)), new EventListenerOptions());
        }

        Press(p, "z", KeyModifiers.Control);
        Assert.Equal(["beforeinput historyUndo cancelable abcXY|Z", "input historyUndo abcXY||"], log);
        Press(p, "z", KeyModifiers.Control);
        Assert.Equal("abcXY", Flat(ed));
        Press(p, "z", KeyModifiers.Control);
        Assert.Equal("abc", Flat(ed));
        Assert.Equal(3, p.DocumentSelection.FocusOffset);
        log.Clear();
        Press(p, "z", KeyModifiers.Control | KeyModifiers.Shift);
        Assert.Equal("abcXY", Flat(ed));
        Assert.Equal(["beforeinput historyRedo cancelable abc", "input historyRedo abcXY"], log);
        Press(p, "y", KeyModifiers.Control);
        Assert.Equal("abcXY||", Flat(ed));
        Press(p, "y", KeyModifiers.Control);
        Assert.Equal("abcXY|Z", Flat(ed));
        // The meta key is the same chord on macOS, and a fresh edit drops what was undone.
        Press(p, "z", KeyModifiers.Meta);
        Type(p, "Q");
        Press(p, "y", KeyModifiers.Control);
        Assert.Equal("abcXY|Q", Flat(ed));
    }

    // The host's text with each line break written as | so that the DOM shape does not matter to the assertions.
    private static string Flat(MutableNode ed) => ed.GetHtml().Replace("<br>", "|", StringComparison.Ordinal).Replace("<div>", "|", StringComparison.Ordinal).Replace("</div>", string.Empty, StringComparison.Ordinal);

    [Fact]
    public void ACanceledHistoryBeforeinputLeavesTheEditingToTheListener()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(3);
        Type(p, "X");
        int inputs = 0;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e =>
        {
            if (((InputEvent)e).InputType == "historyUndo")
            {
                e.PreventDefault();
            }
        }, new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "input", _ => inputs++, new EventListenerOptions());
        InputOutcome o = Press(p, "z", KeyModifiers.Control);
        Assert.NotEqual(InputOutcome.None, o & InputOutcome.DefaultPrevented);
        Assert.Equal("abcX", ed.TextContent);
        Assert.Equal(0, inputs);
    }

    [Fact]
    public void BeforeinputIsNotAskedWithNothingToUndo()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(1);
        var types = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e => types.Add(((InputEvent)e).InputType), new EventListenerOptions());
        Press(p, "z", KeyModifiers.Control);
        Assert.Empty(types);
        Assert.Equal("abc", ed.TextContent);
    }

    [Fact]
    public void AScriptEditEndsTheHistoryInsteadOfRestoringAStaleCopy()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(3);
        Type(p, "X");
        ed.FirstChild.AppendData("!");
        p.Flush();
        Press(p, "z", KeyModifiers.Control);
        Assert.Equal("abcX!", ed.TextContent);
    }

    [Fact]
    public void ExecCommandRunsTheSameEventsAndEdits()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(1);
        var log = new List<string>();
        foreach (string type in new[] { "beforeinput", "input" })
        {
            string t = type;
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), t, e => log.Add(t + ":" + ((InputEvent)e).InputType + ":" + ((InputEvent)e).Data), new EventListenerOptions());
        }

        Assert.True(p.ExecCommand("insertText", "XY"));
        Assert.Equal("aXYbc", ed.TextContent);
        Assert.Equal(["beforeinput:insertText:XY", "input:insertText:XY"], log);
        Assert.True(p.ExecCommand("DELETE"));
        Assert.Equal("aXbc", ed.TextContent);
        Assert.True(p.ExecCommand("forwardDelete"));
        Assert.Equal("aXc", ed.TextContent);
        Assert.True(p.ExecCommand("insertLineBreak"));
        // The host preserves line feeds, so the break is one.
        Assert.Contains("\n", ed.GetHtml(), StringComparison.Ordinal);
        Assert.True(p.ExecCommand("insertParagraph"));
        Assert.True(p.ExecCommand("undo"));
        Assert.True(p.ExecCommand("undo"));
        Assert.Equal("aXc", ed.TextContent);
        Assert.True(p.ExecCommand("redo"));
        Assert.Contains("\n", ed.GetHtml(), StringComparison.Ordinal);
        Assert.True(p.ExecCommand("selectAll"));
        Assert.Equal(ed.TextContent.Replace("\n", string.Empty, StringComparison.Ordinal), p.GetDocumentSelectionText().Replace("\n", string.Empty, StringComparison.Ordinal));
        Assert.False(p.ExecCommand("foreColor"));
        Assert.False(p.ExecCommand("insertText", ""));
    }

    [Fact]
    public void ExecCommandReportsACanceledBeforeinputAsFalse()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(1);
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e => e.PreventDefault(), new EventListenerOptions());
        Assert.False(p.ExecCommand("insertText", "Z", out InputOutcome o));
        Assert.NotEqual(InputOutcome.None, o & InputOutcome.DefaultPrevented);
        Assert.Equal("abc", ed.TextContent);
    }

    [Fact]
    public void UpAndDownKeepWorkingPastTheEdgeOfAScrollingHost()
    {
        string lines = string.Join("\\n", Enumerable.Range(0, 40).Select(i => "line" + i));
        string html = Doc.Replace("#ed{", "#ed{height:80px;overflow:auto;", StringComparison.Ordinal).Replace(">abc<", ">" + lines.Replace("\\n", "\n", StringComparison.Ordinal) + "<", StringComparison.Ordinal);
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(0, html);
        for (int i = 0; i < 20; i++)
        {
            Press(p, "ArrowDown");
        }

        string text = ed.TextContent;
        int expected = text.IndexOf("line20", StringComparison.Ordinal);
        Assert.Equal(p.NodeOf(ed.FirstChild), p.DocumentSelection.FocusNode);
        Assert.Equal(expected, p.DocumentSelection.FocusOffset);
        Assert.True(p.Layout.ScrollTop(ed) > 0);
        Assert.True(p.TryGetCaretRect(out OneRender.Layout.Rect r));
        OneRender.Layout.Rect box = p.GetBoundingClientRect(ed);
        Assert.InRange(r.Y, box.Y - 0.5, box.Bottom - r.Height + 0.5);
        for (int i = 0; i < 20; i++)
        {
            Press(p, "ArrowUp");
        }

        Assert.Equal(0, p.DocumentSelection.FocusOffset);
        Assert.Equal(0, p.Layout.ScrollTop(ed), 0.5);
    }

    [Fact]
    public void UpAndDownScrollThePageWhenTheHostIsLongerThanTheViewport()
    {
        string lines = string.Join("\n", Enumerable.Range(0, 60).Select(i => "line" + i));
        string html = Doc.Replace(">abc<", ">" + lines + "<", StringComparison.Ordinal);
        (MutableDocument _, InteractivePage p, MutableNode ed) = Started(0, html, height: 100);
        for (int i = 0; i < 30; i++)
        {
            Press(p, "ArrowDown");
        }

        Assert.Equal(ed.TextContent.IndexOf("line30", StringComparison.Ordinal), p.DocumentSelection.FocusOffset);
        Assert.True(p.TryGetCaretRect(out OneRender.Layout.Rect r));
        Assert.InRange(r.Y, 0, 100 - r.Height + 0.5);
    }

    [Fact]
    public void TheCaretBetweenTwoElementsStandsAtTheEdgeBetweenThem()
    {
        string html = Doc.Replace(">abc<", "><span id=a style='display:inline-block;width:20px;height:10px'></span><span id=b style='display:inline-block;width:30px;height:10px'></span><", StringComparison.Ordinal);
        MutableDocument md = MutableDocument.Parse(html);
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        MutableNode ed = Find(md, "ed");
        p.Focus(ed, FocusReason.Script);
        p.CollapseSelection(ed, 1);
        Assert.True(p.TryGetCaretRect(out OneRender.Layout.Rect r));
        Assert.Equal(20, r.X, 0.5);
        Assert.Equal(10, r.Height, 0.5);
        Assert.True(HasRedCaretAt(p, 20));
        p.CollapseSelection(ed, 2);
        Assert.True(p.TryGetCaretRect(out r));
        Assert.Equal(50, r.X, 0.5);
        Assert.True(HasRedCaretAt(p, 50));
        p.CollapseSelection(ed, 0);
        Assert.True(p.TryGetCaretRect(out r));
        Assert.Equal(0, r.X, 0.5);
        Assert.True(HasRedCaretAt(p, 0));
    }

    private static bool HasRedCaretAt(InteractivePage p, double x)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && it.Paint.Color.R > 0.9f && it.Paint.Color.G < 0.1f && it.RootBounds.Width <= 1.01f && Math.Abs(it.RootBounds.X - x) < 1.01)
            {
                return true;
            }
        }

        return false;
    }
}
