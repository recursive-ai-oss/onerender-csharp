using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>Attributes that change no box, or only the text of a field, are followed without building the page again.</summary>
[Collection("ContainedLayoutSwitch")]
public class AttributeInPlaceTests
{
    private static (InteractivePage Page, MutableDocument Document) Load(string body)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}[value=x]{color:red}</style></head><body>" + body + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        return (p, md);
    }

    private static void Step(InteractivePage p, MutableDocument md, MutableNode node, string name, string? value)
    {
        if (value is null)
        {
            node.RemoveAttribute(name);
        }
        else
        {
            node.SetAttribute(name, value);
        }

        AssertSameAsFresh(p, md, name + "=" + value);
        Assert.Null(p.LastMutationRebuildReason);
    }

    [Theory]
    [InlineData("<input id=t>")]
    [InlineData("<input id=t type=search placeholder='Find' value=a>")]
    [InlineData("<input id=t type=password placeholder='Secret'>")]
    [InlineData("<input id=t style='field-sizing:content'>")]
    public void TheValueAttributeOfAFieldTheUserHasNotTouched(string field)
    {
        (InteractivePage p, MutableDocument md) = Load("<p>before " + field + " after</p>");
        MutableNode t = Find(md, "t");
        Step(p, md, t, "value", "hello world");
        Step(p, md, t, "value", "x");
        Step(p, md, t, "value", string.Empty);
        Step(p, md, t, "value", "again");
        Step(p, md, t, "value", null);
    }

    [Fact]
    public void AValueNoBoxShows()
    {
        (InteractivePage p, MutableDocument md) = Load("<input type=checkbox id=c><button id=b>go</button><div id=d>text</div>");
        foreach (string id in new[] { "c", "b", "d" })
        {
            Step(p, md, Find(md, id), "value", "x");
            Step(p, md, Find(md, id), "value", null);
        }
    }

    [Fact]
    public void PopoverAndHyphenatedAttributes()
    {
        (InteractivePage p, MutableDocument md) = Load("<div id=d>text <span id=s>more</span></div><p>after</p>");
        Step(p, md, Find(md, "s"), "popover", "auto");
        Step(p, md, Find(md, "s"), "popover", null);
        Step(p, md, Find(md, "d"), "x-click", "run");
    }

    [Fact]
    public void AttributesNothingReads()
    {
        (InteractivePage p, MutableDocument md) = Load("<style>[jsaction]{color:blue}[ping]::after{content:attr(ping)}</style><div id=d jsname=x>text <a id=a href=u>more</a></div>");
        Step(p, md, Find(md, "d"), "jsaction", "click:x");
        Step(p, md, Find(md, "d"), "jsname", "y");
        Step(p, md, Find(md, "a"), "ping", "/p");
        Step(p, md, Find(md, "a"), "ping", "/q");
        Step(p, md, Find(md, "d"), "jsaction", null);
    }
}
