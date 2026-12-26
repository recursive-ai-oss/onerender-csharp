using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using OneRender.Tree;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Edits that change custom properties leave a page that follows a mutable document exactly as a page built from the same document is,
/// the styles behind computed values included, although elements whose custom properties alone changed are not computed again.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class CustomPropertyEditEqualityTests
{
    private const string Sheet =
        "body{margin:0;font:14px Liberation Sans}" +
        ":root{--c:#111;--w:120px;--gap:2px;--t:'x'}" +
        ".dark{--c:#eee;--unused:1}.wide{--w:220px}.spaced{--gap:9px}.other{--unused:2}" +
        ".red{color:#a00}.big{font-size:20px}" +
        ".ink{color:var(--c)}.box{width:var(--w);border:1px solid var(--c);padding:var(--gap)}" +
        ".tag::before{content:var(--t);color:var(--c)}.tag::after{content:'.';margin-left:var(--gap)}" +
        "li::marker{color:var(--c)}input::placeholder{color:var(--c)}a:visited{color:var(--c)}" +
        "#sc::-webkit-scrollbar{width:var(--gap)}rect{fill:var(--c)}" +
        "#q{container-name:q}" +
        "table{border-spacing:var(--gap)}td{color:var(--c)}" +
        ".flex{display:var(--d,block);zoom:var(--z,1)}";

    private const string StyleQuery = "@container q style(--mode: on){.cq{text-indent:30px}}";

    private const string Motion =
        "@keyframes k{from{width:10px}to{width:var(--w)}}.anim:hover{color:red}.anim{height:5px;animation:k 10s linear -5s paused}" +
        ".fade{transition:color 1s}";

    private const string Body =
        "<div id=a class=ink>alpha <span class=plain>beta <em>gamma</em></span></div><div id=b class=box>delta</div>" +
        "<p id=t class=tag>tag</p><ul><li>one</li><li class=ink>two</li></ul><input id=i placeholder=hint><a href=''>link</a>" +
        "<div id=sc style='height:30px;overflow:auto'>x<br>y<br>z<br>w</div><svg id=g width=20 height=20><rect width=10 height=10></rect></svg>" +
        "<div id=q><div class=cq>query <span>inside</span></div></div><table><tbody><tr><td>a</td><td><b>b</b></td></tr></tbody></table>" +
        "<div id=x class=flex><div style='display:contents'><span class=plain>s1</span> <span class=ink>s2</span></div><span class=plain>s3</span></div><div class='plain anim'></div><div id=f class='plain fade'>fade</div><div hidden><span>none</span></div>";

    private static readonly string[] Ids = ["a", "b", "t", "i", "sc", "q", "f", "g", "x"];
    private static readonly string[] Classes = ["dark", "wide", "spaced", "other", "red", "big", "ink", "box", "tag", "cq"];
    private static readonly string[] Declarations =
        ["", "--c:#070", "--c:#700", "--w:90px", "--gap:7px", "--t:'y'", "--t:none", "--mode:on", "--unused:3", "--c:#070;--w:200px", "color:#00f", "--d:flex", "--d:grid", "--z:2"];

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 700 };

    private static void SameSources(InteractivePage p, MutableDocument md, string where)
    {
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
        StyledTree a = p.Page.Styled, b = fresh.Page.Styled;
        var stack = new Stack<(int, int)>();
        stack.Push((0, 0));
        while (stack.Count > 0)
        {
            (int x, int y) = stack.Pop();
            Assert.True(a.KindOf(x) == b.KindOf(y), where + ": node kinds");
            ComputedStyle? s = a.ComputedSourceOf(x), f = b.ComputedSourceOf(y);
            string node = where + ": " + a.TagNameOf(x) + " " + (StyledNodeKind)a.KindOf(x);
            Assert.True(s is null ? f is null : f is not null && s.ValueEquals(f), node + " computed style");
            foreach (string name in (string[])["--c", "--w", "--gap", "--t", "--mode", "--unused", "--n", "--p", "--q"])
            {
                Assert.True(a.TryGetCustom(x, name, out string v) == b.TryGetCustom(y, name, out string w) && v == w, node + " " + name + ": " + v);
            }

            int c = a.FirstChildOf(x), d = b.FirstChildOf(y);
            for (; c >= 0 && d >= 0; c = a.NextSiblingOf(c), d = b.NextSiblingOf(d))
            {
                stack.Push((c, d));
            }

            Assert.True(c < 0 && d < 0, node + " children");
        }
    }

    // What is drawn must match too: a value computed from the parent's, such as a flex item's display, is in no cascaded style.
    private static void SameList(InteractivePage p, MutableDocument md, string where)
    {
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
        var a = new DisplayList();
        var b = new DisplayList();
        p.Page.Paint(a);
        fresh.Page.Paint(b);
        Assert.True(a.Count == b.Count, where + ": display lists differ in length " + a.Count + " vs " + b.Count);
        for (int k = 0; k < a.Count; k++)
        {
            Assert.True(a[k].Kind == b[k].Kind && a[k].ContentHash == b[k].ContentHash && a[k].RootBounds == b[k].RootBounds, where + ": item " + k + " " + a[k].Kind + " " + a[k].RootBounds + " vs " + b[k].RootBounds);
        }
    }

    private static void Edit(MutableDocument md, Random rng)
    {
        MutableNode target = rng.Next(3) == 0 ? md.DocumentElement : md.GetElementById(Ids[rng.Next(Ids.Length)]);
        if (rng.Next(2) == 0)
        {
            string keep = target == md.GetElementById("sc") ? "height:30px;overflow:auto;" : string.Empty;
            target.SetAttribute("style", keep + Declarations[rng.Next(Declarations.Length)]);
            return;
        }

        string name = Classes[rng.Next(Classes.Length)];
        var names = new List<string>((target.GetAttribute("class") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (!names.Remove(name))
        {
            names.Add(name);
        }

        target.SetAttribute("class", string.Join(' ', names));
    }

    // Rules that read custom properties where no element's computed style shows it: other pseudo-elements, parts, keyframes, container units.
    private const string PseudoSheet =
        "#t::first-line{letter-spacing:var(--n,0px)}#f::first-letter{font-size:var(--n,18px)}.ink::first-line{color:var(--c)}.box::first-letter{font-size:var(--n,20px);color:var(--c)}::selection{color:var(--c)}" +
        "details::details-content{padding-left:var(--gap);color:var(--c)}summary::marker{color:var(--c)}" +
        "input[type=file]::file-selector-button{margin-right:var(--gap)}dialog::backdrop{background:var(--c)}" +
        "#q{container-type:inline-size}.cq{width:calc(var(--n,10px)*1 + 5cqw);border:1px solid}.tag::after{content:var(--t) ' ' counter(list-item)}" +
        "@keyframes v{from{color:var(--c)}to{color:var(--c)}}.anim{animation:v 10s linear -5s paused}#b::before{content:var(--t);width:calc(var(--gap) + 2cqw)}";

    private const string PseudoBody = "<details open><summary>sum</summary>held</details><input type=file><dialog open>dialog</dialog>";

    private static readonly string[] Arriving =
    [
        ":root{--c:#070}", ":root{--w:300px}", ":root{--gap:6px;--t:'z'}", ":root{--n:40px}", ":root{--unused:7}", ":root{--q:1}", ".ink{--c:#700}", "#q{--n:25px}",
        ":root{--mode:on}", ":root{--d:flex;--z:2}", "html{--c:#007;line-height:1.5}", ":root{--c:#770}.plain{letter-spacing:2px}", ":root{--unused:8}.box{margin-top:4px}",
        "@property --p{syntax:'<length>';inherits:false;initial-value:7px}.plain{margin-left:var(--p)}", "@property --q{syntax:'<number>';inherits:true;initial-value:3}",
        "@property --n{syntax:'<length>';inherits:true;initial-value:12px}:root{--unused:9}", "@property --c{syntax:'<color>';inherits:false;initial-value:#0a0}",
        ".plain::before{content:var(--t)}:root{--unused:4}", ".box::first-line{color:var(--w)}", ".ink::first-letter{color:var(--c)}:root{--c:#909}",
        "::-webkit-scrollbar{width:var(--gap)}:root{--gap:11px}", "input::placeholder{letter-spacing:var(--gap)}",
        "@keyframes v{from{color:var(--t)}to{color:red}}",
    ];

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ArrivingSheetsThatSetCustomPropertiesEqualAFreshPage(bool motion, bool pseudo)
    {
        int kept = 0;
        for (int seed = 0; seed < 16; seed++)
        {
            var rng = new Random(seed);
            string html = "<!DOCTYPE html><html><head><style>" + Sheet + (motion ? Motion : string.Empty) + (pseudo ? PseudoSheet : string.Empty) + "</style></head><body>" +
                Body + (pseudo ? PseudoBody : string.Empty);
            MutableDocument md = MutableDocument.Parse(html);
            InteractivePage p = InteractivePage.Create(md, Options());
            MutableNode head = md.Root.QuerySelector("head");
            var sheets = new List<MutableNode>();
            var log = new List<string>();
            for (int step = 0; step < 14; step++)
            {
                if (sheets.Count > 0 && rng.Next(4) == 0)
                {
                    int i = rng.Next(sheets.Count);
                    sheets[i].Remove();
                    sheets.RemoveAt(i);
                    log.Add("remove " + i);
                }
                else
                {
                    string css = Arriving[rng.Next(Arriving.Length)];
                    MutableNode style = md.CreateElement("style");
                    style.AppendChild(md.CreateTextNode(css));
                    head.AppendChild(style);
                    sheets.Add(style);
                    log.Add(css);
                }

                if (rng.Next(3) == 0)
                {
                    Edit(md, rng);
                    log.Add("edit");
                }

                string where = $"seed {seed}: {string.Join(" | ", log)}";
                p.Flush();
                kept += p.LastKeptStyles;
                double later = 100_000 * ((seed * 100) + step + 1);
                StructuralEditEqualityTests.AssertSameAsFresh(p, md, where, Options(), motion ? x => x.Advance(later) : null);
                SameSources(p, md, where);
                SameList(p, md, where);
            }
        }

        Assert.True(kept > 100, "elements kept: " + kept);
    }

    [Fact]
    public void ASheetThatAddsCustomPropertiesComputesNoElementAgain()
    {
        var html = new StringBuilder("<!DOCTYPE html><html><head><style>:root{--a:1}div{color:#123}</style></head><body>");
        for (int i = 0; i < 1000; i++)
        {
            html.Append("<div><span>x</span></div>");
        }

        MutableDocument md = MutableDocument.Parse(html.ToString());
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode(":root{--b:2}"));
        md.Root.QuerySelector("head").AppendChild(style);
        p.Flush();
        Assert.True(p.LastKeptStyles >= 2000, "elements kept: " + p.LastKeptStyles);
        Assert.False(p.Page.LastRestyleRelaid);
        SameSources(p, md, "sheet");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RandomCustomPropertyEditsEqualAFreshPage(bool motion, bool query)
    {
        int kept = 0;
        for (int seed = 0; seed < 12; seed++)
        {
            var rng = new Random(seed);
            string html = "<!DOCTYPE html><html><head><style>" + Sheet + (motion ? Motion : string.Empty) + (query ? StyleQuery : string.Empty) + "</style></head><body>" + Body;
            MutableDocument md = MutableDocument.Parse(html);
            InteractivePage p = InteractivePage.Create(md, Options());
            for (int step = 0; step < 14; step++)
            {
                var where = new StringBuilder($"seed {seed} step {step}");
                for (int n = rng.Next(1, 3); n > 0; n--)
                {
                    Edit(md, rng);
                }

                if (rng.Next(4) == 0)
                {
                    _ = p.FlushStyles();
                    Edit(md, rng);
                }

                where.Append(' ').Append(md.Snapshot().Document.DocumentElement.GetAttribute("style"));
                p.Flush();
                kept += p.LastKeptStyles;

                // A transition a change starts runs on the followed page only, so both are taken past its end.
                double later = 100_000 * ((seed * 100) + step + 1);
                StructuralEditEqualityTests.AssertSameAsFresh(p, md, where.ToString(), Options(), motion ? x => x.Advance(later) : null);
                SameSources(p, md, where.ToString());
                SameList(p, md, where.ToString());
            }
        }

        // With a style query on custom properties the cascade lists no element as differing in custom properties only.
        Assert.True(query || kept > 100, "elements kept: " + kept);
    }
}
