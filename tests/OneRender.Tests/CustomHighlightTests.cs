using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Custom highlights (CSS Custom Highlight API 1): a highlighted page is drawn as the same page with the styles on elements.</summary>
public class CustomHighlightTests
{
    private const string Head = "<!doctype html><style>body { font: 20px/1.5 monospace; margin: 8px } img { width: 20px; height: 20px }</style>";

    private static (MutableDocument Doc, InteractivePage Page) Open(string html)
    {
        MutableDocument md = MutableDocument.Parse(Head + html);
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 120, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        return (md, page);
    }

    private static MutableNode Body(MutableDocument md)
    {
        MutableNode n = md.Root.LastChild.LastChild;
        Assert.Equal("body", n.LocalName);
        return n;
    }

    // A range over the text of the body's n-th child element or text node.
    private static HighlightRange Range(InteractivePage page, MutableNode text, int from, int to)
    {
        Node n = page.NodeOf(text);
        return new HighlightRange(n, from, n, to);
    }

    private sealed class Screen(InteractivePage page)
    {
        private readonly Painter _painter = new();
        private readonly RetainedDisplayList _list = new();

        public byte[] Draw()
        {
            page.Repaint(_painter, _list, new PaintOptions(300, 120) { Fonts = FontProviders.CreateDefault(), Scroll = page.Page.Scroll });
            return DisplayListRasterizer.Render(_list.Current, 300, 120, new RasterOptions { Background = PaintColor.White }).Pixels;
        }
    }

    private static byte[] Draw(string html) => new Screen(Open(html).Page).Draw();

    [Theory]
    [InlineData("background-color: yellow; color: blue")]
    [InlineData("text-decoration: underline line-through; text-decoration-color: red")]
    [InlineData("color: transparent")]
    [InlineData("text-shadow: 5px 10px green; color: blue")]
    public void AHighlightLooksLikeTheStyleOnAnElement(string style)
    {
        (MutableDocument md, InteractivePage page) = Open($"<style>::highlight(a) {{ {style} }}</style><body>one two three");
        MutableNode text = Body(md).FirstChild;
        page.SetCustomHighlights([new CustomHighlight("a", [Range(page, text, 4, 7)])]);

        Assert.Equal(Draw($"<style>span {{ {style} }}</style><body>one <span>two</span> three"), new Screen(page).Draw());
    }

    [Fact]
    public void LayersStackByPriorityAndThenByRegistration()
    {
        const string rules = "<style>::highlight(a) { background-color: yellow; color: blue } ::highlight(b) { background-color: orange }</style>";
        (MutableDocument md, InteractivePage page) = Open(rules + "<body>abcdefghi");
        MutableNode text = Body(md).FirstChild;
        HighlightRange first = Range(page, text, 0, 6), second = Range(page, text, 3, 9);
        var screen = new Screen(page);

        page.SetCustomHighlights([new CustomHighlight("a", [first]), new CustomHighlight("b", [second])]);
        string both = "<style>.y { background: yellow; color: blue } .o { background: orange }</style><body>";
        Assert.Equal(Draw(both + "<span class=y>abc</span><span class=o style='color: blue'>def</span><span class=o>ghi</span>"), screen.Draw());

        page.SetCustomHighlights([new CustomHighlight("a", [first], 1), new CustomHighlight("b", [second])]);
        Assert.Equal(Draw(both + "<span class=y>abcdef</span><span class=o>ghi</span>"), screen.Draw());

        page.SetCustomHighlights([]);
        Assert.Equal(Draw(rules + "<body>abcdefghi"), screen.Draw());
    }

    [Fact]
    public void AHighlightFollowsItsNodesThroughEditsAndLiesBelowTheSelection()
    {
        const string rules = "<style>::highlight(a) { background-color: yellow; color: green } ::selection { background-color: black }</style>";
        (MutableDocument md, InteractivePage page) = Open(rules + "<body><div>second</div>");
        MutableNode body = Body(md);
        MutableNode text = body.FirstChild.FirstChild;
        page.SetCustomHighlights([new CustomHighlight("a", [Range(page, text, 0, 6)])]);
        var screen = new Screen(page);
        screen.Draw();

        MutableNode added = md.CreateElement("div");
        added.AppendChild(md.CreateTextNode("first"));
        body.InsertBefore(added, body.FirstChild);

        string expected = rules + "<body><div>first</div><div><span style='background: yellow; color: green'>second</span></div>";
        Assert.Equal(Draw(expected), screen.Draw());

        // The selection covers the highlighted word and paints over it, keeping the highlight's text color.
        Assert.True(page.SetBaseAndExtent(text, 0, text, 6));
        Assert.Equal(Draw(expected.Replace("background: yellow", "display: inline-block; height: 30px; vertical-align: top; background: black", StringComparison.Ordinal)), screen.Draw());
    }

