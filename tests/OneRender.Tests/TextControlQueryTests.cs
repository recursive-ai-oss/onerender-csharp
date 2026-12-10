using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What a host asks about text controls and editing hosts: the caret position under a point, PageUp/PageDown in a textarea and whether
/// undo or redo is available. The page-key numbers were measured in headless Chrome (149, black box over the DevTools protocol) on the same
/// markup: a 100 px textarea with 20 px lines, 40 lines "line NN abcdefghij klmnop", caret at column 8.
/// </summary>
public class TextControlQueryTests
{
    private const string Style = "#t{font:16px/20px Liberation Sans;padding:0;border:0;width:320px;height:100px;box-sizing:content-box;display:block}";

    private static readonly string Lines = string.Join("\n", Enumerable.Range(0, 40).Select(i => $"line {i:D2} abcdefghij klmnop"));

    private static InteractivePage Area(string extraStyle = "")
    {
        InteractivePage p = Ix.Page("<textarea id=t></textarea><input id=o>", 400, 300, Style + extraStyle);
        Node t = Ix.Id(p, "t");
        p.SetValue(t, Lines);
        p.Focus(t, FocusReason.Script);
        return p;
    }

    private static int Line(string value, int offset) => value.AsSpan(0, offset).Count('\n');

    private static void Press(InteractivePage p, string key, KeyModifiers m = KeyModifiers.None) => p.HandleKey(Ix.Key(key, true, m));

    private static (int Start, int End, int Line, double Scroll) State(InteractivePage p)
    {
        Node t = Ix.Id(p, "t");
        p.GetSelection(t, out int s, out int e);
        return (s, e, Line(p.GetValue(t), e), p.Layout.ScrollTop(t));
    }

    private static int Offset(int line, int col) => (line * 26) + col;

    // ------------------------------------------------------------------ page keys

    [Fact]
    public void PageDownAndUpMoveTheCaretByAPageOfLinesAndPutItsLineAtTheTop()
    {
        InteractivePage p = Area();
        p.SetSelection(Ix.Id(p, "t"), 8, 8);
        for (int i = 1; i <= 7; i++)
        {
            Press(p, "PageDown");
            (int s, int e, int line, double scroll) = State(p);
            Assert.Equal((Offset(i * 4, 8), Offset(i * 4, 8)), (s, e));
            Assert.Equal(i * 4, line);

            // Chrome: scrollTop = 80 * i + 1, the caret rect's top (the line is 20 px, the caret 18 px high and 1 px down).
            Assert.InRange(scroll, (80 * i) + 0.5, (80 * i) + 1.5);
        }

        for (int i = 6; i >= 1; i--)
        {
            Press(p, "PageUp");
            (int s, _, int line, double scroll) = State(p);
            Assert.Equal(Offset(i * 4, 8), s);
            Assert.Equal(i * 4, line);
            Assert.InRange(scroll, (80 * i) + 0.5, (80 * i) + 1.5);
        }

        // From line 4 the target is the first line: the start of the text, as ArrowUp does on the first line.
        Press(p, "PageUp");
        Assert.Equal((0, 0), (State(p).Start, State(p).End));
    }

    [Fact]
    public void PageDownLandingOnTheLastLineGoesToTheEndAndAPageFromThereStays()
    {
        InteractivePage p = Area();
        Node t = Ix.Id(p, "t");
        int len = p.GetValue(t).Length;
        p.SetSelection(t, Offset(34, 8), Offset(34, 8));
        Press(p, "PageDown");
        Assert.Equal(Offset(38, 8), State(p).Start);
        p.SetSelection(t, Offset(35, 8), Offset(35, 8));
        Press(p, "PageDown");
        (int s, _, int line, double scroll) = State(p);
        Assert.Equal((len, 39), (s, line));
        Assert.Equal(700, scroll); // the end of the content: 40 lines of 20 px less the 100 px box
        Press(p, "PageDown");
        Assert.Equal(len, State(p).Start);
        p.SetSelection(t, Offset(5, 8), Offset(5, 8));
        Press(p, "PageUp");
        Assert.Equal(Offset(1, 8), State(p).Start);
    }

