using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The hook asked before input starts a selection (<c>selectstart</c>, Selection API). When it is asked and what a cancelled start leaves behind are
/// what Chrome 156 does with real input events.
/// </summary>
public class SelectionStartTests
{
    // Rows of 20px: p1 at 0, p2 20, ed 40, in 60, ns 80, b 100, blank 120 (40px), ta 160, host 180.
    private const string Html = "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px 'Liberation Sans'}p,div,input,button,textarea{margin:0;padding:0;border:0;"
        + "display:block;width:300px;height:20px;font:inherit;text-align:left}#ns{user-select:none}#blank{height:40px}textarea{resize:none}</style></head><body>"
        + "<p id=p1>alpha beta gamma</p><p id=p2>second line here</p><div id=ed contenteditable>editable text here</div><input id=in value='input value'>"
        + "<p id=ns>no select text</p><button id=b>button</button><div id=blank></div><textarea id=ta>textarea words</textarea>"
        + "<div id=host><template shadowrootmode=open><p id=sp style='margin:0;height:20px'>shadow words</p></template></div></body></html>";

    private const double P1 = 10, P2 = 30, Ed = 50, In = 70, Ns = 90, Button = 110, Blank = 140, Area = 170, Shadow = 190;

    private sealed class Run
    {
        public readonly MutableDocument Doc = MutableDocument.Parse(Html);
        public readonly InteractivePage Page;
        public readonly List<string> Log = [];
        public bool Cancel;
        private double _time;

        public Run(bool hook = true, bool drag = false)
        {
            Page = InteractivePage.Create(Doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden },
                new InteractionOptions { DragAndDrop = drag });
            Page.PointerSelectsText = true;
            foreach (string type in new[] { "mousedown", "focusin" })
            {
                Page.Events.AddEventListener(EventTarget.Window, type, e => Log.Add(e.Type), new EventListenerOptions { Capture = true });
            }

            if (hook)
            {
                Page.BeforeSelectionStart = (node, offset) =>
                {
                    Log.Add("start " + Name(node) + ":" + offset);
                    return !Cancel;
                };
            }
        }

        public int Asked => Log.FindAll(s => s.StartsWith("start ", System.StringComparison.Ordinal)).Count;

        public static string Name(Node n) => n.IsNull ? "-" : n.Kind == NodeKind.Text ? "#" + Name(n.Parent) : n.GetAttribute("id") ?? n.LocalName;

        public string Selection
        {
            get
            {
                PageSelection s = Page.DocumentSelection;
                return s.Type == SelectionType.None ? "-" : Name(s.AnchorNode) + ":" + s.AnchorOffset + ".." + Name(s.FocusNode) + ":" + s.FocusOffset;
            }
        }

        public void Press(double x, double y, bool up = true, KeyModifiers modifiers = KeyModifiers.None, int count = 1)
        {
            Page.HandlePointer(Ix.Down(x, y, _time += 10) with { ClickCount = count, Modifiers = modifiers });
            if (up)
            {
                Release(x, y);
            }
        }

        public void Drag(double x, double y) => Page.HandlePointer(Ix.Move(x, y, _time += 10, MouseButtons.Primary));

        public void Release(double x, double y) => Page.HandlePointer(Ix.Up(x, y, _time += 10));

        public void Key(string key, KeyModifiers modifiers) => Page.HandleKey(Ix.Key(key, m: modifiers));

