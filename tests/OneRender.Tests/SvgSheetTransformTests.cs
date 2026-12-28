using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>A style sheet inside a drawing does not transform its elements a second time (CSS Transforms 1 section 7).</summary>
public class SvgSheetTransformTests
{
    [Theory]
    [InlineData("#r{transform:scale(2);fill:blue}", "#r{;fill:blue}")]
    [InlineData("a{fill:red;transform-box:fill-box}", "a{fill:red;}")]
    [InlineData("a{ rotate : 4deg ;x:1px}", "a{ ;x:1px}")]
    [InlineData("@media print{a{scale:2}}", "@media print{a{}}")]
    [InlineData("a{font-family:';transform:x';stroke:red}", "a{font-family:';transform:x';stroke:red}")]
    [InlineData("scale:hover{fill:red}", "scale:hover{fill:red}")]
    [InlineData("a{transform-style:flat}", "a{transform-style:flat}")]
    [InlineData("a{transform:translate(1px", "a{transform:translate(1px")]
    public void TransformDeclarationsAreLeftOut(string css, string expected) => Assert.Equal(expected, SvgSerializer.WithoutTransformDeclarations(css));
}
