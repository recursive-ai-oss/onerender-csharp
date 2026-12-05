using OneRender.Style;
using OneRender.Tests.Support;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>getComputedStyle() reads of <c>content</c>: attr() is replaced by the attribute's value and alternative text is kept.</summary>
public class ComputedContentTests
{
    private static StyledNode Find(string body, string css, string id, StyledNodeKind kind)
    {
        string html = "<!DOCTYPE html><html><head><style>" + css + "</style></head><body>" + body + "</body></html>";
        Pipeline p = Pipeline.FromHtml(html, 400, 300, userAgentSheet: true);
        StyledNode e = p.Styled.FindBySource(p.Document.GetElementById(id).Index);
        if (kind == StyledNodeKind.Element)
        {
            return e;
        }

        for (StyledNode c = e.FirstChild; c.IsValid; c = c.NextSibling)
        {
            if (c.Kind == kind)
            {
                return c;
            }
        }

        throw new InvalidOperationException("no " + kind);
    }

    [Fact]
    public void AttrInContentReadsBackAsTheAttributeValue()
    {
        Assert.Equal("\"T\"", ComputedStyleSerializer.Get(Find("<div id=a title=T></div>", "#a::after{content:attr(title)}", "a", StyledNodeKind.After), "content"));
        Assert.Equal("\"\"", ComputedStyleSerializer.Get(Find("<div id=a></div>", "#a{content:attr(title)}", "a", StyledNodeKind.Element), "content"));
        Assert.Equal("\"[T]\"", ComputedStyleSerializer.Get(Find("<div id=a title=T></div>", "#a::before{content:'[' attr(title) ']'}", "a", StyledNodeKind.Before), "content"));
    }

    [Fact]
    public void AlternativeTextIsKeptInContent()
    {
        Assert.Equal("\"x\" / \"alt\"", ComputedStyleSerializer.Get(Find("<div id=a></div>", "#a::before{content:'x' / 'alt'}", "a", StyledNodeKind.Before), "content"));
    }
}
