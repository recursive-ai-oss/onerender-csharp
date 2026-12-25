using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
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

    private static void Point(InteractivePage p, double x, double y) => p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x, Y = y });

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

    // A menu that is a list of its own moves no number outside it.
    [Fact]
    public void MenusOnAPageWithNumberedListsAreBuiltAloneAndEqualAFreshPage()
    {
        MutableDocument md = Parse(0, numbered: true);
        InteractivePage p = Make(md);
        HtmlPage page = p.Page;
        var rng = new Random(4);
        int on = 0;
        for (int step = 0; step < 30; step++)
        {
            int n = step < Menus ? step : rng.Next(Menus);
            on ^= 1 << n;
            Find(md, "t" + n).Checked = (on & (1 << n)) != 0;
            p.Flush();
            Assert.True(ReferenceEquals(page, p.Page), $"step {step}: menu {n} built the page again");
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
        Assert.Equal(25, p.Layout.ScrollTop(p.NodeOf(Find(md, "ma"))));
        Assert.Equal(Find(md, "in"), p.MutableNodeOf(p.FocusedElement));
        Find(md, "b").Checked = false;
        p.Flush();
        Assert.Same(page, p.Page);
    }

    // Changes of display that make other boxes, by a control's state, by a class set from script, and under the pointer.
    [Theory]
    [InlineData("block", "none")]
    [InlineData("block", "list-item")]
    [InlineData("block", "contents")]
    [InlineData("none", "contents")]
    [InlineData("none", "list-item")]
    [InlineData("flex", "inline")]
    [InlineData("block", "block;content-visibility:hidden")]
    public void OtherDisplayChangesAreBuiltAloneAndEqualAFreshPage(string from, string to)
    {
        string style = $"<!DOCTYPE html><style>body{{margin:0;width:300px}}.t{{display:{from};border:1px solid;padding:3px;margin-left:20px}}input:checked~.t,.t.on,.h:hover .t{{display:{to}}}</style>";
        string Html(bool check, bool on) =>
            $"{style}<p>before</p><div><input type=checkbox{(check ? " checked" : "")}><div class='t{(on ? " on" : "")}' id=a><p>one</p> two <b>three</b></div><p>after</p></div><div class=h id=h><p id=over>over</p><div class=t><span>x</span> y</div></div><p>end</p>";
        MutableDocument md = MutableDocument.Parse(Html(false, false));
        InteractivePage p = Make(md);
        HtmlPage page = p.Page;
        MutableNode box = Find(md, "a"), input = box.PreviousSibling;
        for (int i = 0; i < 4; i++)
        {
            bool set = i % 2 == 0;
            input.Checked = set;
            p.Flush();
            AssertSame(p, Make(MutableDocument.Parse(Html(set, false))), $"checkbox {i}");
            Assert.True(ReferenceEquals(page, p.Page), $"checkbox {i} built the page again {p.LastMutationRebuildReason}");
            input.Checked = false;
            box.SetAttribute("class", set ? "t on" : "t");
            p.Flush();
            AssertSame(p, Make(MutableDocument.Parse(Html(false, set))), $"class {i}");
            Assert.True(ReferenceEquals(page, p.Page), $"class {i} built the page again {p.LastMutationRebuildReason}");
            box.SetAttribute("class", "t");
            p.Flush();
        }

        Rect over = p.GetBoundingClientRect(Find(md, "over"));
        for (int i = 0; i < 4; i++)
        {
            Point(p, i % 2 == 0 ? over.X + 2 : 290, i % 2 == 0 ? over.Y + 2 : 2);
            p.Flush();
            InteractivePage fresh = Make(MutableDocument.Parse(Html(false, false)));
            Point(fresh, i % 2 == 0 ? over.X + 2 : 290, i % 2 == 0 ? over.Y + 2 : 2);
            AssertSame(p, fresh, $"hover {i}");
            Assert.True(ReferenceEquals(page, p.Page), $"hover {i} built the page again {p.LastMutationRebuildReason}");
        }

        Assert.Same(page, p.Page);
        Assert.Equal(0, p.MutationRebuildCount);
    }

    // What a menu can hold or be reached by: whether or not the page takes it in place, it shows what a fresh page shows.
    [Theory]
    [InlineData("body{counter-reset:n}li{counter-increment:n}li::before{content:counter(n)}p::after{content:counter(n)}", "<ul><li>a</li><li>b</li></ul>")]
    [InlineData("p::first-letter{font-size:200%}.m::first-line{color:red}", "<p>Words in a menu</p>")]
    [InlineData("iframe{width:80px;height:30px}", "<iframe srcdoc='<p>inside</p>'></iframe>")]
    [InlineData("a:hover::before,input:checked~.m a::before{content:'> '}input:checked~label::after{content:'open'}", "<a href=#>item</a></ul><label>menu</label><ul>")]
    [InlineData(".m{overflow:auto;height:20px}", "<textarea>text</textarea><select><option>one</select><fieldset><legend>l</legend>f</fieldset><table><tr><td>c</table>")]
    public void WhatAMenuHoldsEqualsAFreshPage(string style, string content)
    {
        string Html(bool on) =>
            $"<!DOCTYPE html><style>.m{{display:none}}input:checked~.m{{display:block}}{style}</style><p>Before</p><div><input type=checkbox{(on ? " checked" : "")}><ul class=m>{content}</ul></div><p>After</p><ul><li>z</li></ul>";
        MutableDocument md = MutableDocument.Parse(Html(false).Replace("<input ", "<input id=c ", StringComparison.Ordinal));
        InteractivePage p = Make(md);
        for (int i = 0; i < 4; i++)
        {
            Find(md, "c").Checked = i % 2 == 0;
            p.Flush();
            AssertSame(p, Make(MutableDocument.Parse(Html(i % 2 == 0))), $"toggle {i}");
        }
    }

    // An item built by itself would count from one: the page shows the number a fresh page shows.
    [Theory]
    [InlineData("<b>bold</b> words")]
    [InlineData("words")]
    public void ANumberedItemThatChangesKeepsItsNumber(string content)
    {
        string Html(bool on) =>
            $"<!DOCTYPE html><style>input:checked~ol .t::before{{content:'on '}}</style><div><input id=c type=checkbox{(on ? " checked" : "")}><ol><li>one</li><li>two</li><li class=t>{content}</li></ol></div>";
        MutableDocument md = MutableDocument.Parse(Html(false));
        InteractivePage p = Make(md);
        for (int i = 0; i < 2; i++)
        {
            Find(md, "c").Checked = i % 2 == 0;
            p.Flush();
            AssertSame(p, Make(MutableDocument.Parse(Html(i % 2 == 0))), $"toggle {i}");
        }
    }

    // The pointer finds what a toggle put under it, and an edit after a toggle that nothing pointed at keeps the index right.
    [Fact]
    public void HitTestingFollowsMenusThatOpenAndClose()
    {
        MutableDocument md = Parse(0);
        InteractivePage p = Make(md);
        int on = 0;
        for (int step = 0; step < Menus * 2; step++)
        {
            int n = step % Menus;
            on ^= 1 << n;
            Find(md, "t" + n).Checked = (on & (1 << n)) != 0;
            p.Flush();
            if (step % 3 == 0)
            {
                Find(md, "m0").SetAttribute("title", "t" + step);
                Find(md, "m0").FirstChild.FirstChild.AppendData("x");
                p.Flush();
                Find(md, "m0").FirstChild.FirstChild.DeleteData(5, 1);
                p.Flush();
            }

            InteractivePage fresh = Make(Parse(on));
            for (int y = 5; y < 470; y += 9)
            {
                for (int x = 3; x < 620; x += 23)
                {
                    Point(p, x, y);
                    Point(fresh, x, y);
                    Assert.True(Under(p) == Under(fresh), $"step {step} at {x},{y}: {Under(p)} / fresh {Under(fresh)}");
                }
            }
        }
    }

    private static string Under(InteractivePage p) =>
        p.HoveredElement is { IsNull: false } e ? e.LocalName + " " + e.GetAttribute("id") + " " + e.Index : "";

    // Pseudo-element boxes that a checkbox's state brings: after it, inside what follows it, and anywhere with :has().
    [Theory]
    [InlineData("input:checked+label::after{content:' open'}a:hover::before{content:'>'}")]
    [InlineData("a:hover::before{content:'>'}input:checked~section b::before{content:'in '}input:not(:checked)~section b::after{content:' out'}")]
    [InlineData("a:hover::before{content:'>'}body:has(input:checked) h1::before{content:'seen '}")]
    [InlineData("a:hover::before{content:'>'}input:indeterminate+label::before{content:'? '}input:checked+label::before{content:'! '}")]
    [InlineData("a:hover::before{content:'>'}form:has(:checked)::before{content:'full '}")]
    [InlineData("a:hover::before{content:'>'}label:has(+input:checked)::after{content:' next'}")]
    [InlineData("a:hover::before{content:'>'}#wrap:not(:has(:checked))::before{content:'none '}")]
    [InlineData("a:hover::before{content:'>'}li:nth-last-child(1 of :has(:checked))::before{content:'last '}")]
    [InlineData("a:hover::before{content:'>'}#early:nth-last-child(2 of .pick,:checked)::before{content:'two '}")]
    public void PseudoElementsThatACheckboxBringsEqualAFreshPage(string style)
    {
        string Html(bool on) =>
            $"<!DOCTYPE html><style>{style}</style><h1>Title</h1><form id=wrap><label>first</label><ul><li id=early class=pick>early</li><li><label>before</label><input id=c type=checkbox{(on ? " checked" : "")}><label>menu</label><section><p><b>x</b></p></section></li></ul></form><p><a href=#>a</a></p>";
        MutableDocument md = MutableDocument.Parse(Html(false));
        InteractivePage p = Make(md);
        HtmlPage page = p.Page;
        for (int i = 0; i < 4; i++)
        {
            Find(md, "c").Checked = i % 2 == 0;
            p.Flush();
            AssertSame(p, Make(MutableDocument.Parse(Html(i % 2 == 0))), $"toggle {i}");
        }

        Assert.Same(page, p.Page);
    }

    // Slots show the siblings of a checkbox apart from it, and a host can look into its own tree.
    [Theory]
    [InlineData("a:hover::before{content:'>'}input:checked~b::before{content:'on '}", "<slot name=b></slot><p>between</p><slot name=i></slot>")]
    [InlineData("a:hover::before{content:'>'}", "<style>:host(:has(:checked)) p::before{content:'in '}</style><p>own</p><slot name=i></slot><slot name=b></slot><input type=checkbox>")]
    public void PseudoElementsInAndAroundAShadowTreeEqualAFreshPage(string style, string shadow)
    {
        string Html(bool on) =>
            $"<!DOCTYPE html><style>{style}</style><div><template shadowrootmode=open>{shadow}</template><input slot=i id=c type=checkbox{(on ? " checked" : "")}><b slot=b>bold</b></div><p><a href=#>a</a></p>";
        MutableDocument md = MutableDocument.Parse(Html(false));
        InteractivePage p = Make(md);
        for (int i = 0; i < 4; i++)
        {
            Find(md, "c").Checked = i % 2 == 0;
            p.Flush();
            AssertSame(p, Make(MutableDocument.Parse(Html(i % 2 == 0))), $"toggle {i}");
        }
    }

    [Fact]
    public void AnAnimationStartsWhenItsElementAppears()
    {
        const string html = "<!DOCTYPE html><style>body{margin:0}@keyframes k{from{margin-left:0}to{margin-left:100px}}.m{display:none;width:10px;animation:k 1s linear forwards}" +
            "input:checked~.m{display:block}</style><input type=checkbox id=c><div class=m id=x>m</div>";
        MutableDocument md = MutableDocument.Parse(html);
        InteractivePage p = Make(md);
        for (int i = 0; i < 2; i++)
        {
            Find(md, "c").Checked = true;
            p.Flush();
            p.Advance((i * 2000) + 500);
            Assert.Equal(50, p.GetBoundingClientRect(Find(md, "x")).X, 3);
            Find(md, "c").Checked = false;
            p.Flush();
            p.Advance((i * 2000) + 2000);
        }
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
