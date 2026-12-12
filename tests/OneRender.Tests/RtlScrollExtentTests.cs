using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Scroll sizes and the reachable scroll range of right-to-left pages and boxes, as a browser reports them (CSSOM View §6, CSS Overflow 3 §2.2):
/// the scroll origin is the right edge, so overflow to the left is scrollable and positions run negative, while overflow past the right edge is not.
/// Each case is a hand-written page; the expected numbers are what Chrome 156 reports for it at 400 x 300 with scrollbars hidden
/// (<c>tools/shot/metrics.sh</c> compares them again). Columns: scrollWidth, scrollHeight, clientWidth, clientHeight, then the scroll position
/// after scrolling as far left and up, and as far right and down, as possible.
/// </summary>
public class RtlScrollExtentTests
{
    private static void Check(string html, params (string Id, int Sw, int Sh, int Cw, int Ch, int MinL, int MinT, int MaxL, int MaxT)[] expected)
    {
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden });
        var problems = new List<string>();
        foreach (var e in expected)
        {
            var node = e.Id == "html" ? p.Page.Document.DocumentElement : p.Page.Document.GetElementById(e.Id);
            LayoutQueries q = p.Layout;
            p.ScrollTo(node, new ScrollToOptions { Left = -99999, Top = -99999 });
            (double minL, double minT) = (Math.Round(q.ScrollLeft(node)), Math.Round(q.ScrollTop(node)));
            p.ScrollTo(node, new ScrollToOptions { Left = 99999, Top = 99999 });
            (double maxL, double maxT) = (Math.Round(q.ScrollLeft(node)), Math.Round(q.ScrollTop(node)));
            string got = $"{q.ScrollWidth(node)},{q.ScrollHeight(node)},{q.ClientWidth(node)},{q.ClientHeight(node)},{minL},{minT},{maxL},{maxT}";
            string want = $"{e.Sw},{e.Sh},{e.Cw},{e.Ch},{e.MinL},{e.MinT},{e.MaxL},{e.MaxT}";
            if (got != want)
            {
                problems.Add($"{e.Id}: {got} want {want}");
            }
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    [Fact]
    public void PageR1Carousel() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}.b{width:100px;height:20px;background:#08f}</style><div dir=rtl style="width:300px"><div id=vp style="overflow:hidden"><div id=track style="display:flex;margin-inline-start:-16px"><div id=i1 style="flex:0 0 100%;height:20px;background:#08f"></div><div id=i2 style="flex:0 0 100%;height:20px;background:#f80"></div><div id=i3 style="flex:0 0 100%;height:20px;background:#0f8"></div></div></div></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("vp", 932, 20, 300, 20, -632, 0, 0, 0),
        ("track", 948, 20, 316, 20, 0, 0, 0, 0),
        ("i1", 316, 20, 316, 20, 0, 0, 0, 0),
        ("i2", 316, 20, 316, 20, 0, 0, 0, 0),
        ("i3", 316, 20, 316, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR10InnerRtl() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}</style><div dir=rtl id=d style="width:300px"><div id=w style="width:500px;height:20px;background:#08f"></div></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("d", 500, 20, 300, 20, 0, 0, 0, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR11FlexReverse() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}.b{width:150px;height:150px;flex:none;background:#08f}</style><div id=s1 style="display:flex;flex-direction:row-reverse;overflow:auto;width:200px;height:60px"><div class=b style="height:20px"></div><div class=b style="height:20px"></div></div>
<div id=s2 style="display:flex;flex-direction:column-reverse;overflow:auto;width:200px;height:100px"><div class=b></div><div class=b></div></div>
<div id=s3 dir=rtl style="display:flex;flex-direction:row-reverse;overflow:auto;width:200px;height:60px"><div class=b style="height:20px"></div><div class=b style="height:20px"></div></div>
<div id=s4 dir=rtl style="display:flex;flex-direction:column-reverse;overflow:auto;width:200px;height:100px"><div class=b></div><div class=b></div></div>
<div id=s5 dir=rtl style="display:flex;flex-direction:column;overflow:auto;width:200px;height:100px"><div class=b></div><div class=b></div></div>
<div id=s6 style="display:flex;flex-direction:row;overflow:auto;width:200px;height:60px;justify-content:flex-end"><div class=b style="height:20px"></div><div class=b style="height:20px"></div></div>
<div id=s7 dir=rtl style="display:flex;flex-direction:row;overflow:auto;width:200px;height:60px;justify-content:flex-end"><div class=b style="height:20px"></div><div class=b style="height:20px"></div></div>
""",
        ("html", 400, 540, 400, 300, 0, 0, 0, 240),
        ("s1", 300, 60, 200, 60, -100, 0, 0, 0),
        ("s2", 200, 300, 200, 100, 0, -200, 0, 0),
        ("s3", 300, 60, 200, 60, 0, 0, 100, 0),
        ("s4", 200, 300, 200, 100, 0, -200, 0, 0),
        ("s5", 200, 300, 200, 100, 0, 0, 0, 200),
        ("s6", 200, 60, 200, 60, 0, 0, 0, 0),
        ("s7", 200, 60, 200, 60, 0, 0, 0, 0));

    [Fact]
    public void PageR12BodyVertical() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}</style><body style="writing-mode:vertical-rl"><div id=w style="width:20px;height:500px;background:#08f"></div><div style="width:20px;height:500px;background:#08f"></div><div style="width:20px;height:500px;background:#08f"></div>
""",
        ("html", 400, 500, 400, 300, 0, 0, 0, 200),
        ("w", 20, 500, 20, 500, 0, 0, 0, 0));

    [Fact]
    public void PageR13GridRtl() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}</style><div id=s dir=rtl style="display:grid;grid-template-columns:150px 150px;overflow:auto;width:200px;height:60px"><div style="height:20px;background:#08f"></div><div style="height:20px;background:#f80"></div></div>
