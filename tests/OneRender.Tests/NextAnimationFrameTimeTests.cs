using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// <see cref="InteractivePage.NextAnimationFrameTime"/> asks for frames only while an animation can show, and a page that left frames out is
/// the same as one that drew them all.
/// </summary>
public class NextAnimationFrameTimeTests
{
    private const string Keys = "@keyframes move{to{transform:translateX(50px)}}@keyframes spin{to{transform:rotate(360deg)}}"
        + "@keyframes slide{from{background-position:0 0}to{background-position:100px 0}}@keyframes fade{from{opacity:.2}}"
        + "@keyframes paint{to{background-color:#00f}}@keyframes wide{to{width:90px}}@keyframes far{to{transform:translateY(-4000px)}}";

    private const string Box = "width:50px;height:50px;background:red;";

    private static InteractivePage Create(string body) => InteractivePage.Create(
        "<!DOCTYPE html><style>body{margin:0}" + Keys + "</style>" + body,
        new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });

    private static InteractivePage Run(string body)
    {
        InteractivePage p = Create(body);
        p.Advance(0);
        p.Advance(100);
        return p;
    }

    private static bool Now(InteractivePage p) => p.NextAnimationFrameTime <= p.AnimationTime;

    [Theory]
    [InlineData("visibility:hidden;animation:move 1s linear infinite", "")]
    [InlineData("opacity:0;animation:move 1s linear infinite", "")]
    [InlineData("margin-top:3000px;animation:spin 1s linear infinite", "")]
    [InlineData("margin-top:3000px;animation:move 1s linear infinite", "")]
    [InlineData("animation:slide 1s infinite;background:none", "")]
    [InlineData("width:0;height:0;animation:spin 1s infinite", "")]
    [InlineData("animation:paint 1s infinite", "height:0;overflow:hidden")]
    [InlineData("animation:move 1s infinite", "opacity:0")]
    [InlineData("animation:move 1s infinite", "display:none")]
    [InlineData("animation:move 1s infinite", "visibility:hidden")]
    [InlineData("margin-left:900px;animation:paint 1s infinite", "")]
    public void AnAnimationNobodyCanSeeWaitsForItsNextRepeat(string style, string parent)
    {
        InteractivePage p = Run($"<div style='{parent}'><div style='{Box}{style}'></div></div>");
        double next = p.NextAnimationFrameTime;
        Assert.True(next > p.AnimationTime, $"asked for a frame at {next}");
        Assert.True(double.IsPositiveInfinity(next) || next is > 999 and < 1101, $"next {next}");
    }

    [Theory]
    [InlineData("animation:move 1s linear infinite")]
    [InlineData("animation:slide 1s infinite;background-image:linear-gradient(red,blue)")]
    [InlineData("visibility:hidden;animation:wide 1s infinite")]
    [InlineData("opacity:0;animation:fade 1s infinite")]
    [InlineData("margin-top:3000px;animation:far 1s infinite")]
    [InlineData("margin-top:320px;animation:spin 1s infinite;width:300px")]
    [InlineData("margin-top:3000px;animation:move 1s cubic-bezier(0,-9,1,9) infinite")]
    [InlineData("width:0;height:0;box-shadow:0 0 0 9px red;animation:spin 1s infinite")]
    public void AnAnimationThatMayShowAsksForEveryFrame(string style)
    {
        InteractivePage p = Run($"<div style='{Box}{style}'></div>");
        Assert.True(Now(p), $"next {p.NextAnimationFrameTime}");
    }

    [Theory]
    [InlineData("<div style='visibility:hidden;animation:move 1s infinite'><p style='visibility:visible'>seen</p></div>")]
    [InlineData("<div style='width:0;height:0;animation:move 1s infinite'><div style='position:absolute;width:9px;height:9px;background:red'></div></div>")]
    [InlineData("<div style='margin-top:900px;animation:paint 1s infinite'><div style='position:fixed;top:0;width:9px;height:9px'>x</div></div>")]
    [InlineData("<div style='display:contents;animation:paint 1s infinite'><p>x</p></div><style>p{background:inherit}</style>")]
    public void WhatShowsOutsideTheBoxCounts(string body)
    {
        InteractivePage p = Run(body);
        Assert.True(Now(p), $"next {p.NextAnimationFrameTime}");
    }

    [Fact]
    public void ShowingOrScrollingToTheBoxAsksForFramesAgain()
    {
        InteractivePage p = Run($"<div id=w style='visibility:hidden'><div style='{Box}animation:move 1s infinite'></div></div>"
            + $"<div id=low style='{Box}margin-top:2000px;animation:spin 1s infinite'></div>");
        Assert.False(Now(p));
        p.ScrollViewportTo(0, 1900);
        Assert.True(Now(p));
        p.ScrollViewportTo(0, 0);
        Assert.False(Now(p));
        p.SetAttribute(p.Page.Document.GetElementById("w"), "style", "");

        Assert.True(Now(p));
        p.Advance(200);
        Assert.True(Now(p));
    }

    [Fact]
    public void TheEndOfADelayAndOfAScriptAnimationCountAsTimes()
    {
        InteractivePage p = Run($"<div style='{Box}animation:move 1s 5s'></div>");
        Assert.InRange(p.NextAnimationFrameTime, 5000, 5101);
        p.Advance(p.NextAnimationFrameTime);
        Assert.True(Now(p));

        InteractivePage q = Run($"<div id=a style='{Box}visibility:hidden'></div>");
        PageAnimation a = q.Animate(q.Page.Document.GetElementById("a"), [new AnimationKeyframe().Set("transform", "none"), new AnimationKeyframe().Set("transform", "translateX(9px)")], new AnimationTiming { Duration = 3000 });
        Assert.True(Now(q));
        q.Advance(200);
        Assert.InRange(q.NextAnimationFrameTime, 3000, 3300);
        a.Pause();
        Assert.True(Now(q));
        q.Advance(300);
        Assert.True(double.IsPositiveInfinity(q.NextAnimationFrameTime), $"next {q.NextAnimationFrameTime}");
        a.Play();
        Assert.True(Now(q));
    }

    [Fact]
    public void APageThatLeftFramesOutIsTheSameAsOneThatDrewThemAll()
    {
        const string Body = "<div id=a style='visibility:hidden;width:50px;height:50px;animation:move .7s 3'></div>"
            + "<div id=b style='margin-top:900px;width:50px;height:50px;background:red;animation:spin 1s 0.3s 2 alternate, paint 1.5s forwards'></div>"
            + "<div id=c style='display:none;animation:move 1s 2'></div>"
            + "<div id=d style='opacity:0;transition:transform .4s 2s'>x</div>";
        (InteractivePage all, StringBuilder allSeen) = Logged(Body);
        (InteractivePage some, StringBuilder someSeen) = Logged(Body);
        foreach (InteractivePage p in new[] { all, some })
        {
            p.Advance(0);
            p.SetAttribute(p.Page.Document.GetElementById("d"), "style", "opacity:0;transition:transform .4s 2s;transform:translateX(9px)");
        }

        all.Advance(16);
        some.Advance(16);
        double time = 16;
        int frames = 0;
        while (time < 5000)
        {
            double next = some.NextAnimationFrameTime;
            double to = next <= some.AnimationTime ? time + 16 : Math.Min(next, 5000);
            while (time + 16 < to)
            {
                time += 16;
                all.Advance(time);
            }

            time = to;
            all.Advance(time);
            some.Advance(time);
            frames++;
            Assert.Equal(allSeen.ToString(), someSeen.ToString());
            Assert.Equal(State(all), State(some));
        }

        Assert.True(frames < 30, $"{frames} frames");
        Assert.Contains("animationend", allSeen.ToString(), StringComparison.Ordinal);
        Assert.Contains("transitionend", allSeen.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AskingAllocatesNothing()
    {
        InteractivePage p = Run($"<div style='{Box}visibility:hidden;animation:move 1s infinite'></div>"
            + $"<div style='{Box}margin-top:2000px;animation:spin 1s infinite'></div><div style='{Box}margin-top:2000px;animation:paint 1s infinite'></div>");
        double sum = p.NextAnimationFrameTime;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            sum += p.NextAnimationFrameTime;
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(sum > 0);
    }

    private static (InteractivePage Page, StringBuilder Seen) Logged(string body)
    {
        InteractivePage p = Create(body);
        var seen = new StringBuilder();
        foreach (string type in new[] { "animationstart", "animationend", "transitionrun", "transitionstart", "transitionend" })
        {
            p.Events.AddEventListener(p.DocumentTarget, type, e => seen.Append(e.Type).Append(' ')
                .Append(e is AnimationEvent a ? a.AnimationName + " " + a.ElapsedTime : ((TransitionEvent)e).PropertyName + " " + ((TransitionEvent)e).ElapsedTime).Append('\n'));
        }

        return (p, seen);
    }

    private static string State(InteractivePage p)
    {
        var text = new StringBuilder();
        foreach (string id in new[] { "a", "b", "c", "d" })
        {
            Node n = p.Page.Document.GetElementById(id);
            var styled = p.Page.Styled.FindBySource(n.Index);
            text.Append(p.Layout.GetBoundingClientRect(n)).Append(' ').Append(p.Layout.GetResolvedValue(styled, "transform")).Append(' ')
                .Append(p.Layout.GetResolvedValue(styled, "background-color")).Append('\n');
        }

        return text.ToString();
    }
}
