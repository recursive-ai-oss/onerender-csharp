using System.Linq;
using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Text;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Rendering that differs from a browser's in small ways: gradient stops with two positions, the shades of inset and outset borders (a default
/// button's black frame), hyphenation patterns of other languages, synthesized small capitals and superscripts, find in page and moving selected text in a field.
/// Expected numbers were read from captures of a reference browser at the same size.
/// </summary>
public class NicheRenderingTests
{
    private const string Head = "<!DOCTYPE html><html><body style='margin:0;font:16px Liberation Sans'>";

    private static RgbaImage Render(string body, int w = 64, int h = 64) => HtmlRender.ToImage(Head + body, new HtmlRenderOptions { Width = w, Height = h });

    private static (byte R, byte G, byte B) Px(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    private static void Near((byte R, byte G, byte B) expected, RgbaImage img, int x, int y, int tol = 2)
    {
        (byte r, byte g, byte b) = Px(img, x, y);
        Assert.True(
            Math.Abs(r - expected.R) <= tol && Math.Abs(g - expected.G) <= tol && Math.Abs(b - expected.B) <= tol,
            "pixel (" + x + "," + y + ") is " + r + "," + g + "," + b + ", expected " + expected.R + "," + expected.G + "," + expected.B);
    }

    // ---------------------------------------------------------------- gradients

    [Fact]
    public void ConicStopsWithTwoPositionsMakeHardEdges()
    {
        // Images 4 section 3.4: "blue 0 50%" is two stops; the first is lifted to the previous stop, and "green 0" starts at 50%.
        RgbaImage img = Render("<div style='width:40px;height:40px;background:conic-gradient(red 25%,blue 0 50%,green 0)'></div>");
        Near((255, 0, 0), img, 30, 10); // 0..25%: red (the first stop fills before itself)
        Near((0, 0, 255), img, 30, 30); // 25..50%: blue
        Near((0, 128, 0), img, 10, 30); // 50..100%: green
        Near((0, 128, 0), img, 10, 10);
    }

    // ---------------------------------------------------------------- border shades

    // A reference browser draws an outset border in black as grey edges: 168 on the top and left, 84 on the bottom and right.
    [Theory]
    [InlineData("black", 168, 84)]
    [InlineData("white", 255, 171)]
    [InlineData("#767676", 202, 33)]
    [InlineData("#202020", 200, 116)]
    [InlineData("#ebebeb", 255, 151)]
    public void OutsetBordersUseTheShadesOfABrowser(string color, int light, int dark)
    {
        RgbaImage img = Render("<div style='width:20px;height:20px;border:6px outset " + color + "'></div>", 40, 40);
        Near(((byte)light, (byte)light, (byte)light), img, 0, 15, 1);
        Near(((byte)light, (byte)light, (byte)light), img, 15, 0, 1);
        Near(((byte)dark, (byte)dark, (byte)dark), img, 31, 15, 1);
        Near(((byte)dark, (byte)dark, (byte)dark), img, 15, 31, 1);
        RgbaImage inset = Render("<div style='width:20px;height:20px;border:6px inset " + color + "'></div>", 40, 40);
        Near(((byte)dark, (byte)dark, (byte)dark), inset, 0, 15, 1);
        Near(((byte)light, (byte)light, (byte)light), inset, 31, 15, 1);
    }

    [Fact]
    public void ShadesKeepTheHueOfAColoredBorder()
    {
        RgbaImage img = Render("<div style='width:20px;height:20px;border:6px outset #3b82f6'></div>", 40, 40);
        Near((61, 135, 255), img, 0, 15, 1);
        Near((38, 85, 162), img, 31, 15, 1);
    }

    [Fact]
    public void AButtonWithAnAuthorBackgroundHasNoBlackFrame()
    {
        RgbaImage img = Render("<button style='margin:4px;background:#3b82f6;color:#fff'>Hello</button>", 100, 40);
        // The frame is the default border color shaded as an outset border: grey on the top and left, darker grey on the bottom and right.
        (byte r, byte g, byte b) top = Px(img, 20, 4);
        Assert.InRange(top.r, 150, 190);
        (byte r, byte g, byte b) bottom = Px(img, 20, 4 + 21 - 1);
        Assert.InRange(bottom.r, 70, 100);
    }

    // ---------------------------------------------------------------- hyphenation

    private static string Points(string lang, string word)
    {
        Span<bool> found = new bool[word.Length];
        Assert.True(PatternHyphenator.BuiltIn.TryHyphenate(lang, word, found));
        var sb = new List<int>();
        for (int i = 1; i < word.Length; i++)
        {
            if (found[i])
            {
                sb.Add(i);
            }
        }

        return string.Join(',', sb);
    }

    // The break points a reference browser uses for the same words (read from line breaks at many widths).
    [Theory]
    [InlineData("de", "Kaffeemaschine", "3,6,8")]
    [InlineData("de", "Verantwortlichkeit", "3,6,10,14")]
    [InlineData("de-CH", "Kaffeemaschine", "3,6,8")]
    [InlineData("fr", "gouvernement", "3,6,8")]
    [InlineData("fr", "anticonstitutionnellement", "2,4,8,10,12,16,19,21")]
    [InlineData("es", "información", "2,5,7")]
    [InlineData("it", "informazione", "2,5,7")]
    [InlineData("pt-BR", "desenvolvimento", "2,5,8,10")]
    [InlineData("nl", "ontwikkeling", "3,6,8")]
    [InlineData("uk", "інформація", "2,5,7")]
    [InlineData("en-GB", "programming", "3,7")]
    [InlineData("en", "international", "2,5,7")]
    public void BuiltInPatternsFindTheBreaksOfABrowser(string lang, string word, string expected) => Assert.Equal(expected, Points(lang, word));

    [Fact]
    public void ALanguageWithoutPatternsIsNotHyphenated()
    {
        Span<bool> found = new bool[10];
        Assert.False(PatternHyphenator.BuiltIn.TryHyphenate("zz", "programmer", found));
        Assert.False(PatternHyphenator.BuiltIn.TryHyphenate("", "programmer", found));
    }

    [Fact]
    public void GermanTextHyphenatesUnderItsLangAttribute()
    {
        const string Para = "<p style='width:90px;font:16px Liberation Serif;hyphens:auto;margin:0'>Kaffeemaschine Verantwortlichkeit</p>";
        RgbaImage plain = HtmlRender.ToImage("<!DOCTYPE html><html lang=de><body style='margin:0'>" + Para, new HtmlRenderOptions { Width = 100, Height = 120 });
        RgbaImage unknown = HtmlRender.ToImage("<!DOCTYPE html><html lang=zz><body style='margin:0'>" + Para, new HtmlRenderOptions { Width = 100, Height = 120 });
        Assert.False(plain.Pixels.AsSpan().SequenceEqual(unknown.Pixels), "German text breaks inside its words, other text overflows");
    }

    // ---------------------------------------------------------------- small capitals

    private static double WidthOf(string style, string text, string family = "Liberation Sans")
    {
        InteractivePage p = InteractivePage.Create(Head + "<span id=s style=\"font:20px '" + family + "';" + style + "\">" + text + "</span>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 100 });
        return p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Width;
    }

    [Fact]
    public void AllSmallCapsScalesSpacesToo()
    {
        double plain = WidthOf("font-variant-caps:all-small-caps", "small caps hello");
        double upper = WidthOf("", "SMALL CAPS HELLO");
        // Every character is drawn at 0.7 of the size, spaces included: the line is 0.7 of the capitals' width.
        Assert.InRange(plain / upper, 0.69, 0.71);
    }

    [Fact]
    public void UnicaseScalesTheCapitalsAndKeepsTheLowercase()
    {
        double normal = WidthOf("", "Unicase Hello");
        double unicase = WidthOf("font-variant-caps:unicase", "Unicase Hello");
        Assert.True(unicase < normal, "the capital letters U and H are drawn smaller");
        Assert.Equal(WidthOf("", "unicasehello"), WidthOf("font-variant-caps:unicase", "unicasehello"), 3);
    }

    [Fact]
    public void UnicaseScalesDigitsAndSpacesToo()
    {
        // Chrome 156 draws everything that is not a lowercase letter at the small size: its capture of "abc 123" has the digits and the gap
        // narrower than plain text by the same 0.7.
        Assert.Equal(WidthOf("", "123 ") * 0.7, WidthOf("font-variant-caps:unicase", "123 "), 1);
    }

    [Fact]
    public void SuperscriptPositionIsSynthesizedWhereTheFontHasNoForms()
    {
        // CSS Fonts 4 (font-variant-position): the run is drawn smaller and shifted unless the author turns synthesis off.
        Assert.True(WidthOf("font-variant-position:super", "sup 12") < WidthOf("", "sup 12"));
        Assert.Equal(WidthOf("", "sup 12"), WidthOf("font-variant-position:super;font-synthesis-position:none", "sup 12"), 3);
    }

    // ---------------------------------------------------------------- moving text in a field

    [Fact]
    public void MovingSelectedTextInAFieldUndoesInOneStep()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0;font:16px Liberation Sans'><input id=f value='hello world' style='width:200px;margin:0;box-sizing:border-box'>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = Layout.ScrollbarMode.Hidden }, new InteractionOptions { DragAndDrop = true });
        Node field = Ix.Id(p, "f");
        p.Focus(field, FocusReason.Script);
        p.SetSelection(field, 0, 5);
        var types = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(field), "beforeinput", e => types.Add(((InputEvent)e).InputType), new EventListenerOptions());
        Layout.Rect r = p.Layout.GetBoundingClientRect(field);
        double y = r.Y + 8;
        p.HandlePointer(Ix.Down(r.X + 15, y, 0));
        p.HandlePointer(Ix.Move(r.X + 21, y + 1, 10, MouseButtons.Primary));
        p.HandlePointer(Ix.Move(r.X + 190, y, 20, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(r.X + 190, y, 30));
        Assert.Equal(" worldhello", p.GetValue(field));
        Assert.Equal(["insertFromDrop", "deleteByDrag"], types);
        p.Undo();
        Assert.Equal("hello world", p.GetValue(field));
        p.Redo();
        Assert.Equal(" worldhello", p.GetValue(field));
    }

    // ---------------------------------------------------------------- find in page

    private static InteractivePage FindPage(string body, int h = 200) =>
        InteractivePage.Create("<!DOCTYPE html><html><body style='margin:0;font:16px Liberation Sans'>" + body,
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = h, Scrollbars = Layout.ScrollbarMode.Hidden });