<div id=s2 dir=rtl style="overflow:auto;width:200px;height:60px;padding:10px;border:5px solid"><div id=w2 style="width:500px;height:20px;background:#08f"></div></div>
<div id=s3 dir=rtl style="overflow:scroll;width:200px;height:60px"><div id=w3 style="width:500px;height:20px;background:#08f"></div></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("s", 300, 60, 200, 60, -100, 0, 0, 0),
        ("s2", 520, 80, 220, 80, -300, 0, 0, 0),
        ("w2", 500, 20, 500, 20, 0, 0, 0, 0),
        ("s3", 500, 60, 200, 60, -300, 0, 0, 0),
        ("w3", 500, 20, 500, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR2DocRtl() => Check("""
<!doctype html><html dir=rtl><meta charset=utf-8><style>html,body{margin:0}</style><div id=w style="width:500px;height:20px;background:#08f"></div>
""",
        ("html", 500, 300, 400, 300, -100, 0, 0, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR2bDocRtlAbs() => Check("""
<!doctype html><html dir=rtl><meta charset=utf-8><style>html,body{margin:0}</style><div id=w style="position:absolute;left:-100px;top:0;width:100px;height:20px;background:#08f"></div><div id=x style="position:absolute;left:600px;top:0;width:100px;height:20px;background:#08f"></div>
""",
        ("html", 500, 300, 400, 300, -100, 0, 0, 0),
        ("w", 100, 20, 100, 20, 0, 0, 0, 0),
        ("x", 100, 20, 100, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR2cBodyRtl() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}</style><body dir=rtl><div id=w style="width:500px;height:20px;background:#08f"></div>
""",
        ("html", 500, 300, 400, 300, -100, 0, 0, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR2dHtmlRtlBodyLtr() => Check("""
<!doctype html><html dir=rtl><meta charset=utf-8><style>html,body{margin:0}</style><body dir=ltr><div id=w style="width:500px;height:20px;background:#08f"></div>
""",
        ("html", 500, 300, 400, 300, 0, 0, 100, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR2eDocRtlBoth() => Check("""
<!doctype html><html dir=rtl><meta charset=utf-8><style>html,body{margin:0}</style><body><div id=w style="width:500px;height:20px;background:#08f"></div><div id=x style="width:900px;height:20px;position:relative;left:300px;background:#f80"></div>
""",
        ("html", 600, 300, 400, 300, -200, 0, 0, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0),
        ("x", 900, 20, 900, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR2fDocRtlBodyOverflow() => Check("""
<!doctype html><html dir=rtl style="overflow:hidden"><meta charset=utf-8><style>html,body{margin:0}</style><body style="overflow:auto"><div id=w style="width:500px;height:20px;background:#08f"></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR2gHtmlRtlBodyLtrNeg() => Check("""
<!doctype html><html dir=rtl><meta charset=utf-8><style>html,body{margin:0}</style><body dir=ltr><div id=w style="width:500px;height:20px;margin-left:-100px;background:#08f"></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR2hHtmlLtrBodyRtlLtrCss() => Check("""
<!doctype html><html style="direction:ltr"><meta charset=utf-8><style>html,body{margin:0}body{direction:rtl}</style><body><div id=w style="width:500px;height:20px;background:#08f"></div>
""",
        ("html", 500, 300, 400, 300, -100, 0, 0, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR2iHtmlRtlBodyLtrRight() => Check("""
<!doctype html><html dir=rtl><meta charset=utf-8><style>html,body{margin:0}</style><body dir=ltr><div id=w style="width:500px;height:20px;margin-right:-100px;background:#08f"></div><div id=x style="width:10px;height:20px;position:absolute;left:700px;background:#f00"></div>
""",
        ("html", 710, 300, 400, 300, 0, 0, 310, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0),
        ("x", 10, 20, 10, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR2jBodyRtlOverflowHiddenHtml() => Check("""
<!doctype html><html style="overflow:hidden"><meta charset=utf-8><style>html,body{margin:0}</style><body dir=rtl style="overflow:auto"><div id=w style="width:500px;height:20px;background:#08f"></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR2kBodyRtlQuirks() => Check("""
<meta charset=utf-8><style>html,body{margin:0}</style><body dir=rtl><div id=w style="width:500px;height:20px;background:#08f"></div>
""",
        ("html", 500, 300, 400, 300, 0, 0, 0, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR3DocFits() => Check("""
<!doctype html><html dir=rtl><meta charset=utf-8><style>html,body{margin:0}</style><div id=w style="width:100px;height:20px;background:#08f"></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("w", 100, 20, 100, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR4Box() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}.b{width:100px;height:20px;background:#08f}</style><div id=s dir=rtl style="overflow:auto;width:200px;height:60px"><div id=w style="width:500px;height:20px;background:#08f"></div></div>
<div id=s2 dir=rtl style="overflow:auto;width:200px;height:60px"><div id=w2 style="width:100px;height:20px;background:#08f"></div></div>
<div id=s3 dir=ltr style="overflow:auto;width:200px;height:60px"><div dir=rtl id=w3 style="width:500px;height:20px;background:#08f"></div></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("s", 500, 60, 200, 60, -300, 0, 0, 0),
        ("w", 500, 20, 500, 20, 0, 0, 0, 0),
        ("s2", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w2", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s3", 500, 60, 200, 60, 0, 0, 300, 0),
        ("w3", 500, 20, 500, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR5Negmargin() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}.b{width:100px;height:20px;background:#08f}</style><div id=s dir=rtl style="overflow:auto;width:200px;height:60px"><div id=w style="width:100px;height:20px;margin-left:-50px;background:#08f"></div></div>
<div id=s2 dir=rtl style="overflow:auto;width:200px;height:60px"><div id=w2 style="width:100px;height:20px;margin-right:-50px;background:#08f"></div></div>
<div id=s3 dir=rtl style="overflow:auto;width:200px;height:60px"><div id=w3 style="width:100px;height:20px;margin-inline-start:-50px;background:#08f"></div></div>
<div id=s4 dir=rtl style="overflow:auto;width:200px;height:60px"><div id=w4 style="width:100px;height:20px;margin-inline-end:-50px;background:#08f"></div></div>
<div id=s5 dir=rtl style="overflow:hidden;width:200px;height:60px"><div id=w5 style="width:100px;height:20px;margin-left:-250px;background:#08f"></div></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("s", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s2", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w2", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s3", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w3", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s4", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w4", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s5", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w5", 100, 20, 100, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR6Transform() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}.b{width:100px;height:20px;background:#08f}</style><div id=s dir=rtl style="overflow:auto;width:200px;height:60px"><div id=w style="width:100px;height:20px;transform:translateX(-150px);background:#08f"></div></div>
<div id=s2 dir=rtl style="overflow:auto;width:200px;height:60px"><div id=w2 style="width:100px;height:20px;transform:translateX(150px);background:#08f"></div></div>
<div id=s3 dir=rtl style="overflow:auto;width:200px;height:60px"><div id=w3 style="width:100px;height:20px;transform:scale(3);transform-origin:0 0;background:#08f"></div></div>
<div id=s4 dir=ltr style="overflow:auto;width:200px;height:60px"><div id=w4 style="width:100px;height:20px;transform:translateX(-150px);background:#08f"></div></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("s", 250, 60, 200, 60, -50, 0, 0, 0),
        ("w", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s2", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w2", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s3", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w3", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s4", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w4", 100, 20, 100, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR7Abs() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}.b{width:100px;height:20px;background:#08f}</style><div id=s dir=rtl style="overflow:auto;width:200px;height:60px;position:relative"><div id=w style="position:absolute;top:0;left:-100px;width:100px;height:20px;background:#08f"></div></div>
<div id=s2 dir=rtl style="overflow:auto;width:200px;height:60px;position:relative"><div id=w2 style="position:absolute;top:0;right:-100px;width:100px;height:20px;background:#08f"></div></div>
<div id=s3 dir=rtl style="overflow:auto;width:200px;height:60px;position:relative"><div id=w3 style="position:absolute;top:0;left:300px;width:100px;height:20px;background:#08f"></div></div>
<div id=s4 dir=rtl style="overflow:auto;width:200px;height:60px;position:relative"><div id=w4 style="position:absolute;top:0;inset-inline-start:-80px;width:100px;height:20px;background:#08f"></div></div>
<div id=s5 dir=rtl style="overflow:auto;width:200px;height:60px;position:relative"><div id=w5 style="position:absolute;top:0;width:300px;height:20px;background:#08f"></div></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("s", 300, 60, 200, 60, -100, 0, 0, 0),
        ("w", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s2", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w2", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s3", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w3", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s4", 200, 60, 200, 60, 0, 0, 0, 0),
        ("w4", 100, 20, 100, 20, 0, 0, 0, 0),
        ("s5", 300, 60, 200, 60, -100, 0, 0, 0),
        ("w5", 300, 20, 300, 20, 0, 0, 0, 0));

    [Fact]
    public void PageR8Vertical() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}.b{width:100px;height:20px;background:#08f}</style><div id=s style="writing-mode:vertical-rl;overflow:auto;width:100px;height:200px"><div id=w style="width:20px;height:500px;background:#08f"></div><div style="width:20px;height:500px;background:#f80"></div><div style="width:20px;height:500px;background:#0f8"></div></div>
<div id=s2 style="writing-mode:vertical-rl;overflow:auto;width:200px;height:100px"><div id=w2 style="width:20px;height:50px;background:#08f"></div></div>
<div id=s3 style="writing-mode:vertical-lr;overflow:auto;width:100px;height:200px"><div id=w3 style="width:20px;height:500px;background:#08f"></div><div style="width:20px;height:500px;background:#f80"></div><div style="width:20px;height:500px;background:#0f8"></div></div>
<div id=s4 style="writing-mode:vertical-rl;direction:rtl;overflow:auto;width:100px;height:200px"><div id=w4 style="width:20px;height:500px;background:#08f"></div></div>
""",
        ("html", 400, 700, 400, 300, 0, 0, 0, 400),
        ("s", 100, 500, 100, 200, 0, 0, 0, 300),
        ("w", 20, 500, 20, 500, 0, 0, 0, 0),
        ("s2", 200, 100, 200, 100, 0, 0, 0, 0),
        ("w2", 20, 50, 20, 50, 0, 0, 0, 0),
        ("s3", 100, 500, 100, 200, 0, 0, 0, 300),
        ("w3", 20, 500, 20, 500, 0, 0, 0, 0),
        ("s4", 100, 500, 100, 200, 0, -300, 0, 0),
        ("w4", 20, 500, 20, 500, 0, 0, 0, 0));

    [Fact]
    public void PageR9Flex() => Check("""
<!doctype html><meta charset=utf-8><style>html,body{margin:0}.b{width:100px;height:20px;background:#08f}</style><div id=s dir=rtl style="display:flex;overflow:auto;width:200px;height:60px"><div id=a class=b style="flex:none;width:150px"></div><div id=b class=b style="flex:none;width:150px"></div></div>
<div id=s2 dir=rtl style="display:flex;overflow:auto;width:200px;height:60px;flex-direction:row-reverse"><div class=b style="flex:none;width:150px"></div><div class=b style="flex:none;width:150px"></div></div>
<div id=s3 dir=rtl style="overflow:auto;width:200px;height:60px;white-space:nowrap"><span id=t>aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa</span></div>
""",
        ("html", 400, 300, 400, 300, 0, 0, 0, 0),
        ("s", 300, 60, 200, 60, -100, 0, 0, 0),
        ("a", 150, 20, 150, 20, 0, 0, 0, 0),
        ("b", 150, 20, 150, 20, 0, 0, 0, 0),
        ("s2", 300, 60, 200, 60, 0, 0, 100, 0),
        ("s3", 490, 60, 200, 60, -290, 0, 0, 0));

    [Theory]
    [InlineData("<html dir=rtl>", 500, 285)]
    [InlineData("<html dir=rtl>", 100, 300)]
    [InlineData("<html>", 500, 285)]
    public void ARightToLeftPageGetsTheHorizontalBarOnlyWhenOverflowReachesLeft(string root, int childWidth, int clientHeight)
    {
        // With classic scrollbars a page that fits has no bar, and one whose content spills to the left has the horizontal bar, while a page
        // whose content spills to the right of a right-to-left root has none: that side cannot be scrolled to.
        string html = "<!doctype html>" + root + "<meta charset=utf-8><style>html,body{margin:0}</style><body><div style='width:" + childWidth + "px;height:20px'></div>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        Assert.Equal(clientHeight, p.Layout.ClientHeight(p.Page.Document.DocumentElement));
    }

    [Fact]
    public void ARightToLeftBoxWithItsContentToTheRightHasNoBar()
    {
        // Overflow past the right edge of a right-to-left box is unreachable (CSS Overflow 3 §2.2), so the box has no horizontal bar for it.
        const string html = "<!doctype html><style>html,body{margin:0}</style><div id=s dir=rtl style='overflow:auto;width:200px;height:60px'><div style='width:100px;height:20px;margin-right:-50px'></div></div>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        Assert.Equal(60, p.Layout.ClientHeight(p.Page.Document.GetElementById("s")));
    }
}
