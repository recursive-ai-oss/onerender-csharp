using System.IO;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The first 160 swatches of a grid of 3 px outset borders, against Chrome 156's capture of the same page (testdata/bevel): the lit and
/// shaded sides, and the pixel on each corner's diagonal, which blends the two sides' shades with each other (and is the lit shade itself
/// where the two sides share it) instead of letting the page show through the seam.
/// </summary>
public class BevelGridTests
{
    private const string Colors = "000000 000005 00000a 00000f 000014 000019 00001e 000023 000028 00002d 000032 000037 00003c 000041 000046 00004b 000050 000055 00005a 00005f 000064 000069 00006e 000073 000078 00007d 000082 000087 00008c 000091 000096 00009b 0000a0 0000a5 0000aa 0000af 0000b4 0000b9 0000be 0000c3 0000c8 0000cd 0000d2 0000d7 0000dc 0000e1 0000e6 0000eb 0000f0 0000f5 0000fa 0000ff 000500 000a00 000f00 001400 001900 001e00 002300 002800 002d00 003200 003700 003c00 004100 004600 004b00 005000 005500 005a00 005f00 006400 00667c 006900 006e00 007300 007800 007d00 008200 00845e 008700 008b14 008c00 009100 009600 009b00 00a000 00a500 00aa00 00af00 00b400 00b900 00be00 00c300 00c800 00cd00 00d200 00d700 00dc00 00e100 00e600 00eb00 00f000 00f500 00fa00 00ff00 01367e 01c89d 02037d 029ed7 033073 03b134 043409 047c2e 04ebd9 04ec49 050000 050505 053a92 056378 05986e 05c892 0608c5 06791c 068bdc 0721e0 0803e2 086992 087e9c 088fb4 08d354 090e53 094ed3 0955e9 09917b 09acdb 09d945 0a0000 0a0a0a 0a32fa 0a4799 0a8260 0b23cc 0bd84a 0c8ad0 0caa1a 0cdfab 0d1a7f 0d7d09 0dd494 0e8089 0eac3c 0ecd71 0f0000 0f0f0f 0f3d7d 0f93b1 1083eb 108cc9 10ebd4";

    [Fact]
    public void OutsetBordersMatchChromePixelForPixelWithinRounding()
    {
        string html = "<!doctype html><html><head><meta charset=utf-8><style>body{margin:0;background:#fff;width:400px;font-size:0}i{display:inline-block;box-sizing:border-box;width:10px;height:10px;border:3px outset;margin:0}</style></head><body>";
        foreach (string c in Colors.Split(' '))
        {
            html += "<i style=\"border-color:#" + c + "\"></i>";
        }

        RgbaImage ours = HtmlRender.ToImage(html + "</body></html>", new HtmlRenderOptions { Width = 400, Height = 40 });
        OneImage.Rgba32[] chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", "bevel", "chrome-outset-grid.png")).ToArray<OneImage.Rgba32>();
        int bad = 0;
        for (int n = 0; n < 400 * 40; n++)
        {
            int i = n * 4;
            if (Math.Abs(ours.Pixels[i] - chrome[n].R) > 3 || Math.Abs(ours.Pixels[i + 1] - chrome[n].G) > 3 || Math.Abs(ours.Pixels[i + 2] - chrome[n].B) > 3)
            {
                bad++;
            }
        }

        Assert.True(bad <= 16, bad + " of 16000 pixels differ from Chrome's");
    }
}