    [Fact]
    public void ShiftPageKeysExtendTheSelectionAndScrollOnlyToKeepTheCaretInView()
    {
        InteractivePage p = Area();
        Node t = Ix.Id(p, "t");
        p.SetSelection(t, 8, 8);
        Press(p, "PageDown", KeyModifiers.Shift);
        (int s, int e, _, double scroll) = State(p);
        Assert.Equal((8, Offset(4, 8)), (s, e));
        Assert.Equal(0, scroll); // line 4 is still inside the box
        Press(p, "PageDown", KeyModifiers.Shift);
        (s, e, _, scroll) = State(p);
        Assert.Equal((8, Offset(8, 8)), (s, e));
        Assert.InRange(scroll, 77, 79); // Chrome: 78, the caret rect's bottom at the box's bottom edge
        Press(p, "PageUp", KeyModifiers.Shift);
        Assert.Equal((8, Offset(4, 8)), (State(p).Start, State(p).End));
        Press(p, "PageUp", KeyModifiers.Shift);
        Press(p, "PageUp", KeyModifiers.Shift);
        Assert.Equal((0, 8), (State(p).Start, State(p).End));
    }

    [Fact]
    public void WithoutShiftAPageKeyCollapsesFromTheEdgeOfTheSelectionItMovesAwayFrom()
    {
        InteractivePage p = Area();
        Node t = Ix.Id(p, "t");
        p.SetSelection(t, Offset(10, 8), Offset(14, 8));
        Press(p, "PageDown");
        Assert.Equal(Offset(18, 8), State(p).Start);
        p.SetSelection(t, Offset(10, 8), Offset(14, 8));
        Press(p, "PageUp");
        Assert.Equal(Offset(6, 8), State(p).Start);
    }

    [Fact]
    public void ThePaddingBoxDecidesThePageSizeAndTheScrollAlignment()
    {
        // Chrome with padding 6px 3px and a 2px border: clientHeight 112, so 4 lines a page, and scrollTop 6 + 80 + 1 = 87.
        InteractivePage p = Area("#t{padding:6px 3px;border:2px solid}");
        p.SetSelection(Ix.Id(p, "t"), 8, 8);
        Press(p, "PageDown");
        Assert.Equal(Offset(4, 8), State(p).Start);
        Assert.InRange(State(p).Scroll, 86.5, 87.5);
    }

    [Fact]
    public void PageKeysFollowWrappedLinesAndLeaveASingleLineFieldAlone()
    {
        InteractivePage p = Ix.Page("<textarea id=t>one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen</textarea><input id=i value='hello world'>", 400, 300,
            "#t{font:16px/20px Liberation Sans;padding:0;border:0;width:100px;height:60px;display:block}");
        Node t = Ix.Id(p, "t");
        p.Focus(t, FocusReason.Script);
        p.SetSelection(t, 2, 2);
        Press(p, "PageDown");
        p.GetSelection(t, out int s, out _);
        Assert.Equal(30, s); // Chrome: two visual lines down at 52 of 60 px a page
        Assert.InRange(p.Layout.ScrollTop(t), 40.5, 41.5);
        Node i = Ix.Id(p, "i");
        p.Focus(i, FocusReason.Script);
        p.SetSelection(i, 5, 5);
        Press(p, "PageDown");
        Press(p, "PageUp");
        p.GetSelection(i, out s, out _);
        Assert.Equal(5, s);
    }

    // ------------------------------------------------------------------ caret from a point

    private static (double X, double Y) CenterOfCaret(InteractivePage p)
    {
        Assert.True(p.TryGetCaretRect(out Layout.Rect r));
        return (r.X + 0.25, r.Y + (r.Height / 2));
    }

