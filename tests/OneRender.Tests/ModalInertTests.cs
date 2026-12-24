using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The page behind a modal dialog is inert (HTML "blocked by a modal dialog", §6.6.3), the <c>inert</c> attribute, a resize drag that
/// spans frames, <c>formdata</c> and <c>beforematch</c>.
/// </summary>
public class ModalInertTests
{
    private static HtmlPageOptions Options() =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden };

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

    private const string Modal = "<!DOCTYPE html><html><head><style>html,body{margin:0}button,input{position:absolute;left:10px;width:80px;height:30px;margin:0}" +
        "dialog{border:0;padding:0;margin:0;width:100px;height:100px;position:fixed;left:150px;top:150px}p{position:absolute;left:10px;top:100px;margin:0}</style></head><body>" +
        "<button id=b style='top:10px'>b</button><input id=t style='top:50px' value=text><p id=p>some page text</p>" +
        "<dialog id=d open><input id=di style='left:0;top:0'></dialog></body></html>";

    [Fact]
    public void ThePageBehindAModalDialogTakesNoHitsFocusOrSelection()
    {
        MutableDocument md = MutableDocument.Parse(Modal);
        InteractivePage p = InteractivePage.Create(md, Options());
        Assert.Equal("b", Ix.IdOf(p.ElementFromPoint(20, 20)));
        Assert.Equal(UserSelectKind.Text, p.Layout.GetUsedUserSelect(p.NodeOf(Find(md, "p"))));

        Assert.NotEqual(InputOutcome.None, p.SetModal(p.NodeOf(Find(md, "d")), true));

        // The backdrop covers the viewport and stands in for the page; its target is the dialog.
        Assert.Equal("d", Ix.IdOf(p.ElementFromPoint(20, 20)));
        Assert.Equal(UserSelectKind.None, p.Layout.GetUsedUserSelect(p.NodeOf(Find(md, "p"))));
        p.Focus(p.NodeOf(Find(md, "t")));
        Assert.True(p.FocusedMutableNode.IsNull || p.FocusedMutableNode != Find(md, "t"));
        p.Focus(p.NodeOf(Find(md, "di")));
        Assert.True(p.FocusedMutableNode == Find(md, "di"));

        int clicks = 0;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md, "b"))), "click", _ => clicks++);
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = 20, Y = 20, Button = 0, Buttons = MouseButtons.Primary, Time = 1 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = 20, Y = 20, Button = 0, Time = 2 });
        Assert.Equal(0, clicks);

        // Closing the dialog gives the page back.
        p.SetModal(p.NodeOf(Find(md, "d")), false);
        Assert.Equal("b", Ix.IdOf(p.ElementFromPoint(20, 20)));
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = 20, Y = 20, Button = 0, Buttons = MouseButtons.Primary, Time = 3 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = 20, Y = 20, Button = 0, Time = 4 });
        Assert.Equal(1, clicks);
        Assert.Equal(UserSelectKind.Text, p.Layout.GetUsedUserSelect(p.NodeOf(Find(md, "p"))));
    }

    [Fact]
    public void TheTopmostOfTwoModalsDecidesWhatIsInert()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><body><dialog id=a open><input id=ai></dialog><dialog id=b open><input id=bi></dialog></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.SetModal(p.NodeOf(Find(md, "a")), true);
        p.SetModal(p.NodeOf(Find(md, "b")), true);
        p.Focus(p.NodeOf(Find(md, "ai")));
        Assert.True(p.FocusedMutableNode != Find(md, "ai"));
        p.Focus(p.NodeOf(Find(md, "bi")));
        Assert.True(p.FocusedMutableNode == Find(md, "bi"));
        p.SetModal(p.NodeOf(Find(md, "b")), false);
        p.Focus(p.NodeOf(Find(md, "ai")));
        Assert.True(p.FocusedMutableNode == Find(md, "ai"));
    }

    [Fact]
    public void TheInertAttributeMakesASubtreeUnhittableUnfocusableAndUnselectable()
    {
        InteractivePage p = Ix.Page("<style>input{position:absolute;left:10px;width:80px;height:30px}#under{position:absolute;left:0;top:0;width:200px;height:200px}</style>" +
            "<div id=under></div><div id=i inert><input id=x style='top:10px'><p id=q style='position:absolute;top:80px'>text</p></div>", 300, 300);
        Assert.Equal("under", Ix.IdOf(p.ElementFromPoint(20, 20)));
        p.Focus(Ix.Id(p, "x"));
        Assert.True(p.FocusedElement.IsNull);
        Assert.Equal(UserSelectKind.None, p.Layout.GetUsedUserSelect(Ix.Id(p, "q")));
        p.RemoveAttribute(Ix.Id(p, "i"), "inert");
        Assert.Equal("x", Ix.IdOf(p.ElementFromPoint(20, 20)));
        p.Focus(Ix.Id(p, "x"));
        Assert.False(p.FocusedElement.IsNull);
    }

    [Fact]
    public void ADragOfTheResizeHandleSurvivesAFrameBetweenTheMoves()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}</style></head><body><div id=d style='resize:both;overflow:auto;width:100px;height:80px'>x</div><p id=o>o</p></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode d = Find(md, "d");
        var r = p.GetBoundingClientRect(d);
        double x = r.X + r.Width - 5, y = r.Y + r.Height - 5;
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x, Y = y, Time = 1 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = x, Y = y, Button = 0, Buttons = MouseButtons.Primary, Time = 2 });
        // A frame between the press and the move: another edit commits and the page draws.
        Find(md, "o").SetAttribute("title", "t");
        p.Flush();
        var list = new OneRender.Painting.DisplayList();
        p.Page.Paint(list);
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x + 30, Y = y + 20, Buttons = MouseButtons.Primary, Time = 3 });
        p.Flush();
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x + 50, Y = y + 20, Buttons = MouseButtons.Primary, Time = 4 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = x + 50, Y = y + 20, Button = 0, Time = 5 });
        var after = p.GetBoundingClientRect(d);
        Assert.Equal(r.Width + 50, after.Width);
        Assert.Equal(r.Height + 20, after.Height);
    }

    [Fact]
    public void SubmittingAFormFiresFormdataWithTheEntriesAHostCanChange()
    {
        InteractivePage p = Ix.Page("<form id=f><input name=a value=1><input name=b type=checkbox checked><input name=c type=checkbox><input name=d disabled value=x>" +
            "<select name=s><option value=o1>1<option value=o2 selected>2</select><textarea name=t>l1\nl2</textarea><button id=go name=go value=now>go</button></form>", 300, 300);
        var seen = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "f")), "formdata", e =>
        {
            var fe = (FormDataEvent)e;
            fe.FormData.Append("extra", "yes");
            fe.FormData.Set("a", "changed");
        });
        FormEntries? sent = null;
        p.FormSubmitted += (_, entries) => sent = entries;
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "go"));
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = r.X + 3, Y = r.Y + 3, Button = 0, Buttons = MouseButtons.Primary, Time = 1 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = r.X + 3, Y = r.Y + 3, Button = 0, Time = 2 });
        Assert.NotNull(sent);
        for (int i = 0; i < sent!.Count; i++)
        {
            seen.Add(sent[i].Key + "=" + sent[i].Value);
        }

        Assert.Equal(["a=changed", "b=on", "s=o2", "t=l1\nl2", "go=now", "extra=yes"], seen);
    }

    [Fact]
    public void RevealingFiresBeforematchThenShowsTheHiddenContent()
    {
        InteractivePage p = Ix.Page("<div id=h hidden=until-found><p id=in>found</p></div><div id=after>after</div>", 300, 300);
        Assert.Equal("hidden", p.GetResolvedValue(Ix.Id(p, "in"), "visibility"));
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "h")), "beforematch", e => log.Add(e.Type + ":" + e.Bubbles + ":" + Ix.Id(p, "h").HasAttribute("hidden")));
        Assert.True(p.RevealHiddenUntilFound(Ix.Id(p, "in")));
        Assert.Equal(["beforematch:True:True"], log);
        Assert.Equal("visible", p.GetResolvedValue(Ix.Id(p, "in"), "visibility"));
        Assert.False(p.RevealHiddenUntilFound(Ix.Id(p, "in")));
    }

    [Fact]
    public void RevealingOpensAClosedDetailsAroundTheMatchAndNotForItsSummary()
    {
        InteractivePage p = Ix.Page("<details id=d1><summary id=s1>sum</summary><p id=in1>inside</p></details><details id=d2><summary id=s2>sum</summary>" +
            "<div id=h hidden=until-found><p id=in2>deep</p></div></details>", 300, 300);
        Assert.False(p.RevealHiddenUntilFound(Ix.Id(p, "s1")));
        Assert.Equal(0, p.Layout.GetBoundingClientRect(Ix.Id(p, "in1")).Height);
        Assert.True(p.RevealHiddenUntilFound(Ix.Id(p, "in1")));
        Assert.True(p.Layout.GetBoundingClientRect(Ix.Id(p, "in1")).Height > 0);

        // From the target outward: the hidden ancestor gets beforematch and loses its attribute, then the details around it opens.
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "h")), "beforematch", e => log.Add("beforematch:" + (p.Layout.GetBoundingClientRect(Ix.Id(p, "in2")).Height > 0)));
        Assert.True(p.RevealHiddenUntilFound(Ix.Id(p, "in2")));
        Assert.Equal(["beforematch:False"], log);
        Assert.True(p.Layout.GetBoundingClientRect(Ix.Id(p, "in2")).Height > 0);
    }
}
