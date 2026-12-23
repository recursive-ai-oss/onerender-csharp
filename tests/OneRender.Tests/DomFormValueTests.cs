using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using System.Linq;

namespace OneRender.Tests;

/// <summary>A value or selectedness set on the mutable document is drawn as a page whose markup holds that state draws it.</summary>
public class DomFormValueTests
{
    private const string Head =
        "<!DOCTYPE html><html><head><style>" +
        "html,body{margin:0}body{font:14px Liberation Sans}input,textarea,select{display:block;margin:4px}" +
        "#t:placeholder-shown{margin-left:30px}#a:placeholder-shown{width:220px}" +
        "</style></head><body>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400 };

    private static MutableNode Find(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return default;
    }

    private static (MutableDocument Doc, InteractivePage Page) Make(string body)
    {
        MutableDocument md = MutableDocument.Parse(Head + body);
        return (md, InteractivePage.Create(md, Options()));
    }

    private static Node Of(InteractivePage p, MutableDocument md, string id) => p.NodeOf(Find(md, id));

    private static string Describe(InteractivePage p)
    {
        var sb = new StringBuilder();
        sb.Append(p.Page.Styled.Dump()).Append('\n').Append(p.Page.Boxes.Dump()).Append('\n').Append(p.Page.Fragments.Dump()).Append('\n');
        var list = new DisplayList();
        p.Page.Paint(list);
        for (int i = 0; i < list.Count; i++)
        {
            sb.Append(list[i].Kind).Append(' ').Append(list[i].RootBounds).Append(' ').Append(list[i].ContentHash).Append(' ').Append(list[i].ContextHash).Append('\n');
        }

        return sb.ToString();
    }

