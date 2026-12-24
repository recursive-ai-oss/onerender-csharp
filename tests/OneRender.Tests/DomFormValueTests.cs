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

        p.InsertText("hi");
        p.Flush();
        p.InsertText("!");
        Assert.Equal(InputOutcome.None, p.Flush());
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

    [Theory]
    [InlineData("<input id=t type=range>", "80", "<input id=t type=range value=80>")]
    [InlineData("<input id=t type=range min=0 max=10 value=2>", "9", "<input id=t type=range min=0 max=10 value=9>")]
    [InlineData("<input id=t type=date value=2020-01-02>", "2031-11-30", "<input id=t type=date value=2031-11-30>")]
    [InlineData("<input id=t type=date value=2020-01-02>", "", "<input id=t type=date>")]
    [InlineData("<input id=t type=time>", "13:14:15", "<input id=t type=time value=13:14:15>")]
    [InlineData("<input id=t type=datetime-local>", "2020-01-02T03:04", "<input id=t type=datetime-local value=2020-01-02T03:04>")]
    [InlineData("<input id=t type=month>", "2020-05", "<input id=t type=month value=2020-05>")]
    [InlineData("<input id=t type=week>", "2020-W07", "<input id=t type=week value=2020-W07>")]
    [InlineData("<input id=t type=color>", "#ff8800", "<input id=t type=color value=#ff8800>")]
    public void AValueOfAPickerSetOnTheDocumentIsDrawn(string before, string value, string after)
    {
        (MutableDocument md, InteractivePage p) = Make(before);
        AssertDrawnLike(p, before);
        Find(md, "t").Value = value;
        AssertDrawnLike(p, after);
        Find(md, "t").ResetFormState();
        AssertDrawnLike(p, before, "reset");
        Assert.Equal(InputOutcome.None, p.Flush());
    }

    [Fact]
    public void WhatTheUserChoosesReachesTheDocument()
    {
        (MutableDocument md, InteractivePage p) = Make(
            "<input id=r type=range><input id=d type=date><input id=c type=color><select id=s><option id=a>a</option><option id=b>b</option></select>");
        p.Flush();
        Rect r = p.GetBoundingClientRect(Find(md, "r"));
        double y = r.Y + (r.Height / 2);
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = r.X + 4, Y = y, Buttons = MouseButtons.Primary });
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = r.X + r.Width - 1, Y = y, Buttons = MouseButtons.Primary });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = r.X + r.Width - 1, Y = y });
        Assert.Equal("100", Find(md, "r").Value);
        p.SetRangeValue(Of(p, md, "r"), 30);
        Assert.Equal("30", Find(md, "r").Value);
        p.ChooseDateTime(Of(p, md, "d"), "2024-02-29");
        Assert.Equal("2024-02-29", Find(md, "d").Value);
        p.ChooseColor(Of(p, md, "c"), "#123456");
        Assert.Equal("#123456", Find(md, "c").Value);
        p.SetSelectedIndex(Of(p, md, "s"), 1);
        Assert.True(Find(md, "b").Checked);
        Assert.False(Find(md, "a").Checked);
        p.Flush();

        // A script sets each back to what it was before the user chose: that is a change, and it is drawn.
        Find(md, "r").Value = "50";
        Find(md, "d").Value = string.Empty;
        Find(md, "c").Value = "#000000";
        Find(md, "a").Checked = true;
        AssertDrawnLike(p, "<input id=r type=range><input id=d type=date><input id=c type=color><select id=s><option id=a>a</option><option id=b>b</option></select>");
    }

    [Fact]
    public void ASelectWithNothingSelectedShowsNothing()
    {
        const string Body = "<select id=s><option id=a>one</option><option id=b>two</option></select><select id=e></select>";
        (MutableDocument md, InteractivePage p) = Make(Body);
        p.Flush();
        Find(md, "a").Checked = false;
        p.Flush();
        Node s = Of(p, md, "s");
        Assert.Equal(-1, p.GetSelectedIndex(s));
        string fromDocument = Describe(p);

        (MutableDocument other, InteractivePage q) = Make(Body);
        q.Flush();
        q.SetSelectedIndex(Of(q, other, "s"), -1);
        Assert.Equal(-1, q.GetSelectedIndex(Of(q, other, "s")));
        Assert.Equal(fromDocument, Describe(q));
        Assert.False(Find(other, "a").Checked);

        (_, InteractivePage skipped) = Make("<select id=s><option disabled>a</option><option>b</option></select>");
        Assert.Equal(1, skipped.GetSelectedIndex(skipped.NodeOf(Find(skipped.MutableDocument!, "s"))));
    }

    [Fact]
    public void MaxLengthLimitsTypingOnly()
    {
        (MutableDocument md, InteractivePage p) = Make("<input id=t maxlength=3><input id=u maxlength=3>");
        Node t = Of(p, md, "t");
        p.Focus(t);
        Find(md, "t").Value = "abcdef";
        p.SetValue(Of(p, md, "u"), "ghijkl");
        p.Flush();
        Assert.Equal("abcdef", p.GetValue(t));
        Assert.Equal("ghijkl", p.GetValue(Of(p, md, "u")));
        Assert.Equal("ghijkl", Find(md, "u").Value);
        p.InsertText("z");
        Assert.Equal("abcdef", p.GetValue(t));
        p.HandleKey(new KeyInput { Key = "Backspace", Down = true });
        Assert.Equal("abcde", p.GetValue(t));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TypingUpdatesPlaceholderShown(bool mutableDocument)
    {
        const string Body = "<input id=t placeholder=hint>";
        InteractivePage p = mutableDocument ? Make(Body).Page : InteractivePage.Create(Head + Body, Options());
        Node Field() => mutableDocument ? p.NodeOf(Find(p.MutableDocument!, "t")) : Ix.Id(p, "t");
        p.Focus(Field());
        Assert.Equal(30, p.Layout.GetBoundingClientRect(Field()).X);
        p.InsertText("a");
        Assert.Equal(4, p.Layout.GetBoundingClientRect(Field()).X);
        p.HandleKey(new KeyInput { Key = "Backspace", Down = true });
        Assert.Equal(30, p.Layout.GetBoundingClientRect(Field()).X);
        p.SetValue(Field(), "b");
        Assert.Equal(4, p.Layout.GetBoundingClientRect(Field()).X);
    }

    // Each expectation is what Chrome does with the same edit on abcdef with cd selected.
    [Theory]
    [InlineData("z", "hello world", "hello worldz", 12)]
    [InlineData("z", "abcdef", "abzef", 3)]
    [InlineData("z", "", "z", 1)]
    [InlineData("Backspace", "hello world", "hello worl", 10)]
    [InlineData("Backspace", "abcdef", "abef", 2)]
    [InlineData("Backspace", "", "", 0)]
    [InlineData("Delete", "hello world", "hello world", 11)]
    [InlineData("Delete", "abcdef", "abef", 2)]
    [InlineData("ime", "hello world", "hello worldni", 13)]
    public void AValueSetDuringBeforeInputTakesTheEdit(string edit, string set, string expected, int caret)
    {
        foreach (bool onDocument in (bool[])[true, false])
        {
            (MutableDocument md, InteractivePage p) = Make("<input id=t value=abcdef>");
            Node t = Of(p, md, "t");
            p.Focus(t);
            p.SetSelection(t, 2, 4);
            bool done = false;
            p.Events.AddEventListener(EventTarget.Of(t), "beforeinput", _ =>
            {
                if (done)
                {
                    return;
                }

                done = true;
                if (onDocument)
                {
                    Find(md, "t").Value = set;
                }
                else if (set != p.GetValue(t))
                {
                    p.SetValue(t, set);
                }
            });
            if (edit == "ime")
            {
                p.CompositionUpdate("ni");
                p.CompositionEnd("ni");
            }
            else if (edit == "z")
            {
                p.InsertText(edit);
            }
            else
            {
                p.HandleKey(new KeyInput { Key = edit, Down = true });
            }

            p.Flush();
            Assert.Equal(expected, p.GetValue(t));
            Assert.Equal(expected, onDocument && expected == set && edit == "Delete" ? set : Find(md, "t").Value);
            Assert.True(p.GetSelection(t, out int start, out _));
            Assert.Equal(caret, start);
        }
    }

    [Theory]
    [InlineData("<progress id=t value=0.2></progress>", "value", "0.7", "<progress id=t value=0.7></progress>")]
    [InlineData("<progress id=t></progress>", "value", "0.5", "<progress id=t value=0.5></progress>")]
    [InlineData("<progress id=t value=1></progress>", "max", "4", "<progress id=t value=1 max=4></progress>")]
    [InlineData("<meter id=t value=0.2></meter>", "value", "0.9", "<meter id=t value=0.9></meter>")]
    [InlineData("<meter id=t value=0.5 optimum=0.9></meter>", "low", "0.8", "<meter id=t value=0.5 optimum=0.9 low=0.8></meter>")]
    public void ProgressAndMeterFollowTheirAttributes(string before, string name, string value, string after)
    {
        (MutableDocument md, InteractivePage p) = Make(before);
        AssertDrawnLike(p, before);
        Find(md, "t").SetAttribute(name, value);
        AssertDrawnLike(p, after);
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

    [Fact]
    public void TheDocumentSelectionOfAFocusedFieldTellsWhetherItRunsBackward()
    {
        (MutableDocument md, InteractivePage p) = Make("<input id='t' value='alpha'>");
        Node t = Of(p, md, "t");
        p.Focus(t);

        p.SetSelection(t, 4, 1, fireSelectEvent: false);
        Assert.True(p.DocumentSelection.IsBackward);

        p.SetSelection(t, 1, 4, fireSelectEvent: false);
        Assert.False(p.DocumentSelection.IsBackward);
    }

    [Theory]
    [InlineData("one two\nthree four", 7, 0, 7)]
    [InlineData("ab\n\ncd", 3, 3, 3)]
    [InlineData("ab\n\ncd", 2, 0, 2)]
    public void HomeAndEndBesideALineBreakStayOnTheirLine(string value, int caret, int home, int end)
    {
        (MutableDocument md, InteractivePage p) = Make("<textarea id='t' style='width:300px;height:90px'>" + value + "</textarea>");
        Node t = Of(p, md, "t");
        p.Focus(t);

        foreach ((string key, int expected) in new[] { ("Home", home), ("End", end) })
        {
            p.SetSelection(t, caret, caret, fireSelectEvent: false);
            p.HandleKey(new KeyInput { Key = key, Down = true });
            Assert.True(p.GetSelection(t, out int start, out int stop));
            Assert.Equal((key, expected, expected), (key, start, stop));
        }
    }

    [Fact]
    public void ANumberThatIsNotOneYetIsShownButHasNoValue()
    {
        (MutableDocument md, InteractivePage p) = Make("<input id=t type=number required>");
        using InteractivePage page = p;
        p.Focus(Of(p, md, "t"));
        foreach (string key in new[] { "1", "e" })
        {
            p.HandleKey(Ix.Key(key));
            p.HandleKey(Ix.Key(key, down: false));
            p.Flush();
        }

        Node t = Of(p, md, "t");
        Assert.Equal(string.Empty, p.GetValue(t));
        Assert.Equal(string.Empty, p.GetCommittedValue(t));
        Assert.Equal(string.Empty, Find(md, "t").Value);
        Assert.True(p.GetValidity(t).BadInput);
        Assert.True(p.GetValidity(t).ValueMissing);
        Assert.Equal("Please enter a number.", p.GetValidationMessage(t));
        var list = new DisplayList();
        p.Page.Paint(list);
        Assert.Contains(Enumerable.Range(0, list.Count), i => list[i].Kind == ItemKind.GlyphRun && list[i].GlyphRun.Text.ToString() == "1e");

        p.SetValue(t, string.Empty);
        Assert.False(p.GetValidity(Of(p, md, "t")).BadInput);
    }
}

