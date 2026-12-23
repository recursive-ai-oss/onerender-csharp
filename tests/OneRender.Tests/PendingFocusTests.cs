using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Controls just added to the mutable document take part in sequential navigation before anything else flushes the page.</summary>
public class PendingFocusTests
{
    private static (MutableDocument, InteractivePage, MutableNode) Appended()
    {
        MutableDocument md = MutableDocument.Parse("<!doctype html><body><p>text</p>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        p.Flush();
        MutableNode button = md.CreateElement("button");
        md.Root.LastChild.LastChild.AppendChild(button);
        md.Commit();
        return (md, p, button);
    }

    [Fact]
    public void TheTabOrderHasAnAppendedButton()
    {
        (_, InteractivePage p, _) = Appended();
        Assert.Equal("button", Assert.Single(p.GetTabOrder()).LocalName);
    }

    [Theory]
    [InlineData(KeyModifiers.None)]
    [InlineData(KeyModifiers.Shift)]
    public void TabReachesAnAppendedButton(KeyModifiers modifiers)
    {
        (_, InteractivePage p, MutableNode button) = Appended();
        p.HandleKey(Ix.Key("Tab", m: modifiers));
        Assert.Equal(button, p.FocusedMutableNode);
    }

    [Fact]
    public void FocusAcceptsAnAppendedButton()
    {
        (_, InteractivePage p, MutableNode button) = Appended();
        p.Focus(button);
        Assert.Equal(button, p.FocusedMutableNode);
    }
}
