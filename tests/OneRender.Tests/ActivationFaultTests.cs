using OneRender.Interaction;
using Xunit;
using KeyModifiers = OneRender.Interaction.KeyModifiers;
using MouseEvent = OneRender.Interaction.MouseEvent;

namespace OneRender.Tests;

/// <summary>Clicks that keys make: who is clicked, what the click carries and what it runs.</summary>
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
}
