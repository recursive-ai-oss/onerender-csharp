using System.Globalization;
using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS Transforms 1 section 6: transform-box, transform-origin, translate, rotate and scale on the elements of an inline svg. The expected
/// rectangles (relative to the svg) are what Chrome 156 reports for the same markup.
/// </summary>
public class SvgTransformBoxTests
{
    public static TheoryData<string, string, string> Cases => new()
    {
        { "fill", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'/></svg>", "-20 -20 80 100" },
        { "fill-origin0", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform:scale(2);'/></svg>", "20 30 80 100" },
        { "fill-center", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:center;transform:scale(2);'/></svg>", "0 5 80 100" },
        { "fill-px", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:5px 7px;transform:scale(2);'/></svg>", "15 23 80 100" },
        { "fill-calc", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:calc(50% + 1px) calc(10px);transform:scale(2);'/></svg>", "-1 20 80 100" },
        { "fill-em", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='font-size:10px;transform-box:fill-box;transform-origin:1em 2em;transform:scale(2);'/></svg>", "10 10 80 100" },
        { "fill-onevalue", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:top;transform:scale(2);'/></svg>", "0 30 80 100" },
        { "content", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:content-box;transform-origin:100% 100%;stroke:red;stroke-width:10;transform:scale(2);'/></svg>", "-20 -20 80 100" },
        { "border", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:border-box;transform-origin:100% 100%;stroke:red;stroke-width:10;transform:scale(2);'/></svg>", "-25 -25 80 100" },
        { "stroke-rect", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);stroke:red;stroke-width:10'/></svg>", "-25 -25 80 100" },
        { "stroke-nostroke", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);stroke-width:10'/></svg>", "-20 -20 80 100" },
        { "fill-stroked", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);stroke:red;stroke-width:10'/></svg>", "-20 -20 80 100" },
        { "stroke-inherit", "<svg width='200' height='200'><g stroke='red' stroke-width='6'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);'/></g></svg>", "-23 -23 80 100" },
        { "stroke-tri-plain", "<svg width='200' height='200'><path id='t' d='M20 100 L60 20 L70 100' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);fill:none;stroke:red;stroke-width:10;'/></svg>", "-34.96 -62.24 100 160" },
        { "stroke-line-square", "<svg width='200' height='200'><line id='t' x1='20' y1='30' x2='80' y2='90' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);stroke:red;stroke-width:10;stroke-linecap:square'/></svg>", "-47.07 -37.07 120 120" },
        { "stroke-circle-plain", "<svg width='200' height='200'><circle id='t' cx='50' cy='50' r='20' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);stroke:red;stroke-width:10;'/></svg>", "-15 -15 80 80" },
        { "tri-plain-0", "<svg width='200' height='200'><path id='t' d='M40 100 L60 20 L80 100' style='transform-box:stroke-box;transform-origin:0 0;transform:scale(2);fill:none;stroke:red;stroke-width:10;'/></svg>", "44.85 21.21 80 160" },
        { "trid-plain-0", "<svg width='200' height='200'><path id='t' d='M40 30 L60 110 L80 30 Z' style='transform-box:stroke-box;transform-origin:0 0;transform:scale(2);fill:none;stroke:red;stroke-width:10;'/></svg>", "46.4 35 80 160" },
        { "trid-bevel-1", "<svg width='200' height='200'><path id='t' d='M40 30 L60 110 L80 30 Z' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);fill:none;stroke:red;stroke-width:10;stroke-linejoin:bevel'/></svg>", "-4.85 -51.21 80 160" },
        { "tri-round-0", "<svg width='200' height='200'><path id='t' d='M40 100 L60 20 L80 100' style='transform-box:stroke-box;transform-origin:0 0;transform:scale(2);fill:none;stroke:red;stroke-width:10;stroke-linejoin:round;stroke-linecap:round'/></svg>", "45 25 80 160" },
        { "trid-square-1", "<svg width='200' height='200'><path id='t' d='M40 30 L60 110 L80 30 Z' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);fill:none;stroke:red;stroke-width:10;stroke-linecap:square'/></svg>", "-6.4 -51.21 80 160" },
        { "tri-miter2-1", "<svg width='200' height='200'><path id='t' d='M40 100 L60 20 L80 100' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);fill:none;stroke:red;stroke-width:10;stroke-miterlimit:2'/></svg>", "-4.85 -61.21 80 160" },
        { "curve-fill", "<svg width='200' height='200'><path id='t' d='M20 100 C 20 0 120 0 120 100' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'/></svg>", "-80 -50 200 150" },
        { "curve-min", "<svg width='200' height='200'><path id='t' d='M20 100 C 20 0 120 0 120 100' style='transform-box:fill-box;transform-origin:0 0;transform:scale(2);'/></svg>", "20 25 200 150" },
        { "arc-min", "<svg width='200' height='200'><path id='t' d='M20 100 A 50 30 20 0 1 120 100' style='transform-box:fill-box;transform-origin:0 0;transform:scale(2);'/></svg>", "17.14 63.76 205.71 72.48" },
        { "curve-k0", "<svg width='200' height='200'><path id='t' d='M20 100 C 20 0 120 0 120 100' style='transform-box:stroke-box;transform-origin:0 0;transform:scale(2);stroke:red;stroke-width:10'/></svg>", "25 30 200 150" },
        { "curve-k1", "<svg width='200' height='200'><path id='t' d='M20 100 C 20 0 120 0 120 100' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);stroke:red;stroke-width:10'/></svg>", "-85 -50 200 150" },
        { "ell-1", "<svg width='200' height='200'><ellipse id='t' cx='50' cy='60' rx='20' ry='10' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);stroke:red;stroke-width:10'/></svg>", "-15 25 80 40" },
        { "dot-0", "<svg width='200' height='200'><path id='t' d='M20 20 h0 M50 50 h10' style='transform-box:stroke-box;transform-origin:0 0;transform:scale(2);stroke:red;stroke-width:10;stroke-linecap:round'/></svg>", "25 25 80 60" },
        { "dot-1", "<svg width='200' height='200'><path id='t' d='M20 20 h0 M50 50 h10' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);stroke:red;stroke-width:10;stroke-linecap:round'/></svg>", "-25 -15 80 60" },
        { "hidden-stroke-0", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:stroke-box;transform-origin:0 0;transform:scale(2);stroke:red;stroke-width:10;stroke-opacity:0;visibility:hidden'/></svg>", "25 35 80 100" },
        { "sw0-1", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);stroke:red;stroke-width:0'/></svg>", "-20 -20 80 100" },
        { "swpct-0", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:stroke-box;transform-origin:0 0;transform:scale(2);stroke:red;stroke-width:10%'/></svg>", "30 40 80 100" },
        { "nse-0", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:stroke-box;transform-origin:0 0;transform:scale(2);stroke:red;stroke-width:10;vector-effect:non-scaling-stroke'/></svg>", "20 30 80 100" },
        { "flat-line", "<svg width='200' height='200'><line id='t' x1='20' y1='30' x2='80' y2='30' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'/></svg>", "-40 30 120 0" },
        { "ellipse", "<svg width='200' height='200'><ellipse id='t' cx='50' cy='60' rx='20' ry='10' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'/></svg>", "-10 30 80 40" },
        { "polygon", "<svg width='200' height='200'><polygon id='t' points='10,10 50,20 30,70' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'/></svg>", "-30 -50 80 120" },
        { "pct-geom", "<svg width='200' height='200'><rect id='t' x='10%' y='20%' width='30%' height='25%' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'/></svg>", "-40 -10 120 100" },
        { "css-geom", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);x:11px;width:66px'/></svg>", "-55 -20 132 100" },
        { "group", "<svg width='200' height='200'><g id='t' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'><rect x='10' y='10' width='10' height='10'/><rect x='50' y='60' width='10' height='10' transform='translate(30 5)'/></g></svg>", "-70 -55 160 130" },
        { "group-stroke", "<svg width='200' height='200'><g id='t' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);'><rect x='10' y='10' width='10' height='10' stroke='red' stroke-width='8'/><rect x='50' y='60' width='10' height='10'/></g></svg>", "-40 -50 100 120" },
        { "group-css-child", "<svg width='200' height='200'><g id='t' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'><rect x='10' y='10' width='10' height='10' style='transform-box:fill-box;transform-origin:center;transform:scale(3)'/></g></svg>", "-30 -30 60 60" },
        { "a", "<svg width='200' height='200'><a id='t' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'><rect x='10' y='10' width='10' height='10'/></a></svg>", "0 0 20 20" },
        { "gs-0", "<svg width='200' height='200'><g id='t' style='transform-box:stroke-box;transform-origin:0 0;transform:scale(2);'><rect x='10' y='10' width='10' height='10' stroke='red' stroke-width='8'/><rect x='50' y='60' width='10' height='10' stroke='red' stroke-width='2' transform='scale(2)'/></g></svg>", "14 14 220 260" },
        { "gs-1", "<svg width='200' height='200'><g id='t' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);'><rect x='10' y='10' width='10' height='10' stroke='red' stroke-width='8'/><rect x='50' y='60' width='10' height='10' stroke='red' stroke-width='2' transform='scale(2)'/></g></svg>", "-102 -122 220 260" },
        { "g-isvg", "<svg width='200' height='200'><g id='t' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'><svg x='20' y='30' width='100' height='80' viewBox='0 0 50 40'><rect x='10' y='10' width='20' height='20'/></svg></g></svg>", "0 10 80 80" },
        { "g-use", "<svg width='200' height='200'><defs><rect id='u4' x='5' y='6' width='20' height='30'/></defs><g id='t' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'><use href='#u4' x='40' y='50'/></g></svg>", "25 26 40 60" },
        { "g-text", "<svg width='200' height='200'><g id='t' style='transform-box:fill-box;transform-origin:0 0;transform:scale(2);'><text x='20' y='60' font-size='30' font-family='Liberation Sans'>Hello</text><image x='5' y='70' width='9' height='9'/></g></svg>", "5 33 166.73 92" },
        { "inner-svg", "<svg width='200' height='200'><svg id='t' x='20' y='30' width='100' height='80' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'><rect x='10' y='10' width='20' height='20'/></svg></svg>", "30 50 40 40" },
        { "inner-svg-view", "<svg width='200' height='200'><svg id='t' x='20' y='30' width='100' height='80' style='transform-origin:100% 100%;transform:scale(2);'><rect x='10' y='10' width='20' height='20'/></svg></svg>", "-140 -120 40 40" },
        { "isvg-vb", "<svg width='200' height='200'><svg id='t' x='20' y='30' width='100' height='80' viewBox='0 0 50 40' style='transform-box:fill-box;transform-origin:0 0;transform:scale(2);'><rect x='10' y='10' width='20' height='20'/></svg></svg>", "70 90 80 80" },
        { "use-u", "<svg width='200' height='200'><defs><rect id='u1' x='5' y='6' width='20' height='30'/></defs><use id='t' href='#u1' x='40' y='50' style='transform-box:fill-box;transform-origin:0 0;transform:scale(2);'/></svg>", "85 106 40 60" },
        { "symbol-u", "<svg width='200' height='200'><symbol id='u2' viewBox='0 0 10 10'><rect x='1' y='2' width='3' height='4'/></symbol><use id='t' href='#u2' x='40' y='50' width='100' height='100' style='transform-box:fill-box;transform-origin:0 0;transform:scale(2);'/></svg>", "90 120 60 80" },
        { "text", "<svg width='200' height='200'><text id='t' x='20' y='60' font-size='30' font-family='Liberation Sans' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'>Hello</text></svg>", "-48.37 -0.5 136.73 67" },
        { "text-anchor", "<svg width='200' height='200'><text id='t' x='100' y='60' text-anchor='middle' font-size='30' font-family='Liberation Sans' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'>Hello</text></svg>", "-2.55 -0.5 136.73 67" },
        { "text-0", "<svg width='200' height='200'><text id='t' x='20' y='60' font-size='30' font-family='Liberation Sans' stroke='red' stroke-width='10' style='transform-box:stroke-box;transform-origin:0 0;transform:scale(2);'>Hello</text></svg>", "30 43 136.73 67" },
        { "text-1", "<svg width='200' height='200'><text id='t' x='20' y='60' font-size='30' font-family='Liberation Sans' stroke='red' stroke-width='10' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);'>Hello</text></svg>", "-58.37 -10.5 136.73 67" },
        { "text-f0", "<svg width='200' height='200'><text id='t' x='20' y='60' font-size='30' font-family='Liberation Sans' style='transform-box:fill-box;transform-origin:0 0;transform:scale(2);'>Hello</text></svg>", "20 33 136.73 67" },
        { "tspan-f", "<svg width='200' height='200'><text id='t' x='20' y='60' font-size='30' font-family='Liberation Sans' style='transform-box:fill-box;transform-origin:100% 100%;transform:scale(2);'>Hi<tspan dy='20' font-size='50'>lo</tspan></text></svg>", "-47.26 -24.5 134.52 115" },
        { "img-0", "<svg width='200' height='200'><image id='t' x='20' y='30' width='40' height='50' href='data:,' stroke='red' stroke-width='10' style='transform-box:stroke-box;transform-origin:0 0;transform:scale(2);'/></svg>", "20 30 80 100" },
        { "img-1", "<svg width='200' height='200'><image id='t' x='20' y='30' width='40' height='50' href='data:,' stroke='red' stroke-width='10' style='transform-box:stroke-box;transform-origin:100% 100%;transform:scale(2);'/></svg>", "-20 -20 80 100" },
        { "view-default", "<svg width='200' height='200' viewBox='10 20 100 80'><rect id='t' x='20' y='30' width='40' height='50' style='transform:scale(2);'/></svg>", "60 100 160 200" },
        { "view-center", "<svg width='200' height='200' viewBox='10 20 100 80'><rect id='t' x='20' y='30' width='40' height='50' style='transform-origin:center;transform:scale(2);'/></svg>", "-40 20 160 200" },
        { "view-100", "<svg width='200' height='200' viewBox='10 20 100 80'><rect id='t' x='20' y='30' width='40' height='50' style='transform-origin:100% 100%;transform:scale(2);'/></svg>", "-140 -60 160 200" },
        { "view-px", "<svg width='200' height='200' viewBox='10 20 100 80'><rect id='t' x='20' y='30' width='40' height='50' style='transform-origin:5px 7px;transform:scale(2);'/></svg>", "50 86 160 200" },
        { "view-nested-vb", "<svg width='200' height='200' viewBox='10 20 100 80'><svg width='60' height='40' viewBox='3 4 30 20'><rect id='t' x='20' y='30' width='40' height='50' style='transform-origin:100% 100%;transform:scale(2);'/></svg></svg>", "8 124 320 400" },
        { "attr", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' transform='scale(2)' style='transform-box:fill-box;transform-origin:100% 100%'/></svg>", "-20 -20 80 100" },
        { "attr-origin", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' transform='scale(2)' transform-origin='9 8'/></svg>", "31 52 80 100" },
        { "attr-origin-kw", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' transform='scale(2)' transform-origin='center bottom'/></svg>", "-60 -140 80 100" },
        { "attr-origin-pct-fill", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' transform='scale(2)' transform-origin='100% 100%' style='transform-box:fill-box'/></svg>", "-20 -20 80 100" },
        { "attr-box", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' transform='scale(2)' transform-origin='100% 100%' transform-box='fill-box'/></svg>", "-160 -140 80 100" },
        { "translate", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:center;translate:50% 10%'/></svg>", "40 35 40 50" },
        { "scale-prop", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:100% 100%;scale:2'/></svg>", "-20 -20 80 100" },
        { "rotate-prop", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:center;rotate:90deg'/></svg>", "15 35 50 40" },
        { "all-props", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:center;translate:10px 5px;rotate:90deg;scale:2;transform:translate(10%,20%)'/></svg>", "-20 28 100 80" },
        { "pct-transform", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform:translate(50%,100%)'/></svg>", "40 80 40 50" },
        { "pct-transform-view", "<svg width='200' height='200' viewBox='10 20 100 80'><rect id='t' x='20' y='30' width='40' height='50' style='transform:translate(50%,100%)'/></svg>", "120 200 80 100" },
        { "attr-pct-none", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' transform='scale(2)' style='transform-box:fill-box;transform-origin:center;transform:none'/></svg>", "20 30 40 50" },
        { "css-root-group", "<svg width='200' height='200'><g id='t' style='transform-origin:50px 50px;transform:scale(2);'><rect x='1' y='1' width='1' height='1'/></g></svg>", "-48 -48 2 2" },
        { "z", "<svg width='200' height='200'><rect id='t' x='20' y='30' width='40' height='50' style='transform-box:fill-box;transform-origin:100% 100% 5px;transform:scale(2);'/></svg>", "-20 -20 80 100" },
    };

    private static InteractivePage Page(string body, string css = "") => Ix.Page(body, 1265, 720, "body{margin:0}svg{display:block}" + css);

    private static Rect Of(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id));

    private static void Near(Rect r, double x, double y, double w, double h, string name) =>
        Assert.True(Math.Abs(r.X - x) < 1 && Math.Abs(r.Y - y) < 1 && Math.Abs(r.Width - w) < 1 && Math.Abs(r.Height - h) < 1,
            string.Create(CultureInfo.InvariantCulture, $"{name}: got {r.X:0.##} {r.Y:0.##} {r.Width:0.##} {r.Height:0.##}, expected {x} {y} {w} {h}"));

    [Theory]
    [MemberData(nameof(Cases))]
    public void AnElementTurnsAndScalesAboutThePointOfItsReferenceBox(string name, string svg, string expected)
    {
        double[] e = [.. expected.Split(' ').Select(x => double.Parse(x, CultureInfo.InvariantCulture))];
        Near(Of(Page(svg), "t"), e[0], e[1], e[2], e[3], name);
    }

    private const string Turned = "<svg width=200 height=200><rect id=t x=60 y=60 width=60 height=60 style='transform-box:fill-box;transform-origin:center;transform:rotate(45deg)'/></svg>";

    [Theory]
    [InlineData("fill-box", 50)]
    [InlineData("content-box", 50)]
    [InlineData("stroke-box", 100)]
    [InlineData("view-box", 100)]
    public void OnACssBoxTheSvgWordsNameItsContentOrBorderBox(string word, double left)
    {
        // The origin is the left edge of the reference box: 150 for the content box, 100 for the border box, which is 100 wide.
        InteractivePage p = Page("<div id=t style='margin-left:100px;box-sizing:border-box;width:100px;height:100px;border-left:50px solid;transform:scale(2);transform-origin:0 0;transform-box:" + word + "'></div>");
        Rect r = Of(p, "t");
        Near(r, left, 0, 200, 200, word);
    }

    [Fact]
    public void TheDrawingAndTheHitTestAgreeOnTheTurnedShape()
    {
        // About its own middle (90,90) the corners point up, down and to the sides: (90,47.6) to (90,132.4).
        InteractivePage p = Page(Turned);
        Assert.Equal("t", Ix.At(p, 90, 50));
        Assert.NotEqual("t", Ix.At(p, 62, 62));
        RgbaImage img = HtmlRender.ToImage("<!DOCTYPE html><body style='margin:0'>" + Turned, new HtmlRenderOptions { Width = 200, Height = 200 });
        Assert.True(img.Pixels[((50 * img.Width) + 90) * 4] < 128);
        Assert.True(img.Pixels[((62 * img.Width) + 62) * 4] > 128);
    }

    [Theory]
    [InlineData("r", "class", "stroked")]
    [InlineData("r", "width", "100")]
    [InlineData("r", "style", "transform-box:view-box")]
    [InlineData("r", "style", "transform:none")]
    [InlineData("other", "x", "150")]
    [InlineData("other", "style", "display:none")]
    [InlineData("g", "class", "stroked")]
    public void AfterAChangeThePageEqualsAFreshOne(string target, string attribute, string value)
    {
        const string Css = "g{transform-box:fill-box;transform-origin:100% 100%;transform:scale(1.5)}rect#r{transform-box:fill-box;transform-origin:center;transform:rotate(30deg)}" +
            ".stroked,.stroked rect{stroke:red;stroke-width:12;transform-box:stroke-box!important}";
        const string Svg = "<svg width=300 height=300><g id=g><rect id=r x=20 y=30 width=40 height=20 /><rect id=other x=80 y=40 width=10 height=10 /></g></svg>";
        HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400 };
        string Html(string svg) => "<!DOCTYPE html><html><head><style>body{margin:0}svg{display:block}" + Css + "</style></head><body>" + svg + "</body></html>";
        MutableDocument md = MutableDocument.Parse(Html(Svg));
        InteractivePage edited = InteractivePage.Create(md, Options());
        _ = Of(edited, "r");
        Find(md, target).SetAttribute(attribute, value);
        edited.Flush();
        // The attribute is written where the element's tag opens, in place of the one it had.
        string changed = Svg.Replace("id=" + target + " x=80", attribute == "x" ? "id=" + target : "id=" + target + " x=80", StringComparison.Ordinal)
            .Replace("width=40 ", attribute == "width" ? "" : "width=40 ", StringComparison.Ordinal)
            .Replace("id=" + target, "id=" + target + " " + attribute + "='" + value + "'", StringComparison.Ordinal);
        InteractivePage fresh = InteractivePage.Create(Html(changed), Options());
        foreach (string id in new[] { "g", "r", "other" })
        {
            Rect f = Of(fresh, id);
            Near(Of(edited, id), f.X, f.Y, f.Width, f.Height, id);
        }
    }

    private static MutableNode Find(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        throw new Xunit.Sdk.XunitException("no element " + id);
    }
}
