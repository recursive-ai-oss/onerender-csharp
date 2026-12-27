using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Focus between a page and the documents in its frames: cancelled presses, and a host that drops a frame's focus. The order of the events is
/// Chrome 156's (HTML §6.6.4 focus update steps): only the focused document's window gets <c>focus</c> and <c>blur</c>.
/// </summary>
public class FrameFocusDropTests
{
    private sealed class Host(InteractivePage inner) : IFrameHost
    {
        public bool TryGetFrame(Node element, double width, double height, out InteractivePage page)
        {
            page = inner;
            page.Resize(width, height);
            return true;
        }
    }

    // Three documents, each an input at its top, text below it and, but for the innermost, a frame at 40px.
    private sealed class Tree
    {
        public readonly List<string> Log = [];
        public readonly InteractivePage Top, Mid, Leaf;
        public string? Cancel;

        public Tree()
        {
            Leaf = Make("L", null);
            Mid = Make("M", Leaf);
            Top = Make("T", Mid);
            Top.Repaint(new Painter(), new RetainedDisplayList(), new PaintOptions(400, 300));
        }

        private InteractivePage Make(string name, InteractivePage? child)
        {
            var options = new HtmlPageOptions(FontProviders.CreateDefault())
            {
                ViewportWidth = 400, ViewportHeight = 300, Scrollbars = Layout.ScrollbarMode.Hidden,
                FrameHost = child is null ? null : new Host(child),
            };
            var page = InteractivePage.Create(
                "<!DOCTYPE html><style>body{margin:0;font:16px/20px 'Liberation Sans'}input,p{display:block;margin:0;padding:0;border:0;width:100px;height:20px}"
                + "iframe{display:block;border:0;width:300px;height:" + (name == "T" ? 100 : 60) + "px}</style><input id=i><p>text</p>"
                + (child is null ? "" : "<iframe></iframe>"),
                options);
            Node input = page.Page.Document.GetElementById("i");
            foreach (string type in new[] { "focus", "blur", "focusout" })
            {
                page.Events.AddEventListener(EventTarget.Of(input), type, e => Log.Add(name + " " + e.Type));
            }

            foreach (string type in new[] { "focus", "blur" })
            {
                page.Events.AddEventListener(EventTarget.Window, type, e => Log.Add(name + " window " + e.Type), new EventListenerOptions());
            }

            foreach (string type in new[] { "mousedown", "pointerdown" })
            {
                page.Events.AddEventListener(EventTarget.Window, type, e =>
                {
                    if (Cancel == name + " " + e.Type)
                    {
                        e.PreventDefault();
                    }

                    if (e.Type == "mousedown")
                    {
                        Log.Add(name + " mousedown");
                    }
                }, new EventListenerOptions { Capture = true, NonPassive = true });
            }

            return page;
        }

        // The inputs of the three documents and the text of the top one.
        public void Click(double y)
        {
            Top.HandlePointer(Ix.Down(5, y));
            Top.HandlePointer(Ix.Up(5, y));
        }

        public void Tap(double y)
        {
            foreach (PointerAction action in new[] { PointerAction.Down, PointerAction.Up })
            {
                Top.HandlePointer(new PointerInput
                {
                    Action = action, X = 5, Y = y, PointerType = "touch", PointerId = 2,
                    Buttons = action == PointerAction.Up ? MouseButtons.None : MouseButtons.Primary,
                });
            }
        }

        // The value each document's input holds after one character each: only the focused one takes it.
        public string Typed()
        {
            Top.InsertText("x");
            return Value(Top) + "|" + Value(Mid) + "|" + Value(Leaf);
        }

        private static string Value(InteractivePage p) => p.GetValue(p.Page.Document.GetElementById("i"));
    }

    private const double TopInput = 10, TopText = 30, MidInput = 50, MidText = 70, LeafInput = 90;

    [Fact]
    public void APressInAFrameAndBackMovesTheWindowsFocusInOrder()
    {
        var t = new Tree();
        t.Click(TopInput);
        t.Log.Clear();
        t.Click(MidInput);
        Assert.Equal(["M mousedown", "T blur", "T focusout", "T window blur", "M window focus", "M focus"], t.Log);

        t.Log.Clear();
        t.Click(TopText);
        Assert.Equal(["T mousedown", "M blur", "M focusout", "M window blur", "T window focus"], t.Log);
    }

