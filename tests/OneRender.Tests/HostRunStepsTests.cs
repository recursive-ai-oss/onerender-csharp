using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>The activation behaviour and events a host may run itself.</summary>
public class HostRunStepsTests
{
    [Fact]
    public void AHostCanRunInvokersAndSelectEventsItself()
    {
        InteractivePage p = Ix.Page("<button id=b popovertarget=m>open</button><div id=m popover>menu</div><input id=t value=hello>", 400, 300, "");
        p.HostRunsInvokers = true;
        Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "b"));
        p.HandlePointer(Ix.Down(r.X + 2, r.Y + 2, 1));
        p.HandlePointer(Ix.Up(r.X + 2, r.Y + 2, 2));
        Assert.False(p.IsPopoverShowing(Ix.Id(p, "m")));

        int selects = 0;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "t")), "select", _ => selects++);
        p.SetSelection(Ix.Id(p, "t"), 0, 3, fireSelectEvent: false);
        Assert.Equal(0, selects);
        p.SetSelection(Ix.Id(p, "t"), 0, 4);
        Assert.Equal(1, selects);
    }
}
