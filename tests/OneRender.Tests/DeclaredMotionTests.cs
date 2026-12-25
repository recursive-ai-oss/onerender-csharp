using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

// The engine reads an element's transition and animation values only where one is declared, so every way of writing one must say so.
public class DeclaredMotionTests
{
    [Theory]
    [InlineData("transition:color 1s", "transition-duration")]
    [InlineData("transition:color 0s 2s", "transition-delay")]
    [InlineData("-webkit-transition:all 1s", "transition-duration")]
    [InlineData("transition-duration:1s", "transition-duration")]
    [InlineData("transition-delay:1s", "transition-delay")]
    [InlineData("--t:all 1s;transition:var(--t)", "transition-duration")]
    [InlineData("all:inherit", "transition-duration")]
    [InlineData("animation:a 1s", "animation-name")]
    [InlineData("-webkit-animation:a 1s", "animation-name")]
    [InlineData("animation-name:a", "animation-name")]
    [InlineData("--n:a;animation-name:var(--n)", "animation-name")]
    [InlineData("animation-name:inherit", "animation-name")]
    public void AWrittenTransitionOrAnimationIsDeclared(string css, string property)
    {
        Document doc = Document.Parse("<style>body{transition:all 3s;animation:b 1s}div{" + css + "}</style><div id=d></div>");
        ComputedStyle style = DocumentStyles.Create(doc, new StyleContext(), new StyleSourceOptions { DeclarationValidator = OneRender.Style.StyleValidation.Validator }).GetStyle(doc.GetElementById("d"))!;
        Assert.NotEqual(property == "animation-name" ? "none" : "0s", style.GetComputedValue(property));
        Assert.True(style.IsDeclared(property));
    }
}
