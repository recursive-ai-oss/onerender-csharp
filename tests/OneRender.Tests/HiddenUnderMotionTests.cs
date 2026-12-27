using System.Collections.Generic;
using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Hiding an element with a transition or a CSS animation running under it cancels that and keeps the page, equal to a page built from the same document.</summary>
public class HiddenUnderMotionTests
{
    private const string Css = "body{margin:0;font:14px Liberation Sans} .t{transition:width 10s linear;width:50px;height:10px} .wide{width:200px}" +
        "@keyframes k{from{color:lime}to{color:blue}} .a{animation:k 10s linear} .gone{display:none}";

    private const string Body = "<div id=o class=a><div id=h><span class=a>x <b>y</b></span><div id=t class=t>z</div></div>after</div><p>end</p>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 500 };

    // A page built afresh starts its animations at its first frame: both pages are taken past the end of them.
    private static void Ended(InteractivePage p)
    {
        p.Advance(100_000);
        p.Advance(200_000);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HidingCancelsWhatRunsUnder(bool bySheet)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html lang=en><head><style>" + Css + "</style></head><body>" + Body + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        p.Advance(100);
        md.GetElementById("t").SetAttribute("class", "t wide");
        p.Flush();
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "t")), "transitioncancel", e => log.Add(e.Type));
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "h")), "animationcancel", e => log.Add(e.Type));
        p.Advance(2000);
        HtmlPage page = p.Page;

        if (bySheet)
        {
            MutableNode style = md.CreateElement("style");
            style.AppendChild(md.CreateTextNode("#h{display:none}"));
            md.Root.QuerySelector("head").AppendChild(style);
        }
        else
        {
            md.GetElementById("h").SetAttribute("class", "gone");
        }

        p.Flush();
        Assert.True(ReferenceEquals(page, p.Page), p.LastMutationRebuildReason);
        p.Advance(30_000);
        Assert.Equal(["animationcancel", "transitioncancel"], log.Order(System.StringComparer.Ordinal));
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "hidden", Options(), Ended);
        if (!bySheet)
        {
            md.GetElementById("h").RemoveAttribute("class");
            p.Flush();
            p.Advance(60_000);
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "shown", Options(), Ended);
        }
    }

    [Theory]
    [InlineData("#h{animation:k 10s linear}")]
    [InlineData("@keyframes s{from,to{display:block}} #h{animation:s 10s}")]
    [InlineData("#h{animation:k 10s linear;display:none!important}")]
    public void HidingAnElementThatIsItselfAnimatedIsAsAFreshPage(string rules)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html lang=en><head><style>" + Css + rules + "</style></head><body>" + Body + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        p.Advance(100);
        md.GetElementById("h").SetAttribute("class", "gone");
        p.Flush();
        p.Advance(30_000);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, rules, Options(), Ended);
    }
}