    [Fact]
    public void NestedFramesGiveWindowEventsToTheFocusedDocumentOnly()
    {
        var t = new Tree();
        t.Click(TopInput);
        t.Log.Clear();
        t.Click(LeafInput);
        Assert.Equal(["L mousedown", "T blur", "T focusout", "T window blur", "L window focus", "L focus"], t.Log);
        Assert.Equal("||x", t.Typed());

        t.Log.Clear();
        t.Click(MidInput);
        Assert.Equal(["M mousedown", "L blur", "L focusout", "L window blur", "M window focus", "M focus"], t.Log);

        t.Click(LeafInput);
        t.Log.Clear();
        t.Click(TopText);
        Assert.Equal(["T mousedown", "L blur", "L focusout", "L window blur", "T window focus"], t.Log);
    }

    [Theory]
    [InlineData("T mousedown", TopText)]
    [InlineData("T mousedown", TopInput)]
    [InlineData("T pointerdown", TopText)]
    [InlineData("T pointerdown", TopInput)]
    public void ACancelledPressOutsideAFrameLeavesItsFocus(string cancel, double y)
    {
        var t = new Tree();
        t.Click(LeafInput);
        t.Log.Clear();
        t.Cancel = cancel;
        t.Click(y);
        Assert.Equal(cancel.EndsWith("mousedown", System.StringComparison.Ordinal) ? ["T mousedown"] : [], t.Log);
        Assert.Equal("||x", t.Typed());
    }

    [Theory]
    [InlineData("M mousedown", MidInput)]
    [InlineData("M mousedown", MidText)]
    [InlineData("M pointerdown", MidInput)]
    [InlineData("L mousedown", LeafInput)]
    [InlineData("L pointerdown", LeafInput)]
    public void ACancelledPressInsideAFrameLeavesTheFocusOfThePageAround(string cancel, double y)
    {
        var t = new Tree();
        t.Click(TopInput);
        t.Log.Clear();
        t.Cancel = cancel;
        t.Click(y);
        Assert.DoesNotContain(t.Log, s => s.Contains("blur") || s.Contains("focus"));
        Assert.Equal("x||", t.Typed());
    }

    [Fact]
    public void ACancelledTapMovesNoFocusAndAnotherDoes()
    {
        var t = new Tree();
        t.Click(TopInput);
        t.Cancel = "M mousedown";
        t.Tap(MidInput);
        Assert.Equal("x||", t.Typed());

        t.Cancel = null;
        t.Log.Clear();
        t.Tap(MidInput);
        Assert.Equal(["M mousedown", "T blur", "T focusout", "T window blur", "M window focus", "M focus"], t.Log);

        t.Cancel = "T mousedown";
        t.Log.Clear();
        t.Tap(TopText);
        Assert.Equal(["T mousedown"], t.Log);
        Assert.Equal("x|x|", t.Typed());
    }

    [Theory]
    [InlineData(MidInput, "M")]
    [InlineData(LeafInput, "L")]
    public void TheHostDropsAFramesFocusOnce(double y, string focused)
    {
        var t = new Tree();
        t.Click(y);
        t.Log.Clear();
        Assert.NotEqual(InputOutcome.None, t.Top.DropFrameFocus(windowTakesFocus: true));
        Assert.Equal([focused + " blur", focused + " focusout", focused + " window blur", "T window focus"], t.Log);

        t.Log.Clear();
        Assert.Equal(InputOutcome.None, t.Top.DropFrameFocus(windowTakesFocus: true));
        Assert.Empty(t.Log);
        Assert.Equal("||", t.Typed());
    }

    [Fact]
    public void FocusThatGoesElsewhereLeavesThisWindowWithoutItUntilSomethingHereTakesIt()
    {
        var t = new Tree();
        t.Click(MidInput);
        t.Log.Clear();
        t.Top.DropFrameFocus(windowTakesFocus: false);
        Assert.Equal(["M blur", "M focusout", "M window blur"], t.Log);

        t.Log.Clear();
        t.Top.Focus(t.Top.Page.Document.GetElementById("i"));
        Assert.Equal(["T window focus", "T focus"], t.Log);
    }

    [Fact]
    public void TheFrameInBetweenCanDropTheOneInsideIt()
    {
        var t = new Tree();
        t.Click(LeafInput);
        t.Log.Clear();
        t.Mid.DropFrameFocus(windowTakesFocus: true);
        Assert.Equal(["L blur", "L focusout", "L window blur", "M window focus"], t.Log);
    }

    [Fact]
    public void TabIntoAndOutOfAFrameGivesItsWindowTheFocusAndTakesIt()
    {
        var t = new Tree();
        t.Click(TopInput);
        t.Log.Clear();
        t.Top.HandleKey(Ix.Key("Tab"));
        Assert.Equal(["T blur", "T focusout", "T window blur", "M window focus", "M focus"], t.Log);

        t.Log.Clear();
        t.Top.HandleKey(Ix.Key("Tab", m: KeyModifiers.Shift));
        Assert.Equal(["M blur", "M focusout", "M window blur", "T window focus", "T focus"], t.Log);
    }
}
