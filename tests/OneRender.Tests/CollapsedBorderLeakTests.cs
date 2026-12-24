using System.Linq;
using OneRender.Image;
using OneRender.Paged;
using OneRender.Painting;
using OneRender.TestSupport;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Collapsed table borders (CSS2 §17.6.2) belong to the table and its cells only. A box that is not a cell must paint its own
/// border style, widths and radii, however the table around it was laid out.
/// </summary>
public class CollapsedBorderLeakTests
{
    // A table inside a flex item is laid out more than once (to learn its size, then for real); the first pass's fragments are
    // discarded and their indices reused by later boxes.
    private const string Page = """
        <!doctype html>
        <style>
          body { margin: 16px }
          .card { display: flex }
          table { border-collapse: collapse }
          tr { border-bottom: 1px solid #555 }
          td { padding: 8px }
          button { display: inline-flex; width: 28px; height: 28px; padding: 0 }
          span { display: inline-flex; padding: 0 8px; height: 22px; align-items: center; border: 1px solid #aaa; border-radius: 999px }
        </style>
        <div class="card">
          <table>
            <tr><td><button><svg width="16" height="16"></svg></button></td></tr>
            <tr><td><button><svg width="16" height="16"></svg></button></td></tr>
            <tr><td><span>Succeeded</span></td><td></td></tr>
          </table>
        </div>
        """;