    [Fact]
    public void TheCaretOfASingleLineFieldComesBackFromItsPointFocusedOrNot()
    {
        InteractivePage p = Ix.Page("<input id=a value='hello world, more words' style='width:200px'><input id=b>", 400, 100, "input{font:16px Liberation Sans;display:block}");
        Node a = Ix.Id(p, "a");
        p.Focus(a, FocusReason.Script);
        var points = new List<(int Offset, double X, double Y)>();
        foreach (int k in new[] { 0, 1, 5, 6, 11, 20 })
        {
            p.SetSelection(a, k, k);
            (double x, double y) = CenterOfCaret(p);
            points.Add((k, x, y));
            Assert.True(p.TextControlCaretFromPoint(x, y, out Node c, out int off));
            Assert.Equal((a, k), (c, off));
        }

        // Unfocused, the same answer; nothing changed on the page.
        p.Focus(Ix.Id(p, "b"), FocusReason.Script);
        foreach ((int k, double x, double y) in points)
        {
            Assert.True(p.TextControlCaretFromPoint(x, y, out Node c, out int off));
            Assert.Equal((a, k), (c, off));
        }

        Assert.Equal(Ix.Id(p, "b"), p.FocusedElement);
        p.GetSelection(a, out int s, out int e);
        Assert.Equal((20, 20), (s, e));
        Assert.False(p.TextControlCaretFromPoint(390, 90, out _, out _)); // page background
    }

    [Fact]
    public void ThePointInTheSelectionCanBeTestedFromTheOffset()
    {
        InteractivePage p = Ix.Page("<input id=a value='hello world' style='width:200px'>", 400, 100, "input{font:16px Liberation Sans}");
        Node a = Ix.Id(p, "a");
        p.Focus(a, FocusReason.Script);
        p.SetSelection(a, 6, 11);
        p.SetSelection(a, 6, 6);
        (double x6, double y) = CenterOfCaret(p);
        p.SetSelection(a, 8, 8);
        (double x8, _) = CenterOfCaret(p);
        p.SetSelection(a, 6, 11);
        Assert.True(p.TextControlCaretFromPoint(x8, y, out _, out int off));
        p.GetSelection(a, out int s, out int e);
        Assert.True(s <= off && off < e);
        Assert.True(p.TextControlCaretFromPoint(x6 - 20, y, out _, out off));
        Assert.False(s <= off && off < e);
    }

    [Fact]
    public void TheCaretOfAWrappedAndScrolledTextareaComesBackFromItsPoint()
    {
        InteractivePage p = Area();
        Node t = Ix.Id(p, "t");
        // Scrolled by the page keys, then every few offsets round trip through the caret rectangle.
        p.SetSelection(t, 8, 8);
        Press(p, "PageDown");
        Press(p, "PageDown");
        foreach (int k in new[] { Offset(8, 0), Offset(8, 8), Offset(9, 12), Offset(10, 25), Offset(11, 3) })
        {
            p.SetSelection(t, k, k);
            (double x, double y) = CenterOfCaret(p);
            Assert.True(p.TextControlCaretFromPoint(x, y, out Node c, out int off));
            Assert.Equal((t, k), (c, off));
        }

        // Below the last visible line is still a caret position in the box: the nearest line.
        Layout.Rect box = p.Layout.GetBoundingClientRect(t);
        Assert.True(p.TextControlCaretFromPoint(box.X + 2, box.Bottom - 1, out _, out int low));
        Assert.True(low >= Offset(10, 0));

        InteractivePage w = Ix.Page("<textarea id=t>aaaa bbbb cccc dddd eeee ffff</textarea>", 400, 200, "#t{font:16px/20px Liberation Sans;padding:0;border:0;width:90px;height:100px}");
        Node wt = Ix.Id(w, "t");
        w.Focus(wt, FocusReason.Script);
        w.SetSelection(wt, 12, 12);
        (double wx, double wy) = CenterOfCaret(w);
        Assert.True(w.TextControlCaretFromPoint(wx, wy, out _, out int woff));
        Assert.Equal(12, woff);
    }

    [Fact]
    public void AFieldScrolledSidewaysAnswersForWhatIsShown()
    {
        InteractivePage p = Ix.Page("<input id=a style='width:60px'>", 400, 100, "input{font:16px Liberation Sans}");
        Node a = Ix.Id(p, "a");
        p.Focus(a, FocusReason.Script);
        p.InsertText("abcdefghijklmnopqrstuvwxyz");
        p.Page.Paint(new DisplayList());
        foreach (int k in new[] { 26, 22, 25 })
        {
            p.SetSelection(a, k, k);
            (double x, double y) = CenterOfCaret(p);
            Assert.True(p.TextControlCaretFromPoint(x, y, out _, out int off));
            Assert.Equal(k, off);
        }
    }

