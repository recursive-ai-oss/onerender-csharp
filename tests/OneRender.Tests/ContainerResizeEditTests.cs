using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A container that changes size leaves the page as a build of the same document makes it, with and without descendants sized from it.
/// </summary>
public class ContainerResizeEditTests
{
    private const string Page = "<!DOCTYPE html><style>body{margin:0;font:14px/18px Liberation Sans}.c{container-type:inline-size;width:300px}"
        + ".narrow{width:180px}.u{width:50cqw;font-size:5cqw}.plain{padding:2px}@container (max-width:200px){.q{color:#900;margin-left:8px}}</style>"
        + "<div class=c id=c><div class=plain><p>first words of the page</p><div><span>plain</span></div></div><div class=u>sized</div><p class=q>queried</p></div><p>after</p>";

    [Fact]
    public void ResizedContainerEqualsAFreshPage()
    {
        var md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        foreach (string classes in new[] { "c narrow", "c", "c narrow", "c" })
        {
            Find(md, "c").SetAttribute("class", classes);
            AssertSameAsFresh(p, md, classes);
        }
    }
}
