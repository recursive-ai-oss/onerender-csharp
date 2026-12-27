using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// The boxes a control makes inside itself have no element of their own, and follow the control's style as a build of the page makes them.
public class GeneratedControlPartRestyleTests
{
    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    [Theory]
    [InlineData("file", "color:teal")]
    [InlineData("file", "font-size:20px")]
    [InlineData("file", "font-family:serif;line-height:3")]
    [InlineData("file", "zoom:2")]
    [InlineData("color", "font-size:20px;border:3px solid red")]
    [InlineData("date", "color:teal;font-size:20px")]
    [InlineData("time", "color:teal;font-size:20px")]
    [InlineData("number", "color:teal;font-size:20px")]
    [InlineData("search", "color:teal;font-size:20px")]
    [InlineData("range", "accent-color:teal;font-size:20px")]
    [InlineData("text", "color:teal;font-size:20px")]
    public void PartsFollowANewStyle(string type, string css)
    {
        MutableDocument document = MutableDocument.Parse("<!DOCTYPE html><input id=f type=" + type + ">");
        InteractivePage page = InteractivePage.Create(document, Options());
        page.Flush();
        document.GetElementById("f").SetAttribute("style", css);
        StructuralEditEqualityTests.AssertSameAsFresh(page, document, css, Options());
        document.GetElementById("f").SetAttribute("style", string.Empty);
        StructuralEditEqualityTests.AssertSameAsFresh(page, document, "taken back", Options());
    }

    [Theory]
    [InlineData("div{color:teal;font-size:20px}")]
    [InlineData("input{color:teal;font-size:20px}")]
    public void PartsFollowANewStyleSheet(string sheet)
    {
        MutableDocument document = MutableDocument.Parse("<!DOCTYPE html><div style='font:16px serif'><input type=file style='color:inherit;font:inherit'></div><p>after");
        InteractivePage page = InteractivePage.Create(document, Options());
        page.Flush();
        MutableNode style = document.CreateElement("style");
        style.AppendChild(document.CreateTextNode(sheet));
        document.Root.LastChild.AppendChild(style);
        StructuralEditEqualityTests.AssertSameAsFresh(page, document, sheet, Options());
    }
}
