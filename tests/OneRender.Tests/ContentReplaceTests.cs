using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>SetTextContent follows the DOM textContent setter, and a listener that throws does not stop dispatch.</summary>
public class ContentReplaceTests
{
    private const string Css = "body{margin:0;font:14px Liberation Sans}p,div{margin:4px}b{color:#c00}#box{border:1px solid #888;padding:3px}" +
                               "#box:hover{background:#eee}#fixed{height:30px;background:#cde}input{width:80px}";

    private static string Page(string box) =>
        "<!DOCTYPE html><html><head><style>" + Css + "</style></head><body><p id=echo></p><div id=box>" + box + "</div><div id=fixed>after</div></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    private static string Geometry(InteractivePage p)
    {
        // Fragment geometry by element id, so source indices (which differ after a removal) do not matter.
        var sb = new System.Text.StringBuilder();
        foreach (string id in new[] { "echo", "box", "fixed" })
        {
            Node n = Ix.Id(p, id);
            sb.Append(id).Append(' ').Append(p.Layout.GetBoundingClientRect(n)).Append('\n');
        }

        var list = new DisplayList();
        p.Page.Paint(list);
        for (int k = 0; k < list.Count; k++)
        {
            sb.Append(list[k].Kind).Append(' ').Append(list[k].ContentHash).Append(' ').Append(list[k].RootBounds).Append('\n');
        }

        return sb.ToString();
    }

    private static void AssertEqualsFresh(InteractivePage p, string equivalentBox, string expectedText)
    {
        InteractivePage fresh = InteractivePage.Create(Page(equivalentBox), Options());
        Assert.Equal(Geometry(fresh), Geometry(p));
        Assert.Equal(expectedText, p.GetTextContent(Ix.Id(p, "box")));
    }

    [Theory]
    [InlineData("", "a")]
    [InlineData("one", "")]
    [InlineData("one <b>two</b> three", "plain")]
    [InlineData("one <b>two</b> three", "")]
    [InlineData("<i>x</i><i>y</i>", "a longer text that wraps across the narrow box when it is long enough to need more than one line")]
    [InlineData("a<!-- c -->b", "z")]
    public void ReplacingContentEqualsAPageFromTheEquivalentHtml(string original, string text)
    {
        InteractivePage p = InteractivePage.Create(Page(original), Options());
        Assert.Equal(InputOutcome.Relaid, p.SetTextContent(Ix.Id(p, "box"), text) & InputOutcome.Relaid);
        AssertEqualsFresh(p, System.Net.WebUtility.HtmlEncode(text), text);

        // And again in every direction: another text, empty, back to text.
        p.SetTextContent(Ix.Id(p, "box"), "second");
        AssertEqualsFresh(p, "second", "second");
        p.SetTextContent(Ix.Id(p, "box"), string.Empty);
        AssertEqualsFresh(p, string.Empty, string.Empty);
        p.SetTextContent(Ix.Id(p, "box"), "third one");
        AssertEqualsFresh(p, "third one", "third one");
    }

    [Fact]
    public void AnEmptyElementTakesTextAndTheEmptyStringClearsIt()
    {
        InteractivePage p = InteractivePage.Create(Page("x"), Options());
        Assert.Equal(InputOutcome.Relaid, p.SetTextContent(Ix.Id(p, "echo"), "hello") & InputOutcome.Relaid);
        Assert.Equal("hello", p.GetTextContent(Ix.Id(p, "echo")));
        Assert.Equal(InputOutcome.None, p.SetTextContent(Ix.Id(p, "echo"), "hello"));
        p.SetTextContent(Ix.Id(p, "echo"), string.Empty);
        Assert.Equal(string.Empty, p.GetTextContent(Ix.Id(p, "echo")));
        Assert.Equal(InputOutcome.None, p.SetTextContent(Ix.Id(p, "echo"), string.Empty));
        InteractivePage fresh = InteractivePage.Create(Page("x"), Options());
        Assert.Equal(Geometry(fresh), Geometry(p));
    }

