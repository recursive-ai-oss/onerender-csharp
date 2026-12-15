using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using OneRender.Image;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

// Lines that carry an annotation under the base (ruby-position: under), as measured in Chrome 156 with Liberation Sans: the heights of the
// lines, the annotation rows and what follows them (CSS Ruby 1 section 4, CSS Inline 3 line heights). The expected boxes are Chrome's own
// border boxes; a box may differ by max(1 px, 0.5% of its extent).
public class RubyUnderLineHeightTests
{
    public static TheoryData<string> Cases => ["under-line-heights", "under-line-heights-open"];

    [Theory]
    [MemberData(nameof(Cases))]
    public void EveryBoxIsWhereChromeHasIt(string name)
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "testdata", "ruby-under");
        // The reference browser does not implement line-clamp: auto, so the boxes it measured are those of the unclamped page; clamping is
        // CSS Overflow 4 behaviour and is tested in LineClampTests.
        string html = File.ReadAllText(Path.Combine(dir, name + ".html")).Replace("line-clamp:auto;", "");
        using JsonDocument expect = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, name + ".json")));

        var boxList = GeometryProbe.LayOut(html, null, null, 1280, 720, FontProviders.ForCurrentThread());
        Dictionary<string, ElementBox> boxes = boxList.ToDictionary(b => b.Path);

        var bad = new List<string>();
        foreach (JsonElement e in expect.RootElement.GetProperty("expect").GetProperty("elements").EnumerateArray())
        {
            string path = e.GetProperty("path").GetString()!;
            Assert.True(boxes.TryGetValue(path, out ElementBox r), path);
            double[] want = [.. e.GetProperty("box").EnumerateArray().Select(v => v.GetDouble())];
            double[] got = [r.X, r.Y, r.Width, r.Height];
            for (int i = 0; i < 4; i++)
            {
                double extent = i < 2 ? Math.Max(Math.Abs(want[i]), 1) : want[i];
                if (Math.Abs(got[i] - want[i]) > Math.Max(1, 0.005 * extent))
                {
                    bad.Add($"{path} <{e.GetProperty("tag").GetString()}> {"xywh"[i]} {got[i]} (Chrome {want[i]})");
                }
            }
        }

        Assert.True(bad.Count == 0, string.Join('\n', bad));
    }

    // A font whose content area is exactly its em (Ahem, the web-platform tests' square-glyph font, testdata/fonts/Ahem.ttf) lets the annotation reach into the next line by no more than its half-leading: the
    // line grows by the annotation less that and the half-leading below (CSS Ruby 1 section 4). Heights are Chrome 156's, measured with a
    // 300 px wide div holding "xyz" with a half-size annotation, then a break and "def" (or nothing).
    [Theory]
    [InlineData(20, "1em", 50, 30)]
    [InlineData(20, "24px", 54, 32)]
    [InlineData(20, "30px", 60, 35)]
    [InlineData(20, "20px", 50, 30)]
    [InlineData(16, "24px", 48, 28)]
    [InlineData(16, "30px", 60, 31)]
    public void AnnotationOfAFontWithoutExtraContentAreaTakesNoReachIntoTheNextLine(int size, string lineHeight, double more, double last)
    {
        string style = $"width:300px;font:{size}px/{lineHeight} Ahem";
        string rt = $"<rt style='font-size:{size / 2}px'>XYZ</rt>";
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>@font-face{font-family:Ahem;src:url(Ahem.ttf)}body{margin:0}ruby{ruby-position:under}</style></head><body>"
            + $"<div style='{style}'><ruby>xyz{rt}</ruby><br><span>def</span></div><div style='{style}'><ruby>xyz{rt}</ruby></div></body></html>";
        Dictionary<string, ElementBox> boxes = GeometryProbe.LayOut(html, new Uri("http://test.invalid/"), u => u.AbsolutePath.EndsWith("Ahem.ttf", StringComparison.Ordinal) ? File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "fonts", "Ahem.ttf")) : null, 800, 600, FontProviders.ForCurrentThread()).ToDictionary(b => b.Path);
        Assert.Equal(more, boxes["0/1/0"].Height, 0.5);
        Assert.Equal(last, boxes["0/1/1"].Height, 0.5);
    }
}
