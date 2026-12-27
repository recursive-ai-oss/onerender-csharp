using System.Runtime.CompilerServices;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// A frame whose element has left the document is let go by the next flush or layout query, whatever took it out.
public class FrameReleaseTests
{
    private sealed class Host : IFrameHost
    {
        public InteractivePage? Frame;

        public bool TryGetFrame(Node element, double width, double height, out InteractivePage page)
        {
            page = Frame!;
            if (Frame is null || element.GetAttribute("id") != "f")
            {
                return false;
            }

            page.Resize(width, height);
            return true;
        }
    }

    private const string Inner = "<body style='margin:0'><input autofocus><div style='height:900px'>x</div>";

    private sealed record Shown(InteractivePage Page, MutableDocument Doc, Host? Host, Painter Painter, RetainedDisplayList List);

    private static HtmlPageOptions Options(IFrameHost? host) => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, FrameHost = host };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Shown Show(bool hosted, string inner = Inner)
    {
        string frame = "<iframe id=f style='display:block;width:200px;height:80px'" + (hosted ? "" : " srcdoc=\"" + inner + "\"") + "></iframe>";
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'><div id=w><div id=m>" + frame + "</div></div><button id=b>b</button>");
        Host? host = hosted ? new Host { Frame = InteractivePage.Create("<!DOCTYPE html>" + inner, Options(null)) } : null;
        var shown = new Shown(InteractivePage.Create(doc, Options(host)), doc, host, new Painter(), new RetainedDisplayList());
        Paint(shown);
        return shown;
    }

    private static void Paint(Shown s) => s.Page.Repaint(s.Painter, s.List, new PaintOptions(400, 300) { Images = s.Page.Page.Options.Images, Fonts = s.Page.Page.Options.Fonts });

    private static MutableNode Id(Shown s, string id) => s.Page.MutableNodeOf(s.Page.Page.Document.GetElementById(id));

    // Weak references to what the frame shows, after the host's own reference is dropped.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> Watch(Shown s, bool touch)
    {
        Assert.True(s.Page.TryGetFramePage(s.Page.Page.Document.GetElementById("f"), out InteractivePage? frame));
        if (touch)
        {
            s.Page.HandlePointer(Ix.Move(20, 20));
            s.Page.HandlePointer(Ix.Down(20, 20));
            s.Page.HandlePointer(Ix.Up(20, 20));
            s.Page.HandleKey(Ix.Key("Tab"));
            s.Page.HandleWheel(new WheelInput { X = 20, Y = 20, DeltaY = 30 });
            s.Page.Flush();
            Paint(s);
        }

        if (s.Host is not null)
        {
            s.Host.Frame = null;
        }

        return [new WeakReference(frame), new WeakReference(frame!.Page), new WeakReference(frame.Page.Document)];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Take(Shown s, string how)
    {
        switch (how)
        {
            case "alone":
                Id(s, "f").Remove();
                break;
            case "ancestor":
                Id(s, "w").Remove();
                break;
            case "innerHTML":
                Id(s, "w").SetInnerHtml("<p>gone</p>");
                break;
            case "replaced":
                Id(s, "m").ReplaceChild(s.Doc.CreateElement("p"), Id(s, "f"));
                break;
            case "hidden":
                Id(s, "f").SetAttribute("style", "display:none");
                s.Page.Flush();
                Paint(s);
                Id(s, "f").Remove();
                break;
            case "hiddenAncestor":
                Id(s, "w").SetAttribute("style", "display:none");
                s.Page.Flush();
                Id(s, "m").Remove();
                break;
            case "moved":
                Id(s, "b").AppendChild(Id(s, "f"));
                Id(s, "f").SetAttribute("style", "display:none");
                break;
            case "back":
                // Out and back where it was within one batch: the document that was shown ends all the same.
                MutableNode f = Id(s, "f"), parent = Id(s, "m");
                f.Remove();
                parent.AppendChild(f);
                f.SetAttribute("style", "display:none");
                break;
            case "styled":
                // The styles are asked for before anything is laid out.
                Id(s, "f").Remove();
                s.Page.FlushStylesFor(Id(s, "b"));
                break;
        }
    }

    private static void Collect()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            GC.WaitForPendingFinalizers();
        }
    }

    private static string Alive(List<WeakReference> refs) => string.Join(',', refs.ConvertAll(r => r.IsAlive ? "alive" : "gone"));

    public static TheoryData<string, bool, bool, bool> Paths()
    {
        var data = new TheoryData<string, bool, bool, bool>();
        foreach (string how in new[] { "alone", "ancestor", "innerHTML", "replaced", "hidden", "hiddenAncestor", "moved", "back", "styled" })
        {
            foreach (bool hosted in new[] { false, true })
            {
                data.Add(how, hosted, false, false);
                data.Add(how, hosted, true, false);
                data.Add(how, hosted, true, true);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public void ARemovedFrameIsCollected(string how, bool hosted, bool touch, bool query)
    {
        Shown s = Show(hosted);
        List<WeakReference> refs = Watch(s, touch);
        Take(s, how);
        if (query)
        {
            s.Page.Layout.GetBoundingClientRect(s.Page.Page.Document.DocumentElement);
        }
        else
        {
            s.Page.Flush();
        }

        Collect();
        Assert.Equal("gone,gone,gone", Alive(refs));
        GC.KeepAlive(s);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHiddenFrameKeepsItsDocument(bool hosted)
    {
        Shown s = Show(hosted);
        List<WeakReference> refs = Watch(s, false);
        Id(s, "f").SetAttribute("style", "display:none");
        s.Page.Flush();
        Paint(s);
        Collect();
        Assert.Equal("alive,alive,alive", Alive(refs));
        GC.KeepAlive(s);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADisposedAndDroppedPageHoldsNoFrame(bool hosted)
    {
        List<WeakReference> refs = DisposeOne(hosted, out MutableDocument doc);
        Collect();
        Assert.Equal("gone,gone,gone", Alive(refs));
        GC.KeepAlive(doc);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> DisposeOne(bool hosted, out MutableDocument doc)
    {
        Shown s = Show(hosted);
        doc = s.Doc;
        List<WeakReference> refs = Watch(s, true);
        s.Page.Dispose();
        return refs;
    }

    [Fact]
    public void AFrameInsideARemovedFrameIsCollected()
    {
        Shown s = Show(false, "<body><iframe id=g srcdoc='inner' style='width:100px;height:40px'></iframe>");
        List<WeakReference> refs = Watch(s, false);
        refs.AddRange(WatchInner(s, false));
        Id(s, "w").Remove();
        s.Page.Flush();
        Collect();
        Assert.Equal("gone,gone,gone,gone,gone,gone", Alive(refs));
        GC.KeepAlive(s);
    }

    [Fact]
    public void AFrameRemovedInsideAHostedFrameIsCollected()
    {
        Shown s = Show(true);
        MutableDocument childDoc = MutableDocument.Parse("<!DOCTYPE html><body><iframe id=g srcdoc='inner' style='width:100px;height:40px'></iframe>");
        s.Host!.Frame = InteractivePage.Create(childDoc, Options(null));
        s.Page.InvalidateFrame(s.Page.Page.Document.GetElementById("f"));
        Paint(s);
        List<WeakReference> refs = WatchInner(s, true);
        Collect();
        Assert.Equal("gone,gone,gone", Alive(refs));
        GC.KeepAlive(s);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> WatchInner(Shown s, bool remove)
    {
        Assert.True(s.Page.TryGetFramePage(s.Page.Page.Document.GetElementById("f"), out InteractivePage? outer));
        Assert.True(outer!.TryGetFramePage(outer.Page.Document.GetElementById("g"), out InteractivePage? inner));
        List<WeakReference> refs = [new WeakReference(inner), new WeakReference(inner!.Page), new WeakReference(inner.Page.Document)];
        if (remove)
        {
            outer.MutableNodeOf(outer.Page.Document.GetElementById("g")).Remove();
            outer.Flush();
            Paint(s);
        }

        return refs;
    }

    [Theory]
    [InlineData("pointerdown", false)]
    [InlineData("pointerdown", true)]
    [InlineData("mousedown", false)]
    [InlineData("mousedown", true)]
    [InlineData("pointerup", false)]
    [InlineData("pointerup", true)]
    [InlineData("click", false)]
    [InlineData("click", true)]
    [InlineData("keydown", false)]
    [InlineData("keydown", true)]
    public void AListenerInAFrameMayRemoveItDuringTheInput(string type, bool hosted)
    {
        Shown s = Show(hosted, "<body style='margin:0'><button id=x style='width:100px;height:40px'>x</button>");
        List<WeakReference> refs = RemoveDuring(s, type);
        s.Page.HandlePointer(Ix.Move(30, 30));
        s.Page.Flush();
        Paint(s);
        Collect();
        Assert.Equal("gone,gone,gone", Alive(refs));
        GC.KeepAlive(s);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> RemoveDuring(Shown s, string type)
    {
        Assert.True(s.Page.TryGetFramePage(s.Page.Page.Document.GetElementById("f"), out InteractivePage? frame));
        bool removed = false;
        frame!.Events.AddEventListener(EventTarget.Of(frame.Page.Document.GetElementById("x")), type, _ =>
        {
            removed = true;
            Id(s, "f").Remove();
            s.Page.Flush();
        });
        s.Page.HandlePointer(Ix.Down(20, 20));
        s.Page.HandlePointer(Ix.Up(20, 20));
        s.Page.HandleKey(Ix.Key("a"));
        Assert.True(removed);
        if (s.Host is not null)
        {
            s.Host.Frame = null;
        }

        return [new WeakReference(frame), new WeakReference(frame.Page), new WeakReference(frame.Page.Document)];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARemovedFramesDocumentIsDisposedUnlessTheHostOwnsIt(bool hosted)
    {
        Shown s = Show(hosted);
        Assert.True(s.Page.TryGetFramePage(s.Page.Page.Document.GetElementById("f"), out InteractivePage? frame));
        Id(s, "w").Remove();
        s.Page.Flush();
        Assert.Equal(!hosted, frame!.IsDisposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposingThePageDisposesItsOwnFramesOnly(bool hosted)
    {
        Shown s = Show(hosted);
        Assert.True(s.Page.TryGetFramePage(s.Page.Page.Document.GetElementById("f"), out InteractivePage? frame));
        s.Page.Dispose();
        Assert.Equal(!hosted, frame!.IsDisposed);
    }

    private sealed class Documents : IResourceResolver
    {
        public readonly List<WeakReference> Asked = [];

        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            width = height = 0;
            return false;
        }

        public bool TryGetDocument(string address, out string? html)
        {
            // A string of its own each time, which the document built from it holds.
            html = new string("<p>frame");
            Asked.Add(new WeakReference(html));
            return true;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static LivePage AddAndRemove(Documents documents)
    {
        var tree = new StyledTree { Resolver = documents };
        StyledNode root = tree.AddRoot("div", new StyleDeclaration().Set("display", "block"));
        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()));
        for (int i = 0; i < 100; i++)
        {
            StyledNode frame = tree.InsertElement(root, default, "iframe", new StyleDeclaration().Set("display", "block"));
            tree.SetReplacedSource(frame, "https://example.test/" + i);
            page.Flush();
            tree.Remove(frame);
            page.Flush();
        }

        return page;
    }

    // A page built from a styled tree: 100 frames are more than it shows at once, so the removed ones must give their places back.
    [Fact]
    public void ALivePageLetsGoOfRemovedFrames()
    {
        var documents = new Documents();
        LivePage page = AddAndRemove(documents);
        // The parser may keep the last source it read; give it another.
        HtmlPage.Create("<p>other", Options(null));
        Collect();
        Assert.Equal(100, documents.Asked.Count);
        Assert.All(documents.Asked, r => Assert.False(r.IsAlive));
        GC.KeepAlive(page);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AThousandFramesAddedShownAndRemovedLeaveNothing(bool hosted)
    {
        Shown s = Show(hosted);
        var refs = new List<WeakReference>();
        Id(s, "f").Remove();
        s.Page.Flush();
        for (int i = 0; i < 1000; i++)
        {
            AddShowRemove(s, i % 100 == 0 ? refs : null);
        }

        Collect();
        Assert.All(refs, r => Assert.False(r.IsAlive));
        Assert.Equal(10 * 3, refs.Count);
        GC.KeepAlive(s);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AddShowRemove(Shown s, List<WeakReference>? watch)
    {
        MutableNode f = s.Doc.CreateElement("iframe");
        f.SetAttribute("id", "f");
        f.SetAttribute("style", "display:block;width:200px;height:80px");
        if (s.Host is null)
        {
            f.SetAttribute("srcdoc", "x");
        }
        else
        {
            s.Host.Frame = InteractivePage.Create("x", Options(null));
        }

        Id(s, "w").AppendChild(f);
        s.Page.Flush();
        Paint(s);
        if (watch is not null)
        {
            watch.AddRange(Watch(s, false));
        }
        else
        {
            Assert.True(s.Page.TryGetFramePage(s.Page.Page.Document.GetElementById("f"), out _));
        }

        if (s.Host is not null)
        {
            s.Host.Frame = null;
        }

        f.Remove();
        s.Page.Flush();
        Paint(s);
    }

    private static InteractivePage Hosting(Host? host, string id = "f") =>
        InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><p id=p>p</p><iframe id=" + id + " style='display:block;width:150px;height:60px'"
            + (host is null ? " srcdoc='<p>leaf'" : "") + "></iframe>", Options(host));

    // A page a script still holds after its frame left the document, with a frame in a frame inside it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (InteractivePage Held, List<WeakReference> Inner, Host? Host) HoldRemovedFrame(bool hosted)
    {
        var middleHost = new Host();
        var outerHost = new Host();
        InteractivePage held;
        if (hosted)
        {
            middleHost.Frame = InteractivePage.Create("<!DOCTYPE html><p>leaf", Options(null));
            outerHost.Frame = Hosting(middleHost);
            held = Hosting(outerHost);
        }
        else
        {
            held = InteractivePage.Create("<!DOCTYPE html><p id=p>p</p><iframe id=f style='display:block;width:150px;height:70px' srcdoc=\"<iframe id=f srcdoc='<p>leaf'></iframe>\"></iframe>", Options(null));
        }

        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><iframe id=f style='display:block;width:200px;height:100px'></iframe>");
        var top = new Shown(InteractivePage.Create(doc, Options(new Host { Frame = held })), doc, null, new Painter(), new RetainedDisplayList());
        Paint(top);
        Assert.True(held.TryGetFramePage(held.Page.Document.GetElementById("f"), out InteractivePage? middle));
        Assert.True(middle!.TryGetFramePage(middle.Page.Document.GetElementById("f"), out InteractivePage? leaf));
        held.HandlePointer(Ix.Down(20, 60));
        held.HandlePointer(Ix.Up(20, 60));
        doc.Root.QuerySelector("#f")!.Remove();
        top.Page.Flush();
        Paint(top);
        outerHost.Frame = null;
        middleHost.Frame = null;
        return (held, [new WeakReference(middle), new WeakReference(middle.Page.Document), new WeakReference(leaf), new WeakReference(leaf!.Page.Document)], hosted ? outerHost : null);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AHeldPageLetsGoOfTheFramesInside(bool hosted, bool dispose)
    {
        (InteractivePage held, List<WeakReference> inner, Host? host) = HoldRemovedFrame(hosted);
        Collect();
        Assert.Equal("alive,alive,alive,alive", Alive(inner));
        if (dispose)
        {
            held.Dispose();
        }
        else
        {
            held.ReleaseNestedPages();
        }

        Collect();
        // Disposing keeps the last frame of the engine's own documents.
        Assert.Equal(dispose && !hosted ? "alive,alive,alive,alive" : "gone,gone,gone,gone", Alive(inner));
        Assert.True(held.Layout.GetBoundingClientRect(held.Page.Document.GetElementById("p")).Height > 0);
        if (!dispose)
        {
            AssertShownAgain(held, host);
        }

        GC.KeepAlive(held);
    }

    private static void AssertShownAgain(InteractivePage held, Host? host)
    {
        Node element = held.Page.Document.GetElementById("f");
        Assert.False(held.TryGetFramePage(element, out _));
        if (host is not null)
        {
            host.Frame = InteractivePage.Create("<!DOCTYPE html><p>again", Options(null));
        }

        held.Repaint(new Painter(), new RetainedDisplayList(), new PaintOptions(400, 300) { Images = held.Page.Options.Images, Fonts = held.Page.Options.Fonts });
        Assert.True(held.TryGetFramePage(element, out InteractivePage? again));
        Assert.True(host is null || ReferenceEquals(again, host.Frame));
    }
}