    [Fact]
    public void TextContentOfAnAncestorReadsTheReplacement()
    {
        InteractivePage p = InteractivePage.Create("<body id=b><div id=d>one <b id=in>two <i>three</i></b> four</div><p id=q>tail</p></body>", Options());
        Assert.Equal("one two three four", p.GetTextContent(Ix.Id(p, "d")));
        p.SetTextContent(Ix.Id(p, "in"), "X");
        Assert.Equal("one X four", p.GetTextContent(Ix.Id(p, "d")));
        Assert.Equal("one X fourtail", p.GetTextContent(Ix.Id(p, "b")));
        p.SetTextContent(Ix.Id(p, "d"), "all");
        Assert.Equal("alltail", p.GetTextContent(Ix.Id(p, "b")));
        // The handle of a removed node still reads the document as created, but the page no longer has it.
        Assert.Equal("two three", p.Page.Document.GetElementById("in").TextContent);
        Assert.Throws<InvalidOperationException>(() => p.SetTextContent(Ix.Id(p, "in"), "again"));
        Assert.True(Ix.Id(p, "in").IsElement);
    }

    [Fact]
    public void SurvivingNodesKeepListenersFocusScrollAndFormState()
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>" + Css + "#s{height:50px;overflow:auto}#s div{height:300px}</style></head><body>" +
            "<input id=keep value=abc><input id=cb type=checkbox><div id=s><div>tall</div></div>" +
            "<div id=box><button id=gone>go</button><span id=inner>x</span></div><p id=tail>tail</p></body></html>", Options());
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "tail")), "click", _ => log.Add("tail"));
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "box")), "click", _ => log.Add("box"));
        p.Focus(Ix.Id(p, "keep"));
        p.SetChecked(Ix.Id(p, "cb"), true);
        p.ScrollElementTo(Ix.Id(p, "s"), 0, 40);
        p.SetTextContent(Ix.Id(p, "box"), "replaced");
        Assert.Equal("keep", Ix.IdOf(p.FocusedElement));
        Assert.True(p.IsChecked(Ix.Id(p, "cb")));
        Assert.Equal(40, p.Layout.ScrollTop(Ix.Id(p, "s")));
        p.Click(Ix.Id(p, "tail"), 10);
        p.Click(Ix.Id(p, "box"), 20);
        Assert.Equal(["tail", "box"], log);
        Assert.DoesNotContain("gone", p.GetTabOrder().Select(Ix.IdOf));
    }

    [Fact]
    public void FocusOnARemovedElementIsFixedUpAndHoverMovesOn()
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>" + Css + "#box button{width:100px;height:40px}</style></head><body>" +
            "<div id=box><button id=b>go</button></div><div id=fixed>after</div></body></html>", Options());
        p.Focus(Ix.Id(p, "b"));
        p.HandlePointer(Ix.Move(20, 20, 1));
        Assert.Equal("b", Ix.IdOf(p.HoveredElement));
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "box")), "mouseover", e => log.Add(e.Type + ":" + Ix.IdOf(e.Target.Node)));
        p.SetTextContent(Ix.Id(p, "box"), "text");
        Assert.True(p.FocusedElement.IsNull);
        Assert.NotEqual("b", Ix.IdOf(p.HoveredElement));
        // The pointer now sits over the text of #box, so the box is hovered.
        Assert.Equal("box", Ix.IdOf(p.HoveredElement));
        Assert.Empty(p.GetTabOrder());
    }

    [Fact]
    public void ReplacingOneTextChildWithOneTextChildStaysInPlaceAndAllocatesNothingOnceWarm()
    {
        InteractivePage p = InteractivePage.Create(Page("<span id=t>12</span>"), Options());
        Node t = Ix.Id(p, "t");
        for (int i = 0; i < 20; i++)
        {
            p.SetTextContent(t, i % 2 == 0 ? "78" : "90");
        }

        HtmlPage page = p.Page;
        long before = GC.GetAllocatedBytesForCurrentThread();
        p.SetTextContent(t, "78");
        p.SetTextContent(t, "90");
        long used = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Same(page, p.Page);
        Assert.Equal(0, used);
        Assert.Equal("90", p.GetTextContent(t));
    }

    [Fact]
    public void ARandomSequenceOfReplacementsEqualsAFreshPage()
    {
        var rng = new Random(7);
        string[] originals = ["", "<b>a</b>b", "plain", "x<i>y</i>z<u>w</u>"];
        string[] texts = ["", "q", "a few words in the box", "\u00e9\u00e8 mixed", "line one line two line three line four line five line six"];
        for (int round = 0; round < originals.Length; round++)
        {
            InteractivePage p = InteractivePage.Create(Page(originals[round]), Options());
            string current = originals[round];
            string currentText = round == 0 ? string.Empty : p.GetTextContent(Ix.Id(p, "box"));
            for (int step = 0; step < 25; step++)
            {
                string text = texts[rng.Next(texts.Length)];
                p.SetTextContent(Ix.Id(p, "box"), text);
                current = System.Net.WebUtility.HtmlEncode(text);
                currentText = text;
                AssertEqualsFresh(p, current, currentText);
            }
        }
    }

    [Fact]
    public void RefusedElementsAndSheetsThatReadChildren()
    {
        InteractivePage p = InteractivePage.Create("<body><textarea id=ta>x</textarea><select id=s><option id=o>a</option></select><p id=a>x</p><svg id=v><g id=g></g></svg><div id=h><style>p{}</style>q</div></body>", Options());
        Assert.Throws<InvalidOperationException>(() => p.SetTextContent(Ix.Id(p, "ta"), "y"));
        Assert.Throws<InvalidOperationException>(() => p.SetTextContent(Ix.Id(p, "s"), "y"));
        Assert.Throws<InvalidOperationException>(() => p.SetTextContent(Ix.Id(p, "o"), "y"));
        Assert.Throws<InvalidOperationException>(() => p.SetTextContent(Ix.Id(p, "g"), "y"));
        Assert.Throws<InvalidOperationException>(() => p.SetTextContent(Ix.Id(p, "h"), "y"));
        Assert.Throws<ArgumentNullException>(() => p.SetTextContent(Ix.Id(p, "a"), null!));

        InteractivePage q = InteractivePage.Create("<style>p:empty{height:9px}</style><body><p id=a>x</p><p id=b></p></body>", Options());
        Assert.Equal(InputOutcome.Relaid, q.SetTextContent(Ix.Id(q, "a"), "yy") & InputOutcome.Relaid);
        Assert.Throws<InvalidOperationException>(() => q.SetTextContent(Ix.Id(q, "b"), "z"));
    }

    // ---------------------------------------------------------------- listener exceptions

    private static InteractivePage Nested(InteractionOptions? io = null) =>
        Ix.Page("<div id=outer><div id=inner><button id=btn>b</button></div></div>", io: io);

    [Fact]
    public void AThrowingListenerDoesNotStopTheRestOfTheDispatch()
    {
        var log = new List<string>();
        InteractivePage p = Nested();
        EventDispatcher d = p.Events;
        EventTarget outer = EventTarget.Of(Ix.Id(p, "outer")), btn = EventTarget.Of(Ix.Id(p, "btn"));
        d.AddEventListener(EventTarget.Window, "click", _ => log.Add("window-capture"), new EventListenerOptions { Capture = true });
        d.AddEventListener(outer, "click", _ => { log.Add("outer-capture-throws"); throw new InvalidOperationException("one"); }, new EventListenerOptions { Capture = true });
        d.AddEventListener(btn, "click", _ => log.Add("target-1"));
        d.AddEventListener(btn, "click", _ => { log.Add("target-2-throws"); throw new InvalidOperationException("two"); });
        d.AddEventListener(btn, "click", e => { log.Add("target-3"); e.PreventDefault(); });
        d.AddEventListener(outer, "click", _ => log.Add("outer-bubble"));
        d.AddEventListener(EventTarget.Window, "click", _ => log.Add("window-bubble"));

        var e = new DomEvent("click", true, true);
        bool notCanceled = d.Dispatch(e, btn);
        Assert.False(notCanceled);
        Assert.Equal(["window-capture", "outer-capture-throws", "target-1", "target-2-throws", "target-3", "outer-bubble", "window-bubble"], log);
        Assert.Equal(2, d.ListenerExceptionCount);
        Assert.Equal("two", d.LastListenerException!.Message);
    }

    [Fact]
    public void TheHandlerReceivesTheExceptionTheEventAndTheCurrentTarget()
    {
        var seen = new List<string>();
        var io = new InteractionOptions
        {
            ListenerExceptionHandler = (ex, e, target) => seen.Add(ex.Message + "|" + e.Type + "|" + Ix.IdOf(target.Node) + "|" + e.Phase),
        };
        InteractivePage p = Nested(io);
        EventTarget outer = EventTarget.Of(Ix.Id(p, "outer")), btn = EventTarget.Of(Ix.Id(p, "btn"));
        p.Events.AddEventListener(outer, "click", _ => throw new ArgumentException("cap"), new EventListenerOptions { Capture = true });
        p.Events.AddEventListener(btn, "click", _ => throw new InvalidOperationException("tgt"));
        p.Events.AddEventListener(outer, "click", _ => throw new FormatException("bub"));
        p.Events.Dispatch(new DomEvent("click", true, true), btn);
        Assert.Equal(["cap|click|outer|Capturing", "tgt|click|btn|AtTarget", "bub|click|outer|Bubbling"], seen);

        // The engine's own input events go through the same dispatcher.
        seen.Clear();
        p.HandlePointer(Ix.Move(5, 5, 1));
        p.Click(Ix.Id(p, "btn"), 10);
        Assert.Contains(seen, s => s.StartsWith("tgt|click|btn", StringComparison.Ordinal));
    }

    [Fact]
    public void AThrowingHandlerDoesNotStopDispatchEither()
    {
        int calls = 0;
        var log = new List<string>();
        InteractivePage p = Nested();
        p.Events.ListenerExceptionHandler = (_, _, _) => { calls++; throw new InvalidOperationException("handler"); };
        EventTarget btn = EventTarget.Of(Ix.Id(p, "btn"));
        p.Events.AddEventListener(btn, "click", _ => throw new InvalidOperationException("a"));
        p.Events.AddEventListener(btn, "click", _ => log.Add("next"));
        Assert.True(p.Events.Dispatch(new DomEvent("click", true, true), btn));
        Assert.Equal(1, calls);
        Assert.Equal(["next"], log);
        Assert.Equal("handler", p.Events.LastListenerException!.Message);
    }

    [Fact]
    public void WithoutAHandlerTheExceptionIsCountedAndDropped()
    {
        InteractivePage p = Nested();
        EventTarget btn = EventTarget.Of(Ix.Id(p, "btn"));
        p.Events.AddEventListener(btn, "click", _ => throw new InvalidOperationException("quiet"), new EventListenerOptions { Once = true });
        var e = new DomEvent("click", true, true);
        Assert.True(p.Events.Dispatch(e, btn));
        Assert.Equal(1, p.Events.ListenerExceptionCount);
        Assert.Equal("quiet", p.Events.LastListenerException!.Message);
        // The Once listener was removed before it threw; a second dispatch runs nothing and the dispatcher is intact.
        Assert.True(p.Events.Dispatch(e, btn));
        Assert.Equal(1, p.Events.ListenerExceptionCount);
        Assert.False(e.IsDispatching);
    }

    [Fact]
    public void CancellationFromAListenerStillPropagates()
    {
        InteractivePage p = Nested();
        EventTarget btn = EventTarget.Of(Ix.Id(p, "btn"));
        var log = new List<string>();
        p.Events.ListenerExceptionHandler = (_, _, _) => log.Add("reported");
        p.Events.AddEventListener(btn, "click", _ => throw new OperationCanceledException());
        Assert.Throws<OperationCanceledException>(() => p.Events.Dispatch(new DomEvent("click", true, true), btn));
        Assert.Empty(log);
        Assert.Equal(0, p.Events.ListenerExceptionCount);
    }
}
