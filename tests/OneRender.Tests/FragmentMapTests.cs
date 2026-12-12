using System.Globalization;
using System.Text;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Image;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// When a layout adds or removes fragments, the delta pairs the new tree with the old one: every paired fragment that is not listed as changed or moved holds the
/// values it held, the added and removed fragments are exactly those without a counterpart, and a run of siblings that only moved is one shift.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class FragmentMapTests
{
    private const int W = 600, H = 400;

    private static MutableDocument Page(int rows)
    {
        var html = new StringBuilder("<!DOCTYPE html><style>.r{margin:0}</style><body style=\"margin:0;font:14px/20px sans-serif\"><label id=lb>Name</label><ul id=list style=\"margin:0;padding:0;list-style:none\">");
        for (int i = 0; i < rows; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<li class=r>row {i}</li>");
        }

        return MutableDocument.Parse(html.Append("</ul><div id=tail style='height:30px'>tail</div></body>").ToString());
    }

    [Theory]
    [InlineData(40, 1)]
    [InlineData(40, 2)]
    [InlineData(200, 3)]
    public void ThePairingOfTwoLayoutsDescribesTheChange(int rows, int seed)
    {
        FragmentTree.MapEnabled = true;
        var fonts = FontProviders.CreateDefault();
        MutableDocument md = Page(rows);
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H }, null);
        MutableNode list = md.Root.QuerySelector("#list");
        var rng = new Random(seed);
        int mapped = 0, runs = 0;
        string why = "";
        for (int step = 0; step < 24; step++)
        {
            int kind = rng.Next(4);
            MutableNode at = list.FirstChild;
            for (int k = rng.Next(0, rows / 2); k > 0 && !at.NextSibling.IsNull; k--)
            {
                at = at.NextSibling;
            }

            switch (kind)
            {
                case 0:
                    MutableNode li = md.CreateElement("li");
                    li.SetAttribute("class", "r");
                    li.AppendChild(md.CreateTextNode("new " + step));
                    list.InsertBefore(li, at);
                    break;
                case 1:
                    at.Remove();
                    break;
                case 2:
                    md.Root.QuerySelector("#lb").SetTextContent("Name " + step);
                    break;
                default:
                    md.Root.QuerySelector("#tail").SetAttribute("style", "height:" + (20 + rng.Next(40)) + "px");
                    break;
            }

            page.Flush();
            FragmentTree now = page.Page.Fragments;
            FragmentTree? before = page.Page.Updater!.ReplacedTree;
            LayoutDelta d = page.Page.Updater.LayoutDelta;
            if (!d.Mapped)
            {
                why += $" [{kind}: aligned {d.Aligned} why {d.Why} map {d.MapWhy}]";
                continue;
            }

            mapped++;
            runs += d.ShiftCount;
            Assert.NotNull(before);
            Assert.Equal(before!.Count, d.OldCount);
            Assert.Equal(now.Count, d.NewCount);
            var changed = new HashSet<int>();
            for (int k = 0; k < d.Count; k++)
            {
                changed.Add(d.IndexAt(k));
            }

            int added = 0;
            var seen = new HashSet<int>();
            for (int i = 0; i < now.Count; i++)
            {
                int o = d.OldIndexOf(i);
                if (o < 0)
                {
                    added++;
                    continue;
                }

                Assert.True(seen.Add(o), "an old fragment is paired once");
                Assert.Equal(before.KindOf(o), now.KindOf(i));
                if (changed.Contains(i) || d.IsInRun(i))
                {
                    continue;
                }

                // Not listed: it is what it was, wherever it moved with its parent.
                Assert.Equal(before.BorderBoxOf(o), now.BorderBoxOf(i));
                Assert.Equal(before.BoxOf(o), now.BoxOf(i));
                Assert.Equal(before.BaselineOf(o), now.BaselineOf(i));
            }

            Assert.Equal(added, d.MapAddedCount);
            Assert.Equal(before.Count - seen.Count, d.MapRemovedCount);
            for (int r = 0; r < d.ShiftCount; r++)
            {
                for (int s = d.ShiftFirstAt(r); s >= 0; s = now.NextSiblingOf(s))
                {
                    int o = d.OldIndexOf(s);
                    Assert.True(o >= 0);
                    Assert.Equal(d.ShiftDyAt(r), now.BorderBoxOf(s).Y - before.BorderBoxOf(o).Y, 6);
                }
            }
        }

        FragmentTree.MapEnabled = false;
        Assert.True(mapped >= 1, "some layouts are paired: " + mapped + why);
    }
}
