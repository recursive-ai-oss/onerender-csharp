using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>HTML section 15.5.5: an input of type file shows a file-selector button and a "No file chosen" label (measured on Chrome 156).</summary>
public class FileInputTests
{
    [Theory]
    [InlineData("", 253, 21)]
    [InlineData("font-size:20px", 379, 29)]
    [InlineData("font-size:10px", 190, 17)]
    [InlineData("width:100px", 100, 21)]
    [InlineData("padding:5px;border:3px solid red", 269, 37)]
    public void TheBoxTakesChromesDefaultSizeAndTheButtonSetsItsHeight(string style, double width, double height)
    {
        InteractivePage p = Ix.Page("<div style='margin:0'><input type=file id=f style='" + style + "'></div>", 600, 200);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "f"));
        Assert.Equal(width, r.Width, 0.6);
        Assert.Equal(height, r.Height, 0.6);
    }

    // Chrome: the button keeps a normal line whatever the input's line-height, and its margins are the author's, so a button with
    // negative margins as large as its padding adds nothing to the box.
    [Theory]
    [InlineData("font-size:16px;line-height:40px", "", 40)]
    [InlineData("appearance:none;font:16px/24px sans-serif;padding:6px 12px;border:1px solid", "#f::file-selector-button{padding:6px 12px;margin:-6px -12px;margin-right:12px;border:0}", 38)]
    public void TheButtonsLineAndMarginsDoNotGrowTheBox(string style, string css, double height)
    {
        InteractivePage p = Ix.Page("<style>" + css + "</style><div><input type=file id=f style='" + style + "'></div>", 600, 200);
        Assert.Equal(height, p.Layout.GetBoundingClientRect(Ix.Id(p, "f")).Height, 0.6);
    }

    // Chrome: line-height does not reach a menu list's widget, but applies once appearance is none.
    [Theory]
    [InlineData("", 21)]
    [InlineData("appearance:none", 38)]
    public void LineHeightAppliesToASelectWithoutAppearance(string appearance, double height)
    {
        InteractivePage p = Ix.Page("<select id=s style='font:16px/24px sans-serif;" + appearance + (height > 30 ? ";padding:6px 12px;border:1px solid" : "") + "'><option>a</select>", 600, 200);
        Assert.Equal(height, p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Height, 1.1);
    }

    [Fact]
    public void TheButtonAndLabelAreDrawnAndADisabledInputDiffers()
    {
        byte[] Render(string attr)
        {
            InteractivePage p = Ix.Page("<div style='padding:10px'><input type=file " + attr + "></div>", 300, 60);
            var list = new DisplayList();
            p.Page.Paint(list);
            return DisplayListRasterizer.Render(list, 300, 60).Pixels;
        }

        byte[] plain = Render(""), blank = Render("style='display:none'"), disabled = Render("disabled");
        Assert.False(plain.AsSpan().SequenceEqual(blank));
        Assert.False(plain.AsSpan().SequenceEqual(disabled));
        Assert.False(Render("multiple").AsSpan().SequenceEqual(plain));
    }

    // Chrome: padding and borders do not apply to a native checkbox, and line-height does not apply to a native button input.
    [Theory]
    [InlineData("<input type=checkbox id=f style='padding:6px;border:2px solid'>", 13, 13)]
    [InlineData("<input type=radio id=f style='display:block;width:30px;padding:6px 12px'>", 30, 13)]
    [InlineData("<input type=submit id=f value='' style='font:16px sans-serif;line-height:40px;height:auto;width:40px'>", 40, 24)]
    public void WidgetsIgnoreWhatTheNativeLookDoesNotTake(string html, double width, double height)
    {
        InteractivePage p = Ix.Page("<div>" + html + "</div>", 600, 200);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "f"));
        Assert.Equal(width, r.Width, 0.6);
        Assert.Equal(height, r.Height, 1.1);
    }

    // Chrome: a block-level field gives the inline-block around it the baseline of its text.
    [Fact]
    public void ABlockFieldGivesItsInlineBlockABaseline()
    {
        InteractivePage p = Ix.Page("<div id=f style='font:16px/24px sans-serif'><div style='display:inline-block'><input style='display:block;font:inherit;padding:6px;border:1px solid'></div></div>", 600, 200);
        Assert.Equal(38, p.Layout.GetBoundingClientRect(Ix.Id(p, "f")).Height, 0.6);
    }
}
