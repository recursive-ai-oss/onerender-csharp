using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// CSS Animations 1 section 3: a running animation follows its @keyframes rule, so a later rule of the same name takes over.
public class KeyframesRedefinedTests
{
    private const string Old = "<style>@keyframes k{from{width:40px}to{width:80px}} div{animation:k 10s -5s linear paused}</style><div>x</div>";
    private const string New = "@keyframes k{from{width:140px}to{width:180px}}";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    private static MutableNode Sheet(MutableDocument document, string css)
    {
        MutableNode style = document.CreateElement("style");
        style.AppendChild(document.CreateTextNode(css));
        return style;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARunningAnimationTakesTheNewKeyframes(bool shadow)
    {
        MutableDocument document = MutableDocument.Parse("<!DOCTYPE html>" + (shadow ? "<div id=h></div>" : Old));
        MutableNode root = document.Root.LastChild.LastChild;
        if (shadow)
        {
            root = document.GetElementById("h").AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
            root.SetInnerHtml(Old);
        }

        InteractivePage page = InteractivePage.Create(document, Options());
        page.Flush();
        MutableNode added = Sheet(document, New);
        root.AppendChild(added);
        page.Flush();
        StructuralEditEqualityTests.AssertSameAsFresh(page, document, "redefined", Options());
        root.RemoveChild(added);
        StructuralEditEqualityTests.AssertSameAsFresh(page, document, "taken back", Options());
    }
}
