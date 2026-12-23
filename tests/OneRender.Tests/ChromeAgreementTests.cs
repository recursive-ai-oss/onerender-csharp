using System.Linq;
using OneRender.Interaction;
using System.Collections.Generic;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Layout details found by the geometry differential against the reference browser on document templates and Tailwind pages.
/// Each test pins one rule written up in <c>docs/layout-conventions.md</c>.
/// </summary>
public class ChromeAgreementTests
{
    private static Dictionary<string, ElementBox> Lay(string body, string css = "", int width = 800)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>body{margin:0;font:14px/20px Arial,sans-serif}" + css + "</style></head><body>" + body + "</body></html>";
        var map = new Dictionary<string, ElementBox>();
        foreach (ElementBox b in GeometryProbe.LayOut(html, null, null, width, 600, FontProviders.ForCurrentThread()))
        {
            map[b.Path] = b;
        }

        return map;
    }

    // CSS Inline 3 §2.2 and CSS2 §9.3: neither an empty inline box nor an absolutely positioned one makes a line box, so the margins
    // around them adjoin.
    [Theory]
    [InlineData("<a></a><div style='position:fixed'>x</div>")]
    [InlineData("<a></a><div style='position:absolute'><span>x</span></div>")]
    public void AnEmptyInlineBesideAPositionedBoxLetsMarginsCollapse(string content)
    {
        InteractivePage p = Ix.Page("<div style='display:flow-root'><div style='margin-top:8px'>" + content + "<div id=c style='margin-top:8px;height:5px'></div></div></div>");
        Assert.Equal(8, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Y);
    }

    // Margins, padding, gaps and heights are cut toward zero to 1/64 px, so 100 of 10.656 px add up to 100 of 681/64 px.
    [Theory]
    [InlineData("height:1px;margin-bottom:10.656px", 1164.0625)]
    [InlineData("padding-top:0.666em", 1064.0625)]
    [InlineData("height:10.656px", 1064.0625)]
    [InlineData("height:1px;margin-bottom:-0.3px", 70.3125)]
    public void WrittenLengthsAreCutToTheGrid(string declarations, double height)
    {
        InteractivePage p = Ix.Page("<div id=a style='display:flow-root'>" + string.Concat(Enumerable.Repeat("<div style='" + declarations + "'></div>", 100)) + "</div>");
        Assert.Equal(height, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Height, 6);
    }

    // A number line-height scales the font size rounded to 1/64 px (11.9px is 762/64), a length goes to the nearest step, halves up.
    [Theory]
    [InlineData("11.9px", "1.5", 1143)]
    [InlineData("11.9px", "17.85px", 1142)]
    [InlineData("11.9px", "150%", 1142)]
    [InlineData("14px", "22.4px", 1434)]
    [InlineData("14px", "22.3984375px", 1434)]
    [InlineData("14px", "160%", 1434)]
    [InlineData("14px", "1.6em", 1434)]
    [InlineData("14px", "calc(1.6 * 1em)", 1434)]
    [InlineData("14px", "1.6", 1433)]
    [InlineData("19px", "1.4736842105", 1792)]
    [InlineData("19px", "1.4210526316", 1728)]
    [InlineData("14px", "1.2857142857", 1152)]
    [InlineData("18px", "1.3888888", 1600)]
    [InlineData("10.7px", "10", 6850)]
    [InlineData("13px", "1.4", 1164)]
    public void ANumberLineHeightScalesTheFontSizeOnTheGrid(string size, string height, int sixtyFourths)
    {
        var m = Lay("<div style='font-size:" + size + ";line-height:" + height + "'>x</div>");
        Assert.Equal(sixtyFourths / 64.0, m["0/1/0"].Height, 6);
    }

    // Layout geometry sits on a 1/64 px grid: 1.6 x 16px = 25.6px is cut to 25.59375px per line, and three lines add up exactly.
    [Fact]
    public void LineHeightIsCutToTheSixtyFourthPixelGrid()
    {
        Dictionary<string, ElementBox> m = Lay("<p style='margin:0;width:1px;font:16px/1.6 Arial'>a b c</p>");
        Assert.Equal(3 * 25.59375, m["0/1/0"].Height, 6);
    }

    // The reference browser breaks after a hyphen that follows a letter or digit even when digits come next (UAX #14 LB25 would not).
    [Theory]
    [InlineData("INV-2026-0418", 3)]
    [InlineData("1-2", 2)]
    [InlineData("a-b", 2)]
    [InlineData("-5", 1)]
    [InlineData("1.5%-2", 1)]
    public void HyphenBeforeDigitsBreaksAfterAWordCharacter(string text, int lines)
    {
        Dictionary<string, ElementBox> m = Lay("<div style='width:1px'>" + text + "</div>");
        Assert.Equal(lines * 20, m["0/1/0"].Height, 3);
    }

    // No break after a slash, bar or exclamation mark that is followed by a letter or digit; a question mark still breaks.
    [Theory]
    [InlineData("a/b", 1)]
    [InlineData("http://x.test/a/b", 1)]
    [InlineData("a|b", 1)]
    [InlineData("a!b", 1)]
    [InlineData("a?b", 2)]
    public void PunctuationThatKeepsPathsInOnePiece(string text, int lines)
    {
        Dictionary<string, ElementBox> m = Lay("<div style='width:1px'>" + text + "</div>");
        Assert.Equal(lines * 20, m["0/1/0"].Height, 3);
    }

    // CSS2 §10.3.3: wider than the container, an auto margin is zero, so a right-aligned table that does not fit starts at the left edge.
    [Fact]
    public void AutoMarginOfAnOverWideBoxIsZero()
    {
        Dictionary<string, ElementBox> m = Lay("<div style='width:100px'><div style='width:150px;margin-left:auto;height:10px'></div></div>");
        Assert.Equal(0, m["0/1/0/0"].X, 3);
        Assert.Equal(150, m["0/1/0/0"].Width, 3);
    }

    // A cell's align attribute aligns the table placed in it, not the text inside that table.
    [Fact]
    public void CellAlignDoesNotReachTextInsideANestedTable()
    {
        Dictionary<string, ElementBox> m = Lay(
            "<table width=400><tr><td align=center><table width=300><tr><td><span>x</span></td></tr></table><p><span>y</span></p></td></tr></table>");
        ElementBox innerCell = m["0/1/0/0/0/0/0/0/0/0"];
        ElementBox inside = m["0/1/0/0/0/0/0/0/0/0/0"];
        Assert.True(inside.X - innerCell.X < 3, "text in the nested table starts at its cell's left edge");
        ElementBox outsideP = m["0/1/0/0/0/0/1"];
        ElementBox outside = m["0/1/0/0/0/0/1/0"];
        Assert.True(outside.X > outsideP.X + 50, "text beside the nested table is still centered");
    }

    // Balanced columns start from an equal share of the content, trailing margin included, and nothing trails the columns.
    [Fact]
    public void BalancedColumnsIncludeTheTrailingMarginOfAnEvenSplit()
    {
        Dictionary<string, ElementBox> m = Lay("<ol style='columns:2;margin:0;padding:0;list-style:none'>"
            + "<li style='height:10px;margin-bottom:4px'></li><li style='height:10px;margin-bottom:4px'></li></ol>");
        Assert.Equal(14, m["0/1/0"].Height, 3);
    }

    // Shorthands of a pair of logical sides take var() like any other property.
    [Fact]
    public void LogicalPairShorthandWithVarApplies()
    {
        Dictionary<string, ElementBox> m = Lay(
            "<div style='--s:4px'><div id=a style='padding-block:calc(var(--s) * 4)'>x</div></div>");

        Assert.Equal(52, m["0/1/0/0"].Height, 3);
    }

    // CSS Properties and Values 1 §2: a registered custom property has its initial value on every element until a declaration changes it.
    [Fact]
    public void RegisteredInitialValueFeedsVar()
    {
        Dictionary<string, ElementBox> m = Lay(
            "<div id=a>x</div><div id=b style='--x:30px'>y</div><div><div>z</div></div>",
            "@property --x{syntax:'*';inherits:false;initial-value:20px}div{height:var(--x,5px)}");
        Assert.Equal(20, m["0/1/0"].Height, 3);
        Assert.Equal(30, m["0/1/1"].Height, 3);
        Assert.Equal(20, m["0/1/2"].Height, 3);
        Assert.Equal(20, m["0/1/2/0"].Height, 3); // inherits: false, so the child gets the initial value, not its parent's
    }

    // CSS Inline 3 §4.4 / Flexbox §8.5: an inline-flex container sits on the baseline of its first item, also when it is measured inside
    // the item of another flex container, so the line box around it is no taller than the container itself.
    [Fact]
    public void InlineFlexBaselineSurvivesMeasurementInsideAFlexItem()
    {
        Dictionary<string, ElementBox> m = Lay(
            "<div style='display:flex'><div style='flex:none'><ul style='margin:0;padding:8px;list-style:none;font:14px/21px Arial;display:inline-flex'><li>Link</li></ul></div></div>",
            "");
        Assert.Equal(m["0/1/0/0/0"].Height, m["0/1/0/0"].Height, 3);
    }

    // Registrations are bounded: a page full of them, or with values that could break out of the generated rule, still lays out.
    [Fact]
    public void ManyPropertyRegistrationsAreBounded()
    {
        var css = new System.Text.StringBuilder();
        for (int i = 0; i < 10000; i++)
        {
            css.Append("@property --p").Append(i).Append("{syntax:'*';inherits:false;initial-value:").Append(i).Append("px}");
        }

        css.Append("@property --evil{syntax:'*';inherits:false;initial-value:\"};x{height:1px}\"} @property --bad{syntax:'*';inherits:false;initial-value:1px;color:red}");
        css.Append("div{height:var(--p0,7px)}");
        Dictionary<string, ElementBox> m = Lay("<div>x</div>", css.ToString());
        Assert.Equal(0, m["0/1/0"].Height, 3);
    }

    // CSS2 §10.4 with an aspect ratio and no size to share (an image of unknown size, a ratio, an indefinite width) and a minimum
    // height: the width follows from the minimum height and the ratio. It used to come out as 0/0, a NaN that made every flex and grid
    // container around it place later items at a non-finite offset.
    [Fact]
    public void RatioBoxWithMinHeightKeepsFiniteGeometry()
    {
        Dictionary<string, ElementBox> m = Lay(
            "<div style='display:grid;grid-template-columns:repeat(auto-fit,minmax(20%,1fr))'><div style='display:flex;width:25%;margin-right:24px'>"
            + "<div style='display:flex;flex:1 1 auto'><img style='aspect-ratio:7/3;width:100%;height:100%;min-height:120px'></div></div>"
            + "<div style='display:flex;width:25%'><div style='display:flex;flex:1 1 auto'><img style='aspect-ratio:7/3;width:100%;height:100%;min-height:120px'></div></div></div>");
        foreach (ElementBox b in m.Values)
        {
            Assert.True(double.IsFinite(b.X) && double.IsFinite(b.Y) && double.IsFinite(b.Width) && double.IsFinite(b.Height), b.Path);
        }

        Dictionary<string, ElementBox> inl = Lay("<div style='display:inline-block'><img style='aspect-ratio:7/3;min-height:120px'></div>");
        Assert.Equal(280, inl["0/1/0"].Width, 3);
    }

    // The no-break-after-slash tailoring does not apply under word-break: break-all, which keeps the UAX #14 break after "/" (CSS Text 3 §5.2).
    [Theory]
    [InlineData("normal", 1)]
    [InlineData("break-all", 2)]
    public void SlashTailoringIsOffUnderBreakAll(string wordBreak, int lines)
    {
        Dictionary<string, ElementBox> m = Lay("<div style='width:1px;word-break:" + wordBreak + "'>a/b</div>");
        Assert.Equal(lines * 20, m["0/1/0"].Height, 3);
    }

    // Balanced columns share out a trailing margin only when it is no longer than the content: a 20px float with 40px margins in two
    // columns keeps its 40px lead and trail around one 20px column (100px in all), not 30px columns.
    [Fact]
    public void TrailingMarginLongerThanContentIsNotSharedAmongColumns()
    {
        Dictionary<string, ElementBox> m = Lay("<div style='width:100px'><div style='columns:2;line-height:20px'><div style='float:left;width:100%;height:20px;margin:40px 0'></div></div></div>");
        Assert.Equal(100, m["0/1/0/0"].Height, 3);
    }

    // CSS2 §9.5.1 rule 5: a float is no higher than an earlier float. The first float does not fit beside the text and goes below the line,
    // so the small ones after it on the same line go below it too instead of taking the line's top.
    [Fact]
    public void FloatsAfterOneThatWentBelowTheLineStayBelowIt()
    {
        Dictionary<string, ElementBox> m = Lay("<div style='width:100px'>H<div style='float:left;width:100px;height:100px'></div><div style='float:left;width:30px;height:30px'></div></div>");
        Assert.True(m["0/1/0/1"].Y >= m["0/1/0/0"].Y + 100 - 0.001);
    }
}