    [Fact]
    public void RangesThatAreNotInTheDocumentOrAreInvertedPaintNothing()
    {
        const string rules = "<style>::highlight(a) { background-color: yellow }</style>";
        (MutableDocument md, InteractivePage page) = Open(rules + "<body>text");
        MutableNode body = Body(md);
        MutableNode text = body.FirstChild;
        Node inDocument = page.NodeOf(text);
        page.SetCustomHighlights(
        [
            new CustomHighlight("a", [new HighlightRange(inDocument, 3, inDocument, 1), new HighlightRange(default, 0, inDocument, 2), new HighlightRange(inDocument, 2, inDocument, 2)]),
            new CustomHighlight("::selection", [new HighlightRange(inDocument, 0, inDocument, 4)]),
            new CustomHighlight("", [new HighlightRange(inDocument, 0, inDocument, 4)]),
        ]);

        Assert.Equal(Draw(rules + "<body>text"), new Screen(page).Draw());
    }

    private static byte[] Selected(string html, int from, int to)
    {
        (MutableDocument md, InteractivePage page) = Open(html);
        MutableNode block = Body(md).FirstChild;
        page.SetBaseAndExtent(block, from, block, to);
        return new Screen(page).Draw();
    }

    [Theory]
    [InlineData("text-decoration: underline; color: blue")]
    [InlineData("text-shadow: 5px 10px green; color: blue")]
    public void ASelectionDrawsItsRulesDecorationsAndShadows(string style)
    {
        byte[] selected = Selected($"<style>div::selection {{ {style} }}</style><body><div>one two three</div>", 0, 1);

        Assert.Equal(Draw($"<style>span {{ {style} }}</style><body><div><span>one two three</span></div>"), selected);
    }

    // CSS Pseudo-Elements 4 section 3.5: a rule that gives neither color leaves the browser's pair.
    [Theory]
    [InlineData("foo: bar")]
    [InlineData("background-color: red; background-color: revert")]
    public void ARuleWithoutColorsKeepsTheBrowsersHighlight(string style)
    {
        const string body = "<body><div>one two</div>";

        Assert.Equal(Selected(body, 0, 1), Selected($"<style>div::selection {{ {style} }}</style>" + body, 0, 1));
    }

    [Fact]
    public void ASelectionEndingWithItsBlockDoesNotSelectTheLineBreak()
    {
        const string body = "<body><div>one two</div>\n<div>after</div>";
        (MutableDocument md, InteractivePage page) = Open(body);
        MutableNode text = Body(md).FirstChild.FirstChild;
        page.SetBaseAndExtent(text, 0, text, 7);

        Assert.Equal(new Screen(page).Draw(), Selected(body, 0, 1));
    }

    [Theory]
    [InlineData("background: green")]
    [InlineData("text-decoration: underline; text-decoration-color: red")]
    public void AChangedSelectionIsRepaintedAsAFreshPageDrawsIt(string style)
    {
        string html = $"<style>::selection {{ {style} }}</style><body><div>one</div>\n<div>two</div><div>three</div>";
        (MutableDocument md, InteractivePage page) = Open(html);
        var screen = new Screen(page);
        MutableNode body = Body(md);
        foreach ((int from, int to) in new[] { (0, 1), (0, 3), (2, 3), (0, 0), (0, 4) })
        {
            page.SetBaseAndExtent(body, from, body, to);
            (MutableDocument fresh, InteractivePage other) = Open(html);
            other.SetBaseAndExtent(Body(fresh), from, Body(fresh), to);

            Assert.Equal(new Screen(other).Draw(), screen.Draw());
        }
    }

    // CSS Pseudo-Elements 4 section 3 (highlight bounds): at least the text's own box, and out to the edges of a taller line.
    [Theory]
    [InlineData("line-height: 0.5", "line-height: 0.5")]
    [InlineData("line-height: 3", "display: inline-block; height: 60px; vertical-align: top")]
    public void ASelectionCoversTheTextsBoxAndTheLine(string line, string marked)
    {
        const string colors = "background: green; color: yellow";
        byte[] selected = Selected($"<style>div {{ {line} }} div::selection {{ {colors} }}</style><body><div>one</div>", 0, 1);

        Assert.Equal(Draw($"<style>div {{ {line} }} span {{ {colors}; {marked} }}</style><body><div><span>one</span></div>"), selected);
    }

    [Fact]
    public void ATransparentSelectionColorHidesTheSelectedText()
    {
        byte[] selected = Selected("<style>div::selection { background: blue; color: transparent }</style><body><div>one</div>", 0, 1);

        Assert.Equal(Draw("<style>span { display: inline-block; height: 30px; vertical-align: top; background: blue; color: transparent }</style><body><div><span>one</span></div>"), selected);
    }