    [Fact]
    public void FindTextCountsMatchesAcrossInlineElementsButNotBlocks()
    {
        InteractivePage p = FindPage("<p>Hello <b>wor</b>ld and hello again</p><p>hel</p><p>lo</p>");
        Assert.Equal(2, p.FindText("hello"));
        Assert.Equal(1, p.FindText("hello", FindOptions.MatchCase));
        Assert.Equal(1, p.FindText("o wor"));
        Assert.Equal(0, p.FindText("hello wo rld"));
        Assert.Equal(1, p.FindText("hello   World"));
        Assert.Equal(0, p.FindText("hel lo"));
        Assert.Equal(2, p.FindText("hello", FindOptions.WholeWord));
    }

    [Fact]
    public void FindTextWholeWordSkipsPartsOfWords()
    {
        InteractivePage p = FindPage("<p>cat concatenate cat. Cat</p>");
        Assert.Equal(4, p.FindText("cat"));
        Assert.Equal(3, p.FindText("cat", FindOptions.WholeWord));
        Assert.Equal(2, p.FindText("cat", FindOptions.WholeWord | FindOptions.MatchCase));
    }

    [Fact]
    public void FindTextSelectsTheActiveMatchAndFindNextWraps()
    {
        InteractivePage p = FindPage("<p id=a>one two one two one</p>");
        Assert.Equal(3, p.FindText("one"));
        Assert.Equal(0, p.FindActiveIndex);
        PageSelection s = p.DocumentSelection;
        Assert.Equal((0, 3), (s.AnchorOffset, s.FocusOffset));
        Assert.True(p.FindNext());
        Assert.Equal(8, p.DocumentSelection.AnchorOffset);
        Assert.True(p.FindNext());
        Assert.True(p.FindNext());
        Assert.Equal(0, p.FindActiveIndex);
        Assert.True(p.FindNext(forward: false));
        Assert.Equal(2, p.FindActiveIndex);
        Assert.Equal("one", string.Join("", p.FindMatches.Select(m => m.StartNode.Data.ToString().Substring(m.StartOffset, m.EndOffset - m.StartOffset)).Distinct()));
    }

