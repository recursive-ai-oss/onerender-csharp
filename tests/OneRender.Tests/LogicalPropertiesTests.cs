using System.Text;
using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS Logical Properties and Values Level 1: every flow-relative longhand and shorthand resolves to the physical property its element's
/// <c>writing-mode</c> and <c>direction</c> select (section 4), checked by writing the logical declaration and reading the physical one back.
/// </summary>
public class LogicalPropertiesTests
{
    private sealed record Mode(string Writing, string Dir, string BlockStart, string InlineStart);

    private static readonly Mode[] Modes =
    [
        new("horizontal-tb", "ltr", "top", "left"),
        new("horizontal-tb", "rtl", "top", "right"),
        new("vertical-lr", "ltr", "left", "top"),
        new("vertical-lr", "rtl", "left", "bottom"),
        new("vertical-rl", "ltr", "right", "top"),
        new("vertical-rl", "rtl", "right", "bottom"),
        new("sideways-rl", "ltr", "right", "top"),
        new("sideways-lr", "ltr", "left", "bottom"),
    ];

    private static string Opposite(string side) => side switch { "top" => "bottom", "bottom" => "top", "left" => "right", _ => "left" };

    public static TheoryData<int> ModeIndexes()
    {
        var d = new TheoryData<int>();
        for (int i = 0; i < Modes.Length; i++)
        {
            d.Add(i);
        }

        return d;
    }

    private static InteractivePage Page(string style)
    {
        string html = "<!DOCTYPE html><html><body style=\"margin:0\"><div style=\"width:600px;height:400px\"><div id=t style=\"" + style + "\"></div></div></body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
    }

    private static string? Read(string style, string property)
    {
        InteractivePage p = Page(style);
        return p.GetResolvedValue(p.Page.Document.GetElementById("t"), property);
    }

