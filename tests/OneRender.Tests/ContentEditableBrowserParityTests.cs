using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Editing hosts: the event order, target ranges, white space and selection text that browsers produce for the same input.</summary>
public class ContentEditableBrowserParityTests
{
    private sealed class MemoryClipboard : ITextClipboard
    {
        public string? Text;

        public string? GetText() => Text;

        public void SetText(string text) => Text = text;
    }

    private static (MutableDocument Doc, InteractivePage Page, MutableNode Host) Make(string body, string attrs = "contenteditable")
    {
        string html = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}#ed{width:300px;outline:none}p,div{margin:0}</style></head><body>"
            + $"<div id=ed {attrs}>{body}</div></body></html>";
        MutableDocument md = MutableDocument.Parse(html);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        MutableNode host = default;
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == "ed")
            {
                host = n;
                break;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        p.Focus(host, FocusReason.Script);
        return (md, p, host);
    }

    private static void Type(InteractivePage p, string text)
    {
        foreach (char c in text)
        {
            p.HandleKey(Ix.Key(c.ToString()));
            p.HandleKey(Ix.Key(c.ToString(), down: false));
        }
    }

    private static void Press(InteractivePage p, string key, KeyModifiers m = KeyModifiers.None)
    {
        p.HandleKey(Ix.Key(key, true, m));
        p.HandleKey(Ix.Key(key, false, m));
    }

    private static List<string> Record(InteractivePage p, MutableNode host, params string[] types)
    {
        var log = new List<string>();
        foreach (string t in types)
        {
            string type = t;
            p.Events.AddEventListener(EventTarget.Window, type, e => log.Add(type + (e is InputEvent ie ? " " + ie.InputType + " data=" + ie.Data + " ranges=" + ie.GetTargetRanges().Count + " dt=" + ie.DataTransfer?.GetData("text/plain") : string.Empty)), new EventListenerOptions { Capture = true });
        }

        return log;
    }

    [Fact]
    public void UndoWithNothingToUndoFiresNothing()
    {
        (_, InteractivePage p, MutableNode host) = Make("hello");
        p.CollapseSelection(host.FirstChild, 2);
        List<string> log = Record(p, host, "beforeinput", "input");
        Press(p, "z", KeyModifiers.Control);
        Assert.Empty(log);
        Type(p, "x");
        log.Clear();
        Press(p, "z", KeyModifiers.Control);
        Assert.Equal(["beforeinput historyUndo data= ranges=1 dt=", "input historyUndo data= ranges=0 dt="], log);
    }

    [Fact]
    public void BackspaceAtTheStartOfTheHostAsksBeforeInputAndEditsNothing()
    {
        (_, InteractivePage p, MutableNode host) = Make("hello");
        p.CollapseSelection(host.FirstChild, 0);
        List<string> log = Record(p, host, "beforeinput", "input");
        Press(p, "Backspace");
        Assert.Equal(["beforeinput deleteContentBackward data= ranges=1 dt="], log);
        Assert.Equal("hello", host.TextContent);
    }

    [Fact]
    public void PlaintextOnlyHostsReportNoRangesAndTakeEnterAsALineBreak()
    {
        (_, InteractivePage p, MutableNode host) = Make("hello", "contenteditable=plaintext-only");
        p.CollapseSelection(host.FirstChild, 5);
        List<string> log = Record(p, host, "beforeinput");
        Press(p, "Enter");
        Assert.Equal(["beforeinput insertLineBreak data= ranges=0 dt="], log);
        Assert.Equal("hello\n", host.TextContent);
    }

    [Fact]
    public void PastedTextTravelsAsDataTransferInRichHostsAndAsDataInPlaintextOnlyHosts()
    {
        (_, InteractivePage p, MutableNode host) = Make("ab");
        p.Clipboard = new MemoryClipboard { Text = "XY" };
        p.CollapseSelection(host.FirstChild, 1);
        List<string> log = Record(p, host, "beforeinput", "input");
        Press(p, "v", KeyModifiers.Control | KeyModifiers.Shift);
        Assert.Equal(["beforeinput insertFromPaste data= ranges=1 dt=XY", "input insertFromPaste data= ranges=0 dt="], log);
        Assert.Equal("aXYb", host.TextContent);

        (_, InteractivePage q, MutableNode plain) = Make("ab", "contenteditable=plaintext-only");
        q.Clipboard = new MemoryClipboard { Text = "XY" };
        q.CollapseSelection(plain.FirstChild, 1);
        List<string> plog = Record(q, plain, "beforeinput");
        Press(q, "v", KeyModifiers.Control | KeyModifiers.Shift);
        Assert.Equal(["beforeinput insertFromPaste data=XY ranges=0 dt="], plog);
    }

    [Fact]
    public void SelectionTextHasLineFeedsBetweenBlocksAndTwoBetweenParagraphs()
    {
        (_, InteractivePage p, MutableNode host) = Make("<p>one</p><p>two</p><div>three</div>");
        Press(p, "a", KeyModifiers.Control);
        Assert.Equal("one\n\ntwo\n\nthree", p.GetDocumentSelectionText());
    }

    [Fact]
    public void SelectionChangeIsQueuedAndSharedByChangesMadeBeforeItRuns()
    {
        (_, InteractivePage p, MutableNode host) = Make("hello");
        p.DispatchQueuedEvents();
        int count = 0;
        p.Events.AddEventListener(EventTarget.Window, "selectionchange", _ => count++, new EventListenerOptions { Capture = true });
        p.CollapseSelection(host.FirstChild, 1);
        p.CollapseSelection(host.FirstChild, 2);
        p.CollapseSelection(host.FirstChild, 3);
        Assert.Equal(0, count);
        p.DispatchQueuedEvents();
        Assert.Equal(1, count);
        p.DispatchQueuedEvents();
        Assert.Equal(1, count);
    }

    [Fact]
    public void RunsOfSpacesAlternateNoBreakSpaceAndSpaceAndEndWithOneAtTheEndOfABlock()
    {
        (_, InteractivePage p, MutableNode host) = Make(string.Empty);
        p.CollapseSelection(host, 0);
        Type(p, "a  b   c ");
        Assert.Equal("a\u00A0 b\u00A0 \u00A0c\u00A0", host.TextContent);
    }

    [Fact]
    public void EnterAfterATrailingSpaceKeepsItVisible()
    {
        (_, InteractivePage p, MutableNode host) = Make("hello world");
        p.CollapseSelection(host.FirstChild, 6);
        Press(p, "Enter");
        Assert.Equal("hello\u00A0", host.FirstChild.Data);
    }

    [Fact]
    public void EnterAtTheStartOfTheFirstLineAddsAnEmptyLineAboveAndKeepsTheCaretWithTheText()
    {
        (_, InteractivePage p, MutableNode host) = Make("hello");
        p.CollapseSelection(host.FirstChild, 0);
        Press(p, "Enter");
        Assert.Equal("div", host.FirstChild.LocalName);
        Assert.Equal("hello", host.LastChild.Data);
        PageSelection s = p.DocumentSelection;
        Assert.Equal(0, s.FocusOffset);
        Assert.Equal("hello", p.MutableNodeOf(s.FocusNode).Data);
    }

    [Fact]
    public void AnInlineElementEmptiedByDeletingItsLastCharacterIsRemoved()
    {
        (_, InteractivePage p, MutableNode host) = Make("ab<b>c</b>de");
        p.CollapseSelection(host.FirstChild.NextSibling.FirstChild, 1);
        Press(p, "Backspace");
        Assert.Equal(2, DomChildCount(host));
        PageSelection s = p.DocumentSelection;
        Assert.Equal(2, s.FocusOffset);
    }

    private static int DomChildCount(MutableNode n)
    {
        int count = 0;
        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            count++;
        }

        return count;
    }

    [Fact]
    public void BoundaryEventsForWhatTheEditPutUnderThePointerComeAfterInputAndNeverEnterTheNewNode()
    {
        (_, InteractivePage p, MutableNode host) = Make("hello world");
        var move = new PointerInput { Action = PointerAction.Move, X = 20, Y = 8 };
        p.HandlePointer(in move);
        p.CollapseSelection(host.FirstChild, 0);
        p.Flush();
        List<string> log = Record(p, host, "input", "pointerout", "pointerover", "pointerenter");
        Press(p, "a", KeyModifiers.Control);
        Press(p, "b", KeyModifiers.Control);
        Assert.Equal(["input"], log.Select(x => x.Split(' ')[0]).ToList());
        p.Advance(100);
        Assert.Contains("pointerover", log);
        Assert.DoesNotContain("pointerenter", log);
    }
}
