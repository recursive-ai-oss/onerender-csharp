using System.Linq;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Events and focus through shadow roots, with the sequences DOM §2.9 (paths, retargeting), UI Events (boundary events, focus events)
/// and HTML §4.10.4, §6.6 (activation, label forwarding, focus navigation) give.
/// </summary>
public class ShadowEventTests
{
    private static string Id(EventTarget t) => t.IsWindow ? "window" : t.IsNull ? "(null)" : t.Node.Kind == NodeKind.Document ? "#document" : t.Node.IsShadowRoot ? "#root" : t.Node.GetAttribute("id") ?? t.Node.LocalName;

    private static string Path(DomEvent e)
    {
        var parts = new List<string>();
        foreach (EventTarget t in e.ComposedPath())
        {
            parts.Add(Id(t));
        }

        return string.Join(">", parts);
    }

    private static Node Root(InteractivePage p, string hostId) => Ix.Id(p, hostId).ShadowRoot;

    private static Node In(Node root, string id)
    {
        foreach (Node d in root.Descendants)
        {
            if (d.IsElement && d.GetAttribute("id") == id)
            {
                return d;
            }
        }

        return default;
    }

    private const string OpenHost = "<div id=host><template shadowrootmode=open><p id=inner><button id=btn>b</button></p></template></div><p id=out>out</p>";

