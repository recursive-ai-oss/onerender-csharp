using System.Globalization;
using System.Text;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Tree;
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
        var html = new StringBuilder("<!DOCTYPE html><style>.r{margin:0}.h{display:none}</style><body style=\"margin:0;font:14px/20px sans-serif\"><label id=lb>Name</label><ul id=list style=\"margin:0;padding:0;list-style:none\">");
        for (int i = 0; i < rows; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<li class=r>row {i}</li>");
        }

        return MutableDocument.Parse(html.Append("</ul><div id=tail style='height:30px'>tail</div></body>").ToString());
    }

    // What a tree held, read before the edit: the layout may write the published tree in place, so the earlier one is not kept anywhere to read afterwards.
    private sealed class Snapshot
    {
        public readonly int Count;
        public readonly bool[] Dead;
        public readonly byte[] Kind;
        public readonly int[] Box, Parent, Next;
        public readonly Rect[] Bounds;
        public readonly double[] Baseline;

        public Snapshot(FragmentTree t)
        {
            Count = t.Count;
            Dead = new bool[Count];
            Kind = new byte[Count];
            Box = new int[Count];
            Parent = new int[Count];
            Next = new int[Count];
            Bounds = new Rect[Count];
            Baseline = new double[Count];
            for (int i = 0; i < Count; i++)
            {
                Dead[i] = t.IsDead(i);
                if (Dead[i])
                {
                    continue;
                }

                Kind[i] = t.KindOf(i);
                Box[i] = t.BoxOf(i);
                Parent[i] = t.ParentOf(i);
                Next[i] = t.NextSiblingOf(i);
                Bounds[i] = t.BorderBoxOf(i);
                Baseline[i] = t.BaselineOf(i);
            }
        }
    }

    [Theory]
    [InlineData(40, 1, true)]
    [InlineData(40, 2, true)]
    [InlineData(200, 3, true)]
    [InlineData(40, 1, false)]
    [InlineData(40, 2, false)]
    [InlineData(200, 3, false)]
    public void ThePairingOfTwoLayoutsDescribesTheChange(int rows, int seed, bool inPlace)
    {
        bool wasMapped = FragmentTree.MapEnabled, wasWindow = BoxTree.WindowedRegenerationEnabled, wasContained = BlockLayoutEngine.ContainedLayoutEnabled;
        FragmentTree.MapEnabled = true;
        BoxTree.WindowedRegenerationEnabled = inPlace;
        // Only two whole layouts are paired, and without windows these edits are otherwise laid out where they are.
        BlockLayoutEngine.ContainedLayoutEnabled = inPlace;
        try
        {
            Run(rows, seed);
        }
        finally
        {
            FragmentTree.MapEnabled = wasMapped;
            BoxTree.WindowedRegenerationEnabled = wasWindow;
            BlockLayoutEngine.ContainedLayoutEnabled = wasContained;
        }
    }

    private static void Run(int rows, int seed)
    {
        var fonts = FontProviders.CreateDefault();
        MutableDocument md = Page(rows);
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H }, null);
        MutableNode list = md.Root.QuerySelector("#list");
        var rng = new Random(seed);
        int mapped = 0;
        string why = "";
        for (int step = 0; step < 40; step++)
        {
            int kind = rng.Next(6);
            MutableNode at = list.FirstChild;
            for (int k = rng.Next(0, rows / 2); k > 0 && !at.NextSibling.IsNull; k--)
            {
                at = at.NextSibling;
            }

            var old = new Snapshot(page.Page.Fragments);
            int version = page.Page.Fragments.Version;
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
                case 3:
                    // A row moves to another place in the list.
                    list.InsertBefore(at, list.LastChild);
                    break;
                case 4:
                    at.ToggleClass("h");
                    break;
                default:
                    md.Root.QuerySelector("#tail").SetAttribute("style", "height:" + (20 + rng.Next(40)) + "px");
                    break;
            }

            page.Flush();
            FragmentTree now = page.Page.Fragments;
            // A step that moves no box (a hidden row taken out or moved) lays nothing out, and the delta still describes the layout before it.
            // The painter tells the two apart by the version of the tree.
            if (now.Version == version)
            {
                continue;
            }

            LayoutDelta d = page.Page.Updater!.LayoutDelta;
            if (!d.Mapped)
            {
                why += $" [{kind}: aligned {d.Aligned} why {d.Why} map {d.MapWhy}]";
                continue;
            }

            mapped++;
            Assert.Equal(old.Count, d.OldCount);
            Assert.Equal(now.Count, d.NewCount);
            var changed = new HashSet<int>();
            for (int k = 0; k < d.Count; k++)
            {
                changed.Add(d.IndexAt(k));
            }

            // Each shift moves a sibling and the ones after it; shifts of one parent add up.
            var dyOf = new Dictionary<int, double>();
            for (int r = 0; r < d.ShiftCount; r++)
            {
                for (int sf = d.ShiftFirstAt(r); sf >= 0; sf = now.NextSiblingOf(sf))
                {
                    Assert.Equal(d.ShiftParentAt(r), now.ParentOf(sf));
                    dyOf[sf] = dyOf.GetValueOrDefault(sf) + d.ShiftDyAt(r);
                }
            }

            int added = 0;
            var seen = new HashSet<int>();
            for (int i = 0; i < now.Count; i++)
            {
                int o = d.OldIndexOf(i);
                if (now.IsDead(i))
                {
                    Assert.True(o < 0, "a slot that waits for reuse stands for nothing");
                    continue;
                }

                if (o < 0)
                {
                    added++;
                    continue;
                }

                Assert.True(seen.Add(o), "an old fragment is paired once");
                Assert.False(old.Dead[o]);
                Assert.Equal(old.Kind[o], now.KindOf(i));
                int p = now.ParentOf(i);
                Assert.True(p < 0 ? old.Parent[o] < 0 : d.OldIndexOf(p) == old.Parent[o], "a pair stands under a pair");
                int nx = now.NextSiblingOf(i);
                if (nx >= 0 && d.OldIndexOf(nx) >= 0)
                {
                    // Siblings that are paired keep their order.
                    int q = old.Next[o];
                    while (q >= 0 && q != d.OldIndexOf(nx))
                    {
                        q = old.Next[q];
                    }

                    Assert.True(q >= 0, "paired siblings keep their order");
                }

                if (changed.Contains(i))
                {
                    continue;
                }

                // Not listed: it is what it was, wherever it moved with its parent, and moved by its shifts.
                Rect was = old.Bounds[o];
                Assert.Equal(new Rect(was.X, was.Y + dyOf.GetValueOrDefault(i), was.Width, was.Height), now.BorderBoxOf(i));
                Assert.Equal(old.Box[o], now.BoxOf(i));
                Assert.Equal(old.Baseline[o], now.BaselineOf(i));
            }

            Assert.Equal(added, d.MapAddedCount);
            int gone = 0;
            for (int o = 0; o < old.Count; o++)
            {
                if (!old.Dead[o] && !seen.Contains(o))
                {
                    gone++;
                }
            }

            Assert.Equal(gone, d.MapRemovedCount);
        }

        Assert.True(mapped >= 1, "some layouts are paired: " + mapped + why);
    }
}