    private static void AssertDrawnLike(InteractivePage p, string body, string where = "")
    {
        p.Flush();
        using InteractivePage fresh = InteractivePage.Create(MutableDocument.Parse(Head + body), Options());
        fresh.Flush();
        string[] a = Describe(p).Split('\n'), b = Describe(fresh).Split('\n');
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            string x = i < a.Length ? a[i] : "(end)", y = i < b.Length ? b[i] : "(end)";
            Assert.True(x == y, $"{where} line {i}\n page:  {x}\n fresh: {y}");
        }
    }

    [Theory]
    [InlineData("<input id=t value=old>", "new", "<input id=t value=new>")]
    [InlineData("<input id=t value=old placeholder=hint>", "", "<input id=t placeholder=hint>")]
    [InlineData("<input id=t placeholder=hint>", "typed", "<input id=t placeholder=hint value=typed>")]
    [InlineData("<input id=t type=password value=abc>", "secret", "<input id=t type=password value=secret>")]
    [InlineData("<input id=t type=number value=1>", "25", "<input id=t type=number value=25>")]
    [InlineData("<input id=t type=number value=1>", "x", "<input id=t type=number>")]
    [InlineData("<input id=t type=search value=abc>", "", "<input id=t type=search>")]
    [InlineData("<textarea id=t>old</textarea>", "one\r\ntwo", "<textarea id=t>one\ntwo</textarea>")]
    [InlineData("<textarea id=t placeholder=hint>old</textarea>", "", "<textarea id=t placeholder=hint></textarea>")]
    [InlineData("<textarea id=t placeholder=hint></textarea>", "text", "<textarea id=t placeholder=hint>text</textarea>")]
    public void AValueSetOnTheDocumentIsDrawn(string before, string value, string after)
    {
        (MutableDocument md, InteractivePage p) = Make(before);
        AssertDrawnLike(p, before);
        Find(md, "t").Value = value;
        Assert.NotEqual(InputOutcome.None, p.Flush());
        AssertDrawnLike(p, after);
        Find(md, "t").ResetFormState();
        AssertDrawnLike(p, before, "reset");
    }

    [Theory]
    [InlineData("<select id=s><option>one</option><option id=o>two, the longer</option></select>",
        "<select id=s><option>one</option><option id=o selected>two, the longer</option></select>")]
    [InlineData("<select id=s><optgroup label=g><option>one</option><option id=o>two</option></optgroup></select>",
        "<select id=s><optgroup label=g><option>one</option><option id=o selected>two</option></optgroup></select>")]
    [InlineData("<select id=s size=3><option selected>one</option><option id=o>two</option></select>",
        "<select id=s size=3><option>one</option><option id=o selected>two</option></select>")]
    [InlineData("<select id=s multiple><option selected>one</option><option id=o>two</option></select>",
        "<select id=s multiple><option selected>one</option><option id=o selected>two</option></select>")]
    public void SelectednessSetOnTheDocumentIsDrawn(string before, string after)
    {
        (MutableDocument md, InteractivePage p) = Make(before);
        AssertDrawnLike(p, before);
        Find(md, "o").Checked = true;
        AssertDrawnLike(p, after);
        Find(md, "s").ResetFormState();
        AssertDrawnLike(p, before, "reset");
    }

    [Fact]
    public void AValueSetWithOtherEditsAndValuesKeptAcrossThem()
    {
        (MutableDocument md, InteractivePage p) = Make("<p id=p>x</p><input id=t placeholder=hint value=a>");
        p.Flush();
        Find(md, "t").Value = string.Empty;
        Find(md, "p").SetAttribute("style", "height:40px");
        AssertDrawnLike(p, "<p id=p style=height:40px>x</p><input id=t placeholder=hint>");

        MutableNode extra = md.CreateElement("textarea");
        extra.Value = "made by script";
        Find(md, "p").Parent.AppendChild(extra);
        AssertDrawnLike(p, "<p id=p style=height:40px>x</p><input id=t placeholder=hint><textarea>made by script</textarea>");

        // The attribute is the default only: a control whose value was set keeps it.
        Find(md, "t").SetAttribute("value", "default");
        p.Flush();
        Assert.Equal(string.Empty, p.GetValue(Of(p, md, "t")));
    }

    [Fact]
    public void AFocusedControlTakesTheValueWithTheCaretAtTheEndAndNoEvents()
    {
        (MutableDocument md, InteractivePage p) = Make("<input id=t value=abcdef>");
        Node t = Of(p, md, "t");
        p.Focus(t);
        p.SetSelection(t, 2, 4);
        var events = new List<string>();
        foreach (string type in (string[])["input", "beforeinput", "change", "select", "selectionchange", "compositionupdate", "compositionend"])
        {
            p.Events.AddEventListener(EventTarget.Of(t), type, e => events.Add(e.Type));
        }

        Find(md, "t").Value = "abcdef";
        p.Flush();
        Assert.True(p.GetSelection(t, out int start, out int end));
        Assert.Equal((2, 4), (start, end));

        Find(md, "t").Value = "xyz";
        p.Flush();
        Assert.True(p.GetSelection(t, out start, out end));
        Assert.Equal((3, 3), (start, end));
        p.Undo();
        Assert.Equal("xyz", p.GetValue(t));

        p.Blur();
        Assert.Empty(events);
    }

    [Fact]
    public void AValueFromTheDocumentEndsACompositionWithoutEvents()
    {
        (MutableDocument md, InteractivePage p) = Make("<input id=t value=ab>");
        Node t = Of(p, md, "t");
        p.Focus(t);
        p.SetSelection(t, 2, 2);
        p.CompositionUpdate("ni");
        var events = new List<string>();
        foreach (string type in (string[])["input", "compositionupdate", "compositionend"])
        {
            p.Events.AddEventListener(EventTarget.Of(t), type, e => events.Add(e.Type));
        }

        Find(md, "t").Value = "done";
        p.Flush();
        Assert.False(p.IsComposingIn(t));
        Assert.Equal("done", p.GetValue(t));
        Assert.Empty(events);
        p.InsertText("!");
        Assert.Equal("done!", p.GetValue(t));
    }

    [Fact]
    public void TypedTextReachesTheDocumentSoThatALaterClearIsAChange()
    {
        (MutableDocument md, InteractivePage p) = Make("<input id=t placeholder=hint>");
        Node t = Of(p, md, "t");
        p.Focus(t);
        for (int round = 0; round < 3; round++)
        {
            p.InsertText("hello");
            Assert.Equal("hello", Find(md, "t").Value);
            p.Flush();
            Find(md, "t").Value = string.Empty;
            p.Flush();
            Assert.Equal(string.Empty, p.GetValue(t));
        }

        p.InsertText("abc");
        Find(md, "t").ResetFormState();
        p.Flush();
        Assert.Equal(string.Empty, p.GetValue(t));
    }

    [Fact]
    public void ChangeFiresAfterAScriptValueOnlyWhenTheUserEditedSinceFocus()
    {
        (MutableDocument md, InteractivePage p) = Make("<input id=t value=a><input id=u>");
        Node t = Of(p, md, "t");
        int changes = 0;
        p.Events.AddEventListener(EventTarget.Of(t), "change", _ => changes++);
        p.Focus(t);
        Find(md, "t").Value = "script";
        p.Flush();
        p.Blur();
        Assert.Equal(0, changes);

        // A host that mirrors the script's value through the page changes nothing about that.
        p.Focus(t);
        Find(md, "t").Value = "mirrored";
        p.SetValue(t, "mirrored");
        p.Blur();
        Assert.Equal(0, changes);

        p.Focus(t);
        p.InsertText("x");
        Find(md, "t").Value = "script again";
        p.Flush();
        p.Blur();
        Assert.Equal(1, changes);
    }

    [Fact]
    public void AnInputListenerCanClearOrReplaceWhatWasTyped()
    {
        (MutableDocument md, InteractivePage p) = Make("<input id=t placeholder=hint>");
        Node t = Of(p, md, "t");
        p.Focus(t);
        string read = string.Empty, next = string.Empty;
        p.Events.AddEventListener(EventTarget.Of(t), "input", _ =>
        {
            read = Find(md, "t").Value;
            Find(md, "t").Value = next;
        });
        p.InsertText("a");
        Assert.Equal("a", read);
        p.Flush();
        Assert.Equal(string.Empty, p.GetValue(t));
        next = "A";
        p.InsertText("a");
        p.Flush();
        Assert.Equal("A", p.GetValue(t));
        p.InsertText("a");
        Assert.Equal("Aa", read);
    }

    [Fact]
    public void ASteadyFlushAfterValuesAllocatesNothing()
    {
        (MutableDocument md, InteractivePage p) = Make("<input id=t value=a><select id=s><option>a</option><option id=o>b</option></select>");
        p.Flush();
        Find(md, "t").Value = "b";
        Find(md, "o").Checked = true;
        p.Flush();
        p.Flush();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            p.Flush();
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomValueEditsDrawLikeAFreshPage(int seed)
    {
        string[] words = ["", "a", "hello world", "a much longer value that does not fit inside the control at all", "\u00e9\U0001F600", "x y"];
        string text = "start", area = string.Empty;
        int selected = 0, height = 10;
        string Body() =>
            $"<div id=d style='height:{height}px'></div><input id=t placeholder=hint value=\"{text}\"><textarea id=a placeholder=area>{area}</textarea>" +
            "<select id=s>" + string.Concat(Enumerable.Range(0, 3).Select(i => $"<option id=o{i}{(i == selected ? " selected" : string.Empty)}>option {new string('w', i * 3)}</option>")) + "</select>";

        (MutableDocument md, InteractivePage p) = Make(Body().Replace(" selected", string.Empty, StringComparison.Ordinal).Replace("value=\"start\"", "value=start", StringComparison.Ordinal));
        var rng = new Random(seed);
        var log = new StringBuilder();
        for (int step = 0; step < 40; step++)
        {
            int edits = 1 + rng.Next(3);
            for (int e = 0; e < edits; e++)
            {
                switch (rng.Next(5))
                {
                    case 0:
                        Find(md, "t").Value = text = words[rng.Next(words.Length)];
                        log.Append($" t={text}");
                        break;
                    case 1:
                        Find(md, "a").Value = area = words[rng.Next(words.Length)];
                        log.Append($" a={area}");
                        break;
                    case 2:
                        selected = rng.Next(3);
                        Find(md, "o" + selected).Checked = true;
                        log.Append($" s={selected}");
                        break;
                    case 3:
                        height = 10 + rng.Next(50);
                        Find(md, "d").SetAttribute("style", $"height:{height}px");
                        log.Append($" h={height}");
                        break;
                    default:
                        Node node = Of(p, md, "t");
                        p.Focus(node);
                        p.SetSelection(node, 0, text.Length);
                        text = words[1 + rng.Next(words.Length - 1)];
                        p.InsertText(text);
                        p.Blur();
                        log.Append($" type={text}");
                        break;
                }

                if (rng.Next(3) == 0)
                {
                    p.Flush();
                }
            }

            AssertDrawnLike(p, Body(), $"seed {seed} step {step}:{log}");
        }
    }
}
