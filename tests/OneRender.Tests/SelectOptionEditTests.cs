using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// Attributes of the options of a drop-down, which have no box of their own, change what the select shows and how wide it is (HTML sections
/// 4.10.10 and 15.5.14).
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class SelectOptionEditTests
{
    [Theory]
    [InlineData("o", "label", "a much longer label than the option had")]
    [InlineData("q", "label", "short")]
    [InlineData("q", "selected", "")]
    public void AnAttributeWrittenAndTakenAwayEqualsAFreshPage(string id, string name, string value)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><select><optgroup label=g><option id=o>a</option><option id=q>the second option</option></optgroup></select> after");
        InteractivePage p = InteractivePage.Create(md, Options());
        Find(md, id).SetAttribute(name, value);
        AssertSameAsFresh(p, md, "written");
        Find(md, id).RemoveAttribute(name);
        AssertSameAsFresh(p, md, "taken away");
    }
}
