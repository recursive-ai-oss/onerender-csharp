using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A page made from HTML edits <c>contenteditable</c> text like one that follows a mutable document: the first editing host to take focus
/// puts the page on the mutable layer under it (the twin events already use), keeping its nodes and listeners.
/// </summary>
public class ParsedPageEditingTests
{
    private const string Body = "<div id=ed contenteditable style='width:200px;height:20px;font:16px Liberation Sans'>hello</div><input id=i style='display:block;height:20px'><p id=p style='margin:0;height:20px'>x</p>";

    [Fact]
    public void TypingInAnEditingHostOfAParsedPageEditsTheTextAndFiresBeforeInputAndInput()
    {
        InteractivePage p = Ix.Page(Body, 300, 100);
        Assert.Null(p.MutableDocument);
        Node ed = Ix.Id(p, "ed");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(ed), "beforeinput", e => log.Add("beforeinput " + ((InputEvent)e).GetTargetRanges().Count), new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(ed), "input", e => log.Add("input " + ((InputEvent)e).GetTargetRanges().Count), new EventListenerOptions());

        p.Focus(ed, FocusReason.Script);
        Assert.NotNull(p.MutableDocument);
        p.HandleKey(Ix.Key("End", true, KeyModifiers.Control));
        p.InsertText("q");
        Assert.Equal(["beforeinput 1", "input 0"], log);
        Assert.Equal("helloq", p.Page.Document.GetElementById("ed").TextContent);
    }

    [Fact]
    public void ListenersAndNodesAddedBeforeTheSwitchKeepWorking()
    {
        InteractivePage p = Ix.Page(Body, 300, 100);
        Node para = Ix.Id(p, "p");
        int clicks = 0;
        p.Events.AddEventListener(EventTarget.Of(para), "click", _ => clicks++, new EventListenerOptions());
        p.Focus(Ix.Id(p, "ed"), FocusReason.Script);
        p.InsertText("a");
        Assert.Equal("p", Ix.At(p, 5, 50));
        p.HandlePointer(Ix.Down(5, 50, 1));
        p.HandlePointer(Ix.Up(5, 50, 2));
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void FocusingAnOrdinaryControlLeavesAParsedPageAsItWas()
    {
        InteractivePage p = Ix.Page(Body, 300, 100);
        p.Focus(Ix.Id(p, "i"), FocusReason.Script);
        Assert.Null(p.MutableDocument);
    }
}

/// <summary>A style sheet edited after a parsed page moved onto its mutable twin reaches the page.</summary>
public class ParsedPageStyleEditTests
{
    private const string Body = "<style id=s>#box{width:50px;height:10px}</style><div id=ed contenteditable style='width:100px;height:20px'>x</div><div id=box></div>";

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

    [Fact]
    public void AStyleElementEditedAfterTheSwitchRestylesThePage()
    {
        InteractivePage p = Ix.Page(Body, 300, 100);
        p.Focus(Ix.Id(p, "ed"), FocusReason.Script);
        MutableDocument md = p.MutableDocument!;
        Assert.Equal(50, p.GetBoundingClientRect(Find(md, "box")).Width);

        Find(md, "s").FirstChild.SetData("#box{width:80px;height:10px}");
        p.Flush();
        Assert.Equal(80, p.GetBoundingClientRect(Find(md, "box")).Width);

        // A sheet added after the switch is seen too, and so is one removed.
        MutableNode extra = md.CreateElement("style");
        extra.AppendChild(md.CreateTextNode("#box{width:120px}"));
        Find(md, "s").Parent.AppendChild(extra);
        p.Flush();
        Assert.Equal(120, p.GetBoundingClientRect(Find(md, "box")).Width);
        extra.Parent.RemoveChild(extra);
        p.Flush();
        Assert.Equal(80, p.GetBoundingClientRect(Find(md, "box")).Width);
    }

    [Fact]
    public void AdoptedAndElementSheetsSetAfterTheSwitchSurviveRebuildsAndResizes()
    {
        InteractivePage p = Ix.Page(Body + "<input id=t value=a>", 300, 100);
        p.Focus(Ix.Id(p, "ed"), FocusReason.Script);
        MutableDocument md = p.MutableDocument!;
        MutableNode root = md.Root;
        root.AdoptedStyleSheets = [RecursiveAI.OneHtml.Css.ConstructedStyleSheet.Create("#box{width:70px}")];
        p.Flush();
        Assert.Equal(70, p.GetBoundingClientRect(Find(md, "box")).Width);

        // A change that builds the page again as a whole keeps what the document adopted.
        Find(md, "t").SetAttribute("value", "b");
        p.Flush();
        Assert.Equal(70, p.GetBoundingClientRect(Find(md, "box")).Width);

        p.Resize(250, 100);
        Assert.Equal(70, p.GetBoundingClientRect(Find(md, "box")).Width);
        Find(md, "t").SetAttribute("value", "c");
        p.Flush();
        Assert.Equal(70, p.GetBoundingClientRect(Find(md, "box")).Width);
    }
}
