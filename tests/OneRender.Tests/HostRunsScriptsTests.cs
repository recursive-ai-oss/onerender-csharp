using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>noscript follows <see cref="InteractivePage.HostRunsScripts"/> when it changes on a live page, and an open dialog takes focus.</summary>
public class HostRunsScriptsTests
{
    private const string Html = "<!DOCTYPE html><html><head><noscript id=h><style>p{margin:0}</style></noscript><style>body{margin:0}div:hover noscript{color:red}</style></head>"
        + "<body><noscript id=n><p>Turn scripts on <a id=a href=#x>here</a></p></noscript><div id=d><noscript id=m>in</noscript>text</div>"
        + "<div style='height:50px;overflow:auto' id=s><p style='height:500px'>tall</p></div></body></html>";

    private static HtmlPageOptions Options(bool scripts) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300, HostRunsScripts = scripts };

    private static string Describe(InteractivePage p) => p.Page.Styled.Dump() + "\n--\n" + p.Page.Boxes.Dump() + "\n--\n" + p.Page.Fragments.Dump();

    private static string? Display(InteractivePage p, string id) => p.GetResolvedValue(p.Page.Document.GetElementById(id), "display");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingItOnALivePageEqualsAPageBuiltWithIt(bool from)
    {
        InteractivePage page = InteractivePage.Create(Html, Options(from));
        page.HostRunsScripts = !from;
        Assert.Equal(!from, page.HostRunsScripts);
        Assert.Equal(Describe(InteractivePage.Create(Html, Options(!from))), Describe(page));
        page.HostRunsScripts = from;
        Assert.Equal(Describe(InteractivePage.Create(Html, Options(from))), Describe(page));
    }

    [Fact]
    public void TheResolvedDisplayIsNoneAlsoAfterARestyleAndInTheHead()
    {
        InteractivePage page = InteractivePage.Create(Html, Options(false));
        Assert.Equal("inline", Display(page, "m"));
        page.HostRunsScripts = true;
        page.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 5, Y = 5, PointerId = 1 });
        page.SetClassName(page.Page.Document.GetElementById("d"), "z");
        foreach (string id in new[] { "h", "n", "m" })
        {
            Assert.Equal("none", Display(page, id));
        }
    }

    [Fact]
    public void ANoscriptInsertedAfterTheChangeIsHidden()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><body><div id=d></div>");
        InteractivePage page = InteractivePage.Create(doc, Options(false));
        page.HostRunsScripts = true;
        MutableNode added = doc.CreateElement("noscript");
        added.AppendChild(doc.CreateTextNode("no"));
        doc.GetElementById("d").AppendChild(added);
        page.Flush();
        Assert.Equal(0, page.GetBoundingClientRect(doc.GetElementById("d")).Height);
    }

    [Fact]
    public void FocusInsideHiddenNoscriptIsDropped()
    {
        InteractivePage page = InteractivePage.Create(Html, Options(false));
        page.Focus(page.Page.Document.GetElementById("a"));
        page.HostRunsScripts = true;
        Assert.True(page.FocusedElement.IsNull);
    }

    [Theory]
    [InlineData("<dialog id=d open>x</dialog>", "d")]
    [InlineData("<dialog id=d open><button>b</button></dialog>", "d")]
    [InlineData("<dialog id=d>x</dialog>", null)]
    [InlineData("<dialog id=d open style='visibility:hidden'>x</dialog>", null)]
    public void AnOpenDialogTakesFocus(string body, string? focused)
    {
        InteractivePage page = InteractivePage.Create("<!DOCTYPE html><body>" + body, Options(false));
        page.Focus(page.Page.Document.GetElementById("d"));
        Assert.Equal(focused, page.FocusedElement.IsNull ? null : page.FocusedElement.GetAttribute("id"));
    }

    [Fact]
    public void AnOpenDialogIsNoTabStop()
    {
        InteractivePage page = InteractivePage.Create("<!DOCTYPE html><body><dialog open><button id=b>b</button></dialog>", Options(false));
        page.MoveFocus(forward: true);
        Assert.Equal("b", page.FocusedElement.GetAttribute("id"));
    }
}