    [Fact]
    public void FindTextSkipsHiddenTextAndSearchesFieldValues()
    {
        InteractivePage p = FindPage("<p style='display:none'>needle</p><script>needle</script><p>a needle</p><input value='needle here'><textarea>needle\nneedle</textarea>");
        Assert.Equal(4, p.FindText("needle"));
        Assert.Equal([false, true, true, true], p.FindMatches.Select(m => m.InControl).ToArray());
    }

    [Fact]
    public void FindTextScrollsTheActiveMatchIntoView()
    {
        InteractivePage p = FindPage("<div style='height:800px'>top</div><p id=t>the target word</p><div style='height:1600px'></div><p>bottom</p>", 200);
        Assert.Equal(1, p.FindText("target"));
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.InRange(r.Y, 0, 200 - r.Height);
        // The next search starts from where the viewport is now: the match at the bottom of the page is found when the viewport is there.
        Assert.Equal(1, p.FindText("bottom"));
        Layout.Rect b = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.True(b.Y < 0, "the page scrolled further down");
    }

    private static int Count(RgbaImage img, int x0, int x1, int r, int g, int b)
    {
        int n = 0;
        for (int y = 0; y < img.Height; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                (byte pr, byte pg, byte pb) = Px(img, x, y);
                n += Math.Abs(pr - r) < 4 && Math.Abs(pg - g) < 4 && Math.Abs(pb - b) < 4 ? 1 : 0;
            }
        }

