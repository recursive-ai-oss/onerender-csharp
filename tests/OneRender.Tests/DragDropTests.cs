using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>HTML §6.11 drag and drop driven by pointer input: event order, the drag data store, drop targets, default drops into text.</summary>
public class DragDropTests
{
    private const string Doc =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}div,a,p{box-sizing:border-box}" +
        "#src{width:100px;height:40px}#dst{width:200px;height:40px}#ed{width:300px;height:30px}#f{width:200px;margin:0}</style></head>" +
        "<body><div id=src draggable=true>drag</div><div id=dst>drop here</div><div id=ed contenteditable=true>abc def</div>" +
        "<input id=f value='hello world'><a id=lnk href='/page'>link</a><img id=im alt=x width=10 height=10 src='data:,'>" +
        "<div id=plain>not draggable</div></body></html>";

    private static readonly InteractionOptions On = new() { DragAndDrop = true };

    private static (MutableDocument Doc, InteractivePage Page) Make(string html = Doc)
    {
        MutableDocument md = MutableDocument.Parse(html);
        return (md, InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden }, On));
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

    private static readonly string[] DragTypes = ["dragstart", "drag", "dragenter", "dragover", "dragleave", "drop", "dragend", "pointercancel", "click"];

    private static void Log(InteractivePage p, List<string> log, Node n, string label)
    {
        foreach (string t in DragTypes)
        {
            p.Events.AddEventListener(EventTarget.Of(n), t, e => log.Add(t + "@" + label), new EventListenerOptions());
        }
    }

    // A drop target says so by canceling dragenter and dragover (HTML §6.11.5).
    private static void Accept(InteractivePage p, Node n)
    {
        Enter(p, n);
        p.Events.AddEventListener(EventTarget.Of(n), "dragover", e => e.PreventDefault(), new EventListenerOptions());
    }

    private static void Enter(InteractivePage p, Node n) =>
        p.Events.AddEventListener(EventTarget.Of(n), "dragenter", e => e.PreventDefault(), new EventListenerOptions());

    private static InputOutcome Drag(InteractivePage p, double x0, double y0, double x1, double y1, KeyModifiers m = KeyModifiers.None, bool release = true)
    {
        p.HandlePointer(Ix.Down(x0, y0, 0));
        p.HandlePointer(Ix.Move(x0 + 6, y0 + 1, 10, MouseButtons.Primary) with { Modifiers = m });
        p.HandlePointer(Ix.Move(x1, y1, 20, MouseButtons.Primary) with { Modifiers = m });
        return release ? p.HandlePointer(Ix.Up(x1, y1, 30) with { Modifiers = m }) : InputOutcome.None;
    }

    [Fact]
    public void AcceptedDropRunsTheEventsInSpecOrder()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        Log(p, log, p.NodeOf(Find(md, "src")), "src");
        Log(p, log, p.NodeOf(Find(md, "dst")), "dst");
        Accept(p, p.NodeOf(Find(md, "dst")));
        Drag(p, 20, 10, 50, 60);
        // pointercancel follows the dragstart. The first iteration enters the element under the pointer (the source, which does not take drops, so
        // the body does); the second enters #dst, which cancels dragenter and is the target from then on.
        Assert.Equal(
            ["dragstart@src", "pointercancel@src", "drag@src", "dragenter@src", "drag@src", "dragenter@dst", "dragover@dst", "drop@dst", "dragend@src"],
            log);
        Assert.False(p.IsDragging);
    }

    [Fact]
    public void DataTransferModesFollowTheDragDataStore()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node src = p.NodeOf(Find(md, "src")), dst = p.NodeOf(Find(md, "dst"));
        var seen = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(src), "dragstart", e =>
        {
            DataTransfer dt = ((DragEvent)e).DataTransfer!;
            dt.SetData("Text", "payload");
            dt.SetData("application/x-thing", "{}");
            dt.EffectAllowed = "copyMove";
            seen.Add("start:" + dt.GetData("text/plain") + ":" + dt.DropEffect);
        }, new EventListenerOptions());
        DataTransfer? kept = null;
        Enter(p, dst);
        p.Events.AddEventListener(EventTarget.Of(dst), "dragover", e =>
        {
            DragEvent de = (DragEvent)e;
            DataTransfer dt = de.DataTransfer!;
            kept = dt;
            dt.SetData("text/plain", "changed");
            dt.EffectAllowed = "all";
            seen.Add("over:" + dt.GetData("text") + "|" + string.Join(",", dt.Types) + "|" + dt.EffectAllowed + "|" + dt.DropEffect);
            e.PreventDefault();
        }, new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(dst), "drop", e =>
        {
            DataTransfer dt = ((DragEvent)e).DataTransfer!;
            dt.SetData("text/plain", "late");
            seen.Add("drop:" + dt.GetData("text/plain") + "|" + dt.GetData("application/x-thing") + "|" + dt.DropEffect + "|" + dt.EffectAllowed);
            e.PreventDefault();
        }, new EventListenerOptions());
        string? endEffect = null;
        p.Events.AddEventListener(EventTarget.Of(src), "dragend", e => endEffect = ((DragEvent)e).DataTransfer!.DropEffect, new EventListenerOptions());
        Drag(p, 20, 10, 50, 60);
        Assert.Equal("start:payload:none", seen[0]);
        // Protected mode: types are listed, data is hidden, nothing is added, effectAllowed cannot change.
        Assert.Equal("over:|text/plain,application/x-thing|copyMove|copy", seen[1]);
        // Read-only mode: data is readable, not writable.
        Assert.Equal("drop:payload|{}|copy|copyMove", seen[^1]);
        Assert.Equal("copy", endEffect);
        // After the event the object is detached.
        Assert.Equal(string.Empty, kept!.GetData("text/plain"));
        Assert.Empty(kept.Types);
        Assert.Equal("none", kept.EffectAllowed);
    }

    [Fact]
    public void DropEffectNotAllowedByEffectAllowedCancelsTheDrop()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node src = p.NodeOf(Find(md, "src")), dst = p.NodeOf(Find(md, "dst"));
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(src), "dragstart", e => ((DragEvent)e).DataTransfer!.EffectAllowed = "copy", new EventListenerOptions());
        Enter(p, dst);
        p.Events.AddEventListener(EventTarget.Of(dst), "dragover", e =>
        {
            ((DragEvent)e).DataTransfer!.DropEffect = "move";
            e.PreventDefault();
        }, new EventListenerOptions());
        Log(p, log, dst, "dst");
        string? endEffect = null;
        p.Events.AddEventListener(EventTarget.Of(src), "dragend", e => endEffect = ((DragEvent)e).DataTransfer!.DropEffect, new EventListenerOptions());
        Drag(p, 20, 10, 50, 60);
        Assert.DoesNotContain("drop@dst", log);
        Assert.Contains("dragleave@dst", log);
        Assert.Equal("none", endEffect);
    }

    [Fact]
    public void ADragoverNobodyCancelsFallsBackToTheBodyAndDropsNothing()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        var bodyLog = new List<string>();
        Node dst = p.NodeOf(Find(md, "dst"));
        Log(p, log, dst, "dst");
        foreach (string t in DragTypes)
        {
            Node body = p.NodeOf(Find(md, "src")).Parent;
            p.Events.AddEventListener(EventTarget.Of(body), t, e => bodyLog.Add(e.Type + "@" + (e.Target.Node.GetAttribute("id") ?? "body")), new EventListenerOptions());
        }

        Drag(p, 20, 10, 50, 60);
        // dragenter was not canceled at #dst, so the body takes over: dragenter again at the body, then dragover there.
        Assert.Contains("dragenter@dst", log);
        Assert.Contains("dragenter@body", bodyLog);
        Assert.Contains("dragover@body", bodyLog);
        Assert.DoesNotContain("drop@dst", log);
        Assert.DoesNotContain("drop@body", bodyLog);
        Assert.Contains("dragend@src", bodyLog);
    }

    [Fact]
    public void CancelingDragstartKeepsTheDragFromStarting()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node src = p.NodeOf(Find(md, "src"));
        var log = new List<string>();
        Log(p, log, src, "src");
        p.Events.AddEventListener(EventTarget.Of(src), "dragstart", e => e.PreventDefault(), new EventListenerOptions());
        Drag(p, 20, 10, 50, 60);
        Assert.Equal(["dragstart@src"], log.Where(s => s.StartsWith("drag", StringComparison.Ordinal)).ToList());
        Assert.False(p.IsDragging);
    }

    [Fact]
    public void ACanceledDragEventEndsTheDragWithoutADrop()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node src = p.NodeOf(Find(md, "src")), dst = p.NodeOf(Find(md, "dst"));
        Accept(p, dst);
        var log = new List<string>();
        Log(p, log, src, "src");
        Log(p, log, dst, "dst");
        p.Events.AddEventListener(EventTarget.Of(src), "drag", e => e.PreventDefault(), new EventListenerOptions());
        Drag(p, 20, 10, 50, 60);
        Assert.False(p.IsDragging);
        Assert.Contains("dragend@src", log);
        Assert.DoesNotContain("drop@dst", log);
    }

    [Fact]
    public void EscapeCancelsARunningDrag()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node src = p.NodeOf(Find(md, "src")), dst = p.NodeOf(Find(md, "dst"));
        Accept(p, dst);
        var log = new List<string>();
        Log(p, log, src, "src");
        Log(p, log, dst, "dst");
        string? effect = null;
        p.Events.AddEventListener(EventTarget.Of(src), "dragend", e => effect = ((DragEvent)e).DataTransfer!.DropEffect, new EventListenerOptions());
        Drag(p, 20, 10, 50, 60, release: false);
        Assert.True(p.IsDragging);
        Assert.Equal("copy", p.DragOperation);
        p.HandleKey(Ix.Key("a"));
        Assert.True(p.IsDragging);
        p.HandleKey(Ix.Key("Escape"));
        Assert.False(p.IsDragging);
        Assert.Equal("none", effect);
        Assert.Equal(["dragleave@dst", "dragend@src"], log.TakeLast(2).ToArray());
        Assert.DoesNotContain("drop@dst", log);
        Assert.Equal("none", p.DragOperation);
    }

    [Fact]
    public void ReleasingOutsideTheViewportOrOnNothingDropsNothing()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        Node src = p.NodeOf(Find(md, "src"));
        Log(p, log, src, "src");
        Drag(p, 20, 10, 20, 900);
        Assert.Contains("dragend@src", log);
        Assert.DoesNotContain("drop", string.Join(",", log));
    }

    [Fact]
    public void OnlyDraggableThingsStartADragAndDefaultsAreLinksAndImages()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        foreach (string id in new[] { "plain", "lnk", "im" })
        {
            Node n = p.NodeOf(Find(md, id));
            p.Events.AddEventListener(EventTarget.Of(n), "dragstart", e => log.Add(id + ":" + ((DragEvent)e).DataTransfer!.GetData("URL") + ":" + string.Join(",", ((DragEvent)e).DataTransfer!.Types)), new EventListenerOptions());
        }

        Rect(p, md, "plain", out double px, out double py);
        Drag(p, px + 5, py + 5, px + 40, py + 5);
        Assert.Empty(log);
        Rect(p, md, "lnk", out double lx, out double ly);
        Drag(p, lx + 3, ly + 3, lx + 3, ly + 70);
        Assert.Equal(["lnk:/page:text/uri-list,text/plain"], log);
        log.Clear();
        Rect(p, md, "im", out double ix, out double iy);
        Drag(p, ix + 3, iy + 3, ix + 3, iy + 70);
        Assert.Single(log);
        Assert.StartsWith("im:data:,", log[0], StringComparison.Ordinal);
    }

    [Fact]
    public void DraggableFalseOnAnImageTurnsItOff()
    {
        (MutableDocument md, InteractivePage p) = Make("<!DOCTYPE html><html><body style='margin:0'><img id=a draggable=false width=50 height=50 src='data:,'></body></html>");
        bool started = false;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md, "a"))), "dragstart", e => started = true, new EventListenerOptions());
        Drag(p, 10, 10, 60, 10);
        Assert.False(started);
    }

    private static void Rect(InteractivePage p, MutableDocument md, string id, out double x, out double y)
    {
        OneRender.Layout.Rect r = p.GetBoundingClientRect(Find(md, id));
        x = r.X;
        y = r.Y;
    }

    [Fact]
    public void DroppingTextIntoATextFieldInsertsItWithInputEvents()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node src = p.NodeOf(Find(md, "src")), field = p.NodeOf(Find(md, "f"));
        p.Events.AddEventListener(EventTarget.Of(src), "dragstart", e => ((DragEvent)e).DataTransfer!.SetData("text/plain", "XY"), new EventListenerOptions());
        var log = new List<string>();
        foreach (string t in new[] { "beforeinput", "input" })
        {
            p.Events.AddEventListener(EventTarget.Of(field), t, e => log.Add(t + ":" + ((InputEvent)e).InputType + ":" + ((InputEvent)e).Data), new EventListenerOptions());
        }

        Rect(p, md, "f", out double fx, out double fy);
        Drag(p, 20, 10, fx + 190, fy + 8);
        Assert.Equal("hello worldXY", p.GetValue(field));
        Assert.Equal(["beforeinput:insertFromDrop:XY", "input:insertFromDrop:XY"], log);
        Assert.Same(field.Document, p.Page.Document);
    }

    [Fact]
    public void PreventingDropKeepsTheDefaultInsertionAway()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node src = p.NodeOf(Find(md, "src")), field = p.NodeOf(Find(md, "f"));
        p.Events.AddEventListener(EventTarget.Of(src), "dragstart", e => ((DragEvent)e).DataTransfer!.SetData("text/plain", "XY"), new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(field), "drop", e => e.PreventDefault(), new EventListenerOptions());
        Rect(p, md, "f", out double fx, out double fy);
        Drag(p, 20, 10, fx + 190, fy + 8);
        Assert.Equal("hello world", p.GetValue(field));
    }

    [Fact]
    public void CancelingBeforeinputOfADropLeavesTheFieldAlone()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node src = p.NodeOf(Find(md, "src")), field = p.NodeOf(Find(md, "f"));
        p.Events.AddEventListener(EventTarget.Of(src), "dragstart", e => ((DragEvent)e).DataTransfer!.SetData("text/plain", "XY"), new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(field), "beforeinput", e => e.PreventDefault(), new EventListenerOptions());
        Rect(p, md, "f", out double fx, out double fy);
        Drag(p, 20, 10, fx + 190, fy + 8);
        Assert.Equal("hello world", p.GetValue(field));
    }

    [Fact]
    public void DroppingTextIntoAnEditingHostInsertsItAtThePointerWithTargetRanges()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode ed = Find(md, "ed");
        Node src = p.NodeOf(Find(md, "src"));
        p.Events.AddEventListener(EventTarget.Of(src), "dragstart", e => ((DragEvent)e).DataTransfer!.SetData("text/plain", "ONE\nTWO"), new EventListenerOptions());
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e =>
        {
            var ie = (InputEvent)e;
            log.Add(ie.InputType + ":" + ie.GetTargetRanges().Count);
        }, new EventListenerOptions());
        Rect(p, md, "ed", out double ex, out double ey);
        Drag(p, 20, 10, ex + 280, ey + 8);
        Assert.Equal(["insertFromDrop:1"], log);
        Assert.Contains("abc defONE", ed.TextContent);
        Assert.Contains("TWO", ed.TextContent);
    }

    [Fact]
    public void MovingSelectedTextInAFieldInsertsThenDeletes()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node field = p.NodeOf(Find(md, "f"));
        p.Focus(field, FocusReason.Script);
        p.SetSelection(field, 0, 5);
        var log = new List<string>();
        foreach (string t in new[] { "beforeinput", "input" })
        {
            p.Events.AddEventListener(EventTarget.Of(field), t, e => log.Add(t + ":" + ((InputEvent)e).InputType), new EventListenerOptions());
        }

        var drag = new List<string>();
        Log(p, drag, field, "f");
        Rect(p, md, "f", out double fx, out double fy);
        Drag(p, fx + 15, fy + 8, fx + 190, fy + 8);
        Assert.Equal(" worldhello", p.GetValue(field));
        Assert.Equal(["beforeinput:insertFromDrop", "input:insertFromDrop", "beforeinput:deleteByDrag", "input:deleteByDrag"], log);
        // dragend comes before the deletion of the source (the default action of dragend).
        Assert.Contains("dragend@f", drag);
    }

    [Fact]
    public void ControlDragCopiesInsteadOfMoving()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node field = p.NodeOf(Find(md, "f"));
        p.Focus(field, FocusReason.Script);
        p.SetSelection(field, 0, 5);
        Rect(p, md, "f", out double fx, out double fy);
        Drag(p, fx + 15, fy + 8, fx + 190, fy + 8, KeyModifiers.Control);
        Assert.Equal("hello worldhello", p.GetValue(field));
    }

    [Fact]
    public void DroppingASelectionOnItselfChangesNothing()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node field = p.NodeOf(Find(md, "f"));
        p.Focus(field, FocusReason.Script);
        p.SetSelection(field, 0, 8);
        Rect(p, md, "f", out double fx, out double fy);
        Drag(p, fx + 15, fy + 8, fx + 30, fy + 8);
        Assert.Equal("hello world", p.GetValue(field));
    }

    [Fact]
    public void PressingOnTheSelectionWithoutDraggingPlacesTheCaret()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node field = p.NodeOf(Find(md, "f"));
        p.Focus(field, FocusReason.Script);
        p.SetSelection(field, 0, 8);
        Rect(p, md, "f", out double fx, out double fy);
        p.HandlePointer(Ix.Down(fx + 15, fy + 8, 0));
        p.GetSelection(field, out int s, out int e);
        Assert.Equal((0, 8), (s, e));
        p.HandlePointer(Ix.Up(fx + 15, fy + 8, 10));
        p.GetSelection(field, out s, out e);
        Assert.Equal(s, e);
        Assert.True(s is > 0 and < 8);
    }

    [Fact]
    public void MovingASelectionInAnEditingHostMovesTheText()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode ed = Find(md, "ed");
        p.Focus(ed, FocusReason.Script);
        Assert.True(p.SetBaseAndExtent(p.NodeOf(ed.FirstChild), 0, p.NodeOf(ed.FirstChild), 3));
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e => log.Add(((InputEvent)e).InputType), new EventListenerOptions());
        string? selected = null;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "dragstart", e => selected = ((DragEvent)e).DataTransfer!.GetData("text/plain"), new EventListenerOptions());
        Rect(p, md, "ed", out double ex, out double ey);
        Drag(p, ex + 12, ey + 8, ex + 280, ey + 8);
        Assert.Equal("abc", selected);
        Assert.Equal("\u00A0defabc", ed.TextContent);
        Assert.Equal(["insertFromDrop", "deleteByDrag"], log);
        p.Undo();
    }

    [Fact]
    public void DragEventsWorkOnAPageWithoutAMutableDocument()
    {
        InteractivePage p = Ix.Page("<div id=src draggable=true style='width:100px;height:40px'>a</div><div id=dst style='height:40px'>b</div>", io: On);
        Node src = Ix.Id(p, "src"), dst = Ix.Id(p, "dst");
        var log = new List<string>();
        Log(p, log, src, "src");
        Log(p, log, dst, "dst");
        Accept(p, dst);
        Drag(p, 20, 10, 50, 60);
        Assert.Contains("dragstart@src", log);
        Assert.Contains("drop@dst", log);
        Assert.Equal("dragend@src", log[^1]);
    }

    [Fact]
    public void PeriodicDragoverFollowsTheHostClock()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node dst = p.NodeOf(Find(md, "dst"));
        Accept(p, dst);
        int over = 0;
        p.Events.AddEventListener(EventTarget.Of(dst), "dragover", e => over++, new EventListenerOptions());
        Drag(p, 20, 10, 50, 60, release: false);
        int before = over;
        p.Advance(100);
        Assert.Equal(before, over);
        p.Advance(400);
        Assert.Equal(before + 1, over);
        p.HandlePointer(Ix.Up(50, 60, 500));
    }

    [Fact]
    public void DragAndDropIsOffUnlessTheHostAsksForIt()
    {
        MutableDocument md = MutableDocument.Parse(Doc);
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        var log = new List<string>();
        Log(p, log, p.NodeOf(Find(md, "src")), "src");
        Log(p, log, p.NodeOf(Find(md, "dst")), "dst");
        Drag(p, 20, 10, 50, 60);
        Assert.False(p.IsDragging);
        Assert.Empty(log);
    }
}