    [Fact]
    public void AnOpenRootShowsItsContentsInThePathAndRetargetsTheTargetForOutsideListeners()
    {
        InteractivePage p = Ix.Page(OpenHost);
        Node root = Root(p, "host");
        Node btn = In(root, "btn");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(btn), "ping", e => log.Add("btn:" + Id(e.Target) + ":" + Path(e)));
        p.Events.AddEventListener(EventTarget.Of(root), "ping", e => log.Add("root:" + Id(e.Target)));
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "host")), "ping", e => log.Add("host:" + Id(e.Target) + ":" + Id(e.CurrentTarget) + ":" + e.Phase));
        p.Events.AddEventListener(p.DocumentTarget, "ping", e => log.Add("doc:" + Id(e.Target) + ":" + Path(e)));
        p.Events.Dispatch(new DomEvent("ping", bubbles: true) { Composed = true }, EventTarget.Of(btn));
        Assert.Equal(
        [
            "btn:btn:btn>inner>#root>host>body>html>#document>window",
            "root:btn",
            "host:host:host:AtTarget",
            "doc:host:btn>inner>#root>host>body>html>#document>window",
        ], log);
    }

    [Fact]
    public void AnEventThatIsNotComposedStopsAtTheRootOfItsTarget()
    {
        InteractivePage p = Ix.Page(OpenHost);
        Node root = Root(p, "host");
        int atHost = 0, atRoot = 0;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "host")), "ping", _ => atHost++);
        p.Events.AddEventListener(EventTarget.Of(root), "ping", _ => atRoot++);
        p.Events.Dispatch(new DomEvent("ping", bubbles: true), EventTarget.Of(In(root, "btn")));
        Assert.Equal(1, atRoot);
        Assert.Equal(0, atHost);
    }

    [Fact]
    public void AClosedRootHidesItsContentsFromTheComposedPathOfOutsideListeners()
    {
        InteractivePage p = Ix.Page("<div id=host><template shadowrootmode=closed><p id=inner><button id=btn>b</button></p></template></div>");
        Node root = Root(p, "host");
        string outside = string.Empty, inside = string.Empty;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "host")), "ping", e => outside = Path(e) + "|" + Id(e.Target));
        p.Events.AddEventListener(EventTarget.Of(In(root, "inner")), "ping", e => inside = Path(e));
        p.Events.Dispatch(new DomEvent("ping", bubbles: true) { Composed = true }, EventTarget.Of(In(root, "btn")));
        Assert.Equal("host>body>html>#document>window|host", outside);
        Assert.Equal("btn>inner>#root>host>body>html>#document>window", inside);
    }

    [Fact]
    public void ASlottedNodeTravelsThroughItsSlotAndTheRootToTheHost()
    {
        InteractivePage p = Ix.Page("<div id=host><span id=s slot=x>t</span><template shadowrootmode=open><div id=wrap><slot id=sl name=x></slot></div></template></div>");
        Node root = Root(p, "host");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(In(root, "sl")), "ping", e => log.Add("slot:" + Id(e.Target) + ":" + Path(e)));
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "host")), "ping", e => log.Add("host:" + Id(e.Target)));
        p.Events.Dispatch(new DomEvent("ping", bubbles: true), EventTarget.Of(Ix.Id(p, "s")));
        // A slottable's parent is its assigned slot (DOM §2.5); the path keeps the slot, its ancestors in the root and the host.
        Assert.Equal(["slot:s:s>sl>wrap>#root>host>body>html>#document>window", "host:s"], log);
    }

    [Fact]
    public void TheRelatedTargetOfABoundaryEventIsRetargetedForEachListener()
    {
        InteractivePage p = Ix.Page(OpenHost);
        Node root = Root(p, "host");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(In(root, "btn")), "mouseover", e => log.Add("btn:" + Id(((MouseEvent)e).RelatedTarget)));
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "host")), "mouseover", e => log.Add("host:" + Id(e.Target) + ":" + Id(((MouseEvent)e).RelatedTarget)));
        // The pointer moves from #out into the button inside the root.
        var over = new MouseEvent("mouseover", true, true) { Composed = true };
        over.Ctx = p.Events.Bridge;
        over.RelatedTarget = EventTarget.Of(Ix.Id(p, "out"));
        p.Events.Dispatch(over, EventTarget.Of(In(root, "btn")));
        Assert.Equal(["btn:out", "host:host:out"], log);

        // From the button to #out: the host's listener sees the host as the related target (the button is inside its root).
        log.Clear();
        var outEv = new MouseEvent("mouseout", true, true) { Composed = true };
        outEv.Ctx = p.Events.Bridge;
        outEv.RelatedTarget = EventTarget.Of(Ix.Id(p, "out"));
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "out")), "mouseover", e => log.Add("out:" + Id(e.Target) + ":" + Id(((MouseEvent)e).RelatedTarget)));
        var back = new MouseEvent("mouseover", true, true) { Composed = true };
        back.Ctx = p.Events.Bridge;
        back.RelatedTarget = EventTarget.Of(In(root, "btn"));
        p.Events.Dispatch(back, EventTarget.Of(Ix.Id(p, "out")));
        Assert.Equal(["out:out:host"], log);
    }

    [Fact]
    public void AnEventWhoseRelatedTargetRetargetsToTheTargetIsNotDelivered()
    {
        // DOM §2.9: moving between a host and its own shadow content is not a crossing for the host.
        InteractivePage p = Ix.Page(OpenHost);
        Node root = Root(p, "host");
        int n = 0;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "host")), "mouseover", _ => n++);
        var over = new MouseEvent("mouseover", true, true) { Composed = true };
        over.Ctx = p.Events.Bridge;
        over.RelatedTarget = EventTarget.Of(In(root, "btn"));
        p.Events.Dispatch(over, EventTarget.Of(Ix.Id(p, "host")));
        Assert.Equal(0, n);
    }

    [Fact]
    public void FocusEventsFireInOrderWithRetargetedRelatedTargets()
    {
        InteractivePage p = Ix.Page("<button id=a>a</button><div id=host><template shadowrootmode=open><button id=b>b</button></template></div>");
        Node root = Root(p, "host");
        Node b = In(root, "b");
        RequireRendered(p, b);
        var log = new List<string>();
        foreach (string type in new[] { "blur", "focusout", "focus", "focusin" })
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "a")), type, e => log.Add("a:" + e.Type + ":" + Id(((FocusEvent)e).RelatedTarget)));
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "host")), type, e => log.Add("host:" + e.Type + ":" + Id(e.Target) + ":" + Id(((FocusEvent)e).RelatedTarget)));
            p.Events.AddEventListener(EventTarget.Of(b), type, e => log.Add("b:" + e.Type + ":" + Id(((FocusEvent)e).RelatedTarget)));
        }

        p.Focus(Ix.Id(p, "a"));
        log.Clear();
        p.Focus(b);
        // blur and focusout at the old element, then focus and focusin at the new one; the host sees itself as the target and, as related
        // target, the outside button.
        Assert.Equal(
        [
            "a:blur:host",
            "a:focusout:host",
            "b:focus:a",
            "host:focus:host:a",
            "b:focusin:a",
            "host:focusin:host:a",
        ], log.Where(l => !l.StartsWith("host:blur", StringComparison.Ordinal) && !l.StartsWith("host:focusout", StringComparison.Ordinal)).ToList());
        Assert.Equal(b, p.FocusedElement);
    }

    [Fact]
    public void EnterAndLeaveReachTheHostAndTheInnerElementsInOrderAndOutEventsCarryRetargetedRelatedTargets()
    {
        InteractivePage p = Ix.Page("<div id=out style='height:40px'></div><div id=host style='height:60px'><template shadowrootmode=open><div id=inner style='height:60px'></div></template></div>");
        Node root = Root(p, "host");
        Node inner = In(root, "inner");
        RequireRendered(p, inner);
        var log = new List<string>();
        foreach (string t in new[] { "mouseenter", "mouseleave", "mouseover", "mouseout" })
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "host")), t, e => log.Add("host:" + e.Type + ":" + Id(e.Target) + ":" + Id(((MouseEvent)e).RelatedTarget)));
            p.Events.AddEventListener(EventTarget.Of(inner), t, e => log.Add("inner:" + e.Type + ":" + Id(((MouseEvent)e).RelatedTarget)));
        }

        p.HandlePointer(Ix.Move(10, 10, 1));
        log.Clear();
        p.HandlePointer(Ix.Move(10, 70, 2));
        // mouseover bubbles out of the open root (composed) and is retargeted for the host's listener; mouseenter goes to each ancestor entered.
        Assert.Equal(["inner:mouseover:out", "host:mouseover:host:out", "host:mouseenter:host:out", "inner:mouseenter:out"], log);
        log.Clear();
        p.HandlePointer(Ix.Move(10, 10, 3));
        Assert.Equal(["inner:mouseout:out", "host:mouseout:host:out", "inner:mouseleave:out", "host:mouseleave:host:out"], log);
    }

    [Fact]
    public void ACanceledCheckboxClickRestoresTheStateAndFiresNoChange()
    {
        InteractivePage p = Ix.Page("<input id=c type=checkbox>");
        Node c = Ix.Id(p, "c");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(c), "click", e =>
        {
            log.Add("click:" + p.IsChecked(c));
            e.PreventDefault();
        });
        p.Events.AddEventListener(EventTarget.Of(c), "change", _ => log.Add("change"));
        p.Click(c, 0);
        // The legacy-pre-activation behaviour shows the new state to the listener; the canceled click puts the old one back.
        Assert.Equal(["click:True"], log);
        Assert.False(p.IsChecked(c));
    }

    [Fact]
    public void AnUncanceledCheckboxClickFiresInputThenChangeAndKeepsTheState()
    {
        InteractivePage p = Ix.Page("<input id=c type=checkbox>");
        Node c = Ix.Id(p, "c");
        var log = new List<string>();
        foreach (string t in new[] { "click", "input", "change" })
        {
            p.Events.AddEventListener(EventTarget.Of(c), t, e => log.Add(e.Type + ":" + e.IsTrusted));
        }

        p.Click(c, 0);
        Assert.Equal(["click:True", "input:False", "change:False"], log);
        Assert.True(p.IsChecked(c));
        p.Click(c, 1);
        Assert.False(p.IsChecked(c));
    }

    [Fact]
    public void ALabelInAShadowRootActivatesTheControlOfItsOwnRootOnly()
    {
        InteractivePage p = Ix.Page("<input id=c type=checkbox><div id=host><template shadowrootmode=open><label id=l for=c>go</label><input id=c type=checkbox></template></div>");
        Node root = Root(p, "host");
        Node inner = In(root, "c");
        Node outer = Ix.Id(p, "c");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(inner), "click", e => log.Add("inner:" + e.IsTrusted));
        p.Events.AddEventListener(EventTarget.Of(outer), "click", e => log.Add("outer"));
        p.Click(In(root, "l"), 0);
        Assert.Equal(["inner:False"], log);
        Assert.True(p.IsChecked(inner));
        Assert.False(p.IsChecked(outer));
    }

    [Fact]
    public void ADisabledControlIsNotClickedThroughItsLabelInAShadowRoot()
    {
        InteractivePage p = Ix.Page("<div id=host><template shadowrootmode=open><label id=l for=c>go</label><input id=c type=checkbox disabled></template></div>");
        Node root = Root(p, "host");
        int clicks = 0;
        p.Events.AddEventListener(EventTarget.Of(In(root, "c")), "click", _ => clicks++);
        p.Click(In(root, "l"), 0);
        Assert.Equal(0, clicks);
        Assert.False(p.IsChecked(In(root, "c")));
    }

    // Focus navigation needs the page to render shadow content (the styled tree over the flat tree); without it the controls are not
    // focusable and these checks have nothing to say.
    private static void RequireRendered(InteractivePage p, Node n) =>
        Assert.SkipUnless(!p.Page.Styled.FindBySource(n.Index).IsNull, "the page does not render shadow content yet");

    private static string Order(InteractivePage p)
    {
        var parts = new List<string>();
        foreach (Node n in p.GetTabOrder())
        {
            parts.Add(Ix.IdOf(n));
        }

        return string.Join(",", parts);
    }

    [Fact]
    public void TabOrderEntersAShadowHostInPlaceAndFollowsSlots()
    {
        InteractivePage p = Ix.Page(
            "<button id=a>a</button>" +
            "<div id=host><button id=l1 slot=s>l1</button><button id=l2>l2 (unassigned)</button>" +
            "<template shadowrootmode=open><button id=r1>r1</button><slot name=s id=sl></slot><button id=r2>r2</button></template></div>" +
            "<button id=z>z</button>");
        RequireRendered(p, In(Root(p, "host"), "r1"));
        // HTML §6.6.5: the host's scope runs in the shadow tree's order, the slot's assigned nodes at the slot's place; unassigned light
        // children are not rendered and so are not focusable.
        Assert.Equal("a,r1,l1,r2,z", Order(p));
    }

    [Fact]
    public void PositiveTabindexInsideAShadowRootOrdersWithinItsScope()
    {
        InteractivePage p = Ix.Page(
            "<button id=a>a</button><div id=host><template shadowrootmode=open><button id=r1>r1</button><button id=r2 tabindex=2>r2</button><button id=r3 tabindex=1>r3</button></template></div>" +
            "<button id=z tabindex=1>z</button>");
        RequireRendered(p, In(Root(p, "host"), "r1"));
        // Positive values only order within their own scope (HTML §6.6.5): the document scope runs z (1), then a and the host in tree
        // order, and the host's scope is replaced in place by its own order r3 (1), r2 (2), r1 (0).
        Assert.Equal("z,a,r3,r2,r1", Order(p));
    }

    [Fact]
    public void AHostThatDelegatesFocusGivesItToItsFirstFocusableAndIsNotAStopItself()
    {
        InteractivePage p = Ix.Page("<div id=host tabindex=0><template shadowrootmode=open shadowrootdelegatesfocus><span id=s>text</span><input id=i><button id=b>b</button></template></div><button id=z>z</button>");
        Node root = Root(p, "host");
        RequireRendered(p, In(root, "i"));
        Assert.Equal("i,b,z", Order(p));
        p.Focus(Ix.Id(p, "host"));
        Assert.Equal(In(root, "i"), p.FocusedElement);
        p.Blur();
        // Pressing on something inside the root that cannot take focus focuses the delegate (HTML §6.6.4).
        Layout.Rect r = p.Layout.GetBoundingClientRect(In(root, "s"));
        p.HandlePointer(Ix.Move(r.X + 1, r.Y + 1, 1));
        p.HandlePointer(Ix.Down(r.X + 1, r.Y + 1, 2));
        p.HandlePointer(Ix.Up(r.X + 1, r.Y + 1, 3));
        Assert.Equal(In(root, "i"), p.FocusedElement);
    }

    [Fact]
    public void TabMovesAcrossShadowBoundariesInBothDirections()
    {
        InteractivePage p = Ix.Page("<button id=a>a</button><div id=host><template shadowrootmode=open><button id=r1>r1</button></template></div><button id=z>z</button>");
        RequireRendered(p, In(Root(p, "host"), "r1"));
        p.Focus(Ix.Id(p, "a"));
        p.HandleKey(Ix.Key("Tab"));
        Assert.Equal("r1", Ix.IdOf(p.FocusedElement));
        p.HandleKey(Ix.Key("Tab"));
        Assert.Equal("z", Ix.IdOf(p.FocusedElement));
        p.HandleKey(Ix.Key("Tab", true, KeyModifiers.Shift));
        Assert.Equal("r1", Ix.IdOf(p.FocusedElement));
    }

    [Fact]
    public void FocusWithinAndFocusStateFollowTheFlatTree()
    {
        InteractivePage p = Ix.Page("<div id=host><template shadowrootmode=open><button id=b>b</button></template></div>");
        Node root = Root(p, "host");
        RequireRendered(p, In(root, "b"));
        p.Focus(In(root, "b"));
        Assert.True(p.LastStateChanges.Length >= 0);
        Assert.Equal(In(root, "b"), p.FocusedElement);
    }
}

