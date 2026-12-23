using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Cascade 4 §7.3 and CSS Values 4 §7.1: an inherited property nothing declares for an element takes the parent's computed value.</summary>
public class RelativeInheritanceTests
{
    [Theory]
    [InlineData("border-spacing:1em", "border-spacing", "10px")]
    [InlineData("text-shadow:1em 0 red", "text-shadow", "rgb(255, 0, 0) 10px 0px 0px")]
    [InlineData("text-underline-offset:.5em", "text-underline-offset", "5px")]
    [InlineData("text-emphasis:dot", "text-emphasis-style", "filled dot")]
    [InlineData("text-indent:2em", "text-indent", "20px")]
    [InlineData("letter-spacing:.1em", "letter-spacing", "1px")]
    public void ARelativeLengthIsInheritedAsTheParentComputedIt(string declaration, string property, string expected)
    {
        InteractivePage p = Ix.Page("<div style='font-size:10px;" + declaration + "'><div><div id=c style='font-size:40px'>x</div></div></div>");
        Assert.Equal(expected, p.GetResolvedValue(Ix.Id(p, "c"), property));
    }
}
