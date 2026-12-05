using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>Resolved values of form-related properties as <c>getComputedStyle</c> reports them.</summary>
public sealed class FormResolvedValueTests
{
    [Fact]
    public void AutoCaretColorResolvesToTheTextColor()
    {
        // CSS UI 4 section 5.2: caret-color: auto is currentColor for the caret.
        InteractivePage p = Ix.Page("<input id=a style='color:rgb(10, 20, 30)'><input id=b style='color:red;caret-color:blue'>");
        Assert.Equal("rgb(10, 20, 30)", p.GetResolvedValue(Ix.Id(p, "a"), "caret-color"));
        Assert.Equal("rgb(0, 0, 255)", p.GetResolvedValue(Ix.Id(p, "b"), "caret-color"));
    }

    [Theory]
    [InlineData("only light", "light only")]
    [InlineData("dark only", "dark only")]
    [InlineData("light dark", "light dark")]
    [InlineData("only light dark", "light dark only")]
    public void ColorSchemeIsWrittenWithOnlyLast(string declared, string expected)
    {
        // CSS Color Adjust 1 section 2.1: the serialization puts the schemes first and `only` after them.
        InteractivePage p = Ix.Page("<div id=a style='color-scheme:" + declared + "'></div>");
        Assert.Equal(expected, p.GetResolvedValue(Ix.Id(p, "a"), "color-scheme"));
    }

    [Fact]
    public void AButtonsBorderColorComputesToButtonBorderUnderEachScheme()
    {
        // CSS Color 4 section 6.2: the user agent border of a button is the system color ButtonBorder, which the scheme resolves.
        InteractivePage p = Ix.Page("<button id=a>x</button><div style='color-scheme:dark'><button id=b>x</button></div><button id=c style='border:2px outset #000'>x</button>");
        Assert.Equal("rgb(0, 0, 0)", p.GetResolvedValue(Ix.Id(p, "a"), "border-top-color"));
        Assert.Equal("rgb(255, 255, 255)", p.GetResolvedValue(Ix.Id(p, "b"), "border-top-color"));
        Assert.Equal("rgb(0, 0, 0)", p.GetResolvedValue(Ix.Id(p, "c"), "border-top-color"));
    }

    [Fact]
    public void ControlBorderWidthsReadTheSameOnEverySide()
    {
        // The user agent border of a button is 2px and of a text field 2px inset, whether the physical or the logical longhand is asked.
        InteractivePage p = Ix.Page("<button id=a>x</button><input id=b><textarea id=c></textarea><select id=d><option>o</option></select>");
        foreach (string id in new[] { "a", "b" })
        {
            Assert.Equal("2px", p.GetResolvedValue(Ix.Id(p, id), "border-top-width"));
            Assert.Equal("2px", p.GetResolvedValue(Ix.Id(p, id), "border-block-start-width"));
        }

        Assert.Equal("1px", p.GetResolvedValue(Ix.Id(p, "c"), "border-top-width"));
        Assert.Equal("1px", p.GetResolvedValue(Ix.Id(p, "d"), "border-top-width"));
    }

    [Fact]
    public void ARangeAndAnOptionOfADropDownAnswerComputedColors()
    {
        // The range's user agent colors (Chrome 156): the field color behind it and #9d968e as its color, whatever the scheme; an option, which has
        // no styled node of its own, answers from the cascade and inherits the select's colors.
        InteractivePage p = Ix.Page("<input id=a type=range><div style='color-scheme:dark'><input id=b type=range></div><select id=c><option id=o>s</select>");
        Assert.Equal("rgb(255, 255, 255)", p.GetResolvedValue(Ix.Id(p, "a"), "background-color"));
        Assert.Equal("rgb(157, 150, 142)", p.GetResolvedValue(Ix.Id(p, "a"), "color"));
        Assert.Equal("rgb(157, 150, 142)", p.GetResolvedValue(Ix.Id(p, "a"), "border-top-color"));
        Assert.Equal("rgb(59, 59, 59)", p.GetResolvedValue(Ix.Id(p, "b"), "background-color"));
        Assert.Equal("rgb(0, 0, 0)", p.GetResolvedValue(Ix.Id(p, "o"), "color"));
        Assert.Equal("rgba(0, 0, 0, 0)", p.GetResolvedValue(Ix.Id(p, "o"), "background-color"));
    }
}
