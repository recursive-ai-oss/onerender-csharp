using System.Globalization;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Replays the cases of the web-platform-tests css/cssom/getComputedStyle-insets-* files (one test element inside three nested containers,
/// every writing mode of the element against every writing mode of its containing block) through <c>GetResolvedValue</c>.
/// CSSOM §9: the resolved value of an inset of a positioned box is its used value unless the box is over-constrained, then the computed value.
/// </summary>
public class InsetsResolvedValueReplayTests
{
    // Distances of the three containers (css/cssom/support/getComputedStyle-insets.js).
    private const string Sheet = """
        #container-for-inflow { height: 100px; width: 200px; padding: 1px 2px; border-width: 2px 4px; margin: 4px 8px; }
        #container-for-abspos { height: 184px; width: 368px; padding: 8px 16px; border-width: 16px 32px; margin: 32px 64px; position: relative; }
        #container-for-fixed { height: 172px; width: 344px; padding: 64px 128px; border-width: 128px 256px; margin: 256px 512px; position: absolute; transform: scale(1); visibility: hidden; }
        [id ^= container] { border-style: solid; }
        """;

    private sealed record Mode(string Writing, string Dir, string BlockStart, string InlineStart);

    private static readonly Mode[] Modes =
    [
        new("horizontal-tb", "ltr", "top", "left"),
        new("horizontal-tb", "rtl", "top", "right"),
        new("vertical-lr", "ltr", "left", "top"),
        new("vertical-lr", "rtl", "left", "bottom"),
        new("vertical-rl", "ltr", "right", "top"),
        new("vertical-rl", "rtl", "right", "bottom"),
    ];

    private static readonly string[] Sides = ["top", "left", "bottom", "right"];

    private static string Style(Mode m) => "writing-mode: " + m.Writing + "; direction: " + m.Dir + "; ";

    private static string Num(double d) => d.ToString("0.######", CultureInfo.InvariantCulture) + "px";

    public static TheoryData<string, int, int> Cases()
    {
        var data = new TheoryData<string, int, int>();
        foreach (string kind in new[] { "static", "relative", "sticky", "sticky-abspos", "absolute", "fixed", "nobox" })
        {
            for (int t = 0; t < Modes.Length; t++)
            {
                for (int c = 0; c < Modes.Length; c++)
                {
                    data.Add(kind, t, c);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ResolvedInsetsMatchTheWptCases(string kind, int testMode, int cbMode)
    {
        Mode twm = Modes[testMode], cwm = Modes[cbMode];
        string position = kind switch
        {
            "static" => "position: static",
            "relative" => "position: relative",
            "sticky" or "sticky-abspos" => "position: sticky",
            "absolute" => "position: absolute",
            "fixed" => "position: fixed",
            _ => "display: none",
        };

        // The container whose style the case sets, its content box (the percentage basis) and, for out-of-flow boxes, the static position.
        string cbId = kind switch { "absolute" or "sticky-abspos" => "container-for-abspos", "fixed" => "container-for-fixed", "nobox" => "", _ => "container-for-inflow" };
        double cbW, cbH;
        switch (kind)
        {
            case "absolute": cbW = 400; cbH = 200; break;
            case "fixed": cbW = 600; cbH = 300; break;
            case "sticky-abspos": cbW = 400; cbH = 200; break;
            default: cbW = 200; cbH = 100; break;
        }

        bool preservesPercentages = kind is "static" or "nobox";
        bool preservesAuto = kind is "static" or "nobox" or "sticky" or "sticky-abspos";
        bool stretch = kind is "absolute" or "fixed";
        double staticY = kind == "absolute" ? 15 : 127, staticX = kind == "absolute" ? 30 : 254;
        double sTop = cwm.BlockStart == "top" || cwm.InlineStart == "top" ? staticY : cbH - staticY;
        double sLeft = cwm.BlockStart == "left" || cwm.InlineStart == "left" ? staticX : cbW - staticX;
        double sBottom = cwm.BlockStart == "bottom" || cwm.InlineStart == "bottom" ? staticY : cbH - staticY;
        double sRight = cwm.BlockStart == "right" || cwm.InlineStart == "right" ? staticX : cbW - staticX;
        string extraCb = kind == "sticky-abspos" ? "#container-for-abspos { height: 200px; width: 400px; overflow: hidden; }" : kind == "sticky" ? "#container-for-inflow { overflow: hidden; }" : "";

        var failures = new StringBuilder();
        void Check(string title, string declarations, Dictionary<string, string> expected)
        {
            string html = "<!DOCTYPE html><html><head><style>" + Sheet + extraCb + "</style></head><body>" +
                "<div id=container-for-fixed" + (cbId == "container-for-fixed" ? " style=\"" + Style(cwm) + "\"" : "") + ">" +
                "<div id=container-for-abspos" + (cbId == "container-for-abspos" ? " style=\"" + Style(cwm) + "\"" : "") + ">" +
                "<div id=container-for-inflow" + (cbId == "container-for-inflow" ? " style=\"" + Style(cwm) + "\"" : "") + ">" +
                "<div id=test style=\"" + position + "; " + declarations + Style(twm) + "\"></div></div></div></div></body></html>";
            InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 800 });
            Node test = p.Page.Document.GetElementById("test");
            foreach ((string side, string want) in expected)
            {
                string? got = p.GetResolvedValue(test, side);
                if (got != want)
                {
                    failures.Append(title).Append(": ").Append(side).Append(" expected ").Append(want).Append(" got ").Append(got ?? "null").Append('\n');
                }
            }
        }

        Dictionary<string, string> Four(string t, string l, string b, string r) => new() { ["top"] = t, ["left"] = l, ["bottom"] = b, ["right"] = r };

        Check("pixels", "top: 1px; left: 2px; bottom: 3px; right: 4px; ", Four("1px", "2px", "3px", "4px"));
        Check("em", "top: 1em; left: 2em; bottom: 3em; right: 4em; font-size: 10px; ", Four("10px", "20px", "30px", "40px"));
        if (preservesPercentages)
        {
            Check("percent", "top: 10%; left: 25%; bottom: 50%; right: 75%; ", Four("10%", "25%", "50%", "75%"));
        }
        else
        {
            Check("percent", "top: 10%; left: 25%; bottom: 50%; right: 75%; ", Four(Num(cbH * 0.10), Num(cbW * 0.25), Num(cbH * 0.5), Num(cbW * 0.75)));
            Check("calc", "top: calc(10% - 1px); left: calc(25% - 2px); bottom: calc(50% - 3px); right: calc(75% - 4px); ", Four(Num((cbH * 0.10) - 1), Num((cbW * 0.25) - 2), Num((cbH * 0.5) - 3), Num((cbW * 0.75) - 4)));
        }

        if (stretch)
        {
            Check("overconstrained", "top: 1px; left: 2px; bottom: 3px; right: 4px; height: 0px; width: 0px; ", Four("1px", "2px", "3px", "4px"));
            Check("100%", "top: 100%; left: 100%; bottom: 100%; right: 100%; ", Four(Num(cbH), Num(cbW), Num(cbH), Num(cbW)));
        }

        if (preservesAuto)
        {
            Check("start auto", "top: auto; left: auto; bottom: 3px; right: 4px; ", Four("auto", "auto", "3px", "4px"));
            Check("end auto", "top: 1px; left: 2px; bottom: auto; right: auto; ", Four("1px", "2px", "auto", "auto"));
            Check("both auto", "top: auto; left: auto; bottom: auto; right: auto; ", Four("auto", "auto", "auto", "auto"));
        }
        else if (stretch)
        {
            Check("start auto", "top: auto; left: auto; bottom: 3px; right: 4px; ", Four(Num(cbH - 3), Num(cbW - 4), "3px", "4px"));
            Check("end auto", "top: 1px; left: 2px; bottom: auto; right: auto; ", Four("1px", "2px", Num(cbH - 1), Num(cbW - 2)));
            Check("both auto", "top: auto; left: auto; bottom: auto; right: auto; ", Four(Num(sTop), Num(sLeft), Num(sBottom), Num(sRight)));
        }
        else
        {
            // Relative: the offset of the box, so the opposite inset is the negation, and no inset is 0.
            Check("start auto", "top: auto; left: auto; bottom: 3px; right: 4px; ", Four("-3px", "-4px", "3px", "4px"));
            Check("end auto", "top: 1px; left: 2px; bottom: auto; right: auto; ", Four("1px", "2px", "-1px", "-2px"));
            Check("both auto", "top: auto; left: auto; bottom: auto; right: auto; ", Four("0px", "0px", "0px", "0px"));
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    [Fact]
    public void AnOutOfFlowBoxInAGridAreaResolvesAgainstTheArea()
    {
        // css/cssom/getComputedStyle-insets-grid.html: the containing block of an absolutely positioned grid child is its grid area.
        const string Css = ".grid{position:absolute;display:grid;grid-template-columns:100px 100px;grid-template-rows:100px 100px}.item{position:absolute;grid-column:2;grid-row:2;width:60px;height:30px}";
        (string Id, string Style, string L, string R, string T, string B)[] cases =
        [
            ("ltr", "", "0px", "40px", "0px", "70px"),
            ("rtl", "direction:rtl", "40px", "0px", "0px", "70px"),
            ("vlr", "writing-mode:vertical-lr", "0px", "40px", "0px", "70px"),
            ("vrl", "writing-mode:vertical-rl", "40px", "0px", "0px", "70px"),
            ("slr", "writing-mode:sideways-lr", "0px", "40px", "70px", "0px"),
        ];
        var sb = new StringBuilder();
        foreach (var c in cases)
        {
            sb.Append("<div class=grid id=").Append(c.Id).Append(" style=\"").Append(c.Style).Append("\"><span></span><span class=item id=i-").Append(c.Id).Append("></span></div>");
        }

        string html = "<!DOCTYPE html><html><head><style>" + Css + "</style></head><body>" + sb + "</body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 800 });
        var failures = new StringBuilder();
        foreach (var c in cases)
        {
            Node item = p.Page.Document.GetElementById("i-" + c.Id);
            foreach ((string side, string want) in new[] { ("left", c.L), ("right", c.R), ("top", c.T), ("bottom", c.B) })
            {
                string? got = p.GetResolvedValue(item, side);
                if (got != want)
                {
                    failures.Append(c.Id).Append(' ').Append(side).Append(" expected ").Append(want).Append(" got ").Append(got ?? "null").Append('\n');
                }
            }
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    [Fact]
    public void LogicalInsetsFollowTheWritingMode()
    {
        const string Html = "<!DOCTYPE html><html><body><div style='position:relative;width:200px;height:200px'>" +
            "<div id=a style='position:relative;writing-mode:vertical-rl;top:1px;left:2px;right:3px;bottom:4px'></div>" +
            "<div id=b style='position:relative;writing-mode:vertical-lr;direction:rtl;top:1px;left:2px;right:3px;bottom:4px'></div></div></body></html>";
        InteractivePage p = InteractivePage.Create(Html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        Node a = p.Page.Document.GetElementById("a"), b = p.Page.Document.GetElementById("b");
        Assert.Equal("3px", p.GetResolvedValue(a, "inset-block-start"));
        Assert.Equal("2px", p.GetResolvedValue(a, "inset-block-end"));
        Assert.Equal("1px", p.GetResolvedValue(a, "inset-inline-start"));
        Assert.Equal("4px", p.GetResolvedValue(a, "inset-inline-end"));
        Assert.Equal("2px", p.GetResolvedValue(b, "inset-block-start"));
        Assert.Equal("4px", p.GetResolvedValue(b, "inset-inline-start"));
    }
}
