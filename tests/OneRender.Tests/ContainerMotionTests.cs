using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Animations and transitions that rules under a container query start and stop. A change is resolved once, under the container sizes it
/// leads to (CSS Conditional 5 section 5), so a page shows what a page shows whose rules say the same with a class that changes together
/// with the container's width.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class ContainerMotionTests
{
    private const string Head = "<!DOCTYPE html><style>body{margin:0;font:14px/18px Liberation Sans}.c{width:300px}.narrow{width:100px}"
        + "@keyframes paint{from{color:rgb(0,0,0)}to{color:rgb(0,200,0)}}@keyframes hide{from,to{visibility:hidden}}";

    private const string Body = "<div class=c id=box><div id=p><div id=v>words <span id=w>and more</span></div></div></div>";

    // Under a query, or said by the class of the box. :where keeps the specificity of the rule the same.
    private static string Sheet((string Selector, string Declarations, bool Queried)[] rules, bool containers)
    {
        var css = new StringBuilder(containers ? ".c{container-type:inline-size}" : "");
        foreach ((string selector, string declarations, bool queried) in rules)
        {
            css.Append(!queried ? $"{selector}{{{declarations}}}"
                : containers ? $"@container (max-width:150px){{{selector}{{{declarations}}}}}"
                : $":where(.narrow) {selector}{{{declarations}}}");
        }

        return css.ToString();
    }

    private static (InteractivePage Page, MutableDocument Document) Open((string, string, bool)[] rules, bool containers)
    {
        var md = MutableDocument.Parse(Head + Sheet(rules, containers) + "</style>" + Body);
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        page.Flush();
        page.Advance(0);
        return (page, md);
    }

    private static string Shown(InteractivePage page, MutableDocument md)
    {
        var shown = new StringBuilder();
        foreach (string id in (string[])["p", "v", "w"])
        {
            MutableNode n = md.GetElementById(id);
            shown.Append(id).Append(": ").Append(page.GetResolvedValue(n, "visibility")).Append(' ').Append(page.GetResolvedValue(n, "color")).Append("; ");
        }

        return shown.ToString();
    }

    [Theory]
    [InlineData("#v", "visibility:hidden", "transition:visibility 10s linear")]
    [InlineData("#v", "color:rgb(0,0,200)", "transition:color 10s linear")]
    [InlineData("#p", "visibility:hidden", "transition:visibility 10s linear")]
    public void ATransitionThatAContainerRuleDeclaresRunsForAChangeMadeAlongWithTheContainer(string selector, string off, string transition)
    {
        (string, string, bool)[] rules = [(".off" + selector, off, false), (selector, transition, true)];
        (InteractivePage page, MutableDocument md) = Open(rules, containers: true);
        (InteractivePage same, MutableDocument other) = Open(rules, containers: false);
        foreach ((InteractivePage p, MutableDocument d) in new[] { (page, md), (same, other) })
        {
            d.GetElementById("box").SetAttribute("class", "c narrow");
            d.GetElementById(selector[1..]).SetAttribute("class", "off");
            p.Flush();
            p.Advance(5000);
        }

        Assert.Single(page.GetAnimations(md.GetElementById(selector[1..]), false));
        Assert.Equal(Shown(same, other), Shown(page, md));
    }

    [Fact]
    public void AnElementThatArrivesUnderAContainerStartsNoTransitionFromTheStylesOfTheSizesBefore()
    {
        (InteractivePage page, MutableDocument md) = Open([("#p b", "transition:color 10s linear", false), ("#p b", "color:rgb(0,0,200)", true)], containers: true);
        md.GetElementById("box").SetAttribute("class", "c narrow");
        md.GetElementById("v").AppendChild(md.CreateElement("b")).SetAttribute("id", "new");
        page.Flush();
        page.Advance(5000);
        Assert.Equal("rgb(0, 0, 200)", page.GetResolvedValue(md.GetElementById("new"), "color"));
    }

    [Theory]
    [InlineData("visibility", "animation:hide 100s", "hidden")]
    [InlineData("visibility", "visibility:hidden;transition:visibility 100s", "visible")]
    [InlineData("display", "display:none;transition:display 100s allow-discrete", "block")]
    public void AReadOfOnePropertySeesWhatAContainerRuleSetsInMotion(string property, string declarations, string shown)
    {
        foreach (bool shadow in (bool[])[false, true])
        {
            string rule = "@container (max-width:150px){" + (shadow ? ":host" : "#v") + "{" + declarations + "}}";
            var md = MutableDocument.Parse(Head + ".c{container-type:inline-size}" + (shadow ? "" : rule) + "</style>" + Body);
            InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
            MutableNode v = md.GetElementById("v");
            if (shadow)
            {
                v.AttachShadow(new ShadowRootInit(ShadowRootMode.Open)).SetInnerHtml(
                    "<style>@keyframes hide{from,to{visibility:hidden}}" + rule + "</style><slot></slot>");
            }

            page.Flush();
            page.Advance(0);
            md.GetElementById("box").SetAttribute("class", "c narrow");
            page.FlushStylesFor(v, property);
            Assert.False(page.HasPendingChanges, "shadow " + shadow);
            page.Advance(1000);
            Assert.Equal(shown, page.GetResolvedValue(v, property));
        }
    }

    [Fact]
    public void AReadOfOnePropertyStillNeedsNoLayoutWhereNoContainerRuleCanSayAnything()
    {
        var md = MutableDocument.Parse(Head + ".c{container-type:inline-size}@container (max-width:150px){#v{color:red}}#v{transition:color 1s cubic-bezier(0,0,1,1)}</style>" + Body);
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        page.Flush();
        md.GetElementById("box").SetAttribute("class", "c narrow");
        page.FlushStylesFor(md.GetElementById("v"), "visibility");
        Assert.True(page.HasPendingChanges);
    }

    private static readonly string[] Selectors = ["#p", "#v", "#w", ".a", ".b", "#p.a #w", "#v.b"];

    private static readonly string[] Declarations =
    [
        "visibility:hidden", "visibility:visible", "color:rgb(200,0,0)", "color:rgb(0,0,200)", "transition:visibility 10s linear",
        "transition:color 10s linear", "transition:all 10s linear", "transition:none", "transition-duration:4s",
    ];

    public static TheoryData<int> Seeds() => EditSeeds.With(24);

    [Theory]
    [MemberData(nameof(Seeds))]
    public void RandomChangesUnderContainerRulesShowWhatTheSameRulesWithoutAContainerShow(int seed)
    {
        var random = new Random(seed);
        var rules = new (string, string, bool)[3 + random.Next(6)];
        // One element of the seed gets the transitions: what a child with its own transition does with a parent's is not the containers' doing.
        string moving = ((string[])["p", "v", "w"])[random.Next(3)];
        for (int i = 0; i < rules.Length; i++)
        {
            string declarations = Declarations[random.Next(Declarations.Length)];
            string selector = declarations.StartsWith("transition", StringComparison.Ordinal)
                ? "#" + moving + ((string[])["", ".a", ".b"])[random.Next(3)]
                : Selectors[random.Next(Selectors.Length)];
            rules[i] = (selector, declarations, random.Next(2) == 0);
        }

        (InteractivePage page, MutableDocument md) = Open(rules, containers: true);
        (InteractivePage same, MutableDocument other) = Open(rules, containers: false);
        double now = 0;
        string history = string.Join(" | ", rules);
        for (int step = 0; step < 30; step++)
        {
            // One change of the box and one or two of the elements, at once; then time passes.
            int width = random.Next(3);
            var changes = new (string Id, string Class)[random.Next(1, 3)];
            for (int i = 0; i < changes.Length; i++)
            {
                changes[i] = (((string[])["p", "v", "w"])[random.Next(3)], ((string[])["", "a", "b", "a b"])[random.Next(4)]);
            }

            now += random.Next(4) * 1500;
            history += $"\nstep {step}: width {width} {string.Join(',', changes)} then {now}";
            foreach ((InteractivePage p, MutableDocument d) in new[] { (page, md), (same, other) })
            {
                if (width < 2)
                {
                    d.GetElementById("box").SetAttribute("class", width == 0 ? "c" : "c narrow");
                }

                foreach ((string id, string name) in changes)
                {
                    d.GetElementById(id).SetAttribute("class", name);
                }

                p.Flush();
            }

            string a = Shown(page, md), b = Shown(same, other);
            Assert.True(a == b, $"seed {seed} after the change of step {step}\n containers: {a}\n classes:    {b}\n{history}");
            page.Advance(now);
            same.Advance(now);
            a = Shown(page, md);
            b = Shown(same, other);
            Assert.True(a == b, $"seed {seed} at {now} in step {step}\n containers: {a}\n classes:    {b}\n{history}");

            // Every transition has ended before the next change: a transition still running when a change is styled twice is not yet
            // carried over as one pass would carry it.
            now += 30000;
            page.Advance(now);
            same.Advance(now);
        }
    }
}
