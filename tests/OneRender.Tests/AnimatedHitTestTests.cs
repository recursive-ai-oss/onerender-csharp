using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// While transitions and animations run, and after they end or are removed, a page answers hit tests as one indexed from scratch in the
/// same state does.
/// </summary>
public class AnimatedHitTestTests
{
    private const string Css =
        "body{margin:0;font:12px/14px Liberation Sans}#under{position:relative;width:400px;height:300px}" +
        ".box{width:120px;height:60px;background:#ccc}#a{margin-top:-280px}#b,#c{margin-top:-30px}#c{position:relative}" +
        ".box span{display:block;width:200px;height:20px;background:#eee}" +
        ".t{transition:all .3s linear}" +
        ".move{transform:translateX(150px)}.shift{translate:100px 40px}.turn{rotate:40deg}.grow{scale:1.8}.gone{scale:0}" +
        ".path{offset-path:path('M 200 100 L 300 150');offset-distance:50%}.fade{opacity:.5}.up{position:relative;z-index:2}.down{position:relative;z-index:-1}" +
        ".clip{clip-path:inset(0 60% 0 0)}.blur{filter:blur(1px)}.hide{visibility:hidden}.none{pointer-events:none}" +
        ".slide{animation:slide .3s}@keyframes slide{from{transform:translateX(200px)}to{transform:none}}" +
        ".leave{animation:leave .3s forwards}@keyframes leave{from{transform:none}to{transform:translateY(120px)}}" +
        ".pop{animation:pop .3s}@keyframes pop{from{z-index:5;position:relative;opacity:.3}50%{clip-path:inset(0 0 50% 0);filter:blur(2px)}to{opacity:1}}";

    private const string Body = "<div id=under></div><div id=a class='box t'><span></span></div><div id=b class='box t'></div><div id=c class='box t'><span></span></div>";

    private static readonly string[] Ids = ["a", "b", "c"];

    private static readonly string[] Classes =
        ["move", "shift", "turn", "grow", "gone", "path", "fade", "up", "down", "clip", "blur", "hide", "none", "slide", "leave", "pop", "t"];

    private static InteractivePage Make() => InteractivePage.Create(
        "<!DOCTYPE html><style>" + Css + "</style>" + Body,
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });

    private static string Hits(InteractivePage p)
    {
        var s = new StringBuilder();
        for (double y = 3; y < 300; y += 11)
        {
            for (double x = 3; x < 400; x += 13)
            {
                var e = p.ElementFromPoint(x, y);
                s.Append(e.IsNull ? "-" : e.GetAttribute("id") ?? e.Parent.GetAttribute("id") ?? e.LocalName).Append(' ');
            }

            s.Append('\n');
        }

        return s.ToString();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void HitsAtEveryStepEqualAFreshIndex(int seed)
    {
        var rng = new Random(seed);
        InteractivePage p = Make(), fresh = Make();
        p.Advance(0);
        fresh.Advance(0);
        var log = new List<string>();
        double now = 0;
        for (int step = 0; step < 60; step++)
        {
            if (rng.Next(3) == 0)
            {
                string id = Ids[rng.Next(Ids.Length)], name = Classes[rng.Next(Classes.Length)];
                bool add = rng.Next(2) == 0;
                foreach (InteractivePage page in (InteractivePage[])[p, fresh])
                {
                    _ = add ? page.AddClass(page.FindElement(id), name) : page.RemoveClass(page.FindElement(id), name);
                }

                log.Add((add ? "+" : "-") + id + "." + name);
            }

            now += rng.Next(4) == 0 ? 400 : rng.Next(5, 90);
            p.Advance(now);
            fresh.Advance(now);
            log.Add(((int)now).ToString(System.Globalization.CultureInfo.InvariantCulture));
            fresh.Hits.Rebuild();
            string got = Hits(p), expected = Hits(fresh);
            Assert.True(got == expected, $"seed {seed}: {string.Join(' ', log)}\n{got}\nexpected\n{expected}");
        }
    }

    // Transforms 1 section 3: the value none is no transform, which maps a point to itself; a transform that cannot be inverted takes no hit.
    [Theory]
    [InlineData("transition:transform .3s", "transform:translateY(200px)", "transform:none")]
    [InlineData("transition:translate .3s", "translate:0 200px", "translate:none")]
    [InlineData("transition:scale .3s", "scale:.1", "scale:none")]
    [InlineData("transition:rotate .3s", "rotate:120deg", "rotate:none")]
    [InlineData("animation:none", "transform:translateY(200px)", "animation:in .3s")]
    public void AnElementWhoseTransformEndsAtNoneIsHit(string motion, string before, string after)
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><style>body{margin:0}#s{width:100px;height:50px;" + motion + ";" + before + "}#s.on{transform:none;translate:none;scale:none;rotate:none;" + after
            + "}@keyframes in{from{transform:translateY(200px)}to{transform:none}}</style><div id=s></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        p.Advance(0);
        p.AddClass(p.FindElement("s"), "on");
        p.Advance(16);
        p.Advance(150);
        _ = p.ElementFromPoint(50, 25);
        p.Advance(1000);
        Assert.Equal("s", p.ElementFromPoint(50, 25).GetAttribute("id"));
    }
}
