using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A margin that collapses through the boxes around an edit, past boxes whose percentage height behaves as auto (CSS 2.2 sections 8.3.1 and
/// 10.5), stays outside them: the edited page is the one a build of the same document makes.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class CollapsedMarginShiftEditTests
{
    [Theory]
    [InlineData("x")]
    [InlineData("")]
    public void AnInlineBlockLosingWhatItShowsBelowACollapsedMargin(string text)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0;font:14px/18px Liberation Sans}.ph{height:100%}.ib{display:inline-block}</style>"
            + "<div class=ph><pre></pre></div><div class=ph><span id=t0 class=ib>" + text + "</span></div>");
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode t = Find(md, "t0");
        if (text.Length == 0)
        {
            t.Parent.RemoveChild(t);
        }
        else
        {
            t.RemoveChild(t.FirstChild);
        }

        AssertSameAsFresh(p, md, "removed");
    }
}
