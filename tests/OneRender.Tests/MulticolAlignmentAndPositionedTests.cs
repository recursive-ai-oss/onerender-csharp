using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>Columns over content that flex and grid alignment or positioning places away from where block flow would.</summary>
public sealed class MulticolAlignmentAndPositionedTests
{
    private const uint Lime = 0x00FF00, White = 0xFFFFFF;

    private static uint PixelAt(string body, int x, int y)
    {
        var fonts = FontProviders.CreateDefault();
        InteractivePage page = InteractivePage.Create("<!DOCTYPE html><style>body{margin:0;background:white}</style>" + body,
            new HtmlPageOptions(fonts) { ViewportWidth = 200, ViewportHeight = 200 });
        var list = new RetainedDisplayList();
        page.Repaint(new Painter(), list, new PaintOptions(200, 200) { Fonts = fonts });
        RgbaImage image = DisplayListRasterizer.Render(list.Current, 200, 200);
        int at = ((y * image.Width) + x) * 4;
        return (uint)((image.Pixels[at] << 16) | (image.Pixels[at + 1] << 8) | image.Pixels[at + 2]);
    }

    private const string Outer = "<div style='columns:2;column-gap:0;column-fill:auto;width:100px;height:100px;background:red'>";

    [Theory]
    // A positioned box in a grid that the cut leaves as laid out continues in the next column (CSS Break 3 section 5.1).
    [InlineData(Outer + "<div style='position:relative'><div style='display:grid;height:200px'><div style='position:absolute;width:50px;height:200px;background:lime'></div></div></div></div>")]
    // The room alignment leaves above a grid item can be cut, so the item starts the second column.
    [InlineData("<div style='position:relative;columns:2;column-gap:0;width:100px;height:100px;background:red'><div style='display:grid;grid-template-rows:200px'><div style='height:100px;background:lime;align-self:end'></div></div><div style='position:absolute;top:0;left:0;width:50px;height:100px;background:lime'></div></div>")]
    // Balancing holds a positioned box that reaches past a flow with no height of its own (CSS Multicol 1 section 7.1).
    [InlineData("<div style='columns:4;column-gap:0;width:100px;background:red'><div style='position:relative'><div style='position:absolute;width:25px;height:400px;background:lime'></div></div></div>")]
    // A positioned inline box is the containing block of a box that the columns cut.
    [InlineData("<div style='columns:2;column-gap:0;width:100px;background:red'><div><span style='position:relative'><div style='position:absolute;width:50px;height:200px;background:lime'></div></span></div></div>")]
    // A nested container is the containing block: the outer columns cut the box, its own columns do not.
    [InlineData(Outer + "<div style='columns:2;column-gap:0;position:relative'><div style='position:absolute;width:50px;height:200px;background:lime'></div></div></div>")]
    // The offset of a relative inline box split by a block moves that block without moving the breaks in it.
    [InlineData(Outer + "<span style='position:relative;top:50px'><div style='margin-top:-50px;height:200px;background:lime'></div></span></div>")]
    public void TheColumnsHoldTheWholeBox(string body)
    {
        Assert.Equal(Lime, PixelAt(body, 25, 50));
        Assert.Equal(Lime, PixelAt(body, 75, 50));
    }

    [Fact]
    public void ColumnsFilledUnderAMaximumHeightEndWithTheirContent()
    {
        const string body = "<div style='columns:2;column-gap:0;column-fill:auto;width:100px;max-height:150px;background:red'><div style='height:60px;background:lime'></div></div>";
        Assert.Equal(White, PixelAt(body, 75, 100));
    }

    // HTML section 15.3.13: the rendered legend is not column content, so the first column starts with what follows it.
    [Fact]
    public void AFieldsetsLegendStaysAboveItsColumns()
    {
        const string body = "<fieldset style='columns:2;column-gap:0;width:100px;margin:0;border:0;padding:0'><legend style='padding:0;width:50px;height:20px'></legend><div style='height:40px;background:lime'></div></fieldset>";
        Assert.Equal(Lime, PixelAt(body, 25, 30));
        Assert.Equal(Lime, PixelAt(body, 75, 30));
    }
}