    [Theory]
    [MemberData(nameof(ModeIndexes))]
    public void LogicalLonghandsResolveToThePhysicalSideOfTheWritingMode(int index)
    {
        Mode m = Modes[index];
        string mode = "writing-mode:" + m.Writing + ";direction:" + m.Dir + ";";
        bool vertical = m.Writing != "horizontal-tb";
        var sides = new (string Logical, string Physical)[]
        {
            ("block-start", m.BlockStart), ("block-end", Opposite(m.BlockStart)), ("inline-start", m.InlineStart), ("inline-end", Opposite(m.InlineStart)),
        };
        var failures = new StringBuilder();
        int n = 3;
        foreach ((string logical, string physical) in sides)
        {
            n += 2;
            string px = n + "px";
            string[] families = ["margin", "padding", "scroll-margin", "scroll-padding"];
            foreach (string f in families)
            {
                Check(failures, mode + f + "-" + logical + ":" + px, f + "-" + physical, px, m, f + "-" + logical);
            }

            Check(failures, mode + "position:absolute;inset-" + logical + ":" + px, physical, px, m, "inset-" + logical);
            Check(failures, mode + "border-" + logical + "-width:" + px + ";border-" + logical + "-style:solid", "border-" + physical + "-width", px, m, "border-" + logical + "-width");
            Check(failures, mode + "border-" + logical + "-style:dashed", "border-" + physical + "-style", "dashed", m, "border-" + logical + "-style");
            Check(failures, mode + "border-" + logical + "-color:rgb(1, 2, 3)", "border-" + physical + "-color", "rgb(1, 2, 3)", m, "border-" + logical + "-color");
        }

        Check(failures, mode + "inline-size:111px", vertical ? "height" : "width", "111px", m, "inline-size");
        Check(failures, mode + "block-size:112px", vertical ? "width" : "height", "112px", m, "block-size");
        Check(failures, mode + "min-inline-size:11px", vertical ? "min-height" : "min-width", "11px", m, "min-inline-size");
        Check(failures, mode + "min-block-size:12px", vertical ? "min-width" : "min-height", "12px", m, "min-block-size");
        Check(failures, mode + "max-inline-size:511px", vertical ? "max-height" : "max-width", "511px", m, "max-inline-size");
        Check(failures, mode + "max-block-size:512px", vertical ? "max-width" : "max-height", "512px", m, "max-block-size");
        Check(failures, mode + "contain-intrinsic-inline-size:41px", vertical ? "contain-intrinsic-height" : "contain-intrinsic-width", "41px", m, "contain-intrinsic-inline-size");
        Check(failures, mode + "contain-intrinsic-block-size:42px", vertical ? "contain-intrinsic-width" : "contain-intrinsic-height", "42px", m, "contain-intrinsic-block-size");
        Check(failures, mode + "overflow-inline:scroll", vertical ? "overflow-y" : "overflow-x", "scroll", m, "overflow-inline");
        Check(failures, mode + "overflow-block:scroll", vertical ? "overflow-x" : "overflow-y", "scroll", m, "overflow-block");
        Check(failures, mode + "overscroll-behavior-inline:contain", vertical ? "overscroll-behavior-y" : "overscroll-behavior-x", "contain", m, "overscroll-behavior-inline");
        Check(failures, mode + "overscroll-behavior-block:contain", vertical ? "overscroll-behavior-x" : "overscroll-behavior-y", "contain", m, "overscroll-behavior-block");

        foreach ((string bl, string il) in new[] { ("start", "start"), ("start", "end"), ("end", "start"), ("end", "end") })
        {
            string b = bl == "start" ? m.BlockStart : Opposite(m.BlockStart);
            string i = il == "start" ? m.InlineStart : Opposite(m.InlineStart);
            string vert = b is "top" or "bottom" ? b : i;
            string horz = b is "left" or "right" ? b : i;
            Check(failures, mode + "border-" + bl + "-" + il + "-radius:13px", "border-" + vert + "-" + horz + "-radius", "13px", m, "border-" + bl + "-" + il + "-radius");
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    private static void Check(StringBuilder failures, string style, string physical, string want, Mode m, string label)
    {
        string? got = Read(style, physical);
        if (got != want)
        {
            failures.Append(m.Writing).Append('/').Append(m.Dir).Append(' ').Append(label).Append(" -> ").Append(physical).Append(": expected ").Append(want).Append(" got ").Append(got ?? "null").Append('\n');
        }
    }

    [Theory]
    [MemberData(nameof(ModeIndexes))]
    public void LogicalShorthandsExpandToTheirTwoSides(int index)
    {
        Mode m = Modes[index];
        string mode = "writing-mode:" + m.Writing + ";direction:" + m.Dir + ";";
        string bs = m.BlockStart, be = Opposite(m.BlockStart), isd = m.InlineStart, ie = Opposite(m.InlineStart);
        var failures = new StringBuilder();
        foreach (string f in new[] { "margin", "padding", "scroll-margin", "scroll-padding" })
        {
            Check(failures, mode + f + "-block:7px 9px", f + "-" + bs, "7px", m, f + "-block");
            Check(failures, mode + f + "-block:7px 9px", f + "-" + be, "9px", m, f + "-block");
            Check(failures, mode + f + "-inline:8px 10px", f + "-" + isd, "8px", m, f + "-inline");
            Check(failures, mode + f + "-inline:8px 10px", f + "-" + ie, "10px", m, f + "-inline");
            Check(failures, mode + f + "-inline:8px", f + "-" + ie, "8px", m, f + "-inline one value");
        }

        Check(failures, mode + "position:absolute;inset-block:7px 9px", bs, "7px", m, "inset-block");
        Check(failures, mode + "position:absolute;inset-block:7px 9px", be, "9px", m, "inset-block");
        Check(failures, mode + "position:absolute;inset-inline:8px 10px", isd, "8px", m, "inset-inline");
        Check(failures, mode + "position:absolute;inset-inline:8px 10px", ie, "10px", m, "inset-inline");
        Check(failures, mode + "position:absolute;inset:1px 2px 3px 4px", "top", "1px", m, "inset");

        Check(failures, mode + "border-block-width:3px 5px;border-style:solid", "border-" + bs + "-width", "3px", m, "border-block-width");
        Check(failures, mode + "border-block-width:3px 5px;border-style:solid", "border-" + be + "-width", "5px", m, "border-block-width");
        Check(failures, mode + "border-inline-width:3px 5px;border-style:solid", "border-" + isd + "-width", "3px", m, "border-inline-width");
        Check(failures, mode + "border-inline-width:3px 5px;border-style:solid", "border-" + ie + "-width", "5px", m, "border-inline-width");
        Check(failures, mode + "border-inline-style:dotted dashed", "border-" + isd + "-style", "dotted", m, "border-inline-style");
        Check(failures, mode + "border-inline-style:dotted dashed", "border-" + ie + "-style", "dashed", m, "border-inline-style");
        Check(failures, mode + "border-block-color:rgb(1, 2, 3) rgb(4, 5, 6)", "border-" + bs + "-color", "rgb(1, 2, 3)", m, "border-block-color");
        Check(failures, mode + "border-block-color:rgb(1, 2, 3) rgb(4, 5, 6)", "border-" + be + "-color", "rgb(4, 5, 6)", m, "border-block-color");
        Check(failures, mode + "border-inline:4px dotted rgb(1, 2, 3)", "border-" + isd + "-width", "4px", m, "border-inline");
        Check(failures, mode + "border-inline:4px dotted rgb(1, 2, 3)", "border-" + ie + "-style", "dotted", m, "border-inline");
        Check(failures, mode + "border-block:4px dotted rgb(1, 2, 3)", "border-" + be + "-color", "rgb(1, 2, 3)", m, "border-block");
        Check(failures, mode + "border-block-start:4px solid red", "border-" + bs + "-width", "4px", m, "border-block-start");
        Check(failures, mode + "border-inline-end:5px solid red", "border-" + ie + "-width", "5px", m, "border-inline-end");
        Assert.True(failures.Length == 0, failures.ToString());
    }

    [Fact]
    public void ALogicalAndAPhysicalDeclarationOfOneSideFollowTheCascadeOrder()
    {
        // CSS Cascade 4 section 6.4 (logical and physical properties of one group share a cascade, the later declaration wins), also across rules by specificity.
        Assert.Equal("30px", Read("padding-left:10px;padding-inline-start:30px", "padding-left"));
        Assert.Equal("10px", Read("padding-inline-start:30px;padding-left:10px", "padding-left"));
        Assert.Equal("30px", Read("padding-left:10px;padding-inline-start:30px;direction:rtl", "padding-right"));
        Assert.Equal("10px", Read("padding:10px;padding-inline-start:30px;padding-left:10px", "padding-left"));
    }

    // ------------------------------------------------------------------ reftests: the logical page paints what its physical twin paints

    private static RgbaImage Paint(string html, int w = 320, int h = 200) =>
        HtmlRender.ToImage("<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Arial,sans-serif}.p{background:#8cf;outline:1px solid #444}</style></head>" + html, new HtmlRenderOptions { Width = w, Height = h });

    private static void SameImage(RgbaImage a, RgbaImage b)
    {
        Assert.Equal(a.Width, b.Width);
        Assert.Equal(a.Height, b.Height);
        Assert.True(a.Pixels.AsSpan().SequenceEqual(b.Pixels), "the two pages paint differently");
    }

    // Rows are (logical declarations, physical declarations) for a box in a right-to-left, horizontal-tb page.
    public static TheoryData<string, string> RightToLeftTwins() => new()
    {
        { "margin-inline-start:30px;margin-inline-end:5px;margin-block-start:4px", "margin-right:30px;margin-left:5px;margin-top:4px" },
        { "padding-inline:3px 20px;padding-block:6px 2px;border:solid 1px red", "padding-right:3px;padding-left:20px;padding-top:6px;padding-bottom:2px;border:solid 1px red" },
        { "border-inline-start:6px solid red;border-inline-end:2px dashed green;border-block:3px solid navy", "border-right:6px solid red;border-left:2px dashed green;border-top:3px solid navy;border-bottom:3px solid navy" },
        { "position:absolute;inset-inline-start:12px;inset-block-end:3px;inline-size:90px;block-size:30px", "position:absolute;right:12px;bottom:3px;width:90px;height:30px" },
        { "border-start-start-radius:20px;border-end-start-radius:8px 4px;border-start-end-radius:2px", "border-top-right-radius:20px;border-bottom-right-radius:8px 4px;border-top-left-radius:2px" },
        { "text-align:start;inline-size:100px", "text-align:right;width:100px" },
        { "text-align:end;inline-size:100px", "text-align:left;width:100px" },
        { "float:inline-start;inline-size:40px;block-size:20px", "float:right;width:40px;height:20px" },
        { "float:inline-end;inline-size:40px;block-size:20px", "float:left;width:40px;height:20px" },
        { "margin-inline:auto 10px;inline-size:100px", "margin-right:auto;margin-left:10px;width:100px" },
    };

    [Theory]
    [MemberData(nameof(RightToLeftTwins))]
    public void ARightToLeftPageWithLogicalPropertiesPaintsLikeItsPhysicalTwin(string logical, string physical)
    {
        const string Wrap = "<body dir=rtl><div style=\"position:relative;height:150px\"><div class=p style=\"{0}\">text <b>box</b> of some words</div><p style=\"margin:60px 0 0\">after</p></div>";
        SameImage(Paint(string.Format(Wrap, logical)), Paint(string.Format(Wrap, physical)));
    }

    public static TheoryData<string, string, string> VerticalTwins() => new()
    {
        // vertical-rl: block-start is right, inline-start is top.
        { "writing-mode:vertical-rl", "margin-block-start:12px;margin-inline-start:7px;padding-block-end:5px;padding-inline-end:9px;border-block-start:4px solid red;border-inline-end:2px solid green;inline-size:80px;block-size:40px", "margin-right:12px;margin-top:7px;padding-left:5px;padding-bottom:9px;border-right:4px solid red;border-bottom:2px solid green;height:80px;width:40px" },
        // vertical-lr with rtl: block-start is left, inline-start is bottom.
        { "writing-mode:vertical-lr;direction:rtl", "margin-block-start:12px;margin-inline-start:7px;padding-block-end:5px;padding-inline-end:9px;border-block-start:4px solid red;border-inline-end:2px solid green;inline-size:80px;block-size:40px", "margin-left:12px;margin-bottom:7px;padding-right:5px;padding-top:9px;border-left:4px solid red;border-top:2px solid green;height:80px;width:40px" },
        { "writing-mode:sideways-lr", "margin-block-start:12px;margin-inline-start:7px;border-start-start-radius:15px;inline-size:80px;block-size:40px;background:#fc8", "margin-left:12px;margin-bottom:7px;border-bottom-left-radius:15px;height:80px;width:40px;background:#fc8" },
    };

    [Theory]
    [MemberData(nameof(VerticalTwins))]
    public void AVerticalBoxWithLogicalPropertiesPaintsLikeItsPhysicalTwin(string mode, string logical, string physical)
    {
        // The physical twin sits in a block of the same mode, so it is the declarations of the child alone that differ.
        const string Wrap = "<body><div style=\"{0};height:180px;width:300px;position:relative\"><div class=p style=\"{1}\">x</div></div>";
        SameImage(Paint(string.Format(Wrap, mode, logical)), Paint(string.Format(Wrap, mode, physical)));
    }

    // ------------------------------------------------------------------ right-to-left details of the native look

    private static int CountInk(RgbaImage img, int x0, int y0, int x1, int y1)
    {
        int n = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int o = ((y * img.Width) + x) * 4;
                if (img.Pixels[o] < 100 && img.Pixels[o + 1] < 100 && img.Pixels[o + 2] < 100)
                {
                    n++;
                }
            }
        }

        return n;
    }