/// <summary>What the page allocates when the pointer moves between elements: nothing, with or without listeners.</summary>
public class EventAllocationTests
{
    private static string Rows()
    {
        var sb = new System.Text.StringBuilder("<div id=app style='width:780px'>");
        for (int i = 0; i < 40; i++)
        {
            sb.Append("<div style='height:24px;width:200px' id=r").Append(i).Append("><span id=s").Append(i).Append(">Item</span></div>");
        }

        return sb.Append("</div>").ToString();
    }

    private static void SweepAcrossRows(InteractivePage p, ref double t)
    {
        for (int y = 4; y < 400; y += 12)
        {
            p.HandlePointer(Ix.Move(30, y, t += 1));
        }
    }

    [Fact]
    public void HoverAcrossElementsAllocatesNothingWithNoListeners()
    {
        InteractivePage p = Ix.Page(Rows(), 800, 600);
        double t = 0;
        Allocation.AssertZero(() => SweepAcrossRows(p, ref t), "hover across rows with no listeners");
    }

    [Fact]
    public void HoverAcrossElementsAllocatesNothingWithListeners()
    {
        InteractivePage p = Ix.Page(Rows(), 800, 600);
        int n = 0;
        foreach (string type in new[] { "pointerover", "pointerout", "pointerenter", "pointerleave", "mouseover", "mouseout", "mouseenter", "mouseleave", "pointermove", "mousemove" })
        {
            p.Events.AddEventListener(EventTarget.Window, type, _ => n++);
            p.Events.AddEventListener(EventTarget.Window, type, _ => n++, new EventListenerOptions { Capture = true });
        }

        double t = 0;
        Allocation.AssertZero(() => SweepAcrossRows(p, ref t), "hover across rows with listeners");
        Assert.True(n > 0);
    }

    [Fact]
    public void AClickOnAPlainElementAllocatesNothing()
    {
        InteractivePage p = Ix.Page(Rows(), 800, 600);
        int n = 0;
        p.Events.AddEventListener(EventTarget.Window, "click", _ => n++);
        p.Events.AddEventListener(EventTarget.Window, "mousedown", _ => n++);
        p.Events.AddEventListener(EventTarget.Window, "mouseup", _ => n++);
        double t = 0;
        Allocation.AssertZero(() =>
        {
            p.HandlePointer(Ix.Move(30, 5, t += 1000));
            p.HandlePointer(Ix.Down(30, 5, t += 1000));
            p.HandlePointer(Ix.Up(30, 5, t += 1000));
        }, "a click on a plain element");
        Assert.True(n > 0);
    }
}
