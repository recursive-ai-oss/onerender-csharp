using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>keyCode and editing shortcuts follow the keyboard layout: the character the key gives, or the Latin letter the host names.</summary>
public class KeyboardLayoutTests
{
    private static (InteractivePage Page, List<string> Seen) Make(string body)
    {
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html>" + body, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        Node t = p.Page.Document.GetElementById("t");
        p.Focus(t);
        var seen = new List<string>();
        p.Events.AddEventListener(t, "keydown", e => { var k = (KeyboardEvent)e; seen.Add($"{k.Key} {k.KeyCode}"); });
        return (p, seen);
    }

    [Theory]
    [InlineData("z", "KeyY", '\0', KeyModifiers.None, 90)] // German
    [InlineData("y", "KeyZ", '\0', KeyModifiers.None, 89)]
    [InlineData("-", "Slash", '\0', KeyModifiers.None, 189)]
    [InlineData("7", "Digit7", '\0', KeyModifiers.None, 55)]
    [InlineData("/", "Digit7", '\0', KeyModifiers.Shift, 55)]
    [InlineData("&", "Digit1", '\0', KeyModifiers.None, 49)] // French
    [InlineData("1", "Digit1", '\0', KeyModifiers.Shift, 49)]
    [InlineData(",", "KeyM", '\0', KeyModifiers.None, 188)]
    [InlineData("a", "KeyQ", '\0', KeyModifiers.None, 65)]
    [InlineData("с", "KeyC", '\0', KeyModifiers.None, 67)] // Russian
    [InlineData("с", "KeyC", 'c', KeyModifiers.Control, 67)]
    [InlineData("ж", "Semicolon", '\0', KeyModifiers.None, 186)]
    [InlineData("ψ", "KeyC", 'c', KeyModifiers.None, 67)] // Greek
    [InlineData(";", "KeyQ", 'q', KeyModifiers.None, 81)]
    [InlineData("!", "Digit1", '\0', KeyModifiers.Shift, 49)] // US
    [InlineData("?", "Slash", '\0', KeyModifiers.Shift, 191)]
    [InlineData("5", "Numpad5", '\0', KeyModifiers.None, 101)]
    [InlineData("+", "NumpadAdd", '\0', KeyModifiers.None, 107)]
    [InlineData(".", "NumpadDecimal", '\0', KeyModifiers.None, 110)]
    [InlineData("Clear", "Numpad5", '\0', KeyModifiers.None, 12)]
    [InlineData("Enter", "NumpadEnter", '\0', KeyModifiers.None, 13)]
    [InlineData("F13", "F13", '\0', KeyModifiers.None, 124)]
    public void KeyCodeFollowsTheLayout(string key, string code, char letter, KeyModifiers modifiers, int expected)
    {
        (InteractivePage p, List<string> seen) = Make("<div id=t tabindex=0>x</div>");
        p.HandleKey(new KeyInput { Down = true, Key = key, Code = code, ShortcutLetter = letter, Modifiers = modifiers });
        Assert.Equal($"{key} {expected}", Assert.Single(seen));
    }

    [Fact]
    public void AKeyTheInputMethodTakesGives229()
    {
        (InteractivePage p, List<string> seen) = Make("<div id=t tabindex=0>x</div>");
        p.HandleKey(new KeyInput { Down = true, Key = "a", Code = "KeyA", IsComposing = true });
        p.HandleKey(new KeyInput { Down = true, Key = "Process", Code = "KeyA" });
        Assert.Equal(["a 229", "Process 229"], seen);
    }

    [Theory]
    [InlineData("<textarea id=t>word</textarea>")]
    [InlineData("<div id=t contenteditable>word</div>")]
    public void ShortcutsMatchTheNamedLetterAndAltGrIsNone(string body)
    {
        (InteractivePage p, List<string> seen) = Make(body);
        KeyInput A(KeyModifiers m) => new() { Down = true, Key = "ф", Code = "KeyA", ShortcutLetter = 'A', Modifiers = m };
        p.HandleKey(A(KeyModifiers.Control | KeyModifiers.Alt));
        Assert.Equal(string.Empty, p.GetSelectedText());
        p.HandleKey(A(KeyModifiers.Control));
        // AltGr typed its character into the text; Control then selects all of it.
        Assert.EndsWith("word", p.GetSelectedText() + p.GetDocumentSelectionText(), StringComparison.Ordinal);
        Assert.Equal(["ф 65", "ф 65"], seen);
    }
}