    // The text's own decoration takes the highlight's color over the selected stretch.
    [Fact]
    public void ASelectionColorsTheTextsDecoration()
    {
        const string decorated = "div { text-decoration: line-through black 4px }";
        (MutableDocument md, InteractivePage page) = Open($"<style>{decorated} div::selection {{ color: green; background: transparent }}</style><body><div>abcde</div>");
        MutableNode text = Body(md).FirstChild.FirstChild;
        page.SetBaseAndExtent(text, 1, text, 4);

        (MutableDocument other, InteractivePage same) = Open($"<style>{decorated} div::highlight(a) {{ color: green }}</style><body><div>abcde</div>");
        same.SetCustomHighlights([new CustomHighlight("a", [Range(same, Body(other).FirstChild.FirstChild, 1, 4)])]);
        Assert.Equal(new Screen(same).Draw(), new Screen(page).Draw());
    }

    [Theory]
    [InlineData("", "background: #e9d2fd; color: black")]
    [InlineData("::target-text { background: green; color: lime }", "background: green; color: lime")]
    [InlineData("::target-text { color: blue }", "color: blue")]
    public void TargetTextLooksLikeTheStyleOnAnElement(string rules, string style)
    {
        const string link = "div { color: blue }";
        (MutableDocument md, InteractivePage page) = Open($"<style>{link} {rules}</style><body><div>one two three</div>");
        MutableNode text = Body(md).FirstChild.FirstChild;
        var screen = new Screen(page);
        byte[] plain = screen.Draw();
        page.SetTargetText([Range(page, text, 4, 7)]);

        Assert.Equal(Draw($"<style>{link} span {{ {style} }}</style><body><div>one <span>two</span> three</div>"), screen.Draw());

        page.SetTargetText([]);
        Assert.Equal(plain, screen.Draw());
    }

    [Fact]
    public void TargetTextFollowsEditsAndLiesBetweenCustomHighlightsAndTheSelection()
    {
        const string rules = "<style>::highlight(a) { background-color: yellow } ::target-text { background-color: orange } ::selection { background-color: black }</style>";
        (MutableDocument md, InteractivePage page) = Open(rules + "<body><div>abcdefghi</div>");
        MutableNode body = Body(md);
        MutableNode text = body.FirstChild.FirstChild;
        page.SetCustomHighlights([new CustomHighlight("a", [Range(page, text, 0, 6)])]);
        page.SetTargetText([Range(page, text, 3, 9)]);
        page.SetBaseAndExtent(text, 6, text, 9);
        var screen = new Screen(page);
        screen.Draw();
        body.InsertBefore(md.CreateElement("hr"), body.FirstChild);

        Assert.Equal(
            Draw(rules + "<style>.y { background: yellow } .o { background: orange } .s { display: inline-block; height: 30px; vertical-align: top; background: black; color: black }</style><body><hr><div><span class=y>abc</span><span class=o>def</span><span class=s>ghi</span></div>"),
            screen.Draw());
    }

    // ::first-letter cuts the text node: the pieces keep their places in it.
    [Fact]
    public void ARangeOverTextCutByAFirstLetterKeepsItsOffsets()
    {
        const string rules = "<style>div::first-letter { color: purple } ::highlight(a) { background-color: yellow }</style>";
        (MutableDocument md, InteractivePage page) = Open(rules + "<body><div>(abcdef</div>");
        page.SetCustomHighlights([new CustomHighlight("a", [Range(page, Body(md).FirstChild.FirstChild, 1, 4)])]);

        Assert.Equal(
            Draw("<style>span { background: yellow } b { font-weight: normal; color: purple }</style><body><div><b>(</b><span><b>a</b>bc</span>def</div>"),
            new Screen(page).Draw());
    }

    [Fact]
    public void ACaretColorChangedWhileTheFieldIsFocusedIsPaintedAnew()
    {
        const string field = "<body><input value=ab>";
        (MutableDocument md, InteractivePage page) = Open(field);
        MutableNode input = Body(md).FirstChild;
        var screen = new Screen(page);
        page.Focus(input);
        screen.Draw();
        input.SetAttribute("style", "caret-color: red");

        (MutableDocument fresh, InteractivePage other) = Open("<body><input value=ab style='caret-color: red'>");
        other.Focus(Body(fresh).FirstChild);
        Assert.Equal(new Screen(other).Draw(), screen.Draw());
    }

    [Fact]
    public void AnInnerBoxsDecorationLiesOverAnOuterOnes()
    {
        const string both = "text-decoration: 4px underline";

        Assert.Equal(
            Draw($"<style>span {{ {both} black }}</style><body><div><span>abc</span></div>"),
            Draw($"<style>div {{ {both} green }} span {{ {both} black }}</style><body><div><span>abc</span></div>"));
    }

    [Theory]
    [InlineData("vertical-rl")]
    [InlineData("vertical-lr")]
    public void AHighlightInVerticalTextCoversTheTextsBox(string mode)
    {
        string rules = $"<style>body {{ writing-mode: {mode} }} ::highlight(a) {{ background: yellow }} span {{ background: yellow }}</style>";
        (MutableDocument md, InteractivePage page) = Open(rules + "<body>one two");
        page.SetCustomHighlights([new CustomHighlight("a", [Range(page, Body(md).FirstChild, 0, 3)])]);

        Assert.Equal(Draw(rules + "<body><span>one</span> two"), new Screen(page).Draw());
    }
}
