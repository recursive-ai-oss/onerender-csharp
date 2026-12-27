using System;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A change of properties that place nothing (transitions, how input and scrolling treat a box) lays nothing out, and the page stays
/// as a build of the same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class PlacelessStyleEditTests
{
    private const string Page = "<!DOCTYPE html><style>body{margin:0;font:14px/18px Liberation Sans}.row{display:flex;gap:4px}.wide{width:200px}"
        + ".tall{height:40px;overflow:auto}.red{color:#900}.still{transition:none}.abs{position:absolute;left:4px;top:4px}"
        + ".query{container-type:inline-size;width:300px}@container (min-width:250px){.q{margin-left:5px}}</style><body>"
        + "<div class=row id=t0><div id=t1>one</div><div id=t2>two</div></div><div id=t3><span>alpha</span> <span id=t4>beta</span></div>"
        + "<div class=tall id=t5>a<br>b<br>c<br>d</div><div class=query id=t6><p class=q id=t7>in a container</p></div>"
        + "<div style=position:relative;height:50px><div class=abs id=t8>up</div></div>";

    private static readonly string[] Placeless =
    [
        "transition:width 1s", "transition:all .2s ease-in 1s", "transition-behavior:allow-discrete", "transition:none", "pointer-events:none",
        "user-select:none", "touch-action:none", "scroll-behavior:smooth", "overflow-anchor:none",
    ];

    private static (InteractivePage Page, MutableDocument Document) Load(string page)
    {
        var md = MutableDocument.Parse(page);
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        return (p, md);
    }

    [Fact]
    public void AChangeThatPlacesNothingIsNotLaidOut()
    {
        foreach (string declaration in Placeless)
        {
            if (declaration == "transition:none")
            {
                continue;
            }

            (InteractivePage p, MutableDocument md) = Load(Page);
            Find(md, "t3").SetAttribute("style", declaration);
            p.Flush();
            Assert.False(p.Page.LastRestyleRelaid, declaration);
            AssertSameAsFresh(p, md, declaration);
        }
    }

    [Theory]
    [InlineData("transition:none")]
    [InlineData("transition:none;pointer-events:none")]
    [InlineData("transition-property:height")]
    public void ATransitionTakenAwayWhileItRunsLeavesNothingOfIt(string after)
    {
        (InteractivePage p, MutableDocument md) = Load(Page);
        MutableNode box = Find(md, "t1");
        box.SetAttribute("style", "width:20px;transition:width 10s linear");
        p.Flush();
        box.SetAttribute("style", "width:220px;transition:width 10s linear");
        p.Flush();
        p.Advance(5000);
        p.Flush();
        box.SetAttribute("style", "width:220px;" + after);
        p.Flush();
        AssertSameAsFresh(p, md, after);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void RandomEditsEqualAFreshPage(int seed)
    {
        (InteractivePage p, MutableDocument md) = Load(Page);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(p.Page.Options.ViewportWidth, p.Page.Options.ViewportHeight);
        p.Repaint(painter, retained, in options);
        var random = new Random(seed);
        string[] classes = ["", "red", "wide", "still", "row", "tall"];
        for (int step = 0; step < 50; step++)
        {
            string where = "seed " + seed + " step " + step;
            for (int edit = random.Next(3) == 0 ? random.Next(2, 4) : 1; edit > 0; edit--)
            {
                MutableNode n = Find(md, "t" + random.Next(9));
                switch (random.Next(6))
                {
                    case 0 or 1 or 2:
                        n.SetAttribute("style", Placeless[random.Next(Placeless.Length)] + (random.Next(4) == 0 ? ";color:green" : string.Empty));
                        break;
                    case 3:
                        n.SetAttribute("style", Placeless[random.Next(Placeless.Length)] + ";padding-left:" + random.Next(9) + "px");
                        break;
                    case 4:
                        n.RemoveAttribute("style");
                        break;
                    default:
                        if (n.GetAttribute("id") != "t6")
                        {
                            n.SetAttribute("class", classes[random.Next(classes.Length)]);
                        }

                        break;
                }
            }

            // Past the end of any transition, so that the page has the values a build of it has.
            p.Flush();
            p.Advance((step + 1) * 100_000);
            p.Flush();
            p.Repaint(painter, retained, in options);
            retained.ClearDamage();
            var full = new RetainedDisplayList();
            new Painter().Paint(p.Page.Fragments, full, options with { Form = p.Page.Form });
            DisplayList a = retained.Current, b = full.Current;
            Assert.True(a.Count == b.Count, where + ": repainted list length " + a.Count + " vs " + b.Count);
            for (int k = 0; k < a.Count; k++)
            {
                Assert.True(a[k].Kind == b[k].Kind && a[k].ContentHash == b[k].ContentHash && a[k].ContextHash == b[k].ContextHash && a[k].RootBounds == b[k].RootBounds, where + ": item " + k + " " + a[k].Kind);
            }

            AssertSameAsFresh(p, md, where);
        }
    }
}
