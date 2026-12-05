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
}
