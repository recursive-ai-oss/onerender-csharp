using OneRender.Animation;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using OneRender.Tests.Support;

namespace OneRender.Tests;

/// <summary>Computed values and animation of the gap decoration properties (CSS Gaps 1 sections 4 and 5).</summary>
public class GapDecorationValueTests
{
    private static InteractivePage Page(string style) => InteractivePage.Create(
        Ix.Head + "<div id=a style='color:lime;" + style + "'>x</div></body></html>",
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });

    private static string? Read(InteractivePage p, string property) =>
        ComputedStyleSerializer.Get(p.Page.Styled.FindBySource(Ix.Id(p, "a").Index), property);

    [Theory]
    [InlineData("column-rule-color", "repeat(4, yellow)", "repeat(4, rgb(255, 255, 0))")]
    [InlineData("row-rule-color", "currentcolor, repeat(auto, red), blue", "rgb(0, 255, 0), repeat(auto, rgb(255, 0, 0)), rgb(0, 0, 255)")]
    [InlineData("row-rule-width", "repeat(calc(5 + 3), 10px), thin", "repeat(8, 10px), 1px")]
    [InlineData("column-rule-style", "solid, repeat(2, ridge, dotted)", "solid, repeat(2, ridge, dotted)")]
    [InlineData("row-rule-inset-cap-start", "calc(25% + 10px)", "calc(25% + 10px)")]
    [InlineData("column-rule-inset-junction-end", "0.5em", "8px")]
    [InlineData("row-rule-width", "calc(10px - 1em)", "0px")]
    [InlineData("row-rule-break", "intersection", "intersection")]
    [InlineData("column-rule-visibility-items", "around", "around")]
    public void ComputedValueKeepsTheNotation(string property, string value, string expected) =>
        Assert.Equal(expected, Read(Page(property + ":" + value), property));

    [Theory]
    [InlineData("column-rule-width", "10px", "20px, 40px", "15px, 25px")]
    [InlineData("row-rule-width", "repeat(2, 10px, 20px)", "20px, 30px", "15px, 25px, 15px, 25px")]
    [InlineData("column-rule-width", "10px, repeat(auto, 20px), 30px", "20px, repeat(auto, 40px), 40px", "15px, repeat(auto, 30px), 35px")]
    [InlineData("column-rule-width", "10px, repeat(auto, 20px)", "20px", "20px")]
    [InlineData("row-rule-color", "red", "blue, blue", "rgb(128, 0, 128), rgb(128, 0, 128)")]
    [InlineData("row-rule-inset-cap-end", "10px", "20px", "15px")]
    public void ListsInterpolate(string property, string from, string to, string half)
    {
        InteractivePage p = Page("column-rule-style:solid;row-rule-style:solid");
        PageAnimation animation = p.Animate(Ix.Id(p, "a"),
            [new AnimationKeyframe().Set(property, from), new AnimationKeyframe().Set(property, to)],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        animation.Pause();
        animation.CurrentTime = 500;
        p.Advance(10);
        Assert.Equal(half, Read(p, property));
    }

    [Fact]
    public void VisitedRuleColorsApplyToEveryItemOfTheList()
    {
        InteractivePage p = InteractivePage.Create(
            Ix.Head.Replace("</style>", "div{column-rule-color:red}a:visited div{column-rule-color:yellow,blue}</style>", StringComparison.Ordinal)
                + "<a href='x'><div id=a style='text-decoration:none'>x</div></a></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        p.SetVisitedLinks(_ => true);
        ref readonly ComputedValues v = ref p.Page.Styled.FindBySource(Ix.Id(p, "a").Index).Values;
        Assert.Equal(ColorOf(p, "yellow"), v.ColumnRules.Colors.First);
        Assert.Equal(ColorOf(p, "blue"), v.ColumnRules.Colors.Get(1, 2));
    }

    private static ColorValue ColorOf(InteractivePage p, string name)
    {
        InteractivePage probe = Page("color:" + name);
        return probe.Page.Styled.FindBySource(Ix.Id(probe, "a").Index).Values.Color;
    }
}
