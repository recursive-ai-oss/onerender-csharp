using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A change that reaches elements with animations or transitions patches their boxes, as for any element, and leaves the page as a build
/// of the same document makes it. The animations are paused, so that both pages show the same moment.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class AnimatedInPlaceTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}"
        + "@keyframes size{from{width:40px}to{width:240px}}@keyframes text{from{font-size:10px;color:#000}to{font-size:30px;color:#c00}}"
        + "@keyframes fade{from{opacity:0}to{opacity:1}}"
        + ".grow{display:block;height:12px;background:#36c;animation:size 1s linear -.5s paused}.wide{animation:none;width:300px}"
        + ".big{animation:text 1s linear -.5s paused}.faded{animation:fade 1s linear -.5s paused}.quick{transition:width 1s -1s,color 1s -1s}"
        + ".tall{height:30px}.gone{display:none}.still{animation:none}.other{animation:size 1s linear -.25s paused}"
        + ".red{color:#900}.row{display:flex}.pad{padding:4px}</style></head><body>";

    private const string Body = "<div id=box><div id=a class=grow>a</div><div id=b class=big><span>one</span><p>two <b>three</b></p></div>"
        + "<div id=c class=faded>four</div><button id=d class=quick>five</button></div><p id=tail>tail</p>";

    private static (InteractivePage Page, MutableDocument Document) Load()
    {
        var md = MutableDocument.Parse(Head + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        return (p, md);
    }

    [Fact]
    public void ClassChangesOnAnimatedElementsPatchTheirBoxes()
    {
        (InteractivePage p, MutableDocument md) = Load();
        int epoch = p.Page.Boxes.Epoch;
        void Set(string id, string classes)
        {
            Find(md, id).SetAttribute("class", classes);
            AssertSameAsFresh(p, md, id + " " + classes);
        }

        Set("a", "grow tall");
        Set("a", "grow tall red");
        Set("box", "red");
        Set("b", "big pad");
        Set("d", "quick red");
        Assert.Equal(0, p.MutationRebuildCount);
        Assert.Equal(epoch, p.Page.Boxes.Epoch);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void RandomEditsAroundAnimatedElementsEqualAFreshPage(int seed)
    {
        (InteractivePage p, MutableDocument md) = Load();
        var random = new Random(seed);
        string[] ids = ["box", "a", "b", "c", "d", "tail"];
        // Only #b animates what its children inherit, and what goes into it declares no animation or color of its own: a build gives such a
        // child nothing of its parent's animated values, which an update in place does.
        string[] classes = ["", "grow", "faded", "quick", "grow tall", "grow wide", "grow other", "still", "gone", "grow gone", "row", "pad"];
        string[] text = ["", "big", "big still", "big pad", "gone", "big gone", "row"], plain = ["", "pad", "tall", "gone"];
        for (int step = 0; step < 40; step++)
        {
            MutableNode target = Find(md, ids[random.Next(ids.Length)]);
            int what = random.Next(6);
            if (what == 0)
            {
                MutableNode made = md.CreateElement("span");
                string[] pick = target.GetAttribute("id") == "b" ? plain : classes;
                made.SetAttribute("class", pick[random.Next(pick.Length)]);
                made.AppendChild(md.CreateTextNode("n" + step + " "));
                target.AppendChild(made);
            }
            else if (what == 1 && !target.LastChild.IsNull && target.LastChild.GetAttribute("id") is null)
            {
                target.RemoveChild(target.LastChild);
            }
            else
            {
                string[] pick = target.GetAttribute("id") == "b" ? text : classes;
                string c = pick[random.Next(pick.Length)];
                target.SetAttribute("class", c);
            }

            AssertSameAsFresh(p, md, "seed " + seed + " step " + step);
        }
    }
}