        return n;
    }

    [Fact]
    public void FindHighlightsArePaintedYellowAndTheActiveOneOrange()
    {
        InteractivePage p = FindPage("<p style='margin:0;padding:10px 0 0 0;font:20px Liberation Sans'>aa bb aa</p>", 60);
        Assert.Equal(2, p.FindText("aa"));
        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(300, 60) { Fonts = FontProviders.CreateDefault() });
        RgbaImage img = DisplayListRasterizer.Render(list.Current, 300, 60);
        // The first match is active (orange), the second yellow; the text between them keeps the white page.
        Assert.True(Count(img, 0, 22, 255, 150, 50) > 100, "the active match is orange");
        Assert.Equal(0, Count(img, 24, 56, 255, 255, 0) + Count(img, 24, 56, 255, 150, 50));
        Assert.True(Count(img, 70, 100, 255, 255, 0) > 100, "the second match is yellow");
        p.ClearFind();
        var list2 = new RetainedDisplayList();
        p.Repaint(new Painter(), list2, new PaintOptions(300, 60) { Fonts = FontProviders.CreateDefault() });
        RgbaImage clear = DisplayListRasterizer.Render(list2.Current, 300, 60);
        Assert.Equal(0, Count(clear, 0, 100, 255, 150, 50) + Count(clear, 0, 100, 255, 255, 0));
    }

    [Fact]
    public void FindFollowsTheDocumentWhenItChanges()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body><p id=a>one</p><p id=b>one</p>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        Assert.Equal(2, p.FindText("one"));
        MutableNode a = default;
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == "a")
            {
                a = n;
            }

            for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }

        a.SetAttribute("style", "display:none");
        Assert.Equal(1, p.FindCount);
    }
}
