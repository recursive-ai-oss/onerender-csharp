using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// Several changes in one flush, each inside a box of its own, leave the page and its repainted display list as a build of the same document
/// makes them.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class SeveralEditsEqualityTests
{
    private const string Page = "<!DOCTYPE html><style>html{overflow:hidden}body{margin:0;font:14px/18px Liberation Sans}.row{display:flex;gap:4px}"
        + ".cell{width:150px;height:60px}.fc{display:flow-root;height:40px}.rel{position:relative;height:50px}.abs{position:absolute;left:4px;top:4px;width:180px}"
        + ".clip{overflow:hidden}.red{color:#900}.big{font-size:20px}.auto{height:auto}</style>"
        + "<div class=row><div class='cell clip' id=t0><p id=t1>alpha</p></div><div class=cell id=t2><span id=t3>beta</span> <b id=t4>gamma</b></div></div>"
        + "<div class=fc id=t5><div id=t6>delta</div></div><div class=rel><div class=abs id=t7>epsilon</div></div>"
        + "<div class=row><div class='cell clip'><div class=fc id=t8>nested <i id=t9>zeta</i></div></div><div class=rel><div class=abs><u id=t10>eta</u></div></div></div>"
        + "<div><p id=t11>flowing</p></div><p>after</p>";

    private static (InteractivePage Page, MutableDocument Document) Load()
    {
        var md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        return (p, md);
    }

    private static void SetText(MutableDocument md, string id, string text)
    {
        MutableNode n = Find(md, id);
        for (MutableNode c = n.IsNull ? default : n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Text)
            {
                c.SetData(text);
                return;
            }
        }
    }

    [Fact]
    public void ChangesInSeveralBoxesAreLaidOutInTheirBoxes()
    {
        (InteractivePage p, MutableDocument md) = Load();
        int before = p.Page.Updater!.ContainedLayouts;
        SetText(md, "t1", "ahpla");
        SetText(md, "t6", "atled");
        SetText(md, "t7", "nolispe");
        AssertSameAsFresh(p, md, "three boxes");
        Assert.True(p.Page.Updater.ContainedLayouts > before, p.Page.Updater.ContainedRefusal);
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
    public void RandomGroupsOfEditsEqualAFreshPage(int seed)
    {
        (InteractivePage p, MutableDocument md) = Load();
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(p.Page.Options.ViewportWidth, p.Page.Options.ViewportHeight);
        p.Repaint(painter, retained, in options);
        var random = new Random(seed);
        string[] texts = ["a", "b", "alpha", "ahpla", "beta", "ateb", "a much longer run of words that has to wrap onto more lines somewhere", "", "x y z", "WWWWWWWWWWWWWWWWWWWWWWWW"];
        string[] classes = ["", "red", "big", "cell", "cell clip", "fc", "rel", "abs", "auto", "row"];
        for (int step = 0; step < 60; step++)
        {
            string where = "seed " + seed + " step " + step;
            for (int edit = random.Next(2, 6); edit > 0; edit--)
            {
                string id = "t" + random.Next(12);
                MutableNode n = Find(md, id);
                int what = random.Next(20);
                if (n.IsNull)
                {
                    continue;
                }

                if (what < 16)
                {
                    SetText(md, id, texts[random.Next(texts.Length)]);
                }
                else if (what == 16)
                {
                    MutableNode made = md.CreateElement("span");
                    made.AppendChild(md.CreateTextNode(texts[random.Next(texts.Length)]));
                    n.AppendChild(made);
                }
                else if (what == 17 && !n.LastChild.IsNull)
                {
                    n.RemoveChild(n.LastChild);
                }
                else
                {
                    n.SetAttribute("class", classes[random.Next(classes.Length)]);
                }
            }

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
