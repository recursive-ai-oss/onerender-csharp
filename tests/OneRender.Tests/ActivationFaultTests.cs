using OneRender.Interaction;
using OneRender.Image;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using KeyModifiers = OneRender.Interaction.KeyModifiers;
using MouseEvent = OneRender.Interaction.MouseEvent;

namespace OneRender.Tests;

/// <summary>Clicks that keys, buttons and labels make: who is clicked, what the click carries and what it runs.</summary>
public class ActivationFaultTests
{
    private static void Press(InteractivePage p, string key, KeyModifiers modifiers)
    {
        p.HandleKey(Ix.Key(key, true, modifiers));
        p.HandleKey(Ix.Key(key, false, modifiers));
    }

    [Theory]
    [InlineData("a", KeyModifiers.Control)]
    [InlineData("a", KeyModifiers.Shift)]
    [InlineData("a", KeyModifiers.Meta)]
    [InlineData("a", KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData("b", KeyModifiers.Control)]
    [InlineData("b", KeyModifiers.Shift)]
    public void EnterClicksALinkOrButtonWithTheModifiersHeld(string id, KeyModifiers modifiers)
    {
        InteractivePage p = Ix.Page("<a id=a href=#x>link</a><button id=b>b</button>");
        var clicks = new List<KeyModifiers>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, id)), "click", e => clicks.Add(((MouseEvent)e).Modifiers));
        p.Focus(Ix.Id(p, id));
        Press(p, "Enter", modifiers);
        Assert.Equal([modifiers], clicks);
    }

    [Theory]
    [InlineData(KeyModifiers.Control)]
    [InlineData(KeyModifiers.Alt)]
    [InlineData(KeyModifiers.Meta)]
    public void SpaceClicksAButtonAndEnterSubmitsFromAFieldWithAKeyHeld(KeyModifiers modifiers)
    {
        InteractivePage p = Ix.Page("<form id=f><input id=i><button id=b>b</button></form>");
        var clicks = new List<KeyModifiers>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "b")), "click", e => { clicks.Add(((MouseEvent)e).Modifiers); e.PreventDefault(); });
        p.Focus(Ix.Id(p, "b"));
        Press(p, " ", modifiers);
        p.Focus(Ix.Id(p, "i"));
        Press(p, "Enter", modifiers);
        Assert.Equal([modifiers, modifiers], clicks);
    }

    [Theory]
    [InlineData("<button id=b commandfor=d command=show-modal>b</button>")]
    [InlineData("<button id=b commandfor=d>b</button>")]
    [InlineData("<button id=b command=show-modal>b</button>")]
    public void AButtonWithACommandAndNoTypeNeitherSubmitsNorRunsInAForm(string button)
    {
        InteractivePage p = Ix.Page("<form id=f>" + button + "<input id=i name=q></form><dialog id=d>d</dialog>");
        int submits = 0;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "f")), "submit", e => { submits++; e.PreventDefault(); });
        p.Click(Ix.Id(p, "b"), 0);
        p.Focus(Ix.Id(p, "i"));
        var clicks = 0;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "b")), "click", _ => clicks++);
        Press(p, "Enter", KeyModifiers.None);

        // The form has no submit button, so Enter in its one field submits the form itself; the button is not pressed.
        Assert.Equal(1, submits);
        Assert.Equal(0, clicks);
        Assert.False(p.IsModalElement(Ix.Id(p, "d")));
    }

    [Theory]
    [InlineData("<button id=b>b</button>", "popovertarget", "d", true)]
    [InlineData("<button id=b>b</button>", "commandfor command", "d toggle-popover", true)]
    [InlineData("<input id=b type=text>", "type popovertarget", "button d", true)]
    [InlineData("<button id=b popovertarget=d>b</button>", "disabled", "x", false)]
    [InlineData("<button id=b popovertarget=d>b</button>", "popovertargetaction", "hide", false)]
    public void AnInvokerIsReadAsAClickListenerLeftIt(string button, string names, string values, bool opens)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html>" + button + "<div id=d popover>d</div>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        MutableNode b = md.Root.QuerySelector("#b")!;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "b")), "click", _ =>
        {
            string[] n = names.Split(' '), v = values.Split(' ');
            for (int i = 0; i < n.Length; i++)
            {
                b.SetAttribute(n[i], v[i]);
            }
        });
        p.Click(Ix.Id(p, "b"), 0);
        Assert.Equal(opens, p.IsPopoverShowing(Ix.Id(p, "d")));
    }

    [Fact]
    public void ImplicitSubmissionPassesOverACommandButton()
    {
        InteractivePage p = Ix.Page("<form id=f><input id=i><button id=c commandfor=d command=show-modal>c</button><button id=s>s</button></form><dialog id=d>d</dialog>");
        var clicked = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "f")), "click", e => clicked.Add(Ix.IdOf(e.Target.Node)));
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "f")), "submit", e => e.PreventDefault());
        p.Focus(Ix.Id(p, "i"));
        Press(p, "Enter", KeyModifiers.None);
        Assert.Equal(["s"], clicked);
    }

    [Theory]
    [InlineData("<a id=t href=#x>link</a>", 1)]
    [InlineData("<button type=button id=t>b</button>", 3)]
    [InlineData("<input type=button id=t value=b>", 3)]
    [InlineData("<details><summary id=t>s</summary>x</details>", 3)]
    public void AHeldEnterFollowsALinkOnceAndClicksAButtonEveryTime(string html, int expected)
    {
        InteractivePage p = Ix.Page(html);
        int clicks = 0;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "t")), "click", e => { clicks++; e.PreventDefault(); });
        p.Focus(Ix.Id(p, "t"));
        p.HandleKey(Ix.Key("Enter"));
        p.HandleKey(Ix.Key("Enter") with { Repeat = true });
        p.HandleKey(Ix.Key("Enter") with { Repeat = true });
        p.HandleKey(Ix.Key("Enter", false));
        Assert.Equal(expected, clicks);
    }

    [Theory]
    [InlineData("<form id=f><a href=#x><button type=button id=b>b</button></a></form>", "type", "submit", 1)]
    [InlineData("<form id=f><button type=button id=b>b</button></form>", "type", "submit", 1)]
    [InlineData("<form id=f><button type=button id=b command=--x>b</button></form>", "type", "", 0)]
    [InlineData("<form id=f><input required><button type=button id=b>b</button></form>", "type", "submit", 0)]
    public void TheButtonAClickListenerChangedIsTheOneThatIsActivated(string html, string attribute, string value, int expected)
    {
        InteractivePage p = LivePage(html);
        int submits = 0;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "b")), "click", _ => p.MutableNodeOf(Ix.Id(p, "b")).SetAttribute(attribute, value));
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "f")), "submit", e => { submits++; e.PreventDefault(); });
        var at = p.Layout.GetBoundingClientRect(Ix.Id(p, "b"));
        p.HandlePointer(Ix.Down(at.X + 2, at.Y + 2));
        p.HandlePointer(Ix.Up(at.X + 2, at.Y + 2, 10));
        Assert.Equal(expected, submits);
    }

    [Theory]
    [InlineData("form", "novalidate")]
    [InlineData("b", "formnovalidate")]
    public void AClickListenerCanTurnValidationOffForTheSubmissionThatFollows(string id, string attribute)
    {
        InteractivePage p = LivePage("<form id=form><input required><button id=b>b</button></form>");
        int submits = 0;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "b")), "click", _ => p.MutableNodeOf(Ix.Id(p, id)).SetAttribute(attribute, ""));
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "form")), "submit", e => { submits++; e.PreventDefault(); });
        p.Click(Ix.Id(p, "b"), 0);
        Assert.Equal(1, submits);
    }

    private static InteractivePage LivePage(string html) => InteractivePage.Create(
        MutableDocument.Parse(Ix.Head + html),
        new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });

    private sealed class Follow : ActivationBehavior
    {
        public int Count { get; private set; }

        public override void Activate(MutableNode element, RecursiveAI.OneHtml.Events.DomEvent e) => Count++;
    }

    [Theory]
    [InlineData("<input id=c>")]
    [InlineData("<button type=button id=c>b</button>")]
    public void ClickingALabelsTextLeavesTheControlsActivationAlone(string control)
    {
        InteractivePage p = InteractivePage.Create(
            MutableDocument.Parse(Ix.Head + "<a id=a href=#x><label><span id=s>text</span>" + control + "</label></a>"),
            new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        var own = new Follow();
        NodeEvents.SetActivationBehavior(p.MutableNodeOf(Ix.Id(p, "c")), own);
        var at = p.Layout.GetBoundingClientRect(Ix.Id(p, "s"));
        p.HandlePointer(Ix.Down(at.X + 2, at.Y + 2));
        p.HandlePointer(Ix.Up(at.X + 2, at.Y + 2, 10));
        int afterLabel = own.Count;
        p.Click(Ix.Id(p, "c"), 20);
        Assert.Equal(afterLabel + 1, own.Count);
    }
}
