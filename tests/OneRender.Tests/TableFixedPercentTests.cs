using System.Linq;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Tests.Support;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>Column widths of a fixed table layout where lengths and percentages do not add up to the table; numbers observed in Chrome.</summary>
public class TableFixedPercentTests
{
    [Theory]
    [InlineData("32px|100%", "32,368")]
    [InlineData("32px|50%", "200,200")]
    [InlineData("100px|80%", "100,300")]
    [InlineData("100px|50%|50%", "100,150,150")]
    [InlineData("100px|80%|auto", "100,300,0")]
    [InlineData("30%|10%", "300,100")]
    [InlineData("32px|64px|25%", "100,200,100")]
    [InlineData("32px|0%", "400,0")]
    [InlineData("0px|50%", "0,400")]
    public void ColumnsShareTheTable(string columns, string widths)
    {
        string[] given = columns.Split('|');
        string cells = string.Concat(given.Select((w, i) => $"<div id=c{i} style='display:table-cell;width:{w}'></div>"));
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><body style='margin:0'><div style='display:table;table-layout:fixed;width:400px;height:10px'>" + cells,
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        Assert.Equal(widths, string.Join(',', given.Select((_, i) => p.Layout.GetBoundingClientRect(Ix.Id(p, "c" + i)).Width.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }
}
