using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What indexes a page's fragments (hit testing, a text's own fragments) reads them again when the tree's version or count moved. The published tree
/// stays the same object through every layout, so each kind of layout that writes it has to move the version, and only onward: also the whole layout
/// that exchanges its contents with the spare tree.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class FragmentTreeVersionTests
{
    private const string Page = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:14px/18px Liberation Sans}.fc{display:flow-root}.h{height:40px}"
        + ".rel{position:relative}.hid{display:none}</style></head><body>"
        + "<div class='fc h'><p id=a>one</p></div><div class='fc h'><p id=b>one</p></div><div class=rel><div class='fc h'><p id=c>one</p></div></div>"
        + "<div id=grow>plain</div><p>after</p><p id=gone>a row</p><p>the end</p></body></html>";

    private static void SetText(MutableDocument md, string id, string value) => StructuralEditEqualityTests.Find(md, id).FirstChild.SetData(value);

    // The version after the step is a later one than any seen before, on the same tree object; a layout from the change is one step of it.
    private static void Step(InteractivePage page, ref int last, bool? alone, string what, Action edit)
    {
        FragmentTree tree = page.Page.Fragments;
        string before = tree.Dump();
        Assert.Equal(last, tree.Version);
        int laid = page.Page.Updater!.ContainedLayouts;
        edit();
        page.Flush();
        Assert.Same(tree, page.Page.Fragments);
        Assert.NotEqual(before, tree.Dump());
        Assert.True(tree.Version > last, $"{what}: version {last} and then {tree.Version}, over other fragments");
        if (alone is { } expected)
        {
            BlockLayoutEngine.Why why = page.Page.Updater!.FromChangeRefusal;
            Assert.True(expected == (why == BlockLayoutEngine.Why.None && page.Page.Updater!.ContainedLayouts > laid), $"{what}: refused as {why}");
            Assert.True(!expected || tree.Version == last + 1, $"{what}: {tree.Version - last} steps of the version for one layout");
        }

        last = tree.Version;
    }

    [Fact]
    public void EveryLayoutThatWritesTheTreeMovesItsVersion()
    {
        MutableDocument md = MutableDocument.Parse(Page);
        InteractivePage page = InteractivePage.Create(md, StructuralEditEqualityTests.Options());
        page.Flush();
        int last = page.Page.Fragments.Version;
        for (int round = 0; round < 3; round++)
        {
            // After a layout of the page that notes nothing there may be no box to start at: which way a change goes is asserted on the fresh page.
            bool? alone = round == 0 ? true : null;
            Step(page, ref last, alone, "written over in place", () => SetText(md, "a", "two"));
            Step(page, ref last, alone, "other fragments than before", () => SetText(md, "a", "a text that is long enough to run on to a second line, because the page it stands in is not as wide as all of these words"));
            Step(page, ref last, alone, "two places in one layout", () =>
            {
                SetText(md, "b", "2");
                SetText(md, "c", "3");
            });
            Step(page, ref last, alone, "an overflow carried upward", () => SetText(md, "c", "a text that is long enough to run on below the box it stands in, because the page is not as wide as all of these words and the box is only two lines high, so that a third one reaches out of it below"));
            Step(page, ref last, null, "siblings moved", () => SetText(md, "grow", "a longer text that takes two lines, since it is wider than the page is and has to go on below the first of them"));
            Step(page, ref last, null, "a row taken out", () => StructuralEditEqualityTests.Find(md, "gone").SetAttribute("class", "hid"));

            // The whole page, into the spare tree and exchanged.
            Step(page, ref last, null, "the whole page", () => StructuralEditEqualityTests.Find(md, "grow").Parent.SetAttribute("style", "padding:" + (round + 1) + "px;width:" + (300 + round) + "px"));
            Step(page, ref last, null, "all of it back", () =>
            {
                foreach (string id in (string[])["a", "b", "c"])
                {
                    SetText(md, id, "one");
                }

                SetText(md, "grow", "plain");
                StructuralEditEqualityTests.Find(md, "gone").SetAttribute("class", string.Empty);
            });
        }
    }
}
