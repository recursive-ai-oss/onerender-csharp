using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Menus shown and hidden by <c>display</c>: only the menu's boxes are built again, and the page equals one built with the menu that way
/// from the start.
/// </summary>
public class DisplayToggleTests
{
    private const int Menus = 9;

    private static readonly string Style =
        "html,body{margin:0}body{font:14px Liberation Sans;width:600px}" +
        ".m{display:none;list-style:none;margin:0;padding:2px;background:#eee}" +
        "input:checked~.m{display:flex;flex-direction:column}" +
        "a:hover::before{content:'> '}.m::before{content:'menu'}.m li::before{content:'- '}" +
        ".flex{display:flex;gap:4px}.grid{display:grid;grid-template-columns:auto auto auto}.float{float:left;width:200px}" +
        ".abs{position:relative}.abs>.m{position:absolute;top:20px;left:5px}.fixed>.m{position:fixed;bottom:0;right:0}" +
        ".marked>.m{list-style:disc inside}ol{margin:0}";

    // Menu n sits in the n-th kind of parent; the last holds a second toggle of its own.
    private static string Body(int on, bool numbered = false)
    {
        static string Toggle(int on, int n, string extra = "") =>
            $"<input type=checkbox id=t{n}{((on >> n) & 1) switch { 1 => " checked", _ => "" }}><a href=#>open {n}</a><ul class=m id=m{n}><li>first</li><li>second <b>bold</b></li>{extra}</ul>";

        return "<p>Some text before.</p>" + (numbered ? "<ol><li>one</li><li>two</li></ol>" : "") +
            $"<div class=flex>{Toggle(on, 0)}<span>after</span></div>" +
            $"<div class=grid>{Toggle(on, 1)}<span>after</span></div>" +
            $"<table><tr><td>{Toggle(on, 2)}</td><td>cell</td></tr></table>" +
            $"<p>inline <span>{Toggle(on, 3)} tail</span> text</p>" +
            $"<div><div class=float>{Toggle(on, 4)}</div>words that flow beside the float and go on for a while to wrap around it</div>" +
            $"<div class=abs>{Toggle(on, 5)}</div><div class=fixed>{Toggle(on, 6)}</div>" +
            $"<div class=marked>{Toggle(on, 7, "<li><input type=text value=typed></li>" + Toggle(on, 8))}</div>" +
            (numbered ? "<ol start=5><li>five</li></ol>" : "") + "<p>end</p>";
    }

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 640, ViewportHeight = 480 };

    private static InteractivePage Make(MutableDocument md) => InteractivePage.Create(md, Options());

    private static MutableDocument Parse(int on, bool numbered = false) => MutableDocument.Parse($"<!DOCTYPE html><style>{Style}</style><body>{Body(on, numbered)}");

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

        throw new InvalidOperationException("no element " + id);
    }

    private static void AssertSame(InteractivePage p, InteractivePage fresh, string where)
    {
        string[] a = p.Page.Boxes.Dump().Split('\n').Concat(p.Page.Fragments.Dump().Split('\n')).ToArray();
        string[] b = fresh.Page.Boxes.Dump().Split('\n').Concat(fresh.Page.Fragments.Dump().Split('\n')).ToArray();
        int n = 0;
        while (n < a.Length && n < b.Length && a[n] == b[n])
        {
            n++;
        }

        Assert.True(n == a.Length && n == b.Length, $"{where}: line {n}: {(n < a.Length ? a[n] : "(end)")} / fresh {(n < b.Length ? b[n] : "(end)")}");
        var la = new DisplayList();
        var lb = new DisplayList();
        p.Page.Paint(la);
        fresh.Page.Paint(lb);
        Assert.True(la.Count == lb.Count, where + ": display list length " + la.Count + " / fresh " + lb.Count);
        for (int k = 0; k < la.Count; k++)
        {
            Assert.True(la[k].Kind == lb[k].Kind && la[k].ContentHash == lb[k].ContentHash && la[k].ContextHash == lb[k].ContextHash && la[k].RootBounds == lb[k].RootBounds,
                $"{where}: item {k} {la[k].Kind} {la[k].RootBounds} / fresh {lb[k].RootBounds}");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void MenusOpenedByACheckboxAreBuiltAloneAndEqualAFreshPage(int seed)
    {
        MutableDocument md = Parse(0);
        InteractivePage p = Make(md);
        HtmlPage page = p.Page;
        var rng = new Random(seed);
        int on = 0;
        for (int step = 0; step < 60; step++)
        {
            int n = step < Menus ? step : rng.Next(Menus);
            on ^= 1 << n;
            Find(md, "t" + n).Checked = (on & (1 << n)) != 0;
            p.Flush();
            Assert.True(ReferenceEquals(page, p.Page), $"seed {seed} step {step}: menu {n} built the page again ");
            AssertSame(p, Make(Parse(on)), $"seed {seed} step {step} menu {n}");
        }
    }

    // Where a menu's items could move the numbers of another list the page is built again; either way it shows what a fresh page shows.
    [Fact]
    public void MenusOnAPageWithNumberedListsEqualAFreshPage()
    {
        MutableDocument md = Parse(0, numbered: true);
        InteractivePage p = Make(md);
        var rng = new Random(4);
        int on = 0;
        for (int step = 0; step < 30; step++)
        {
            int n = step < Menus ? step : rng.Next(Menus);
            on ^= 1 << n;
            Find(md, "t" + n).Checked = (on & (1 << n)) != 0;
            p.Flush();
            AssertSame(p, Make(Parse(on, numbered: true)), $"step {step} menu {n}");
        }
    }

    [Fact]
    public void AMenuKeepsItsScrollPositionAndTheFocusWhileOtherMenusToggle()
    {
        const string html = "<!DOCTYPE html><style>.m{display:none;height:40px;overflow:auto}input:checked~.m{display:block}p{height:30px;margin:0}</style>" +
            "<input type=checkbox id=a><div class=m id=ma><p>1</p><p>2</p><p>3</p></div><input type=checkbox id=b><div class=m id=mb><p><button id=in>in</button></p><p>2</p></div>";
        MutableDocument md = MutableDocument.Parse(html);
        InteractivePage p = Make(md);
        Find(md, "a").Checked = true;
        p.Flush();
        p.ScrollTo(Find(md, "ma"), new ScrollToOptions { Top = 25 });
        HtmlPage page = p.Page;
        Find(md, "b").Checked = true;
        p.Flush();
        p.Focus(p.NodeOf(Find(md, "in")));
        Find(md, "a").Checked = false;
        p.Flush();
        Find(md, "a").Checked = true;
        p.Flush();
        Assert.Same(page, p.Page);
        Assert.Equal(Find(md, "in"), p.MutableNodeOf(p.FocusedElement));
        Find(md, "b").Checked = false;
        p.Flush();
        Assert.Same(page, p.Page);
    }

    [Fact]
    public void TransitionsStartWhenACheckboxThatOpensAMenuChanges()
    {
        const string html = "<!DOCTYPE html><style>body{margin:0}.m{display:none}#c:checked~.m{display:block}#x{width:10px;height:10px;margin-left:0;transition:margin-left 1s linear}" +
            "#c:checked~#x{margin-left:100px}</style><input type=checkbox id=c><div class=m>menu</div><div id=x></div>";
        MutableDocument md = MutableDocument.Parse(html);
        InteractivePage p = Make(md);
        HtmlPage page = p.Page;
        Find(md, "c").Checked = true;
        p.Flush();
        p.Advance(500);
        Assert.Equal(50, p.GetBoundingClientRect(Find(md, "x")).X, 3);
        Assert.Same(page, p.Page);
    }
}