        public void Select(string id, int from, int to)
        {
            Node text = Page.Page.Document.GetElementById(id).FirstChild;
            Page.SetBaseAndExtent(text, from, text, to);
        }
    }

    [Fact]
    public void APressAsksAfterMousedownAndACancelledOneLeavesTheSelection()
    {
        var r = new Run();
        r.Press(2, P1);
        Assert.Equal(["mousedown", "start #p1:0"], r.Log);
        Assert.Equal("#p1:0..#p1:0", r.Selection);

        r.Select("p2", 0, 6);
        r.Cancel = true;
        r.Press(2, P1, up: false);
        r.Drag(80, P1);
        r.Drag(60, P2);
        r.Release(60, P2);
        Assert.Equal("#p2:0..#p2:6", r.Selection);
        Assert.Equal(2, r.Asked);
    }

    [Fact]
    public void ADragIsAskedAboutOnce()
    {
        var r = new Run();
        r.Press(2, P1, up: false);
        r.Drag(40, P1);
        r.Drag(60, P2);
        r.Release(60, P2);
        Assert.Equal(1, r.Asked);
        Assert.StartsWith("#p1:0..#p2:", r.Selection);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ADoubleOrTripleClickAsksAtEveryPressAndCanBeCancelled(int clicks)
    {
        var r = new Run();
        for (int i = 1; i <= clicks; i++)
        {
            r.Press(10, P1, count: i);
        }

        Assert.Equal(clicks, r.Asked);
        Assert.NotEqual("#p1:1..#p1:1", r.Selection);

        r.Select("p2", 0, 6);
        r.Cancel = true;
        for (int i = 1; i <= clicks; i++)
        {
            r.Press(10, P1, count: i);
        }

        Assert.Equal("#p2:0..#p2:6", r.Selection);
    }

    [Fact]
    public void AShiftClickAsksAndCanBeCancelled()
    {
        var r = new Run();
        r.Select("p2", 0, 6);
        r.Cancel = true;
        r.Press(2, P1, modifiers: KeyModifiers.Shift);
        Assert.Equal(1, r.Asked);
        Assert.Equal("#p2:0..#p2:6", r.Selection);
    }

    [Fact]
    public void EmptyAreaIsAskedAboutAndUnselectableTextButtonsAndTheSelectionItselfAreNot()
    {
        // With drag and drop on, a press inside the selection waits to see whether it becomes a drag, and starts no selection.
        var r = new Run(drag: true) { Cancel = true };
        r.Select("p2", 0, 6);
        r.Press(350, Blank);
        Assert.Equal(1, r.Asked);
        Assert.Equal("#p2:0..#p2:6", r.Selection);

        r.Press(2, Ns);
        r.Select("p2", 0, 6);
        r.Press(2, Button);
        r.Press(10, P2);
        Assert.Equal(1, r.Asked);
    }

    [Fact]
    public void ATextFieldAsksOnlyForSelectAll()
    {
        foreach ((string id, double y) in new[] { ("in", In), ("ta", Area) })
        {
            var r = new Run { Cancel = true };
            r.Press(2, y, up: false);
            r.Drag(60, y);
            r.Release(60, y);
            r.Press(2, y);
            r.Press(2, y, count: 2);
            r.Key("ArrowRight", KeyModifiers.Shift);
            Assert.Equal(0, r.Asked);

            Node field = r.Page.Page.Document.GetElementById(id);
            string selected = r.Page.GetDocumentSelectionText();
            r.Key("a", KeyModifiers.Control);
            Assert.Equal("start " + id + ":0", r.Log[^1]);
            Assert.Equal(selected, r.Page.GetDocumentSelectionText());

            r.Cancel = false;
            r.Key("a", KeyModifiers.Control);
            Assert.Equal(r.Page.GetValue(r.Page.FocusedElement), r.Page.GetDocumentSelectionText());
            Assert.False(field.IsNull);
        }
    }

    [Fact]
    public void AnEditingHostIsAskedAfterItTookTheFocus()
    {
        var r = new Run();
        r.Press(2, Ed);
        Assert.Equal(["mousedown", "focusin", "start #ed:0"], r.Log);
    }

    [Theory]
    [InlineData(false, "#ed:0..#ed:0")]
    [InlineData(true, "#p2:0..#p2:6")]
    public void ACancelledPressInAnEditingHostFocusesItAndMovesNoSelection(bool selectedElsewhere, string expected)
    {
        var r = new Run { Cancel = true };
        if (selectedElsewhere)
        {
            r.Select("p2", 0, 6);
        }

        r.Press(60, Ed, up: false);
        r.Drag(100, Ed);
        r.Release(100, Ed);
        Assert.Equal("ed", Run.Name(r.Page.FocusedElement));
        Assert.Equal(expected, r.Selection);

        // A second click, a double click and Shift change nothing either.
        r.Press(60, Ed);
        r.Press(60, Ed, count: 2);
        r.Press(100, Ed, modifiers: KeyModifiers.Shift);
        Assert.Equal(expected, r.Selection);
    }

    [Fact]
    public void ShiftWithAKeyAsksWhenItStartsFromACaretInAnEditingHost()
    {
        var r = new Run();
        r.Press(2, Ed);
        r.Log.Clear();
        r.Key("ArrowLeft", KeyModifiers.Shift);
        Assert.Empty(r.Log);

        r.Key("ArrowRight", KeyModifiers.Shift);
        r.Key("ArrowRight", KeyModifiers.Shift);
        r.Key("ArrowLeft", KeyModifiers.Shift);
        r.Key("ArrowLeft", KeyModifiers.Shift);
        Assert.Equal(["start #ed:0"], r.Log);
        Assert.Equal("#ed:0..#ed:0", r.Selection);

        r.Cancel = true;
        r.Key("ArrowRight", KeyModifiers.Shift);
        r.Key("End", KeyModifiers.Shift);
        r.Key("ArrowRight", KeyModifiers.Shift | KeyModifiers.Control);
        Assert.Equal(4, r.Asked);
        Assert.Equal("#ed:0..#ed:0", r.Selection);

        r.Key("a", KeyModifiers.Control);
        Assert.Equal("start ed:0", r.Log[^1]);
        Assert.Equal("#ed:0..#ed:0", r.Selection);

        r.Cancel = false;
        r.Key("a", KeyModifiers.Control);
        Assert.Equal("editable text here", r.Page.GetDocumentSelectionText());
    }

    [Fact]
    public void TheNodeOfAShadowTreeIsGiven()
    {
        var r = new Run { Cancel = true };
        r.Press(2, Shadow);
        Assert.Equal("start #sp:0", r.Log[^1]);
        Assert.Equal("-", r.Selection);
    }

    [Fact]
    public void TheHandlerMayChangeTheDocument()
    {
        foreach (double y in new[] { P1, Ed })
        {
            var r = new Run();
            r.Page.BeforeSelectionStart = (_, _) =>
            {
                MutableNode body = r.Doc.DocumentElement.LastChild;
                body.InsertBefore(r.Doc.CreateElement("span"), body.FirstChild);
                return true;
            };
            r.Press(2, y);
            Assert.Equal(y == P1 ? "#p1:0..#p1:0" : "#ed:0..#ed:0", r.Selection);
        }
    }

    [Fact]
    public void ATapAsks()
    {
        var r = new Run { Cancel = true };
        foreach (PointerAction action in new[] { PointerAction.Down, PointerAction.Up })
        {
            r.Page.HandlePointer(new PointerInput
            {
                Action = action, X = 2, Y = P1, PointerType = "touch", PointerId = 2,
                Buttons = action == PointerAction.Up ? MouseButtons.None : MouseButtons.Primary,
            });
        }

        Assert.Equal(1, r.Asked);
        Assert.Equal("-", r.Selection);
    }

    [Fact]
    public void WithoutTheHookAPressInAnEditingHostPlacesTheCaretAsBefore()
    {
        var r = new Run(hook: false);
        r.Select("p2", 0, 6);
        r.Press(2, Ed);
        Assert.Equal("#ed:0..#ed:0", r.Selection);
    }
}
