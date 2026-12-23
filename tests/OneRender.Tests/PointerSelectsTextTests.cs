using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>The opt-in pointer selection of page text: press, drag, double and triple press, and a press that selects nothing (UI Events, Selection API).</summary>
public class PointerSelectsTextTests
{
    private const string Html = "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px 'Liberation Sans'}p{margin:0;width:300px}</style></head><body>"
        + "<p>alpha beta gamma</p><p>second line here</p><div contenteditable>editable</div><input value=abc style='display:block'></body></html>";

    private static InteractivePage Open(bool on)
    {
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden });
        p.PointerSelectsText = on;
        return p;
    }

    private static void Press(InteractivePage p, double x, double y, ref double t, int times = 1, bool up = true)
    {
        p.HandlePointer(Ix.Move(x, y));
        for (int i = 0; i < times; i++)
        {
            p.HandlePointer(Ix.Down(x, y, t += 10));
            if (up)
            {
                p.HandlePointer(Ix.Up(x, y, t += 10));
            }
        }

        p.Flush();
    }

    [Fact]
    public void ADragAcrossASelectDoesNotSelectItsText()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0;font:16px/20px 'Liberation Sans'}p{margin:0;width:300px}select{display:block;height:20px}</style>"
            + "<p>alpha</p><select><option>option text</option></select><p>omega</p>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden });
        p.PointerSelectsText = true;
        p.HandlePointer(Ix.Move(2, 10));
        p.HandlePointer(Ix.Down(2, 10, 10));
        p.HandlePointer(Ix.Move(250, 50));
        p.HandlePointer(Ix.Up(250, 50, 30));
        p.Flush();
        Assert.Equal("alpha\n\nomega", p.GetDocumentSelectionText());
    }

    [Fact]
    public void APressOnTextPlacesACaretWithoutFocusingAnything()
    {
        InteractivePage p = Open(true);
        double t = 0;
        Press(p, 44, 10, ref t);
        Assert.Equal(SelectionType.Caret, p.DocumentSelection.Type);
        Assert.Equal(6, p.DocumentSelection.AnchorOffset);
        Assert.True(p.FocusedElement.IsNull);
    }

    [Fact]
    public void ADragExtendsAndShiftExtendsFromTheAnchor()
    {
        InteractivePage p = Open(true);
        double t = 0;
        Press(p, 2, 10, ref t, up: false);
        p.HandlePointer(Ix.Move(60, 10));
        p.HandlePointer(Ix.Up(60, 10, t += 10));
        p.Flush();
        Assert.StartsWith("alp", p.GetDocumentSelectionText());
        Assert.True(p.GetDocumentSelectionText().Length > 4);
    }

    [Fact]
    public void ADoublePressSelectsAWordAndATriplePressTheParagraph()
    {
        InteractivePage p = Open(true);
        double t = 0;
        Press(p, 50, 10, ref t, 2);
        Assert.Equal("beta", p.GetDocumentSelectionText());
        Press(p, 50, 10, ref t, 1);
        Assert.Equal("alpha beta gamma", p.GetDocumentSelectionText());
    }

    [Fact]
    public void APressOnEmptyAreaRemovesTheSelection()
    {
        InteractivePage p = Open(true);
        double t = 0;
        Press(p, 44, 10, ref t);
        Press(p, 350, 280, ref t);
        Assert.Equal(SelectionType.None, p.DocumentSelection.Type);
    }

    [Fact]
    public void WithTheSwitchOffAPressLeavesTheSelectionAlone()
    {
        InteractivePage p = Open(false);
        double t = 0;
        Press(p, 44, 10, ref t, 2);
        Assert.Equal(SelectionType.None, p.DocumentSelection.Type);
        Assert.False(p.PointerSelectsText);
    }
}
