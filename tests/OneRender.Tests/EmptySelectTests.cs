using OneRender.Image;
using System.Linq;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>A drop-down with nothing selected shows nothing, until an option is chosen, the form is reset or the options change.</summary>
public class EmptySelectTests
{
    private const string Body = "<!DOCTYPE html><form id=f><select id=s name=n required><option id=a>one</option><option id=b>two</option></select></form>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    // The text the page draws.
    private static string Drawn(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        return string.Concat(Enumerable.Range(0, list.Count).Where(i => list[i].Kind == ItemKind.GlyphRun).Select(i => list[i].GlyphRun.Text.ToString()));
    }

    private static KeyInput Press(string key) => new() { Down = true, Key = key };

    [Fact]
    public void NothingSelectedIsShownSubmittedAndValidatedAsNothing()
    {
        InteractivePage p = InteractivePage.Create(Body, Options());
        Node s = p.Page.Document.GetElementById("s");
        p.SetSelectedIndex(s, -1);
        Assert.Equal(-1, p.GetSelectedIndex(s));
        Assert.Equal(string.Empty, Drawn(p));
        Assert.False(p.CheckValidity(s));
        Assert.False(p.IsOptionSelected(p.Page.Document.GetElementById("a")));

        p.Focus(s);
        p.HandleKey(Press(" "));
        Assert.True(p.IsDropdownOpen(s));
        p.HandleKey(Press("Escape"));
        Assert.Equal(-1, p.GetSelectedIndex(s));
        p.HandleKey(Press("ArrowDown"));
        Assert.Equal(0, p.GetSelectedIndex(s));
        Assert.Equal("one", Drawn(p));
    }

    [Fact]
    public void DeselectingTheShownOptionSelectsTheFirst()
    {
        InteractivePage p = InteractivePage.Create(Body, Options());
        Node s = p.Page.Document.GetElementById("s"), a = p.Page.Document.GetElementById("a"), b = p.Page.Document.GetElementById("b");
        p.SetSelectedIndex(s, 1);
        p.SetOptionSelected(b, false);
        Assert.Equal(0, p.GetSelectedIndex(s));
        p.SetOptionSelected(a, false);
        Assert.Equal(0, p.GetSelectedIndex(s));
        p.SetSelectedIndex(s, -1);
        p.SetOptionSelected(a, false);
        Assert.Equal(-1, p.GetSelectedIndex(s));
    }

    [Theory]
    [InlineData(-1, "add", 0, "one")]
    [InlineData(-1, "remove", 0, "one")]
    [InlineData(1, "remove", 0, "one")]
    [InlineData(1, "add", 1, "two")]
    public void ChangedOptionsAskForAReset(int chosen, string change, int index, string text)
    {
        MutableDocument md = MutableDocument.Parse(Body);
        using InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode select = md.Root.QuerySelector("select"), b = md.Root.QuerySelector("#b");
        p.SetSelectedIndex(p.NodeOf(select), chosen);
        p.Flush();
        if (change == "add")
        {
            MutableNode option = md.CreateElement("option");
            option.AppendChild(md.CreateTextNode("three"));
            select.AppendChild(option);
        }
        else
        {
            b.Remove();
        }

        p.Flush();
        Assert.Equal(index, p.GetSelectedIndex(p.NodeOf(select)));
        Assert.Equal(text, Drawn(p));
    }
}
