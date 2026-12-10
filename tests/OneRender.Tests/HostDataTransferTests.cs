using System.IO;
using OneRender.Layout;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>A drag the host starts over the page, with files and text, and the clipboard data of copy, cut and paste events.</summary>
public class HostDataTransferTests
{
    private const string Doc =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}div,p{box-sizing:border-box}" +
        "#dst{width:200px;height:40px}#other{width:200px;height:40px}#ed{width:300px;height:30px}#f{width:200px;margin:0}</style></head>" +
        "<body><div id=dst>drop here</div><div id=other>other</div><div id=ed contenteditable=true>abc</div><input id=f value='hello'></body></html>";

    private static (MutableDocument Doc, InteractivePage Page) Make()
    {
        MutableDocument md = MutableDocument.Parse(Doc);
        return (md, InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden }, new InteractionOptions()));
    }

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

    private static PointerInput At(double x, double y, double t = 0) => new() { Action = PointerAction.Move, X = x, Y = y, Time = t };

    private static DataTransfer FileData(string name, string content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        var dt = new DataTransfer();
        dt.AddFile(new DataTransferFile(name, "text/plain", bytes.Length, () => new MemoryStream(bytes), handle: "/tmp/" + name));
        return dt;
    }

    [Fact]
    public void AHostDragWithAFileReachesRawListenersAndTheDropReadsTheContent()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node dst = p.NodeOf(Find(md, "dst"));
        var log = new List<string>();
        foreach (string t in new[] { "dragenter", "dragover", "dragleave", "drop", "dragend", "dragstart" })
        {
            p.Events.AddEventListener(EventTarget.Of(dst), t, e =>
            {
                DataTransfer dt = ((DragEvent)e).DataTransfer!;
                log.Add($"{t}:{string.Join(",", dt.Types)}:files={dt.Files.Count}");
                e.PreventDefault();
                if (t == "drop")
                {
                    DataTransferFile f = dt.Files[0];
                    using var r = new StreamReader(f.Open());
                    log.Add($"{f.Name}|{f.Type}|{f.Size}|{r.ReadToEnd()}|{f.Handle}|{dt.DropEffect}");
                }
            }, new EventListenerOptions());
        }

        InputOutcome o = p.BeginExternalDrag(FileData("a.txt", "hello"), At(20, 10, 0));
        Assert.True(p.IsDragging && p.IsExternalDrag);
        Assert.Equal("copy", p.DragOperation);
        Assert.NotEqual(InputOutcome.None, o);
        p.MoveExternalDrag(At(30, 12, 20));
        p.DropExternalDrag(At(30, 12, 30), out string effect);
        Assert.Equal("copy", effect);
        Assert.False(p.IsDragging);
        Assert.Equal(
            [
                "dragenter:Files:files=0", "dragover:Files:files=0", "dragover:Files:files=0",
                "drop:Files:files=1", "a.txt|text/plain|5|hello|/tmp/a.txt|copy",
            ],
            log);
    }

    [Fact]
    public void ADragNothingAcceptsIsRefusedAndLeavesAreFired()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        Node body = p.NodeOf(Find(md, "dst")).Parent;
        foreach (string t in new[] { "dragenter", "dragover", "dragleave", "drop" })
        {
            p.Events.AddEventListener(EventTarget.Of(body), t, e => log.Add(t), new EventListenerOptions());
        }

        p.BeginExternalDrag(FileData("a.txt", "x"), At(20, 10));
        Assert.Equal("none", p.DragOperation);
        p.DropExternalDrag(At(20, 10, 5), out string effect);
        Assert.Equal("none", effect);
        Assert.DoesNotContain("drop", log);
        Assert.Contains("dragleave", log);
    }

    [Fact]
    public void EffectAllowedFromTheHostLimitsTheOperation()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node dst = p.NodeOf(Find(md, "dst"));
        p.Events.AddEventListener(EventTarget.Of(dst), "dragenter", e => e.PreventDefault(), new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(dst), "dragover", e =>
        {
            e.PreventDefault();
            ((DragEvent)e).DataTransfer!.DropEffect = "copy";
        }, new EventListenerOptions());
        DataTransfer data = FileData("a.txt", "x");
        data.EffectAllowed = "move";
        p.BeginExternalDrag(data, At(20, 10));
        // The listener asked for copy but the source only allows move.
        Assert.Equal("none", p.DragOperation);
        p.CancelDrag();
        Assert.False(p.IsDragging);
    }

    [Fact]
    public void DroppedTextIsInsertedIntoATextControlAndAnEditingHost()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var dt = new DataTransfer();
        dt.SetData("text/plain", "XY");
        Rect f = p.GetBoundingClientRect(Find(md, "f"));
        p.BeginExternalDrag(dt, At(f.X + 5, f.Y + 5));
        Assert.Equal("copy", p.DragOperation);
        p.DropExternalDrag(At(f.X + 3, f.Y + 5, 10), out string effect);
        Assert.Equal("copy", effect);
        Assert.Equal("XYhello", p.GetValue(p.NodeOf(Find(md, "f"))));

        Rect ed = p.GetBoundingClientRect(Find(md, "ed"));
        p.BeginExternalDrag(dt, At(ed.X + 2, ed.Y + 5, 20));
        p.DropExternalDrag(At(ed.X + 2, ed.Y + 5, 30), out effect);
        Assert.Equal("copy", effect);
        Assert.Equal("XYabc", p.GetTextContent(p.NodeOf(Find(md, "ed"))));
    }

    [Fact]
    public void ADroppedTextHandlerThatCancelsTheDropKeepsTheDefaultInsertionOut()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node fn = p.NodeOf(Find(md, "f"));
        p.Events.AddEventListener(EventTarget.Of(fn), "drop", e => e.PreventDefault(), new EventListenerOptions());
        var dt = new DataTransfer();
        dt.SetData("text/plain", "XY");
        Rect f = p.GetBoundingClientRect(Find(md, "f"));
        p.BeginExternalDrag(dt, At(f.X + 5, f.Y + 5));
        p.DropExternalDrag(At(f.X + 3, f.Y + 5, 10), out _);
        Assert.Equal("hello", p.GetValue(p.NodeOf(Find(md, "f"))));
    }

    [Fact]
    public void ABeginWhileADragRunsIsRefusedAndNullDataIsRejected()
    {
        (_, InteractivePage p) = Make();
        Assert.Throws<ArgumentNullException>(() => p.BeginExternalDrag(null!, At(1, 1)));
        p.BeginExternalDrag(new DataTransfer(), At(1, 1));
        Assert.Throws<InvalidOperationException>(() => p.BeginExternalDrag(new DataTransfer(), At(1, 1)));
        Assert.Equal(InputOutcome.None, new InteractivePageProbe(p).MoveWithoutDrag());
    }

    // ------------------------------------------------------------------ clipboard events

    private sealed class DataClip : IDataClipboard
    {
        public string? Text;
        public string? Html;
        public readonly List<string> Written = [];

        public string? GetText() => Text;

        public void SetText(string text) => Text = text;

        public void Read(DataTransfer data)
        {
            if (Html is not null)
            {
                data.SetData("text/html", Html);
            }

            data.AddFile(new DataTransferFile("p.png", "image/png", 3, () => new MemoryStream([1, 2, 3])));
        }

        public void Write(DataTransfer data)
        {
            Written.Add(string.Join(",", data.Types) + "=" + data.GetData("text/plain") + "|" + data.GetData("text/html"));
            Text = data.GetData("text/plain");
        }
    }

    private sealed class TextClip : ITextClipboard
    {
        public string? Text;

        public string? GetText() => Text;

        public void SetText(string text) => Text = text;
    }

    [Fact]
    public void PasteListenersReadTheClipboardAndTheDefaultStillInserts()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var clip = new DataClip { Text = "clip", Html = "<b>clip</b>" };
        p.Clipboard = clip;
        MutableNode f = Find(md, "f");
        string? seen = null;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(f)), "paste", e =>
        {
            ClipboardEvent ce = Assert.IsType<ClipboardEvent>(e);
            DataTransfer dt = ce.ClipboardData!;
            seen = string.Join(",", dt.Types) + "|" + dt.GetData("text/plain") + "|" + dt.GetData("text/html") + "|" + dt.Files.Count + "|" + dt.Files[0].Name;
            dt.SetData("text/plain", "ignored");
        }, new EventListenerOptions());
        p.Focus(f);
        p.SelectAll();
        p.Paste();
        Assert.Equal("text/plain,text/html,Files|clip|<b>clip</b>|1|p.png", seen);
        Assert.Equal("clip", p.GetValue(p.NodeOf(f)));
    }

    [Fact]
    public void ACanceledPasteInsertsNothing()
    {
        (MutableDocument md, InteractivePage p) = Make();
        p.Clipboard = new TextClip { Text = "clip" };
        MutableNode f = Find(md, "f");
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(f)), "paste", e => e.PreventDefault(), new EventListenerOptions());
        p.Focus(f);
        p.Paste();
        Assert.Equal("hello", p.GetValue(p.NodeOf(f)));
    }

    [Theory]
    [InlineData("f")]
    [InlineData("ed")]
    public void ACopyListenerThatCancelsAndSetsDataChangesWhatIsCopied(string id)
    {
        (MutableDocument md, InteractivePage p) = Make();
        var clip = new TextClip();
        p.Clipboard = clip;
        MutableNode n = Find(md, id);
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(n)), "copy", e =>
        {
            ClipboardEvent ce = (ClipboardEvent)e;
            Assert.Empty(ce.ClipboardData!.Types);
            ce.ClipboardData.SetData("text/plain", "REPLACED");
            e.PreventDefault();
        }, new EventListenerOptions());
        p.Focus(n);
        p.SelectAll();
        p.Copy();
        Assert.Equal("REPLACED", clip.Text);
    }

    [Fact]
    public void ACopyListenerThatDoesNotCancelLeavesTheSelectionToBeCopied()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var clip = new TextClip();
        p.Clipboard = clip;
        MutableNode f = Find(md, "f");
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(f)), "copy", e => ((ClipboardEvent)e).ClipboardData!.SetData("text/plain", "IGNORED"), new EventListenerOptions());
        p.Focus(f);
        p.SelectAll();
        p.Copy();
        Assert.Equal("hello", clip.Text);
    }

    [Fact]
    public void ACanceledCutWritesTheListenersDataAndDeletesNothingAndADataClipboardGetsEveryFormat()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var clip = new DataClip();
        p.Clipboard = clip;
        MutableNode f = Find(md, "f");
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(f)), "cut", e =>
        {
            DataTransfer dt = ((ClipboardEvent)e).ClipboardData!;
            dt.SetData("text/plain", "T");
            dt.SetData("text/html", "<i>T</i>");
            e.PreventDefault();
        }, new EventListenerOptions());
        p.Focus(f);
        p.SelectAll();
        p.Cut();
        Assert.Equal(["text/plain,text/html=T|<i>T</i>"], clip.Written);
        Assert.Equal("hello", p.GetValue(p.NodeOf(f)));
    }
}

internal readonly struct InteractivePageProbe(InteractivePage p)
{
    public InputOutcome MoveWithoutDrag()
    {
        p.CancelDrag();
        return p.MoveExternalDrag(new PointerInput { Action = PointerAction.Move, X = 3, Y = 3 });
    }
}
