using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// Edits below flex, grid, percentage, stretched and positioned boxes leave the page as a build of the same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class FlexGridEditEqualityTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Liberation Sans}"
        + ".row{display:flex;gap:4px}.col{display:flex;flex-direction:column}.grid{display:grid;grid-template-columns:auto 1fr max-content}"
        + ".tall{height:200px}.h{height:40px}.pc{width:50%}.ph{height:100%}.grow{flex:1}.top{align-items:flex-start}.base{align-items:baseline}"
        + ".abs{position:absolute;left:10px;top:300px;width:220px}.rel{position:relative}.ib{display:inline-block}.fl{float:left}"
        + ".clip{overflow:hidden}.scroll{overflow:auto;height:36px}.pad{padding:3px;border:1px solid}.red{color:#900}.wide{letter-spacing:2px}"
        + ".root{display:flow-root}.badge{position:absolute;right:0;top:-2px}.far{position:absolute;bottom:0}.fix{position:fixed;top:0}.min{min-height:30px}.max{max-height:20px}p{margin:4px 0}</style></head><body>";

    // Each leaf the edits reach is named; around it are boxes whose styles do not say how large they are.
    private const string Body =
        "<div class=row><div class=grow><div class=root><p id=t0>alpha beta</p></div></div><div>side</div></div>"
        + "<div class='row top'><div><div class=col><div class='pad'><span id=t1>gamma</span></div><div>under</div></div></div><div class=grow>x</div></div>"
        + "<div class=grid><div><div class=row><span id=t2>delta</span></div></div><div><div class=root id=t3>eps</div></div><div>m</div></div>"
        + "<div class='row tall'><div class=grow><div class=ph><div class=ph id=t4>percent</div></div></div><div class=col><div class=grow id=t5>grown</div><div>low</div></div></div>"
        + "<div class='abs'><div class=row><div class=pc><div class=clip id=t6>positioned text here</div></div><div id=t7>q</div></div></div>"
        + "<div class='col tall'><div class=h><div id=t8>fixed row</div></div><div class='h clip' id=t9>fixed clip</div></div>"
        + "<div class='row base'><div class=scroll><div id=t10>s</div></div><div class=root><b id=t11>based</b></div></div>"
        + "<div class=row><div class=root><div class=rel><i class=badge id=t13>1</i><span id=t14>badged</span></div></div><div>r</div></div>"
        + "<div class=rel><div class=row><div class=root><i class=far id=t15>2</i><span id=t16>outer block</span></div></div></div>"
        + "<div class=row><div class=root><div class=ph id=t17>stretched percent</div></div><div style='height:60px'>s</div></div>"
        + "<div>before <div class=ib><div class=row><div id=t12>inline block</div></div></div> after</div><p id=tail>tail</p>";

    private static (InteractivePage Page, MutableDocument Document) Load()
    {
        var md = MutableDocument.Parse(Head + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        return (p, md);
    }

    private static void SetText(MutableDocument md, string id, string text)
    {
        MutableNode n = Find(md, id);
        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Text)
            {
                c.SetData(text);
                return;
            }
        }

        n.AppendChild(md.CreateTextNode(text));
    }

    [Fact]
    public void TextOfTheSameSizeUnderFlexAndGridEqualsAFreshPage()
    {
        (InteractivePage p, MutableDocument md) = Load();
        foreach ((string id, string text) in new[] { ("t0", "beta alpha"), ("t1", "mamga"), ("t3", "spe"), ("t6", "text here positioned"), ("t14", "gadbed"), ("t16", "block outer") })
        {
            SetText(md, id, text);
            AssertSameAsFresh(p, md, id);
        }
    }

    // As many more seeds as ONERENDER_EDIT_SEEDS asks for.
    [Theory]
    [MemberData(nameof(EditSeeds.More), MemberType = typeof(EditSeeds))]
    public void MoreRandomEditsEqualAFreshPage(int seed) => RandomEditsEqualAFreshPage(seed);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void RandomEditsEqualAFreshPage(int seed)
    {
        (InteractivePage p, MutableDocument md) = Load();
        var random = new Random(seed);
        string[] texts = ["a", "beta alpha", "alpha beta", "gamma", "agmam", "a much longer run of words that has to wrap onto more lines somewhere", "", "x y z", "WWWWWWWWWW", "iiiiiiiiii"];
        string[] classes = ["", "red", "wide", "pad", "root", "clip", "h", "min", "max", "ph", "row", "col", "grow", "rel", "ib", "badge", "far", "fix"];
        for (int step = 0; step < 80; step++)
        {
            string id = "t" + random.Next(18);
            MutableNode n = Find(md, id);
            int what = random.Next(10);
            if (what < 6)
            {
                SetText(md, id, texts[random.Next(texts.Length)]);
            }
            else if (what == 6)
            {
                MutableNode made = md.CreateElement(random.Next(2) == 0 ? "span" : "div");
                made.SetAttribute("class", classes[random.Next(classes.Length)]);
                made.AppendChild(md.CreateTextNode(texts[random.Next(texts.Length)]));
                n.AppendChild(made);
            }
            else if (what == 7 && !n.LastChild.IsNull)
            {
                n.RemoveChild(n.LastChild);
            }
            else
            {
                (what == 8 || n.Parent.Kind != NodeKind.Element ? n : n.Parent).SetAttribute("class", classes[random.Next(classes.Length)]);
            }

            AssertSameAsFresh(p, md, "seed " + seed + " step " + step + " " + id + " " + what);
        }
    }
}
