using System.Linq;
using System.Text;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// Properties that decide which boxes exist, switched on and off on an open page, by the style attribute and by a class: after every
/// change the page must be the one a fresh load of the edited document gives, with the same scroll controls.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class BoxExistenceInPlaceTests
{
    private const string Text = "<span id=a>alpha beta</span> <b>gamma</b>";
    private const string Kids = "<div id=k1>one " + Text + "</div><div id=k2>two</div><div id=k3>three</div>";
    private const string Box = "<p>before</p><div id=t>" + Kids + "</div><p>after</p>";
    private const string Inline = "<p>before <span id=t>inside <i>it</i></span> after</p>";
    private const string List = "<ul><li>first</li><li id=t>second <b>item</b></li><li>third</li></ul>";
    private const string Table = "<table id=tb><caption>cap</caption><tr id=r1><td id=t>a</td><td>b</td></tr><tr id=r2><td></td><td>d</td></tr></table>";

    private const string Scroller = "#t{overflow:auto;height:40px;width:200px}";
    private const string Markers = Scroller + "#t>div::scroll-marker{content:'o';width:10px;height:10px}#t::scroll-marker-group{height:20px;display:flex}";
    private const string Buttons = "#t::scroll-button(down){content:'v'}#t::scroll-button(up){content:'^'}";

    private sealed record Case(string Name, string Body, string Css, string On);

    private static readonly Case[] s_cases = BuildCases();

    private static Case[] BuildCases()
    {
        var all = new List<Case>();
        void Add(string name, string body, string css, string on) => all.Add(new Case(name, body, css, on));
        void Each(string prefix, string body, string css, string property, params string[] values)
        {
            foreach (string v in values)
            {
                Add(prefix + property + ":" + v, body, css, property + ":" + v);
            }
        }

        Each(string.Empty, Box, string.Empty, "display", "none", "contents", "inline", "inline-block", "flex", "grid", "inline-flex", "table", "table-row", "table-cell", "table-row-group", "table-caption", "table-column", "list-item", "flow-root", "ruby", "ruby-text", "-webkit-box");
        Each("inline ", Inline, string.Empty, "display", "none", "contents", "block", "inline-block", "flex", "list-item", "table-cell", "ruby");
        Each("cell ", Table, string.Empty, "display", "none", "contents", "block", "inline");
        Each("item ", List, string.Empty, "display", "none", "contents", "block", "inline");
        Each(string.Empty, Box, string.Empty, "position", "absolute", "fixed", "relative", "sticky");
        Each("inline ", Inline, string.Empty, "position", "absolute", "relative");
        Each(string.Empty, Box, string.Empty, "float", "left", "right");
        Each("inline ", Inline, string.Empty, "float", "left");
        Each(string.Empty, Box, "#t{height:30px;width:60px}", "overflow", "hidden", "scroll", "auto", "clip");
        Each("root ", Box, string.Empty, "overflow", "scroll");
        Each(string.Empty, Box, string.Empty, "container-type", "inline-size", "size");
        Each(string.Empty, Box, string.Empty, "contain", "size", "layout", "paint", "strict", "content");
        Each(string.Empty, Box, string.Empty, "content-visibility", "hidden", "auto");
        Each("inline ", Inline, string.Empty, "content-visibility", "hidden");
        Each(string.Empty, Box, string.Empty, "visibility", "hidden", "collapse");
        Each("row ", Table, "#t{}", "visibility", "collapse");
        Each(string.Empty, Box, string.Empty, "view-transition-name", "x");
        Each(string.Empty, Box, string.Empty, "column-count", "2");
        Each("spanner ", "<div style='column-count:2'><p>one two three</p><div id=t>span</div><p>four five six</p></div>", string.Empty, "column-span", "all");
        Each(string.Empty, Box, string.Empty, "writing-mode", "vertical-rl");
        Each(string.Empty, Box, string.Empty, "direction", "rtl");
        Each(string.Empty, "<div id=t>  one\n   two\n\n three  <b> </b> <i>four</i></div>", string.Empty, "white-space", "pre", "pre-line", "nowrap");
        Each(string.Empty, Box, string.Empty, "text-transform", "uppercase");
        Each(string.Empty, Box, "#t{width:80px;overflow:hidden;white-space:nowrap}", "text-overflow", "ellipsis");
        Each(string.Empty, Box, "#t{display:-webkit-box;-webkit-box-orient:vertical;overflow:hidden}", "-webkit-line-clamp", "2");
        Each(string.Empty, Box, "#t{overflow:hidden}", "line-clamp", "2");
        Each(string.Empty, Box, string.Empty, "initial-letter", "2");
        Each(string.Empty, Box, string.Empty, "content", "url(missing.png)", "'replaced'");
        Each(string.Empty, Box, string.Empty, "zoom", "2");
        Each(string.Empty, Box, string.Empty, "transform", "scale(1.5)");
        Each(string.Empty, Box, string.Empty, "opacity", "0.5");
        Each(string.Empty, Box, string.Empty, "z-index", "3;position:relative");
        Each(string.Empty, Box, "#t{display:flex}", "flex-direction", "column-reverse");
        Each(string.Empty, Box, "#t{display:flex}#k3{order:-1}", "reading-flow", "flex-visual");
        Each("fieldset laid out ", "<fieldset id=t><legend>legend</legend><div>a</div><div>b</div></fieldset>", "#t{display:flex}", "flex-direction", "column");
        Each("legend ", "<fieldset><legend id=t>legend</legend>body</fieldset>", string.Empty, "float", "left");
        Each("fieldset ", "<fieldset id=t><legend>legend</legend>body</fieldset>", string.Empty, "display", "flex", "contents", "none");
        Each("summary ", "<details open><summary id=t>sum</summary>body</details>", string.Empty, "display", "block", "none");
        Each("details ", "<details id=t open><summary>sum</summary>body</details>", string.Empty, "display", "flex", "none");
        foreach ((string control, string html) in new[]
        {
            ("checkbox", "<input id=t type=checkbox checked>"),
            ("radio", "<input id=t type=radio checked>"),
            ("range", "<input id=t type=range>"),
            ("text", "<input id=t value=abc placeholder=p>"),
            ("search", "<input id=t type=search value=abc>"),
            ("number", "<input id=t type=number value=4>"),
            ("date", "<input id=t type=date value=2020-01-02>"),
            ("color", "<input id=t type=color>"),
            ("file", "<input id=t type=file>"),
            ("button", "<button id=t>go</button>"),
            ("select", "<select id=t><option>one</option><option>two</option></select>"),
            ("listbox", "<select id=t size=3><option>one</option><option>two</option></select>"),
            ("textarea", "<textarea id=t>abc</textarea>"),
            ("progress", "<progress id=t value=.5></progress>"),
            ("meter", "<meter id=t value=.5></meter>"),
        })
        {
            Add(control + " appearance:none", "<p>x " + html + " y</p>", string.Empty, "appearance:none");
            Add(control + " display:none", "<p>x " + html + " y</p>", string.Empty, "display:none");
            Add(control + " display:block", "<p>x " + html + " y</p>", string.Empty, "display:block");
        }

        Add("select appearance:base-select", "<p><select id=t><button><selectedcontent></selectedcontent></button><option>one</option></select></p>", string.Empty, "appearance:base-select");
        Add("field-sizing", "<p><input id=t value=abcdefghijklmnopqrstuvwxyz></p>", string.Empty, "field-sizing:content");

        Each(string.Empty, List, string.Empty, "list-style-type", "none", "decimal", "square", "'> '");
        Each(string.Empty, List, "#t{list-style-type:none}", "list-style-type", "disc", "lower-alpha");
        Each(string.Empty, List, string.Empty, "list-style-position", "inside");
        Each(string.Empty, List, string.Empty, "list-style", "none");
        Each(string.Empty, List, string.Empty, "list-style-image", "linear-gradient(red,red)");
        Each("ul ", "<ul id=t><li>a</li><li>b</li></ul>", string.Empty, "list-style", "none", "decimal inside");

        Add("counter-reset", "<div id=t><p>a</p><p>b</p></div>", "p{counter-increment:n}p::before{content:counter(n)' '}", "counter-reset:n 5");
        Add("counter-increment", "<div><p>a</p><p id=t>b</p><p>c</p></div>", "p{counter-increment:n}p::before{content:counter(n)' '}", "counter-increment:n 5");
        Add("counter-set", "<div><p>a</p><p id=t>b</p><p>c</p></div>", "p{counter-increment:n}p::before{content:counter(n)' '}", "counter-set:n 9");
        Add("quotes", "<p><q id=t>quoted</q></p>", string.Empty, "quotes:'[' ']'");

        Add("before content by variable", Box, "#t::before{content:var(--c, none)}", "--c:'gen'");
        Add("after content by variable", Inline, "#t::after{content:var(--c, none)}", "--c:'gen'");
        Add("before display by variable", Box, "#t::before{content:'gen';display:var(--d, inline)}", "--d:none");
        Add("before position by variable", Box, "#t::before{content:'gen';position:var(--p, static)}", "--p:absolute");
        Add("before float by variable", Box, "#t::before{content:'gen';float:var(--f, none)}", "--f:right");
        Add("marker content by variable", List, "#t::marker{content:var(--c, normal)}", "--c:'# '");
        Add("marker none by variable", List, "#t::marker{content:var(--c, normal)}", "--c:none");
        Add("backdrop", "<dialog id=t open>hi</dialog>", "#t::backdrop{background:var(--b, red)}", "--b:blue");
        Add("popover display", "<div id=t popover>hi</div><p>x</p>", string.Empty, "display:block");

        Add("scroll-marker-group after to none", Box, Markers + "#t{scroll-marker-group:after}", "scroll-marker-group:none");
        Add("scroll-marker-group before to none", Box, Markers + "#t{scroll-marker-group:before}", "scroll-marker-group:none");
        Add("scroll-marker-group tabs to none", Box, Markers + "#t{scroll-marker-group:before tabs}", "scroll-marker-group:none");
        Each("markers ", Box, Markers, "scroll-marker-group", "after", "before", "after tabs");
        Each("markers moved ", Box, Markers + "#t{scroll-marker-group:after}", "scroll-marker-group", "before", "after tabs");
        Each("markers overflow ", Box, "#t{height:40px;width:200px;scroll-marker-group:after}#t>div::scroll-marker{content:'o'}#t::scroll-marker-group{height:20px}", "overflow", "auto", "hidden");
        Each("markers display ", Box, Markers + "#t{scroll-marker-group:after}", "display", "none", "contents", "inline", "flex", "grid");
        Add("marker content by variable on a scroll marker", Box, Scroller + "#t{scroll-marker-group:after}#t>div::scroll-marker{content:var(--c, none)}#t::scroll-marker-group{height:20px}", "--c:'o'");
        Add("scroll marker of one item", "<div id=s><div>x</div><div id=t>y</div><div>z</div></div>", "#s{overflow:auto;height:20px;scroll-marker-group:after}#s>div::scroll-marker{content:var(--c, 'o')}#s::scroll-marker-group{height:20px}", "--c:none");
        Add("scroll marker target display", "<div id=s><div>x</div><div id=t>y</div><div>z</div></div>", "#s{overflow:auto;height:20px;scroll-marker-group:after}#s>div::scroll-marker{content:'o'}#s::scroll-marker-group{height:20px}", "display:none");
        Add("scroll button content by variable", Box, Scroller + "#t::scroll-button(down){content:var(--c, none)}", "--c:'v'");
        Add("scroll buttons display by variable", Box, Scroller + Buttons + "#t::scroll-button(*){display:var(--d, inline-block)}", "--d:none");
        Each("buttons display ", Box, Scroller + Buttons, "display", "none", "contents");
        Each("buttons overflow ", Box, "#t{height:40px}" + Buttons, "overflow", "auto");
        const string Positioned = "#t{position:absolute;left:20px;top:44px;width:200px;height:40px;overflow:auto}#t::scroll-marker-group{position:absolute;top:10px;display:flex;height:24px}"
            + "#t::scroll-button(block-start){content:'Up';position:absolute;left:240px;top:44px}#t::scroll-button(block-end){content:'Down';position:absolute;left:240px;top:120px}"
            + "#t>div::scroll-marker{content:'o';display:block;min-width:20px;height:20px}#t>div::scroll-marker:target-current{background:#e00}";
        foreach (string mode in new[] { "before", "before tabs", "after" })
        {
            Add("positioned " + mode + " group to none", Box, Positioned + "#t{scroll-marker-group:" + mode + "}", "scroll-marker-group:none");
        }

        Add("marker item added by a class", Box, Markers + "#t{scroll-marker-group:after}#k3{display:none}.on #k3{display:block}", "color:red");
        Add("column markers", Box, "#t{columns:2;overflow:auto;height:40px;width:200px}#t::column::scroll-marker{content:'c'}#t::scroll-marker-group{height:20px}", "scroll-marker-group:after");
        return [.. all];
    }

    public static IEnumerable<object[]> Names() => s_cases.Select(c => new object[] { c.Name });

    [Theory]
    [MemberData(nameof(Names))]
    public void SwitchedOnAndOff(string name)
    {
        Case c = s_cases.Single(x => x.Name == name);
        var failed = new StringBuilder();
        foreach (bool byClass in new[] { false, true })
        {
            foreach (bool startOn in new[] { false, true })
            {
                string how = (byClass ? "class" : "style") + (startOn ? ", loaded on" : ", loaded off");
                try
                {
                    Run(c, byClass, startOn);
                }
                catch (Exception e)
                {
                    failed.Append(how).Append(": ").AppendLine(e.Message);
                }
            }
        }

        Assert.True(failed.Length == 0, c.Name + "\n" + failed);
    }

    [Fact]
    public void AChangeAwayFromAScrollerWithControlsStaysInPlace()
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}#t{overflow:auto;height:40px;width:200px;scroll-marker-group:after}"
            + "#t>div::scroll-marker{content:'o'}#t::scroll-button(down){content:'v'}.on{color:red}</style></head><body><div id=t><div>a</div><div>b</div></div><p id=o>out</p></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        Find(md, "o").SetAttribute("class", "on");
        Check(p, md, "outside");
        Assert.Null(p.LastMutationRebuildReason);
        Find(md, "t").SetAttribute("class", "on");
        Check(p, md, "scroller");
        Assert.NotNull(p.LastMutationRebuildReason);
    }

    private static void Run(Case c, bool byClass, bool startOn)
    {
        bool root = c.Name.StartsWith("root ", StringComparison.Ordinal);
        string html = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}" + c.Css + (root ? "html" : string.Empty) + ".on:not(#x#y#z){" + c.On
            + "}</style></head><body>" + c.Body + "</body></html>";
        var md = MutableDocument.Parse(html);
        MutableNode t = root ? md.DocumentElement : Find(md, "t");
        void Set(bool on)
        {
            string attribute = byClass ? "class" : "style";
            if (on)
            {
                t.SetAttribute(attribute, byClass ? "on" : c.On);
            }
            else
            {
                t.RemoveAttribute(attribute);
            }
        }

        if (startOn)
        {
            Set(true);
        }

        InteractivePage p = InteractivePage.Create(md, Options());
        Check(p, md, "load");
        bool state = startOn;
        for (int step = 1; step <= 3; step++)
        {
            state = !state;
            Set(state);
            Check(p, md, "step " + step + (state ? " on" : " off"));
        }
    }

    private static void Check(InteractivePage p, MutableDocument md, string where)
    {
        // Scroll button and marker states follow the scroll positions before a paint or a query, on both pages alike.
        AssertSameAsFresh(p, md, where, settle: page => page.UpdateScrollControls());
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
        Assert.True(Controls(fresh) == Controls(p), where + ": scroll controls\n incremental: " + Controls(p) + "\n fresh:       " + Controls(fresh));
    }

    private static string Controls(InteractivePage p)
    {
        var sb = new StringBuilder();
        var stack = new Stack<Node>();
        stack.Push(p.Page.Document.DocumentElement);
        while (stack.Count > 0)
        {
            Node node = stack.Pop();
            foreach (ScrollControlInfo i in p.GetScrollControls(node))
            {
                sb.Append(i.Kind).Append(' ').Append(i.Role).Append(" '").Append(i.Name).Append("' ").Append(i.Element.IsNull ? -1 : i.Element.Index)
                    .Append(' ').Append(i.Bounds).Append(i.Disabled ? " disabled" : string.Empty).Append(i.Current ? " current" : string.Empty).Append("; ");
            }

            for (Node child = node.FlatFirstChild; !child.IsNull; child = child.FlatNextSibling)
            {
                if (child.IsElement)
                {
                    stack.Push(child);
                }
            }
        }

        return sb.ToString();
    }
}
