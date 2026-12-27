using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>A page with a scrollbar follows its first change without laying itself out again from the start.</summary>
[Collection("ContainedLayoutSwitch")]
public class ScrollingPageFirstEditTests
{
    [Fact]
    public void TheFirstAppendedElementIsLaidOutOnItsOwn()
    {
        string rows = string.Concat(Enumerable.Range(0, 80).Select(i => "<div style='display:flex;padding:2px'><a href=#>row " + i + " of the list</a></div>"));
        var md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}</style></head><body><div id=list>" + rows + "</div></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode row = md.CreateElement("div");
        row.AppendChild(md.CreateTextNode("new"));
        Find(md, "list").AppendChild(row);
        p.Flush();
        Assert.True(p.Page.Updater!.ContainedLayouts == 1, "the whole page was laid out: " + p.Page.Updater.ContainedRefusal);
        AssertSameAsFresh(p, md, "append");
    }
}
