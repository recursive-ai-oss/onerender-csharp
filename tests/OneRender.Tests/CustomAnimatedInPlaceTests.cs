using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A change that reaches elements whose animations or transitions drive custom properties patches their boxes, and generates them again
/// only when the change needs other boxes (CSS Variables 1 section 2, CSS Properties and Values 1 section 5). The page then draws what a
/// build of the same document draws, and what the same page draws when it is built again after every change.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class CustomAnimatedInPlaceTests
{
    // The paused animations show the same moment on a page made now as on one that has been running.
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}"
        + "@property --w{syntax:'<length>';inherits:true;initial-value:20px}@property --own{syntax:'<length>';inherits:false;initial-value:5px}"
        + "@keyframes size{from{--w:40px;--own:10px}to{--w:240px;--own:30px}}@keyframes ink{from{--ink:#000}to{--ink:#c00}}"
        + "@keyframes box{from{--d:none;--p:absolute;--f:left;--t:'x'}to{--d:flex;--p:relative;--f:right;--t:'y'}}"
        + ".use{width:var(--w);margin-left:var(--own);color:var(--ink,#333);min-height:4px}.use::before{content:var(--t,'-');color:var(--ink,#060)}"
        + ".use::after{content:'.';display:inline-block;width:var(--w);height:2px;background:var(--ink,#00c)}"
        + ".grow{animation:size 1s linear -.5s paused}.ink{animation:ink 1s linear -.5s paused}.swap{animation:box 1s step-end -.5s paused}"
        + ".late{animation:box 1s step-start -.5s paused}.shape{display:var(--d,block);position:var(--p,static);float:var(--f,none)}"
        + ".own{--w:7px}.d{--d:inline}.n{--d:none}.abs{--p:absolute}.fl{--f:left}.t{--t:'t'}.still{animation:none}.gone{display:none}"
        + ".pad{padding:3px}.row{display:flex}.faded{opacity:.5}.turn{transform:translateX(var(--own))}"
        + ".move{transition:--w 1s linear -.5s,--own 1s linear -.5s}.wide{--w:150px;--own:12px}</style></head><body>";

    private const string Body = "<div id=a class='use grow'><div id=b class='use shape'>b<span id=c class=use>c</span></div><p id=d class='use own'>d</p></div>"
        + "<div id=e class='use ink swap'><div id=f class='use shape'>f</div></div><div id=g class='use move'><div id=h class=use>h</div></div><p id=tail>tail</p>";

    private static readonly string[] Ids = ["a", "b", "c", "d", "e", "f", "g", "h", "tail"];

    private static readonly string[] Classes = ["grow", "ink", "swap", "late", "shape", "own", "d", "n", "abs", "fl", "t", "still", "gone", "pad", "row", "faded", "turn"];

    private static void Toggle(MutableNode n, string name)
    {
        List<string> classes = [.. (n.GetAttribute("class") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        if (!classes.Remove(name))
        {
            classes.Add(name);
        }

        n.SetAttribute("class", string.Join(' ', classes));
    }

    private static string Change(MutableDocument md, Random random, int step, string[] classes)
    {
        string id = Ids[random.Next(Ids.Length)];
        MutableNode target = Find(md, id);
        int what = random.Next(8);
        if (target.IsNull)
        {
            return "nothing";
        }

        if (what == 0)
        {
            MutableNode made = md.CreateElement("span");
            made.SetAttribute("class", "use " + classes[random.Next(classes.Length)]);
            made.AppendChild(md.CreateTextNode("n" + step));
            target.AppendChild(made);
            return "add to " + id + " " + made.GetAttribute("class");
        }

        if (what == 1 && !target.LastChild.IsNull && target.LastChild.Kind == RecursiveAI.OneHtml.NodeKind.Element && target.LastChild.GetAttribute("id") is null)
        {
            target.RemoveChild(target.LastChild);
            return "remove from " + id;
        }

        string name = classes[random.Next(classes.Length)];
        Toggle(target, name);
        return id + " toggle " + name;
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
    public void RandomEditsAroundAnimatedCustomPropertiesEqualAFreshPage(int seed)
    {
        var md = MutableDocument.Parse(Head + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        var random = new Random(seed);
        var log = new List<string>();
        for (int step = 0; step < 40; step++)
        {
            log.Add(Change(md, random, step, Classes));
            AssertSameAsFresh(p, md, "seed " + seed + " after " + string.Join("; ", log));
        }
    }

    // Transitions and running animations have a history a fresh page lacks, so the other page is the same one built again at every change.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void RunningAnimationsAndTransitionsGoOnAsOnAPageBuiltAgain(int seed)
    {
        const string Running = "<style>.grow{animation:size 3s linear infinite alternate}.ink{animation:ink 2s linear forwards}.swap{animation:box 2s linear infinite}</style>";
        var md = MutableDocument.Parse(Head + Running + Body);
        var other = MutableDocument.Parse(Head + Running + Body);
        InteractivePage p = InteractivePage.Create(md, Options()), q = InteractivePage.Create(other, Options());
        q.DisableInPlaceRestyle = true;
        var random = new Random(seed);
        var random2 = new Random(seed);
        string[] classes = [.. Classes, "wide", "wide", "wide"];
        var log = new List<string>();
        double time = 0;
        for (int step = 0; step < 60; step++)
        {
            log.Add(Change(md, random, step, classes));
            Change(other, random2, step, classes);
            string where = "seed " + seed + " at " + time + " after " + string.Join("; ", log);
            p.Flush();
            q.Flush();
            AssertSamePage(p, q, where);
            time += (step % 5) * 90;
            p.Advance(time);
            q.Advance(time);
            AssertSamePage(p, q, where + "; advance");
        }
    }

    private static void AssertSamePage(InteractivePage p, InteractivePage q, string where)
    {
        string a = p.Page.Fragments.Dump(), b = q.Page.Fragments.Dump();
        Assert.True(a == b, where + ": fragments differ\n" + First(a, b));
        var la = new DisplayList();
        var lb = new DisplayList();
        p.Page.Paint(la);
        q.Page.Paint(lb);
        Assert.True(la.Count == lb.Count, where + ": display list length " + la.Count + " vs " + lb.Count);
        for (int k = 0; k < la.Count; k++)
        {
            Assert.True(la[k].Kind == lb[k].Kind && la[k].ContentHash == lb[k].ContentHash && la[k].RootBounds == lb[k].RootBounds,
                where + ": item " + k + " " + la[k].Kind + " " + la[k].RootBounds + " vs " + lb[k].RootBounds);
        }
    }

    private static string First(string a, string b)
    {
        string[] x = a.Split('\n'), y = b.Split('\n');
        int n = 0;
        while (n < x.Length && n < y.Length && x[n] == y[n])
        {
            n++;
        }

        return (n < x.Length ? x[n] : "(end)") + "\n" + (n < y.Length ? y[n] : "(end)");
    }

    [Fact]
    public void APageBuiltAgainKeepsTheRunningCustomValues()
    {
        var md = MutableDocument.Parse(Head + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.DisableInPlaceRestyle = true;
        Toggle(Find(md, "tail"), "pad");
        AssertSameAsFresh(p, md, "built again");
    }

    [Fact]
    public void ADescendantRestyledUnderAnAnimatedCustomPropertyKeepsFollowingIt()
    {
        var md = MutableDocument.Parse(Head + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        Toggle(Find(md, "f"), "faded");
        AssertSameAsFresh(p, md, "restyled");
        MutableNode added = md.CreateElement("span");
        added.SetAttribute("class", "use shape");
        Find(md, "f").AppendChild(added);
        AssertSameAsFresh(p, md, "added under a box the animation hides");
    }

    // A sample in which a custom property changes display, position or float asks for other boxes.
    [Fact]
    public void ATickThatChangesDisplayThroughACustomPropertyGeneratesTheBoxes()
    {
        const string Running = "<style>.swap{animation:box 2s step-end}</style>";
        var md = MutableDocument.Parse(Head + Running + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Advance(0);
        Assert.Equal(0, p.Layout.GetBoundingClientRect(Ix.Id(p, "f")).Height);
        p.Advance(2000);
        Assert.NotEqual(0, p.Layout.GetBoundingClientRect(Ix.Id(p, "f")).Height);
    }

    [Fact]
    public void AClassChangeOnAnElementWithAnAnimatedCustomPropertyKeepsTheBoxes()
    {
        var md = MutableDocument.Parse(Head + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        int epoch = p.Page.Boxes.Epoch;
        foreach ((string id, string name) in new[] { ("a", "pad"), ("e", "faded"), ("b", "pad"), ("a", "own"), ("e", "pad") })
        {
            Toggle(Find(md, id), name);
            AssertSameAsFresh(p, md, id + " " + name);
        }

        Assert.Equal(0, p.MutationRebuildCount);
        Assert.Equal(epoch, p.Page.Boxes.Epoch);
    }
}