    [Fact]
    public void AClickBelowTheTextOfAScrolledTextareaPlacesTheCaretOnTheLastShownLine()
    {
        InteractivePage p = Area("#t{height:130px}");
        Node t = Ix.Id(p, "t");
        p.SetSelection(t, Offset(38, 3), Offset(38, 3)); // near the end: scrolled to the bottom
        Press(p, "PageDown");
        Assert.True(p.Layout.ScrollTop(t) > 600);
        Layout.Rect box = p.Layout.GetBoundingClientRect(t);
        p.HandlePointer(Ix.Down(box.X + 300, box.Bottom - 1, 0));
        p.GetSelection(t, out int s, out _);
        Assert.True(Line(p.GetValue(t), s) >= 38, "caret line " + Line(p.GetValue(t), s));
    }

    // ------------------------------------------------------------------ undo and redo availability

    [Fact]
    public void CanUndoAndRedoFollowTypingUndoAndRedoInAField()
    {
        InteractivePage p = Ix.Page("<input id=a value='abc'><input id=b readonly value='x'>");
        Node a = Ix.Id(p, "a");
        Assert.False(p.CanUndo);
        p.Focus(a, FocusReason.Script);
        Assert.False(p.CanUndo);
        Assert.False(p.CanRedo);
        p.InsertText("Z");
        Assert.True(p.CanUndo);
        Assert.False(p.CanRedo);
        p.Undo();
        Assert.Equal("abc", p.GetValue(a));
        Assert.False(p.CanUndo);
        Assert.True(p.CanRedo);
        p.Redo();
        Assert.True(p.CanUndo);
        Assert.False(p.CanRedo);
        p.Undo();
        p.InsertText("Q"); // a new edit empties redo
        Assert.False(p.CanRedo);
        Assert.True(p.CanUndo);

        // Focus elsewhere: no undo for the control that lost focus, and a read-only field has none.
        Node b = Ix.Id(p, "b");
        p.Focus(b, FocusReason.Script);
        Assert.False(p.CanUndo);
        p.Focus(a, FocusReason.Script);
        Assert.True(p.CanUndo);
        p.CompositionUpdate("日", -1, -1, -1, 0);
        Assert.False(p.CanUndo); // history is not available during a composition, as for the keys
        p.CompositionEnd("日");
        Assert.True(p.CanUndo);
    }

    [Fact]
    public void CanUndoAndRedoFollowTypingUndoAndRedoInAnEditingHost()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><body style='margin:0;font:16px Liberation Sans'><div id=ed contenteditable=true>abc</div><p id=o>x</p></body></html>");
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 200 });
        MutableNode ed = Find(md, "ed");
        Assert.False(p.CanUndo);
        p.Focus(ed, FocusReason.Script);
        p.CollapseSelection(ed.FirstChild, 3);
        Assert.False(p.CanUndo);
        p.InsertText("XY");
        Assert.True(p.CanUndo);
        Assert.False(p.CanRedo);
        p.Undo();
        Assert.Equal("abc", ed.TextContent);
        Assert.False(p.CanUndo);
        Assert.True(p.CanRedo);
        p.Redo();
        Assert.Equal("abcXY", ed.TextContent);
        Assert.True(p.CanUndo);
        Assert.False(p.CanRedo);
        p.Blur();
        Assert.False(p.CanUndo);
    }

    [Fact]
    public void AskingWhetherUndoIsAvailableAllocatesNothing()
    {
        InteractivePage p = Ix.Page("<input id=a value='abc'>");
        p.Focus(Ix.Id(p, "a"), FocusReason.Script);
        p.InsertText("Z");
        bool sink = false;
        for (int i = 0; i < 3; i++)
        {
            sink ^= p.CanUndo ^ p.CanRedo;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            sink ^= p.CanUndo ^ p.CanRedo;
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.False(sink && !sink);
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
}