    [Theory]
    [InlineData("disc")]
    [InlineData("circle")]
    [InlineData("square")]
    public void AnOutsideSymbolMarkerHangsBeyondTheRightEdgeOfARightToLeftItem(string type)
    {
        string ul = "<body dir=rtl><ul style=\"margin:0;padding:0 0 0 0;list-style:" + type + ";width:200px;margin-right:30px\"><li>item</li></ul>";
        RgbaImage img = Paint(ul, 260, 30);
        // The list's right edge is at x = 260 - 30; the symbol sits in the 30 px to its right and nothing is drawn on the left of the text.
        Assert.True(CountInk(img, 232, 0, 260, 30) >= 8, "no symbol right of the item");
        Assert.Equal(0, CountInk(img, 0, 0, 100, 30));
    }

    [Fact]
    public void ADropDownInARightToLeftPageHasItsArrowOnTheLeft()
    {
        RgbaImage img = Paint("<body dir=rtl><select style=\"width:120px\"><option>one</option></select>", 320, 40);
        // The select is 120 px wide against the right edge (x 200-320); the chevron's pixels are in its left 20 px.
        Assert.True(CountInk(img, 200, 0, 222, 40) >= 6, "no arrow on the left");
    }

    private static int[] Columns(RgbaImage img)
    {
        var cols = new int[img.Width];
        for (int x = 0; x < img.Width; x++)
        {
            cols[x] = CountInk(img, x, 6, x + 1, img.Height - 6);
        }

        return cols;
    }

