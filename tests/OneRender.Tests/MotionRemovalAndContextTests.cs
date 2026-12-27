using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Removing an element cancels what runs on it, events wait for a frame, and keyframes follow the values they are computed from.</summary>
public class MotionRemovalAndContextTests
{
    private const string Sheet =
        "<style>@keyframes t{from{margin-left:0}to{margin-left:100px}}#a{width:10px;transition:margin-left 10s}#a.go{margin-left:100px}.n{animation:t 100s}"
        + "@keyframes c{from{column-count:inherit}to{column-count:6}}#k{animation:c 20s -5s linear paused}</style>";

    private static InteractivePage Make(out MutableDocument doc)
    {
        InteractivePage p = InteractivePage.Create(
            MutableDocument.Parse("<!DOCTYPE html>" + Sheet + "<body><div id=w><div id=a></div></div><div id=p><div id=k></div></div>"),
            new HtmlPageOptions(FontProviders.CreateDefault()));
        doc = p.MutableDocument!;
        return p;
    }

    [Theory]
    [InlineData("go", "transitionrun,transitionstart", "transitioncancel")]
    [InlineData("n", "animationstart", "animationcancel")]
    public void RemovingAnElementCancelsItsMotion(string cls, string before, string cancel)
    {
        InteractivePage p = Make(out MutableDocument doc);
        MutableNode a = doc.GetElementById("a");
        List<string> log = [];
        foreach (string type in new[] { "transitionrun", "transitionstart", "transitioncancel", "animationstart", "animationcancel" })
        {
            p.Events.AddEventListener(EventTarget.Of(p.Page.Document.GetElementById("a")), type, e => log.Add(e.Type));
        }

        p.Advance(0);
        a.SetAttribute("class", cls);
        p.Advance(10);
        p.Advance(1000);
        Assert.Equal(before, string.Join(',', log));
        log.Clear();

        a.Remove();
        p.GetResolvedValue(doc.GetElementById("w"), "width");
        Assert.Empty(log);
        p.Advance(1100);
        Assert.Equal(cancel, string.Join(',', log));
    }

    [Fact]
    public void AnEventOfARemovedElementOutlivesLaterFlushes()
    {
        InteractivePage p = Make(out MutableDocument doc);
        MutableNode a = doc.GetElementById("a");
        List<string> log = [];
        p.Events.AddEventListener(EventTarget.Of(p.Page.Document.GetElementById("a")), "animationcancel", e => log.Add(e.Type));
        p.Advance(0);
        a.SetAttribute("class", "n");
        p.Advance(10);
        a.Remove();
        p.GetResolvedValue(doc.GetElementById("w"), "width");
        for (int i = 0; i < 3; i++)
        {
            doc.GetElementById("w").AppendChild(doc.CreateElement("span"));
            p.GetResolvedValue(doc.GetElementById("w"), "width");
        }

        Assert.True(p.IsAnimating);
        p.Advance(100);
        Assert.Equal(["animationcancel"], log);
    }

    [Fact]
    public void AnInheritKeyframeFollowsTheParent()
    {
        InteractivePage p = Make(out MutableDocument doc);
        MutableNode parent = doc.GetElementById("p"), k = doc.GetElementById("k");
        parent.SetAttribute("style", "column-count:2");
        p.Advance(0);
        Assert.Equal("3", p.GetResolvedValue(k, "column-count"));

        parent.SetAttribute("style", "column-count:10");
        Assert.Equal("9", p.GetResolvedValue(k, "column-count"));
    }
}
