using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// A listener may take away the node the default action goes on to use; the input that dispatched the event still finishes.
public class ActivationRemovedTargetTests
{
    private const string Body =
        "<form><button id=submit>s</button><button id=plain type=button>p</button><input type=reset id=reset>" +
        "<input type=checkbox id=check><input type=radio name=r id=radio><label id=label for=other>l</label><input type=checkbox id=other>" +
        "<label id=wrap><input type=checkbox id=wrapped><span id=caption>w</span></label><label id=dangling for=nothing>d</label>" +
        "<details><summary id=summary>s</summary>x</details><a id=link href=#t>a</a><input id=text value=v><select id=select><option>1</option></select>" +
        "<input type=file id=file><input type=color id=color><div id=focusable tabindex=0>f</div><button id=invoker popovertarget=pop type=button>i</button>" +
        "<div popover id=pop>pop</div></form>";

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        string[] ids = ["submit", "plain", "reset", "check", "radio", "label", "caption", "dangling", "summary", "link", "text", "select", "file", "color", "focusable", "invoker"];
        string[] types = ["pointerdown", "mousedown", "focus", "pointerup", "mouseup", "click", "input", "change", "keydown", "keyup"];
        foreach (string id in ids)
        {
            foreach (string type in types)
            {
                data.Add(id, type);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AListenerThatRemovesTheTargetDoesNotBreakTheInput(string id, string type)
    {
        InteractivePage p = Page();
        Node node = Ix.Id(p, id);
        MutableNode target = p.MutableNodeOf(node);
        p.Events.AddEventListener(EventTarget.Of(node), type, _ => target.Remove());
        p.Click(node, 0);

        // The same with a real pointer press, which also moves focus.
        InteractivePage m = Page();
        Node pressed = Ix.Id(m, id);
        var box = m.GetBoundingClientRect(m.MutableNodeOf(pressed));
        MutableNode taken = m.MutableNodeOf(pressed);
        m.Events.AddEventListener(EventTarget.Of(pressed), type, _ => taken.Remove());
        m.HandlePointer(Ix.Down(box.X + 2, box.Y + 2));
        m.HandlePointer(Ix.Up(box.X + 2, box.Y + 2, 10));

        InteractivePage k = Page();
        Node other = Ix.Id(k, id);
        MutableNode gone = k.MutableNodeOf(other);
        k.Events.AddEventListener(EventTarget.Of(other), type, _ => gone.Remove());
        k.Focus(other);
        foreach (string key in new[] { "Enter", " " })
        {
            k.HandleKey(Ix.Key(key));
            k.HandleKey(Ix.Key(key, down: false));
        }
    }

    private static InteractivePage Page() => InteractivePage.Create(
        MutableDocument.Parse(Ix.Head + Body + "</body></html>"),
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 600 });

    [Theory]
    [InlineData("a", false)]
    [InlineData("nothing", false)]
    [InlineData("a", true)]
    public void TheControlALabelNamesAfterItsListenersIsFocusedAndClicked(string named, bool pressed)
    {
        InteractivePage p = InteractivePage.Create(
            MutableDocument.Parse(Ix.Head + "<label id=l for=" + named + ">l</label><input type=checkbox id=a><input type=checkbox id=b></body></html>"),
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        Node label = Ix.Id(p, "l");
        Node b = Ix.Id(p, "b");
        MutableNode renamed = p.MutableNodeOf(label);
        p.Events.AddEventListener(EventTarget.Of(label), "click", _ => renamed.SetAttribute("for", "b"));

        if (pressed)
        {
            // With a page selection, which the press places and the focusing then shows.
            p.PointerSelectsText = true;
            var at = p.Layout.GetBoundingClientRect(label);
            p.HandlePointer(Ix.Down(at.X + 2, at.Y + 2));
            p.HandlePointer(Ix.Up(at.X + 2, at.Y + 2, 10));
        }
        else
        {
            p.Click(label, 0);
        }

        Assert.Equal("b", Ix.IdOf(p.FocusedElement));
        Assert.True(p.IsChecked(Ix.Id(p, "b")));
        Assert.False(p.IsChecked(Ix.Id(p, "a")));
    }

    [Fact]
    public void ALabelThatNamesNoControlTakesAClick()
    {
        InteractivePage p = Page();
        int clicks = 0;
        Node label = Ix.Id(p, "dangling");
        p.Events.AddEventListener(EventTarget.Of(label), "click", _ => clicks++);
        p.Click(label, 0);
        p.Click(label, 1000);
        Assert.Equal(2, clicks);
    }
}
