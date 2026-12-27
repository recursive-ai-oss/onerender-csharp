using System.Globalization;
using System.Text;
using OneRender.Interaction;
using OneRender.Image;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Whether an animated element can be seen is kept between questions. Every kept answer is compared with one worked out afresh, over pages
/// whose ancestors scroll, clip, move and animate, under edits, scrolling, time, resizing and script animations.
/// </summary>
[Collection("AllocationCounts")]
public class KeptSightTests
{
    private static readonly string[] Outer =
    [
        "overflow:auto;height:90px", "overflow:hidden;width:120px;height:40px", "overflow:clip;overflow-clip-margin:12px;height:30px", "position:relative",
        "transform:translate(25px,-8px)", "transform:translateY(400px)", "transform:rotate(17deg) scale(1.2)", "animation:shift 3s infinite alternate",
        "animation:shift 2s infinite;overflow:hidden;height:50px", "position:sticky;top:5px", "position:fixed;right:10px;top:40px", "position:absolute;left:-200px",
        "clip-path:inset(5px)", "margin-top:500px", "visibility:hidden", "opacity:0", "display:none", "height:20px", "", "",
    ];

    private static readonly string[] Leaf =
    [
        "animation:move 1s infinite", "animation:paint 1s infinite", "animation:fade 1s infinite", "animation:spin 2s infinite", "animation:up 4s infinite alternate",
        "animation:move 1s infinite;margin-left:450px", "animation:paint 1s infinite;margin-top:350px", "animation:move 1s infinite;position:fixed;top:310px",
        "animation:paint 1s infinite;position:sticky;bottom:0", "animation:move 1s infinite;visibility:hidden", "animation:move 1s infinite;opacity:0",
        "animation:up 3s 2;margin-top:320px", "animation:move 1s paused infinite", "transition:transform 1s,background-color 1s", "",
    ];

    private const string Sheet = "<style id=sheet>body{margin:0}@keyframes move{to{transform:translateX(60px)}}@keyframes paint{to{background-color:#00f}}"
        + "@keyframes fade{from{opacity:.2}}@keyframes spin{to{transform:rotate(360deg)}}@keyframes up{to{transform:translateY(-500px)}}"
        + "@keyframes shift{to{transform:translate(150px,-300px)}}div{min-width:20px;min-height:12px}</style>";

    private static string Box(Random rng, ref int id, int depth)
    {
        var sb = new StringBuilder();
        bool leaf = depth >= 3 || rng.Next(3) == 0;
        sb.Append("<div id=e").Append(id++).Append(" style='background:red;").Append(leaf ? Leaf[rng.Next(Leaf.Length)] : Outer[rng.Next(Outer.Length)]).Append("'>");
        if (rng.Next(12) == 0)
        {
            sb.Append("<iframe srcdoc=\"<style>@keyframes m{to{transform:translateY(90px)}}</style><div style='height:40px;animation:m 1s infinite'>f</div>\" style='width:90px;height:50px'></iframe>");
        }

        if (!leaf)
        {
            for (int i = rng.Next(1, 5); i > 0; i--)
            {
                sb.Append(Box(rng, ref id, depth + 1));
            }
        }
        else if (rng.Next(3) == 0)
        {
            sb.Append("text");
        }

        return sb.Append("</div>").ToString();
    }

    private static void Ask(InteractivePage p)
    {
        _ = p.NextAnimationFrameTime;
        _ = p.VisualVersion;
        _ = p.NextAnimationFrameTime;
        if (p.Page.Styled.Frames is { } frames)
        {
            foreach (InteractivePage child in frames.LivePages.Values)
            {
                child.CheckKeptSight = true;
            }
        }
    }

