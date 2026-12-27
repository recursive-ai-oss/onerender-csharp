using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>A key whose text the host delivers as its own event (<see cref="KeyInput.TextFollows"/>).</summary>
public class TextFollowsTests
{
    private const string Body = "<div id=w><input id=i style='display:block;width:200px'></div>";

    private static KeyInput Typed(string key, bool down = true) => new() { Key = key, Code = "Key" + key.ToUpperInvariant(), Down = down, TextFollows = true };

    private static (InteractivePage Page, Node Input, List<string> Log) Setup()
    {
        InteractivePage p = Ix.Page(Body, 300, 100);
        Node i = Ix.Id(p, "i");
        var log = new List<string>();
        foreach (string t in new[] { "keydown", "keypress", "beforeinput", "input" })
        {
            p.Events.AddEventListener(EventTarget.Of(i), t, e =>
            {
                log.Add(e is KeyboardEvent k ? $"{t} composing={k.IsComposing}" : t);
                if (t == "keydown" && e is KeyboardEvent { Key: "x" })
                {
                    e.PreventDefault();
                }
            }, new EventListenerOptions());
        }

        p.Focus(i, FocusReason.Script);
        return (p, i, log);
    }

    [Fact]
    public void TheTextEditsOnceAndTheKeyReportsNoComposition()
    {
        var (p, i, log) = Setup();
        p.HandleKey(Typed("a"));
        Assert.Equal("", p.GetValue(i));
        p.InsertText("a");
        p.HandleKey(Typed("a", down: false));
        Assert.Equal("a", p.GetValue(i));
        Assert.Equal(["keydown composing=False", "keypress composing=False", "beforeinput", "input"], log);
    }

    [Fact]
    public void ACancelledKeyDropsItsText()
    {
        var (p, i, _) = Setup();
        p.HandleKey(Typed("x"));
        p.InsertText("x");
        Assert.Equal("", p.GetValue(i));
        p.HandleKey(Typed("b"));
        p.InsertText("b");
        Assert.Equal("b", p.GetValue(i));
    }

    [Fact]
    public void APageThatStopsPropagationOnKeydownStillGetsTheText()
    {
        var (p, i, _) = Setup();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "w")), "keydown", e => e.StopPropagation(), new EventListenerOptions { Capture = true });
        p.HandleKey(Typed("c"));
        p.InsertText("c");
        Assert.Equal("c", p.GetValue(i));
    }

    [Fact]
    public void ARealCompositionStillReportsComposing()
    {
        var (p, i, log) = Setup();
        p.HandleKey(new KeyInput { Key = "Process", Down = true, IsComposing = true });
        p.CompositionUpdate("ni");
        Assert.True(p.IsComposing);
        Assert.Contains("keydown composing=True", log);
        p.CompositionEnd("你");
        Assert.Equal("你", p.GetValue(i));
    }

    [Fact]
    public void KeysWithoutTextAreUnchanged()
    {
        var (p, i, _) = Setup();
        p.InsertText("ab");
        p.HandleKey(new KeyInput { Key = "ArrowLeft", Down = true, TextFollows = true });
        p.HandleKey(new KeyInput { Key = "Backspace", Down = true, TextFollows = true });
        Assert.Equal("b", p.GetValue(i));
    }
}