    private static DisplayList Paint(string html)
    {
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };
        HtmlPage page = HtmlPage.Create(html, options);
        var list = new DisplayList();
        page.Paint(list);
        return list;
    }

    private static void AssertSolid(BorderSide s, float width)
    {
        Assert.Equal(width, s.Width);
        Assert.Equal(BorderStyle.Solid, s.Style);
    }

    [Fact]
    public void AnInlineBoxInACollapsedTableKeepsAllFourBordersAndItsRadii()
    {
        DisplayList list = Paint(Page);
        int pills = 0;
        int rounded = 0;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind != ItemKind.Border || it.Radii.TopLeftX <= 0)
            {
                continue;
            }

            // Every rounded box here (the pill and the two buttons) is not a table part and paints all four of its own sides.
            rounded++;
            Assert.True(it.BorderTop.Width > 0 && it.BorderRight.Width > 0 && it.BorderBottom.Width > 0 && it.BorderLeft.Width > 0);
            if (it.Radii.TopLeftX != 12f)
            {
                continue;
            }

            pills++;
            AssertSolid(it.BorderTop, 1);
            AssertSolid(it.BorderRight, 1);
            AssertSolid(it.BorderBottom, 1);
            AssertSolid(it.BorderLeft, 1);
            Assert.Equal(12f, it.Radii.BottomRightY);
        }

        Assert.Equal(1, pills);
        Assert.Equal(3, rounded);
    }

    // ---- audit: other places a collapsed-table border could be applied to a box that is not a cell ----

    [Fact]
    public void ABoxAfterATrialLaidOutTableKeepsItsOwnBordersWhenTheRowsAreTall()
    {
        // Flex items are laid out once to learn their size and again for real; each item below follows a table, and every box
        // after it must keep its own style.
        const string Html = """
            <!doctype html>
            <style>
              body { margin: 0 } .row { display: flex }
              table { border-collapse: collapse } td { border: 2px solid #333; padding: 4px }
              .b { width: 30px; height: 20px; border: 3px dashed #00f; border-radius: 5px; background: #eee; outline: 1px solid red }
            </style>
            <div class="row"><table><tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr></table>
              <div class="b"></div><div class="b"></div></div>
            <div class="row"><div class="b"></div><table><tr><td>a</td></tr></table><div class="b"></div></div>
            """;
        DisplayList list = Paint(Html);
        int dashed = 0;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.Border && it.BorderTop.Style == BorderStyle.Dashed)
            {
                dashed++;
                Assert.Equal(3f, it.BorderLeft.Width);
                Assert.Equal(BorderStyle.Dashed, it.BorderRight.Style);
                Assert.Equal(5f, it.Radii.TopLeftX);
            }
        }

        Assert.Equal(4, dashed);
    }

    [Fact]
    public void ACollapsedTableInACleanBlockPaintsLikeAFreshOneAfterASiblingChanges()
    {
        // Blocks that hold a table are never copied from the earlier layout (a reuse hazard), so the collapsed borders are
        // recomputed; the result must still equal a fresh layout, border items included.
        static LivePage Build(string siblingCss, out StyledNode sibling)
        {
            var tree = new StyledTree();
            StyledNode root = tree.AddRoot("div", GameUiScene.Declaration("display:block;width:400px;"));
            StyledNode mid = tree.AddElement(root, "div", GameUiScene.Declaration("display:flow-root;"));
            StyledNode table = tree.AddElement(mid, "div", GameUiScene.Declaration("display:table;border-collapse:collapse;"));
            StyledNode row = tree.AddElement(table, "div", GameUiScene.Declaration("display:table-row;"));
            for (int i = 0; i < 2; i++)
            {
                StyledNode cell = tree.AddElement(row, "div", GameUiScene.Declaration("display:table-cell;border:2px solid #333;padding:4px;width:40px;height:20px;"));
                StyledNode pill = tree.AddElement(cell, "div", GameUiScene.Declaration("display:block;border:1px solid #aaa;border-radius:8px;height:10px;"));
                _ = pill;
            }

            sibling = tree.AddElement(root, "div", GameUiScene.Declaration(siblingCss));
            return new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        }

        LivePage live = Build("display:block;height:20px;", out StyledNode sib);
        live.Styled.SetDeclaration(sib, GameUiScene.Declaration("display:block;height:30px;"));
        live.Flush();
        live.Styled.SetDeclaration(sib, GameUiScene.Declaration("display:block;height:35px;"));
        live.Flush();
        LivePage fresh = Build("display:block;height:35px;", out _);
        Assert.Equal(EditSession.Snapshot(fresh), EditSession.Snapshot(live));
    }

    [Fact]
    public void BoxesAfterACollapsedTableSplitAcrossPagesKeepTheirOwnBorders()
    {
        // Fragmentation creates pieces of the table's boxes and moves fragments between pages; the pieces take new fragment slots.
        string rows = string.Concat(Enumerable.Repeat("<tr><td>row</td><td>cell</td></tr>", 12));
        PagedDocument d = PagedDocument.Create(
            "<!DOCTYPE html><html><head><style>@page{size:200px 120px;margin:10px}html,body{margin:0}" +
            "table{border-collapse:collapse}tr{border-bottom:1px solid #555}td{padding:6px;border:1px solid #333}" +
            ".b{display:inline-flex;height:10px;padding:0 4px;border:2px dashed #00f;border-radius:4px}</style></head><body>" +
            "<table>" + rows + "</table><span class='b'>x</span> <span class='b'>y</span> <span class='b'>z</span></body></html>",
            new PagedOptions(FontProviders.CreateDefault()));
        Assert.True(d.PageCount >= 2);
        var list = new DisplayList();
        d.PaintContent(list);
        int dashed = 0;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.Border && it.BorderTop.Style == BorderStyle.Dashed)
            {
                dashed++;
                Assert.Equal(2f, it.BorderLeft.Width);
                Assert.Equal(2f, it.BorderRight.Width);
                Assert.Equal(4f, it.Radii.TopLeftX);
            }
        }

        Assert.Equal(3, dashed);
    }

    [Fact]
    public void ASolidBorderReachesAcrossEmptyRowsToTheNextRowWithCells()
    {
        // Only the nearest rows with cells on either side decide how far the border reaches.
        const string Row = "<tr><td>a</td></tr>";
        const string Empty = "<tr style=height:2px></tr><tr style=height:2px></tr>";
        DisplayList list = Paint("<!DOCTYPE html><style>table{border-collapse:collapse}td{border:10px solid;padding:0}</style><table>" + Row + Empty + Row + Empty + Row + "</table>");
        var reaches = new List<float>();
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && it.Rect.Height is > 0 and <= 10)
            {
                reaches.Add(it.Rect.Height);
            }
        }

        // Two gaps, each reached into from above and from below.
        Assert.Equal(4, reaches.Count);
        Assert.All(reaches, h => Assert.Equal(reaches[0], h));
    }
}
