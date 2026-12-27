using System.IO;
using System.Linq;
using System.Text.Json;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The events of an IME composition come in the order a browser fires them: <c>compositionupdate</c>, then <c>beforeinput</c> (not cancelable, with the
/// value from before the update), then <c>input</c>, and <c>compositionend</c> last. The expected lines are what Chrome reported for the same steps
/// (<c>tools/interaction/composition-order.mjs</c>, saved in <c>testdata/interaction/chrome/composition-order.json</c>), on an editing host and on a text input.
/// </summary>
public class CompositionOrderTests
{
    [Theory]
    [InlineData("ed", "commit")]
    [InlineData("ed", "cancel")]
    [InlineData("inp", "commit")]
    [InlineData("inp", "cancel")]
    public void TheEventsComeInTheOrderChromeFiresThem(string target, string scenario)
    {
        string[] expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "interaction", "chrome", "composition-order.json")))
            .RootElement.GetProperty("scenarios").GetProperty(target + "-" + scenario).EnumerateArray().Select(e => e.GetString()!).ToArray();

        // The cancel steps of the recording start from the text its commit steps left.
        string start = scenario == "cancel" ? "a\u4F60bc" : "abc";
        MutableDocument md = MutableDocument.Parse($"<!DOCTYPE html><html><head><style>html,body{{margin:0}}body{{font:16px Liberation Sans}}</style></head><body><div id=ed contenteditable style='width:200px;height:30px'>{start}</div><input id=inp value='{start}' style='width:200px'></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        MutableNode el = md.Root.QuerySelector("#" + target);
        Node node = p.NodeOf(el);
        p.Focus(el, FocusReason.Script);
        if (target == "ed")
        {
            p.CollapseSelection(el.FirstChild, 1);
        }
        else
        {
            p.SetSelection(node, 1, 1);
        }

        string Value() => target == "ed" ? el.TextContent : p.GetValue(node);
        var log = new List<string>();
        foreach (string type in new[] { "compositionstart", "compositionupdate", "compositionend", "beforeinput", "input" })
        {
            string t = type;
            p.Events.AddEventListener(EventTarget.Of(node), t, e =>
            {
                string line = target + " " + t;
                if (e is InputEvent ie)
                {
                    line += $" {ie.InputType} composing={ie.IsComposing.ToString().ToLowerInvariant()} cancelable={e.Cancelable.ToString().ToLowerInvariant()}";
                    if (ie.Data is not null)
                    {
                        line += $" data={JsonSerializer.Serialize(ie.Data, TextOptions)}";
                    }

                    line += $" value={JsonSerializer.Serialize(Value(), TextOptions)}";
                }
                else if (e is CompositionEvent ce)
                {
                    line += $" data={JsonSerializer.Serialize(ce.Data, TextOptions)}";
                }

                log.Add(line);
            }, new EventListenerOptions());
        }

        p.CompositionStart();
        if (scenario == "commit")
        {
            p.CompositionUpdate("n");
            p.CompositionUpdate("ni");
            p.CompositionEnd("\u4F60");
        }
        else
        {
            p.CompositionUpdate("x");
            p.CompositionEnd(string.Empty);
        }

        Assert.Equal(expected.Length, log.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.True(expected[i] == log[i], $"line {i}\n  chrome: {expected[i]}\n  ours:   {log[i]}");
        }
    }

    private static readonly JsonSerializerOptions TextOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
