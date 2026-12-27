using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSSOM View "run the scroll steps": what is scrolled while the pending events run waits for the next run.</summary>
public class DeferredScrollDrainTests
{
    [Fact]
    public void AScrollFromAListenerWaitsForTheNextDrain()
    {
        InteractivePage page = InteractivePage.Create(
            "<!DOCTYPE html><div id=s style='width:100px;height:100px;overflow:hidden'><div style='height:1000px'></div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 200 });
        Node s = page.Page.Document.GetElementById("s");
        page.DeferScrollEvents = true;
        var seen = new List<string>();
        page.Events.AddEventListener(s, "scrollend", _ =>
        {
            seen.Add("end");
            if (seen.Count == 1)
            {
                page.ScrollElementTo(s, 0, 20);
            }
        });
        page.ScrollElementTo(s, 0, 10);

        page.DispatchPendingScrollEvents();
        Assert.Single(seen);
        Assert.Equal(2, page.PendingScrollEventCount);

        page.DispatchPendingScrollEvents();
        Assert.Equal(2, seen.Count);
        Assert.Equal(0, page.PendingScrollEventCount);
    }

    [Fact]
    public void AScrollFromAScrollListenerKeepsItsOwnScrollend()
    {
        InteractivePage page = InteractivePage.Create(
            "<!DOCTYPE html><div id=s style='width:100px;height:100px;overflow:hidden'><div style='height:1000px'></div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 200 });
        Node s = page.Page.Document.GetElementById("s");
        page.DeferScrollEvents = true;
        var seen = new List<string>();
        page.Events.AddEventListener(s, "scroll", _ =>
        {
            seen.Add("scroll");
            if (seen.Count == 1)
            {
                page.ScrollElementTo(s, 0, 20);
            }
        });
        page.Events.AddEventListener(s, "scrollend", _ => seen.Add("end"));
        page.ScrollElementTo(s, 0, 10);

        page.DispatchPendingScrollEvents();
        page.DispatchPendingScrollEvents();
        Assert.Equal("scroll end scroll end", string.Join(' ', seen));
    }
}
