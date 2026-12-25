using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// A finger moves the focus with the mousedown of a tap (Pointer Events section 11.3), never with its press; the event order is the one
// Chrome 149 gives with touch emulation.
public class TouchFocusTests
{
    private const string Html = "<!DOCTYPE html><style>body{margin:0;height:3000px}a,button,input,div{position:absolute;left:0;width:200px;height:40px;display:block;margin:0;padding:0;border:0}</style>"
        + "<body><input id=first style=top:0><a id=link href=#x style=top:100px>link</a><button id=btn style=top:200px>b</button><input id=field value=hello style=top:300px>"
        + "<div id=plain style=top:400px></div><input id=range type=range style=top:500px><div id=ed contenteditable style=top:600px>text</div>";

    private sealed class Touch
    {
        public readonly InteractivePage Page;
        public readonly List<string> Log = [];
        private double _time;

        public Touch(string? cancel = null, string html = Html)
        {
            Page = InteractivePage.Create(MutableDocument.Parse(html), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 700 });
            Page.Focus(Find("#first"));
            foreach (string type in new[] { "pointerdown", "pointerup", "pointercancel", "mousedown", "mouseup", "focus", "blur", "click", "touchstart", "touchend" })
            {
                Page.Events.AddEventListener(EventTarget.Window, type, e =>
                {
                    Log.Add(e.Type);
                    if (e.Type == cancel)
                    {
                        e.PreventDefault();
                    }
                }, new EventListenerOptions { Capture = true, NonPassive = true });
            }
        }

        public Node Find(string selector) => Page.Page.Document.DocumentElement.QuerySelector(selector);

        public string? Focused => Page.FocusedElement.IsNull ? null : Page.FocusedElement.GetAttribute("id");

        public void Send(PointerAction action, double x, double y) => Page.HandlePointer(new PointerInput
        {
            Action = action, X = x, Y = y, Time = _time += 10, PointerType = "touch", PointerId = 2, Button = 0,
            Buttons = action is PointerAction.Up or PointerAction.Cancel ? MouseButtons.None : MouseButtons.Primary,
        });
    }

    [Theory]
    [InlineData(120, "link")]
    [InlineData(220, "btn")]
    [InlineData(320, "field")]
    [InlineData(420, null)]
    [InlineData(520, "first")]
    [InlineData(620, "ed")]
    public void ATapMovesTheFocusAfterTheRelease(int y, string? expected)
    {
        var t = new Touch();
        t.Send(PointerAction.Down, 50, y);
        Assert.Equal("first", t.Focused);
        t.Send(PointerAction.Up, 50, y);
        Assert.Equal(expected, t.Focused);
        if (expected is not "first")
        {
            Assert.True(t.Log.IndexOf("mousedown") < t.Log.IndexOf("blur"));
            Assert.True(t.Log.IndexOf("blur") < t.Log.IndexOf("mouseup"));
        }
    }

    [Theory]
    [InlineData(120)]
    [InlineData(220)]
    [InlineData(320)]
    [InlineData(420)]
    [InlineData(620)]
    public void AFingerThatScrollsOrIsCanceledLeavesTheFocus(int y)
    {
        foreach (bool cancel in new[] { false, true })
        {
            var t = new Touch();
            t.Send(PointerAction.Down, 50, y);
            t.Send(cancel ? PointerAction.Cancel : PointerAction.Move, 50, y - 90);
            t.Send(PointerAction.Up, 50, y - 90);
            Assert.Equal("first", t.Focused);
            Assert.DoesNotContain("blur", t.Log);
        }
    }

    [Theory]
    [InlineData("pointerdown")]
    [InlineData("touchstart")]
    [InlineData("touchend")]
    [InlineData("mousedown")]
    public void ACanceledTapLeavesTheFocus(string cancel)
    {
        foreach (int y in new[] { 120, 320 })
        {
            var t = new Touch(cancel);
            t.Send(PointerAction.Down, 50, y);
            t.Send(PointerAction.Up, 50, y);
            Assert.Equal("first", t.Focused);
        }
    }

    [Theory]
    [InlineData(0, "first", null)]
    [InlineData(-90, "first", null)]
    public void AFrameTakesTheFocusWithATapOnly(int travel, string before, string? after)
    {
        var t = new Touch(html: Html + "<iframe style='position:absolute;left:0;top:650px;width:200px;height:40px;border:0' srcdoc=\"<body style='margin:0'><input style='width:200px;height:40px'>\"></iframe>");
        t.Page.Page.Paint(new OneRender.Painting.DisplayList(), null, System.Threading.CancellationToken.None);
        Assert.True(t.Page.TryGetFramePage(t.Find("iframe"), out InteractivePage? frame));
        t.Send(PointerAction.Down, 50, 670);
        Assert.Equal(before, t.Focused);
        if (travel != 0)
        {
            t.Send(PointerAction.Move, 50, 670 + travel);
        }

        t.Send(PointerAction.Up, 50, 670 + travel);
        Assert.Equal(travel == 0 ? after : before, t.Focused);
        Assert.Equal(travel == 0, !frame!.FocusedElement.IsNull);

        if (travel == 0)
        {
            // A finger that scrolls this page leaves the frame its focus, a tap outside takes it.
            t.Send(PointerAction.Down, 50, 420);
            t.Send(PointerAction.Move, 50, 330);
            t.Send(PointerAction.Up, 50, 330);
            Assert.False(frame.FocusedElement.IsNull);
        }
    }

    [Fact]
    public void ATapPlacesTheCaretAndTypingGoesThere()
    {
        var t = new Touch();
        t.Send(PointerAction.Down, 180, 320);
        t.Send(PointerAction.Up, 180, 320);
        t.Page.InsertText("!");
        Assert.Equal("hello!", t.Page.GetValue(t.Find("#field")));
    }
}
