using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A text control scrolls to keep its caret in view as Chrome does (numbers from headless Chrome 156 on the same markup): the caret rectangle
/// is revealed inside the padding box edge to edge, a click never scrolls, and a single-line field scrolls the moment the caret moves, so a
/// click before the next paint lands under the pointer.
/// </summary>
public class TextControlScrollFollowTests
{
    private const string Area = "textarea{font:16px 'Liberation Sans';width:120px;height:64px;margin:0;padding:2px;resize:none}";
    private static readonly string Lines = string.Join("\n", Enumerable.Range(0, 14).Select(i => $"line {i}"));

    private static InteractivePage Make(string control, string style)
    {
        InteractivePage p = Ix.Page(control, 400, 200, "body{margin:8px}" + style);
        p.Focus(Ix.Id(p, "t"), FocusReason.Script);
        return p;
    }

    private static InteractivePage TextArea()
    {
        InteractivePage p = Make("<textarea id=t></textarea>", Area);
        p.SetValue(Ix.Id(p, "t"), Lines);
        p.HandleKey(Ix.Key("End", true, KeyModifiers.Control));
        return p;
    }

    [Fact]
    public void CaretAtTheEndEndsTheScrollAtTheCaretNotAtThePadding()
    {
        InteractivePage p = TextArea();
        Assert.Equal(185, p.Layout.ScrollTop(Ix.Id(p, "t")), 0.5);
    }

    [Fact]
    public void CaretMovingUpPutsItsLineAtTheTopOfThePaddingBox()
    {
        InteractivePage p = TextArea();
        for (int i = 0; i < 4; i++)
        {
            p.HandleKey(Ix.Key("ArrowUp"));
        }

        Assert.Equal(164, p.Layout.ScrollTop(Ix.Id(p, "t")), 0.5);
    }

    [Fact]
    public void ClickingInAScrolledTextareaKeepsItsScroll()
    {
        InteractivePage p = TextArea();
        p.HandlePointer(Ix.Down(18, 18, 1));
        p.HandlePointer(Ix.Up(18, 18, 2));
        Assert.Equal(185, p.Layout.ScrollTop(Ix.Id(p, "t")), 0.5);
        p.GetSelection(Ix.Id(p, "t"), out int s, out int e);
        Assert.Equal(s, e);
        Assert.InRange(s, 70, 74);
    }

    [Fact]
    public void ClickingBelowTheLastLineKeepsItsScroll()
    {
        InteractivePage p = TextArea();
        p.HandlePointer(Ix.Down(18, 68, 1));
        p.HandlePointer(Ix.Up(18, 68, 2));
        Assert.Equal(185, p.Layout.ScrollTop(Ix.Id(p, "t")), 0.5);
    }

    [Fact]
    public void TypingLinesFollowsTheCaretToItsBottomEdge()
    {
        InteractivePage p = TextArea();
        p.InsertText("\nmore\nlines\nof text");
        Assert.Equal(239, p.Layout.ScrollTop(Ix.Id(p, "t")), 0.5);
    }

    [Fact]
    public void ASingleLineFieldKeepsItsScrollWhenClickedAndPutsTheCaretUnderThePointer()
    {
        InteractivePage p = Make("<input id=t value='the quick brown fox jumps over the lazy dog'>", "input{font:16px 'Liberation Sans';width:90px;margin:0;padding:2px}");
        p.HandleKey(Ix.Key("End"));
        Node t = Ix.Id(p, "t");
        Assert.Equal(221, p.Layout.ScrollLeft(t), 1);
        p.HandlePointer(Ix.Down(20, 18, 1));
        p.HandlePointer(Ix.Up(20, 18, 2));
        p.GetSelection(t, out int s, out int e);
        Assert.Equal(s, e);
        Assert.InRange(s, 28, 36);
        Assert.Equal(221, p.Layout.ScrollLeft(t), 1);
    }
}
