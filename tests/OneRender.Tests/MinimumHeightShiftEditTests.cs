using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A block that changes height below boxes with a minimum height leaves the page as a build of the same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class MinimumHeightShiftEditTests
{
    private const string Short = "one line";
    private const string Long = "a much longer run of words that has to wrap onto several more lines because it goes on and on, well past the width of the page it is in, "
        + "and then on again past a second and a third line of it";

    private static string Page(string rootCss, string wrapCss) =>
        "<!DOCTYPE html><style>body{margin:0;font:14px/18px Liberation Sans}" + rootCss + ".w{" + wrapCss + "}p{margin:0}</style>"
        + "<div class=w><div><p id=t0>one line</p></div><div><p id=t1>one line</p></div></div><p>after</p>";

    // The minimum is none (under an auto height), below the content, between the two contents, or above both.
    [Theory]
    [InlineData("", "min-height:100%")]
    [InlineData("", "min-height:10px;padding:4px;border:1px solid")]
    [InlineData("", "min-height:60px")]
    [InlineData("", "min-height:60px;box-sizing:border-box;padding:8px")]
    [InlineData("", "min-height:900px")]
    [InlineData("html{height:100%}body{min-height:100%}", "min-height:100%")]
    [InlineData("html{height:30px}body{min-height:100%}", "")]
    [InlineData("html{min-height:100%}", "")]
    [InlineData("html{min-height:5%}", "")]
    [InlineData("html{height:400px}body{height:200px}", "min-height:50%")]
    [InlineData("html{height:400px}body{height:60px}", "min-height:100%")]
    public void GrowingAndShrinkingEqualsAFreshPage(string rootCss, string wrapCss)
    {
        var md = MutableDocument.Parse(Page(rootCss, wrapCss));
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        foreach ((string id, string text) in new[] { ("t0", Long), ("t1", Long), ("t0", Short), ("t1", Short), ("t0", "other words"), ("t1", Long), ("t1", "") })
        {
            Find(md, id).FirstChild.SetData(text.Length == 0 ? " " : text);
            AssertSameAsFresh(p, md, id + " " + text.Length);
        }
    }

    [Fact]
    public void AWrapperAsTallAsItsContentIsMovedInPlace()
    {
        var md = MutableDocument.Parse(Page(string.Empty, "min-height:10px"));
        InteractivePage p = InteractivePage.Create(md, Options());
        int before = p.Page.Updater!.ShiftedLayouts;
        Find(md, "t0").FirstChild.SetData(Long);
        AssertSameAsFresh(p, md, "grown");
        Assert.True(p.Page.Updater.ShiftedLayouts > before, p.Page.Updater.ContainedRefusal);
    }
}
