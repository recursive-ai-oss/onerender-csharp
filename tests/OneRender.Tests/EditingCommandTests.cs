using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>The formatting and block commands of the execCommand draft on editing hosts.</summary>
public class EditingCommandTests
{
    private static (InteractivePage Page, MutableNode Ed) Make(string inner)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{font:16px Liberation Sans}</style></head><body><div id=ed contenteditable=true>" + inner + "</div></body></html>");
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        MutableNode ed = md.GetElementById("ed");
        p.Focus(ed, FocusReason.Script);
        return (p, ed);
    }

    private static void Select(InteractivePage p, MutableNode a, int ao, MutableNode b, int bo) =>
        Assert.True(p.SetBaseAndExtent(p.NodeOf(a), ao, p.NodeOf(b), bo));

    [Theory]
    [InlineData("justifyCenter", "", "<div style=\"text-align: center;\">abc</div>")]
    [InlineData("indent", "", "<blockquote>abc</blockquote>")]
    [InlineData("insertOrderedList", "", "<ol><li>abc</li></ol>")]
    [InlineData("insertUnorderedList", "", "<ul><li>abc</li></ul>")]
    [InlineData("formatBlock", "<h1>", "<h1>abc</h1>")]
    [InlineData("foreColor", "ff0000", "<font color=\"#ff0000\">abc</font>")]
    [InlineData("fontSize", "5", "<font size=\"5\">abc</font>")]
    [InlineData("createLink", "x.html", "<a href=\"x.html\">abc</a>")]
    [InlineData("insertHorizontalRule", "", "<hr><br>")]
    public void ACommandMakesTheMarkupOfTheDraft(string command, string value, string expected)
    {
        (InteractivePage p, MutableNode ed) = Make("abc");
        Select(p, ed.FirstChild, 0, ed.FirstChild, 3);
        Assert.True(p.ExecCommand(command, value));
        Assert.Equal(expected, ed.GetHtml());
    }

    [Fact]
    public void CommandsAreUndoneByTheirOppositesAndAnswerQueries()
    {
        (InteractivePage p, MutableNode ed) = Make("<ul><li>abc</li></ul>");
        Select(p, ed.FirstChild.FirstChild.FirstChild, 1, ed.FirstChild.FirstChild.FirstChild, 2);
        Assert.True(p.QueryCommandState("insertUnorderedList"));
        Assert.False(p.QueryCommandIndeterm("insertUnorderedList"));
        Assert.True(p.ExecCommand("insertUnorderedList"));
        Assert.Equal("<div>abc</div>", ed.GetHtml());
        Assert.True(p.ExecCommand("justifyRight"));
        Assert.Equal("right", p.QueryCommandValue("justifyRight"));
        Assert.True(p.QueryCommandState("justifyRight"));
    }

    [Fact]
    public void AStyleAskedForAtACaretGoesToTheTextTypedNext()
    {
        (InteractivePage p, MutableNode ed) = Make("ab");
        p.CollapseSelection(ed.FirstChild, 1);
        Assert.True(p.ExecCommand("bold"));
        Assert.True(p.QueryCommandState("bold"));
        Assert.True(p.ExecCommand("insertText", "x"));
        Assert.Equal("a<b>x</b>b", ed.GetHtml());
    }

    [Fact]
    public void StyleWithCssWritesStylesAndAHostThatIsTooDeepIsLeftAlone()
    {
        (InteractivePage p, MutableNode ed) = Make("abc");
        Select(p, ed.FirstChild, 0, ed.FirstChild, 3);
        Assert.True(p.ExecCommand("styleWithCSS", "true"));
        Assert.True(p.ExecCommand("bold"));
        Assert.Equal("<span style=\"font-weight: bold;\">abc</span>", ed.GetHtml());

        (p, ed) = Make(string.Concat(Enumerable.Repeat("<span>", 300)) + "x");
        MutableNode text = ed;
        while (!text.FirstChild.IsNull)
        {
            text = text.FirstChild;
        }

        Select(p, text, 0, text, 1);
        string before = ed.GetHtml();
        Assert.False(p.ExecCommand("italic"));
        Assert.Equal(before, ed.GetHtml());
    }

    [Fact]
    public void ACommandActsOnASelectionInAHostWithoutFocus()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><div id=ed contenteditable=true>abc</div>");
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        MutableNode ed = md.GetElementById("ed");
        Select(p, ed.FirstChild, 1, ed.FirstChild, 2);
        Assert.True(p.ExecCommand("italic"));
        Assert.Equal("a<i>b</i>c", ed.GetHtml());
        Assert.True(p.QueryCommandState("italic"));
    }
}
