using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// <see cref="InteractivePage.NextAnimationFrameTime"/> asks for frames only while an animation can show, and a page that left frames out is
/// the same as one that drew them all.
/// </summary>
[Collection("AllocationCounts")]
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
        double sum = 0;
        Allocation.AssertZero(() => sum += p.NextAnimationFrameTime, "asking", warmup: 100, iterations: 1000);
        Assert.True(sum > 0);

        // Nor do the frames a host still draws.
        double time = 100;
        for (int i = 0; i < 3000; i++)
        {
            p.Advance(time += 16);
        }

        long version = p.VisualVersion;
        Allocation.AssertZero(
            () =>
            {
                p.Advance(time += 16);
                sum += p.VisualVersion;
            },
            "a frame of animations nobody can see", iterations: 600);
        Assert.Equal(version, p.VisualVersion);
    }

    [Theory]
    [InlineData("animation:slide 1s infinite;background:none")]
    [InlineData("visibility:hidden;animation:move 1s infinite")]
    [InlineData("opacity:0;animation:move 1s infinite")]
    [InlineData("margin-top:3000px;animation:spin 1s infinite")]
    [InlineData("margin-top:-900px;animation:paint 1s infinite")]
    public void TheVisualVersionStaysWhileNothingShows(string style)
    {
        InteractivePage p = Run($"<div style='{Box}{style}'></div><p>text</p>");
        p.Advance(120);
        long version = p.VisualVersion;
        for (int i = 1; i <= 200; i++)
        {
            p.Advance(120 + (i * 16));
            Assert.Equal(version, p.VisualVersion);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void APictureRepaintedByTheNumberEqualsAFullPaint(int seed)
    {
        var rng = new Random(seed);
        InteractivePage p = Run("<div id=w><div id=a style='width:50px;height:50px;background:red;animation:move .7s infinite'></div>"
            + "<div id=b style='width:50px;height:50px;background:red;animation:paint 1s infinite alternate'></div>"
            + "<div id=c style='margin-top:600px;width:40px;height:40px;background:green;animation:spin 1s infinite'></div>"
            + "<div id=d style='margin-top:20px;width:40px;height:40px;background:green;animation:fade 1s 3'></div></div><p style='height:900px'>tall</p>");
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        double time = 100;
        long painted = -1;
        int kept = 0;
        string[] ids = ["w", "a", "b", "c", "d"];
        for (int step = 0; step < 300; step++)
        {
            Node element = p.Page.Document.GetElementById(ids[rng.Next(ids.Length)]);
            switch (rng.Next(12))
            {
                case 0:
                    p.ScrollViewportTo(0, rng.Next(2) == 0 ? 0 : rng.Next(800));
                    break;
                case 1:
                    p.SetAttribute(element, "class", rng.Next(2) == 0 ? "x" : "");
                    break;
                case 2:
                    string extra = new[] { "", "visibility:hidden", "opacity:0", "margin-left:900px" }[rng.Next(4)];
                    p.SetAttribute(p.Page.Document.GetElementById("w"), "style", extra);
                    break;
                default:
                    time += rng.Next(1, 90);
                    break;
            }

            p.Advance(time);
            kept += p.VisualVersion == painted ? 1 : 0;
            if (p.VisualVersion != painted)
            {
                p.Repaint(painter, list, in options);
                painted = p.VisualVersion;
            }

            // What is shown is compared, which is all that lies in the viewport.
            Assert.True(Shown(list.Current) == Shown(Full(p, in options)), $"seed {seed}, step {step}");
        }

        Assert.True(kept > 20, $"only {kept} steps without a repaint");
    }

    private static DisplayList Full(InteractivePage p, in PaintOptions options)
    {
        var list = new RetainedDisplayList();
        new Painter().Paint(p.Page.Fragments, list, in options);
        return list.Current;
    }

    private static string Shown(DisplayList list)
    {
        var image = DisplayListRasterizer.Render(list, 400, 300, new RasterOptions());
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image.Pixels));
    }

    [Theory]
    [InlineData("animation:paint 1s linear infinite", "", false)]
    [InlineData("animation:fade 1s linear infinite", "", false)]
    [InlineData("animation:move 1s linear infinite", "", true)]
    [InlineData("animation:wide 1s linear infinite", "", true)]
    [InlineData("animation:paint 1s linear infinite", "animation:wide 1s linear infinite", true)]
    [InlineData("animation:paint 1s linear infinite", "animation:move 1s linear infinite", true)]
    public void AFrameThatOnlyRepaintsMovesNoBox(string first, string second, bool moves)
    {
        InteractivePage p = Run($"<div style='{Box}{first}'></div><div style='{Box}{second}'></div>");
        InputOutcome outcome = p.Advance(300);
        Assert.True(outcome.HasFlag(InputOutcome.Animated));
        Assert.Equal(moves, p.LastAdvanceMovedBoxes);
        p.Advance(300);
        Assert.False(p.LastAdvanceMovedBoxes);
    }

    [Fact]
    public void AnEditLaidOutByAdvanceAndATransitionThatEndsMoveBoxes()
    {
        InteractivePage p = Run($"<div id=a style='{Box}transition:transform .1s'></div>");
        Node a = p.Page.Document.GetElementById("a");
        p.SetAttribute(a, "style", Box + "transition:transform .1s;transform:translateX(9px)");
        p.Advance(150);
        p.Advance(900);
        Assert.True(p.LastAdvanceMovedBoxes);
        p.Advance(950);
        Assert.False(p.LastAdvanceMovedBoxes);
    }

    [Theory]
    [InlineData("margin-top:3000px;animation:spin 1s linear infinite")]
    [InlineData("margin-top:400px;animation:spin 1s linear infinite")]
    [InlineData("margin-top:400px;animation:move 1s linear infinite")]
    [InlineData("margin-top:400px;animation:paint 1s linear infinite")]
    [InlineData("margin-top:400px;animation:fade 1s linear infinite")]
    [InlineData("margin-top:400px;box-shadow:0 0 2px red;animation:glow 1s linear infinite")]
    public void BelowTheViewportLeavesNoDamageAndIsRightWhenScrolledTo(string style)
    {
        InteractivePage p = Run($"<style>@keyframes glow{{to{{box-shadow:0 0 8px blue}}}}</style><div style='{Box}{style}'></div><p style='height:4000px'>x</p>");
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        p.Repaint(painter, list, in options);
        double time = 100;
        p.Advance(time += 16);
        p.Repaint(painter, list, in options);
        list.ClearDamage();
        long version = p.VisualVersion;
        for (int i = 0; i < 40; i++)
        {
            InputOutcome outcome = p.Advance(time += 16);
            if ((outcome & InputOutcome.Relaid) != 0)
            {
                p.Repaint(painter, list, in options);
            }
            else if ((outcome & InputOutcome.Animated) != 0)
            {
                p.PatchAnimations(painter, list);
            }

            Assert.Equal(version, p.VisualVersion);
            Assert.True(list.Damage.IsEmpty, $"damage at frame {i}: {(list.Damage.IsEmpty ? default : list.Damage[0])}");
        }

        p.ScrollViewportTo(0, style.Contains("3000", StringComparison.Ordinal) ? 2900 : 300);
        p.Repaint(painter, list, in options);
        Assert.Equal(Shown(Full(p, in options)), Shown(list.Current));
        p.Advance(time += 16);
        p.Repaint(painter, list, in options);
        Assert.Equal(Shown(Full(p, in options)), Shown(list.Current));
    }

    // Effects that do not change at every frame must not take turns at moving the number after something else did.
    [Fact]
    public void AfterAnotherChangeUnseenAnimationsAreQuietAtOnce()
    {
        InteractivePage p = Run($"<p id=t>a</p><div style='{Box}margin-top:900px;animation:paint 1s steps(3) infinite'></div>"
            + $"<div style='{Box}animation:paint 1.3s steps(5) infinite;visibility:hidden'></div>");
        double time = 100;
        for (int round = 0; round < 3; round++)
        {
            p.SetAttribute(p.Page.Document.GetElementById("t"), "style", round % 2 == 0 ? "color:red" : "");
            p.Advance(time += 16);
            long version = p.VisualVersion;
            for (int i = 0; i < 300; i++)
            {
                p.Advance(time += 16);
                Assert.Equal(version, p.VisualVersion);
            }
        }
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
