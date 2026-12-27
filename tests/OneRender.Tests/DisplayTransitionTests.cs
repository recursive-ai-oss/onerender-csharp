using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>A discrete transition of display starts when a state hides the element, though the page is restyled where it stands.</summary>
public class DisplayTransitionTests
{
    [Theory]
    [InlineData("display:block", "display:none", "allow-discrete", "Block")]
    [InlineData("display:block", "display:none", "normal", "None")]
    public void AStateThatHidesAnElementHoldsItsBoxForTheTransition(string before, string after, string behavior, string shown)
    {
        InteractivePage p = InteractivePage.Create(
            "<!doctype html><div id=a tabindex=0><div>x</div></div><style>#a{" + before + "}#a:focus{transition-duration:100s;transition-delay:-50s;"
            + "transition-property:display;transition-behavior:" + behavior + ";" + after + "}</style>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        RecursiveAI.OneHtml.Node a = p.Page.Document.GetElementById("a");
        p.Advance(0);
        p.Focus(a);
        p.Advance(0);
        Assert.Equal(shown, p.Page.Styled.FindBySource(a.Index).Values.Display.IsNone ? "None" : "Block");
    }
}