    private static (int Used, int Wrong) Count(InteractivePage p)
    {
        (int used, int wrong) = (p.KeptSightUsed, p.KeptSightWrong);
        if (p.Page.Styled.Frames is { } frames)
        {
            foreach (InteractivePage child in frames.LivePages.Values)
            {
                wrong += child.KeptSightWrong;
            }
        }

        return (used, wrong);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AKeptAnswerIsTheOneWorkedOutAfresh(int group)
    {
        // A few pages a group in every run; all 100 when ONERENDER_EDIT_SEEDS is set.
        int pages = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ONERENDER_EDIT_SEEDS")) ? 12 : 100;
        int used = 0;
        for (int seed = group * 100; seed < (group * 100) + pages; seed++)
        {
            var rng = new Random(seed);
            int id = 0;
            var body = new StringBuilder(Sheet);
            for (int i = rng.Next(2, 7); i > 0; i--)
            {
                body.Append(Box(rng, ref id, 0));
            }

            MutableDocument md = MutableDocument.Parse(Ix.Head + body);
            InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
            p.CheckKeptSight = true;
            var painter = new Painter();
            var list = new RetainedDisplayList();
            var scripts = new List<PageAnimation>();
            double time = 0;
            p.Advance(time);
            Ask(p);
            for (int step = 0; step < 60; step++)
            {
                string name = "e" + rng.Next(id).ToString(CultureInfo.InvariantCulture);
                Node target = p.Page.Document.GetElementById(name);
                MutableNode edit = md.GetElementById(name);
                int op = rng.Next(16);
                if (op <= 3)
                {
                    p.Advance(time += op == 0 ? 370 : 16);
                }
                else if (op == 4 && !target.IsNull)
                {
                    p.ScrollElementTo(target, rng.Next(120), rng.Next(200));
                }
                else if (op == 5)
                {
                    p.ScrollViewportTo(rng.Next(200), rng.Next(600));
                }
                else if (op == 6 && !edit.IsNull)
                {
                    edit.SetAttribute("style", "background:green;" + (rng.Next(2) == 0 ? Leaf[rng.Next(Leaf.Length)] : Outer[rng.Next(Outer.Length)]));
                }
                else if (op == 7 && !edit.IsNull)
                {
                    edit.SetInnerHtml(rng.Next(2) == 0 ? "changed text that is somewhat longer than before" : "<div style='height:200px'></div>");
                }
                else if (op == 8 && !edit.IsNull)
                {
                    edit.Remove();
                }
                else if (op == 9)
                {
                    p.Resize(rng.Next(100, 700), rng.Next(100, 700));
                }
                else if (op == 10)
                {
                    var options = new PaintOptions(rng.Next(200, 900), rng.Next(200, 900)) { Scroll = p.Page.Scroll };
                    p.Repaint(painter, list, in options);
                }
                else if (op == 11 && !target.IsNull && scripts.Count < 8)
                {
                    AnimationKeyframe[] frames = [new AnimationKeyframe().Set("transform", "translateY(" + rng.Next(-600, 600).ToString(CultureInfo.InvariantCulture) + "px)")];
                    scripts.Add(p.Animate(target, frames, new AnimationTiming { Duration = 2000, Iterations = double.PositiveInfinity }));
                }
                else if (op == 12 && scripts.Count > 0)
                {
                    PageAnimation a = scripts[rng.Next(scripts.Count)];
                    switch (rng.Next(5))
                    {
                        case 0:
                            a.SetKeyframes([new AnimationKeyframe().Set("transform", "translateX(" + rng.Next(-600, 600).ToString(CultureInfo.InvariantCulture) + "px)")]);
                            break;
                        case 1:
                            a.SetKeyframes([new AnimationKeyframe().Set("background-color", "#0f0"), new AnimationKeyframe().Set("background-color", "#00f")]);
                            break;
                        case 2:
                            a.SetTiming(new AnimationTiming { Duration = 1000, Iterations = 3, Easing = rng.Next(2) == 0 ? "linear" : "cubic-bezier(0,-9,1,9)" });
                            break;
                        case 3:
                            a.CurrentTime = rng.Next(3000);
                            break;
                        default:
                            a.Cancel();
                            break;
                    }
                }
                else if (op == 13)
                {
                    // The keyframes a running animation names change under it.
                    md.GetElementById("sheet").SetInnerHtml("body{margin:0}@keyframes move{to{transform:translateY(" + rng.Next(-600, 600).ToString(CultureInfo.InvariantCulture)
                        + "px)}}@keyframes paint{to{background-color:#00f}}@keyframes up{to{width:90px}}div{min-width:20px;min-height:12px}");
                }

                // Questions with nothing changed in between, and straight after a change before it is applied.
                Ask(p);
                if (rng.Next(3) == 0)
                {
                    _ = p.ElementFromPoint(1, 1);
                    Ask(p);
                }

                (_, int wrong) = Count(p);
                Assert.True(wrong == 0, $"seed {seed} step {step} op {op}: {wrong} kept answers differ");
            }

            used += p.KeptSightUsed;
        }

        Assert.True(used > pages * 20, $"only {used} answers were kept");
    }

    // At its start an animation towards a value leaves the element where it is, whatever that value is: only the change itself tells.
    [Fact]
    public void KeyframesThatChangeNoPresentValueAreNotAnsweredFromBefore()
    {
        InteractivePage p = Ix.Page("<div style='height:9px'></div><div id=a style='position:relative;top:500px;width:50px;height:50px;background:red'></div>");
        p.Advance(100);
        Node target = p.Page.Document.GetElementById("a");
        AnimationKeyframe[] stays = [new AnimationKeyframe().Set("transform", "translateX(9px)")];
        AnimationKeyframe[] rises = [new AnimationKeyframe().Set("transform", "translateY(-500px)")];
        PageAnimation a = p.Animate(target, stays, new AnimationTiming { Duration = 1000, Iterations = double.PositiveInfinity });
        p.Advance(100);
        Assert.True(p.NextAnimationFrameTime > p.AnimationTime, "out of view");
        a.SetKeyframes(rises);
        p.Advance(100);
        Assert.True(p.NextAnimationFrameTime <= p.AnimationTime, "rises into view");
    }

    [Fact]
    public void ARedefinedKeyframesRuleIsNotAnsweredFromBefore()
    {
        MutableDocument md = MutableDocument.Parse(Ix.Head + "<style id=k>@keyframes go{to{transform:translateX(9px)}}</style>"
            + "<div style='position:relative;top:700px;width:50px;height:50px;background:red;animation:go 1s infinite'></div>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        p.Advance(100);
        Assert.True(p.NextAnimationFrameTime > p.AnimationTime, "out of view");
        md.GetElementById("k").SetInnerHtml("@keyframes go{to{transform:translateY(-700px)}}");
        p.Advance(100);
        Assert.True(p.NextAnimationFrameTime <= p.AnimationTime, "rises into view");
    }

    [Fact]
    public void QuestionsOnAStillPageAllocateNothingAndAreAnsweredFromWhatWasKept()
    {
        var body = new StringBuilder(Sheet).Append("<div style='transform:translateY(900px);overflow:hidden;height:200px'>");
        for (int i = 0; i < 40; i++)
        {
            body.Append("<div style='background:red;animation:move 1s infinite'></div>");
        }

        InteractivePage p = Ix.Page(body.Append("</div>").ToString());
        p.Advance(0);
        double time = 100;
        for (int i = 0; i < 8; i++)
        {
            p.Advance(time += 16);
            _ = p.NextAnimationFrameTime;
        }

        int used = p.KeptSightUsed;
        _ = p.NextAnimationFrameTime;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Assert.True(p.NextAnimationFrameTime > p.AnimationTime);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(p.KeptSightUsed >= used + (20 * 40), $"{p.KeptSightUsed - used}");
    }
}
