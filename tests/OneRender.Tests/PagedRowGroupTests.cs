using System.Linq;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Paged;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>On each page of a broken table a row group's box holds the rows there and no more.</summary>
public sealed class PagedRowGroupTests
{
    [Theory]
    [InlineData("", 0)]
    [InlineData("<thead><tr style='height:30px'><th style='padding:0'>h</th></tr></thead>", 30)]
    public void ARowGroupGoesFromItsFirstRowToItsLast(string head, double reserved)
    {
        string rows = string.Concat(Enumerable.Repeat("<tr style='height:30px'><td style='padding:0'>r</td></tr>", 9));
        PagedDocument doc = PagedDocument.Create(
            "<!doctype html><style>@page{size:300px 200px;margin:20px}body{margin:0}</style><table style='border-collapse:collapse;width:100%'>" + head + "<tbody>" + rows + "</tbody></table>",
            new PagedOptions(FontProviders.CreateDefault()));

        var groups = new List<(double Top, double Height, double Rows)>();
        Collect(doc.Content.Fragments.Root, groups);

        Assert.True(groups.Count >= 2);
        foreach ((double top, double height, double total) in groups)
        {
            Assert.Equal(total, height, 0.5);
        }

        Assert.Equal(reserved, groups[1].Top, 0.5);
    }

    // 20 rows of 40 px on pages of 400 px with a repeated group of 99 px: a row is cut 21 px into the first page's room.
    [Theory]
    [InlineData("thead", 99)]
    [InlineData("tfoot", 0)]
    public void ARowCutByThePageEndStopsShortOfTheRoomForRepeatedGroups(string group, double top)
    {
        string rows = string.Concat(Enumerable.Repeat("<tr><td style='padding:0'><div style='height:40px'>r</div></td></tr>", 20));
        PagedDocument doc = PagedDocument.Create(
            "<!doctype html><style>@page{size:300px 440px;margin:20px}body{margin:0}</style><table style='border-collapse:collapse;width:100%'><" + group +
            "><tr><td style='padding:0'><div style='height:99px'>g</div></td></tr></" + group + "><tbody>" + rows + "</tbody></table>",
            new PagedOptions(FontProviders.CreateDefault()));

        var groups = new List<(double Top, double Height, double Rows)>();
        Collect(doc.Content.Fragments.Root, groups);

        Assert.Equal([301, 299, 200], groups.Select(g => Math.Round(g.Height)));
        Assert.All(groups, g => Assert.Equal(top, g.Top, 0.5));
    }

    // Content of a table that is in no row is in an anonymous row group, and its header repeats over it like over rows.
    [Fact]
    public void AHeaderRepeatsOverContentThatIsInNoRow()
    {
        HtmlPage page = HtmlPage.Create(
            "<!doctype html><div style='columns:4;column-fill:auto;gap:0;width:100px;height:100px'><div style='display:table'>" +
            "<div style='display:table-header-group;break-inside:avoid'><div style='height:20px'></div></div><div style='width:25px;height:320px'></div></div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()));

        Assert.Equal(3, Repeated(page.Fragments.Root));
    }

    [Fact]
    public void ARepeatedHeaderLeavesOutWhatIsPositionedAgainstABoxOutsideItsTable()
    {
        HtmlPage page = HtmlPage.Create(
            "<!doctype html><div style='columns:4;column-fill:auto;gap:0;width:100px;height:100px'><div style='display:table'>" +
            "<div style='display:table-header-group;break-inside:avoid'><div style='height:20px'><div id=a style='position:absolute'>PASS</div></div></div>" +
            "<div style='width:25px;height:320px'></div></div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()));

        Assert.Equal(3, Repeated(page.Fragments.Root));
        Assert.Equal(1, Absolute(page.Fragments.Root));
    }

    private static int Absolute(Fragment f)
    {
        int count = f.Kind == FragmentKind.Box && f.Box.Values.Position == PositionKind.Absolute ? 1 : 0;
        for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            count += Absolute(c);
        }

        return count;
    }

    private static int Repeated(Fragment f)
    {
        if ((f.Traits & FragmentTraits.Repeated) != 0 && f.Kind == FragmentKind.Box && f.Box.Context == FormattingContext.TableHeaderGroup)
        {
            return 1;
        }

        int count = 0;
        for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            count += Repeated(c);
        }

        return count;
    }

    private static void Collect(Fragment f, List<(double, double, double)> groups)
    {
        if (f.Kind == FragmentKind.Box && f.Box.Context == FormattingContext.TableRowGroup && (f.Traits & FragmentTraits.Repeated) == 0)
        {
            double total = 0;
            for (Fragment row = f.FirstChild; !row.IsNull; row = row.NextSibling)
            {
                total += row.BorderBox.Height;
            }

            groups.Add((f.BorderBox.Y, f.BorderBox.Height, total));
        }

        for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            Collect(c, groups);
        }
    }
}
