using System.Globalization;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tests.Support;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

public class TabSizeKitTests
{
    [Fact]
    public void TabSizesMatchChrome()
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>body{margin:0;font:16px/20px Liberation Sans}</style></head><body>"
            + "<div style='white-space:pre;tab-size:8'><span id=s0>a\tb\t\tc</span></div><div style='white-space:pre;tab-size:4'><span id=s1>a\tb\t\tc</span></div><div style='white-space:pre;tab-size:0'><span id=s2>a\tb\t\tc</span></div><div style='white-space:pre;tab-size:1'><span id=s3>a\tb\t\tc</span></div><div style='white-space:pre;tab-size:20px'><span id=s4>a\tb\t\tc</span></div><div style='white-space:pre;tab-size:2em'><span id=s5>a\tb\t\tc</span></div></body></html>";
        Pipeline p = Pipeline.FromHtml(html, 1280, 800);
        var f = new FragmentTree(p.Boxes);
        new BlockLayoutEngine().Layout(p.Boxes, new LayoutInput(1280, double.NaN, FontProviders.ForCurrentThread()), f);
        // Chrome 156 widths of the span around "a<tab>b<tab><tab>c" at 16px Liberation Sans: tab-size 8, 4, 0, 1, 20px, 2em.
        double[] want = { 114.6875, 61.3438, 25.8125, 39.125, 68, 104 };
        for (int i = 0; i < 6; i++)
        {
            Assert.True(f.TryGetBorderBox(p.Document.GetElementById("s" + i), out Rect r));
            Assert.InRange(r.Width, want[i] - 0.5, want[i] + 0.5);
        }
    }
}
