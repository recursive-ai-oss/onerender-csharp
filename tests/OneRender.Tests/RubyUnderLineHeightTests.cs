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
}
