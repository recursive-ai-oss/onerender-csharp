using OneRender.Interaction;
using OneRender.Image;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A listener that edits the mutable document and asks for layout inside the dispatch: the page may rebuild itself in the middle of the event,
/// and the query, the rest of the dispatch, the default action and focus must all behave as they would without the rebuild.
/// </summary>
public class CommitInDispatchTests
{
    private const string DialogCss =
        ".backdrop{position:fixed;left:0;top:0;right:0;bottom:0;background:rgba(0,0,0,.5)}" +
        ".content{position:fixed;left:100px;top:80px;width:300px;height:160px;background:#fff;padding:10px}" +
        ".content input{display:block;width:200px;height:24px;margin:8px 0}";

    private const string Html =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:14px Liberation Sans}" +
        "#open{position:absolute;left:20px;top:20px;width:100px;height:30px}" +
        "</style></head><body><button id=open>Open</button><input id=pre type=text><input id=box type=checkbox></body></html>";

    // A list written with a counter style of the page's own: a sheet that changes the style has to build the page again.
    private const string Ticked =
        "<style>@counter-style tick{system:cyclic;symbols:x}#ticks{list-style:tick;position:absolute;left:0;top:300px}</style><ul id=ticks><li></li></ul>";

    private const string Retick = "@counter-style tick{system:cyclic;symbols:y}";

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (string mode in new[] { "insert", "query", "focus", "all" })
        {
            // none: an in-place flush; style: a style sheet is added; type: an attribute that boxes read directly changes.
            foreach (string rebuild in new[] { "none", "style", "type" })
            {
                data.Add(mode, rebuild);
            }
        }

        return data;
    }

    private static MutableNode Find(MutableNode n, string id)
    {
        if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
        {
            return n;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            MutableNode r = Find(c, id);
            if (!r.IsNull)
            {
                return r;
            }
        }

        return default;
    }

    private static MutableNode Tag(MutableNode n, string tag)
    {
        if (n.Kind == NodeKind.Element && n.LocalName == tag)
        {
            return n;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            MutableNode r = Tag(c, tag);
            if (!r.IsNull)
            {
                return r;
            }
        }

        return default;
    }

    private static void Click(InteractivePage page, double x, double y)
    {
        void P(PointerAction a) => page.HandlePointer(new PointerInput { Action = a, X = x, Y = y, Button = 0, Buttons = a == PointerAction.Down ? MouseButtons.Primary : default, Time = 100, PointerId = 1 });
        P(PointerAction.Move);
        P(PointerAction.Down);
        P(PointerAction.Up);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheDispatchSurvivesACommitInsideAListener(string mode, string rebuild)
    {
        bool css = rebuild != "style";
        MutableDocument doc = MutableDocument.Parse((css ? Html.Replace("</style>", DialogCss + "</style>") : Html).Replace("</body>", Ticked + "</body>"));
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 400 });
        MutableNode open = Find(doc.Root, "open");
        MutableNode body = Tag(doc.Root, "body");
        MutableNode content = default;
        MutableNode input = default;
        Rect inside = default;
        var log = new List<string>();
        bool second = false;

        void Seen(string what, DomEvent e)
        {
            // The event's identities are those of the page as it is now: the target is the button, the current target is the node listened on.
            Assert.True(second || page.MutableNodeOf(e.Target.Node) == open, what + ": target");
            log.Add(what);
        }

        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(body)), "click", e => Seen("capture body", e), new EventListenerOptions { Capture = true });
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(open)), "click", e =>
        {
            Seen("button", e);
            if (rebuild == "style")
            {
                // A counter style in use that changes builds the page again; plain rules are taken in place.
                MutableNode st = doc.CreateElement("style");
                st.AppendChild(doc.CreateTextNode(DialogCss + Retick));
                Tag(doc.Root, "head").AppendChild(st);
            }
            else if (rebuild == "type")
            {
                Find(doc.Root, "pre").SetAttribute("type", "password");
            }

            MutableNode backdrop = doc.CreateElement("div");
            backdrop.SetAttribute("class", "backdrop");
            content = doc.CreateElement("div");
            content.SetAttribute("class", "content");
            content.SetAttribute("id", "dlg");
            content.SetAttribute("tabindex", "-1");
            input = doc.CreateElement("input");
            input.SetAttribute("id", "first");
            MutableNode ok = doc.CreateElement("button");
            ok.SetAttribute("id", "ok");
            ok.AppendChild(doc.CreateTextNode("OK"));
            content.AppendChild(input);
            content.AppendChild(ok);
            body.AppendChild(backdrop);
            body.AppendChild(content);
            if (mode is "query" or "all")
            {
                inside = page.GetBoundingClientRect(content);
            }

            if (mode is "focus" or "all")
            {
                page.Focus(input, FocusReason.Script);
            }

            // A listener on a node made in this click, added at the end of it.
            page.Events.AddEventListener(EventTarget.Of(page.NodeOf(ok)), "click", _ => log.Add("ok"));
        });
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(open)), "click", e => Seen("button, second listener", e));
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(body)), "click", e => Seen("bubble body", e));
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(doc.Root)), "click", e => Seen("bubble document", e));

        Click(page, 60, 35);

        Assert.Equal(["capture body", "button", "button, second listener", "bubble body", "bubble document"], log);
        Assert.True(page.Events.ListenerExceptionCount == 0, page.Events.LastListenerException?.ToString());
        if (rebuild != "none")
        {
            Assert.Equal(1, page.MutationRebuildCount);
        }

        Rect after = page.GetBoundingClientRect(content);
        Assert.Equal(new Rect(100, 80, 320, 180), after);
        if (mode is "query" or "all")
        {
            Assert.Equal(after, inside);
        }

        if (mode is "focus" or "all")
        {
            Assert.True(page.FocusedMutableNode == input, "focus ends on the input");
        }

        // The page agrees with one made from the document as it is.
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(doc.Snapshot().Document), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 400 });
        Assert.Equal(fresh.Page.Fragments.Dump(), page.Page.Fragments.Dump());

        // A second click reaches the listener added during the first.
        second = true;
        Rect okBox = page.GetBoundingClientRect(Find(doc.Root, "ok"));
        Click(page, okBox.X + 5, okBox.Y + 5);
        Assert.Contains("ok", log);
        Assert.True(page.Events.ListenerExceptionCount == 0, page.Events.LastListenerException?.ToString());
    }

    [Theory]
    [InlineData("none")]
    [InlineData("style")]
    [InlineData("type")]
    public void ACheckboxClickKeepsItsDefaultActionAfterACommitInTheListener(string rebuild)
    {
        MutableDocument doc = MutableDocument.Parse(Html.Replace("</style>", "#box{position:absolute;left:200px;top:20px;width:20px;height:20px}</style>"));
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 400 });
        MutableNode box = Find(doc.Root, "box");
        var log = new List<string>();
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(box)), "click", ev =>
        {
            if (rebuild == "style")
            {
                MutableNode st = doc.CreateElement("style");
                st.AppendChild(doc.CreateTextNode("#pre{color:red}"));
                Tag(doc.Root, "head").AppendChild(st);
            }
            else if (rebuild == "type")
            {
                Find(doc.Root, "pre").SetAttribute("type", "password");
            }
            else
            {
                Find(doc.Root, "pre").SetAttribute("class", "x");
            }

            page.GetBoundingClientRect(Find(doc.Root, "pre"));
        });
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(box)), "change", _ => log.Add("change"));
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(box)), "input", _ => log.Add("input"));

        Click(page, 210, 30);

        Assert.Equal(["input", "change"], log);
        Assert.True(page.Events.ListenerExceptionCount == 0, page.Events.LastListenerException?.ToString());
        Assert.True(page.FocusedMutableNode == box, "a press focuses the checkbox");
        Assert.True(page.IsChecked(page.NodeOf(box)));
    }
}
