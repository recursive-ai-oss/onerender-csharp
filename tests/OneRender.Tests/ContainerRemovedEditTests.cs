using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// An element that stops being a query container (a table takes no size containment, CSS Containment 2 section 3.1) leaves the container units
/// below it to resolve against the next container, or the viewport (CSS Conditional 5 section 6).
/// </summary>
public class ContainerRemovedEditTests
{
    [Theory]
    [InlineData("<span id=q></span>")]
    [InlineData("<div class=c><span id=q></span></div>")]
    public void UnitsFollowTheContainerThatIsLeft(string inside)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><style>.c{container-type:inline-size}#q{font-size:5cqw}.t{display:table}</style><div id=a class=c>" + inside + "</div>");
        InteractivePage p = InteractivePage.Create(md, Options());
        Find(md, "a").SetAttribute("class", "c t");
        AssertSameAsFresh(p, md, "a table");
        Find(md, "a").SetAttribute("class", "c");
        AssertSameAsFresh(p, md, "a container again");
    }
}