    [Theory]
    [InlineData("date")]
    [InlineData("time")]
    public void ADateOrTimeInputKeepsItsFieldOrderAndIndicatorSideInARightToLeftPage(string type)
    {
        // The input's own border and padding mirror by a pixel, so the two pages are compared by where the ink is centred.
        string input = "<input type=" + type + " style=\"width:140px;box-sizing:border-box\">";
        int[] rtl = Columns(Paint("<body dir=rtl style=\"margin:0\"><div style=\"width:140px\">" + input + "</div>", 140, 40));
        int[] ltr = Columns(Paint("<body dir=ltr style=\"margin:0\"><div style=\"width:140px\">" + input + "</div>", 140, 40));
        // Mirrored fields or a mirrored indicator move the ink's centre by tens of pixels; a pixel of padding by about one.
        static double Centre(int[] c, out int total)
        {
            total = 0;
            double sum = 0;
            for (int x = 4; x < 136; x++)
            {
                total += c[x];
                sum += (double)c[x] * x;
            }

            return total == 0 ? 0 : sum / total;
        }

        double a = Centre(ltr, out int inkL), b = Centre(rtl, out int inkR);
        Assert.True(inkL > 40 && inkR > 40, "the field drew nothing");
        Assert.True(Math.Abs(a - b) < 3, "the ink moved from " + a + " to " + b);
    }
}
