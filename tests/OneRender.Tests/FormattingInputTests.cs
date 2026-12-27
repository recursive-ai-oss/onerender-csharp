using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Input Events Level 2 formatting input types on editing hosts: beforeinput with target ranges, the markup change, undo.</summary>
public class FormattingInputTests
{
    private static (MutableDocument Doc, InteractivePage Page, MutableNode Ed) Make(string inner)
    {
        string html = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}#ed{width:300px}</style></head><body><div id=ed contenteditable=true>" + inner + "</div><p id=other>x</p></body></html>";
        MutableDocument md = MutableDocument.Parse(html);
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        MutableNode ed = md.GetElementById("ed");
        p.Focus(ed, FocusReason.Script);
        return (md, p, ed);
    }

    private static void Select(InteractivePage p, MutableNode a, int ao, MutableNode b, int bo) =>
        Assert.True(p.SetBaseAndExtent(p.NodeOf(a), ao, p.NodeOf(b), bo));

    [Fact]
    public void BoldWrapsTheSelectedTextAndTogglesItOff()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Make("abcd");
        Select(p, ed.FirstChild, 1, ed.FirstChild, 3);
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e =>
        {
            var ie = (InputEvent)e;
            StaticRange r = ie.GetTargetRanges().Single();
            log.Add("before:" + ie.InputType + ":" + r.StartOffset + "-" + r.EndOffset + ":" + ed.GetHtml());
        }, new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "input", e => log.Add("input:" + ((InputEvent)e).InputType + ":" + ed.GetHtml()), new EventListenerOptions());
        InputOutcome o = p.ApplyFormat(TextFormat.Bold);
        Assert.NotEqual(InputOutcome.None, o);
        Assert.Equal("a<b>bc</b>d", ed.GetHtml());
        Assert.Equal(["before:formatBold:1-3:abcd", "input:formatBold:a<b>bc</b>d"], log);
        // The selection stays on the formatted text, so a second call toggles it off.
        Assert.Equal("bc", p.GetDocumentSelectionText());
        p.ApplyFormat(TextFormat.Bold);
        Assert.Equal("abcd", ed.TextContent);
        Assert.DoesNotContain("<b>", ed.GetHtml(), StringComparison.Ordinal);
    }

    [Fact]
    public void UnwrappingAPartSplitsTheElementAroundIt()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Make("<b>abcd</b>");
        Select(p, ed.FirstChild.FirstChild, 1, ed.FirstChild.FirstChild, 3);
        p.ApplyFormat(TextFormat.Bold);
        Assert.Equal("<b>a</b>bc<b>d</b>", ed.GetHtml());
    }

    [Fact]
    public void StrongCountsAsBoldAndMixedSelectionsGetTheFormat()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Make("<strong>ab</strong>cd");
        Select(p, ed.FirstChild.FirstChild, 0, ed.LastChild, 2);
        p.ApplyFormat(TextFormat.Bold);
        // Not every text had it: the whole selection is given one b element (execCommand draft, "set the selection's value").
        Assert.Equal("<b>abcd</b>", ed.GetHtml());
        p.ApplyFormat(TextFormat.Bold);
        Assert.Equal("abcd", ed.TextContent);
        Assert.DoesNotContain("<b>", ed.GetHtml(), StringComparison.Ordinal);
        Assert.DoesNotContain("<strong>", ed.GetHtml(), StringComparison.Ordinal);
    }

    [Fact]
    public void FormattingCrossesInlineElementsAndBlocksWithoutSplittingThem()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Make("<p>one <a href=x>two</a> three</p><p>four</p>");
        MutableNode first = ed.FirstChild.FirstChild, last = ed.LastChild.FirstChild;
        Select(p, first, 2, last, 2);
        p.ApplyFormat(TextFormat.Italic);
        Assert.Equal("<p>on<i>e <a href=\"x\">two</a> three</i></p><p><i>fo</i>ur</p>", ed.GetHtml());
    }

    [Fact]
    public void AdjacentWrappersMergeAndUnderlineStrikeAndScriptsUseTheirOwnElements()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Make("abc");
        Select(p, ed.FirstChild, 0, ed.FirstChild, 3);
        p.ApplyFormat(TextFormat.Underline);
        Assert.Equal("<u>abc</u>", ed.GetHtml());
        p.ApplyFormat(TextFormat.StrikeThrough);
        Assert.Equal("<strike><u>abc</u></strike>", ed.GetHtml());
        p.ApplyFormat(TextFormat.Superscript);
        Assert.Equal("<sup><strike><u>abc</u></strike></sup>", ed.GetHtml());
        // Superscript and subscript replace each other.
        p.ApplyFormat(TextFormat.Subscript);
        Assert.Equal("<sub><strike><u>abc</u></strike></sub>", ed.GetHtml());
    }

    [Fact]
    public void KeyboardShortcutsFormatAndAPreventedBeforeinputChangesNothing()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Make("abc");
        Select(p, ed.FirstChild, 0, ed.FirstChild, 2);
        p.HandleKey(Ix.Key("b", true, KeyModifiers.Control));
        Assert.Equal("<b>ab</b>c", ed.GetHtml());
        p.HandleKey(Ix.Key("i", true, KeyModifiers.Meta));
        Assert.Equal("<i><b>ab</b></i>c", ed.GetHtml());
        p.HandleKey(Ix.Key("u", true, KeyModifiers.Control));
        Assert.Contains("<u>", ed.GetHtml(), StringComparison.Ordinal);
        string before = ed.GetHtml();
        string? type = null;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e =>
        {
            type = ((InputEvent)e).InputType;
            e.PreventDefault();
        }, new EventListenerOptions());
        InputOutcome o = p.ApplyFormat(TextFormat.StrikeThrough);
        Assert.Equal("formatStrikeThrough", type);
        Assert.NotEqual(InputOutcome.None, o & InputOutcome.DefaultPrevented);
        Assert.Equal(before, ed.GetHtml());
    }

    [Fact]
    public void UndoAndRedoCoverFormattingEdits()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Make("abcd");
        Select(p, ed.FirstChild, 1, ed.FirstChild, 3);
        p.ApplyFormat(TextFormat.Bold);
        Assert.Equal("a<b>bc</b>d", ed.GetHtml());
        var types = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e => types.Add(((InputEvent)e).InputType), new EventListenerOptions());
        p.HandleKey(Ix.Key("z", true, KeyModifiers.Control));
        Assert.Equal("abcd", ed.TextContent);
        Assert.DoesNotContain("<b>", ed.GetHtml(), StringComparison.Ordinal);
        p.HandleKey(Ix.Key("z", true, KeyModifiers.Control | KeyModifiers.Shift));
        Assert.Equal("a<b>bc</b>d", ed.GetHtml());
        Assert.Equal(["historyUndo", "historyRedo"], types);
    }

    [Fact]
    public void ACollapsedCaretAsksBeforeinputButChangesNoMarkup()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Make("abcd");
        p.CollapseSelection(ed.FirstChild, 2);
        string? type = null;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e => type = ((InputEvent)e).InputType, new EventListenerOptions());
        p.ApplyFormat(TextFormat.Italic);
        Assert.Equal("formatItalic", type);
        Assert.Equal("abcd", ed.GetHtml());
    }

    [Fact]
    public void ExecCommandKnowsTheFormatNamesAndPlainTextHostsRefuse()
    {
        (MutableDocument md, InteractivePage p, MutableNode ed) = Make("abcd");
        Select(p, ed.FirstChild, 0, ed.FirstChild, 4);
        Assert.True(p.ExecCommand("Bold"));
        Assert.Equal("<b>abcd</b>", ed.GetHtml());
        Assert.True(p.ExecCommand("bold"));
        Assert.Equal("abcd", ed.GetHtml());
        ed.SetAttribute("contenteditable", "plaintext-only");
        p.Flush();
        Select(p, ed.FirstChild, 0, ed.FirstChild, 4);
        Assert.False(p.ExecCommand("italic"));
        Assert.Equal("abcd", ed.GetHtml());
        Assert.Throws<ArgumentOutOfRangeException>(() => p.ApplyFormat((TextFormat)99));
        Assert.NotNull(md);
    }

    [Fact]
    public void OnlyExplicitFormatRequestsFireFormatInputTypes()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Make("abc");
        p.CollapseSelection(ed.FirstChild, 3);
        var types = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), "beforeinput", e => types.Add(((InputEvent)e).InputType), new EventListenerOptions());
        Assert.True(p.ExecCommand("insertText", "X"));
        Assert.True(p.ExecCommand("undo"));
        Assert.True(p.ExecCommand("redo"));
        p.HandleKey(Ix.Key("z", true, KeyModifiers.Control));
        p.HandleKey(Ix.Key("y", true, KeyModifiers.Control));
        p.HandleKey(Ix.Key("z", true, KeyModifiers.Control | KeyModifiers.Shift));
        p.HandleKey(Ix.Key("Z", true, KeyModifiers.Meta | KeyModifiers.Shift));
        p.HandleKey(Ix.Key("B", true, KeyModifiers.Control | KeyModifiers.Shift));
        p.HandleKey(Ix.Key("b", true));
        Assert.DoesNotContain(types, t => t.StartsWith("format", StringComparison.Ordinal));
        Assert.Equal(["insertText", "historyUndo", "historyRedo"], types.Take(3));
    }
}
