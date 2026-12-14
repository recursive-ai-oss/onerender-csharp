using System.Linq;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

// A line-clamp: auto container whose lines were cut keeps the block size its max-height allows, as in Chrome 156 (CSS Overflow 4 section 5.2),
// not the height of the lines that stayed. The sizes below are Chrome's.
public class LineClampBlockSizeTests
{
    private const string Style = "body{margin:0}.c{font:16px/32px Liberation Serif;white-space:pre;margin:10px 0 0 0;line-clamp:auto}";

    private static double HeightOf(string body, string maxHeight)
    {
        string html = "<!DOCTYPE html><html><head><style>" + Style + "</style></head><body><div class=c style='max-height:" + maxHeight + "'>" + body + "</div></body></html>";
        return GeometryProbe.LayOut(html, null, null, 1280, 720, FontProviders.ForCurrentThread()).First(b => b.Path == "0/1/0").Height;
    }

    [Fact]
    public void ACutBlockKeepsItsMaxHeightWhereWholeLinesDoNotFillIt()
    {
        string eight = "L1\nL2\nL3\nL4\nL5\nL6\nL7\nL8";
        Assert.Equal(200, HeightOf(eight, "200px"));
        Assert.Equal(192, HeightOf(eight, "192px"));
    }

    [Fact]
    public void ACutBlockWithAnAnnotationUnderItsFifthLineKeepsItsMaxHeight()
    {
        const string Style2 = "ruby{ruby-position:under}rt{font:32px/32px Liberation Sans}";
        string html = "<!DOCTYPE html><html><head><style>" + Style + Style2 + "</style></head><body><div class=c style='max-height:250px'>L1\nL2\nL3\nL4\n<ruby>L5<rt>X</rt></ruby>\nL6\nL7\nL8</div></body></html>";
        Assert.Equal(250, GeometryProbe.LayOut(html, null, null, 1280, 720, FontProviders.ForCurrentThread()).First(b => b.Path == "0/1/0").Height);
    }
}
