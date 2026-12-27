using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>sibling-index() in keyframes (CSS Values 5, tree-counting functions) counts the animated element's siblings.</summary>
public class TreeCountingKeyframeTests
{
    [Fact]
    public void ARegisteredPropertyCountsItsElementAndFollowsSiblingsThatGo()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>@property --n{syntax:'<number>';initial-value:0;inherits:false}"
            + "@keyframes k{from{--n:sibling-index()}to{--n:13}}#t{animation:k 1000s step-end}</style><body><div><div id=first></div><div></div><div id=t></div></div>");
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        MutableNode t = StructuralEditEqualityTests.Find(md, "t");
        Assert.Equal("3", p.GetResolvedValue(t, "--n"));
        StructuralEditEqualityTests.Find(md, "first").Remove();
        Assert.Equal("2", p.GetResolvedValue(t, "--n"));
    }
}
