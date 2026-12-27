using System.Globalization;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Under query containers a style question is answered without layout when the change moves no box. Every such answer must be the one a whole
/// flush and a fresh page give; container units on every probe show any difference in a container's size.
/// </summary>
public class ContainerStyleFlushTests
{
    private const string Sheet = "body{font:10px/12px Liberation Sans;margin:4px}"
        + ".i{container-type:inline-size}.s{container-type:size;height:90px}.n{container-type:inline-size;container-name:card}"
        + ".p{text-indent:10cqw;word-spacing:10cqh;border-top:1cqmin solid}.p::before{content:attr(data-n);letter-spacing:5cqi}.p::after{content:'a';letter-spacing:calc(var(--u, 2cqmin) + 1cqb)}.m{display:list-item;--u:3cqmax}.m::marker{content:'m ';letter-spacing:var(--u)}"
        + "@container (min-width:150px){.p{color:rgb(255,0,0)}}@container card (max-width:120px){.p{text-align:right}}"
        + "@container (min-height:50px){.p{font-style:italic}}"
        + ".float{float:left}.flex{display:flex}.grid{display:grid;grid-template-columns:auto auto}.fit{width:fit-content}.abs{position:absolute}"
        + ".rel{position:relative}.scroll{overflow:auto;max-height:40px}.hide{display:none}.wide{width:260px}.half{width:50%}.pad{padding:0 7px}"
        + ".red{color:rgb(9,9,9);background:blue;opacity:.5}.big{font-size:20px}.t{transition:color 1s}.after::after{content:'after words'}"
        + ".line::first-line{font-size:30px}.col{visibility:collapse}.gone{visibility:hidden}";

    private static readonly string[] Classes = ["i", "s", "n", "float", "flex", "grid", "fit", "abs", "rel", "scroll", "hide", "wide", "half", "pad", "red", "big", "t", "after", "line", "gone", "p", "m"];

    private static readonly string[] Styles =
    [
        "color:rgb(1,2,3)", "left:9px", "top:-3px", "opacity:.3", "opacity:1", "visibility:hidden", "background:red", "z-index:4", "position:relative",
        "position:relative;left:600px", "width:90px", "width:333px", "height:700px", "margin-top:-20px", "display:none", "display:block", "overflow-x:auto",
        "transform:translateY(900px)", "container-type:inline-size", "container-type:normal", "--w:40px", "width:var(--w)", "font-size:14px",
        "box-shadow:0 0 3px red", "cursor:pointer", "writing-mode:vertical-rl", "",
    ];

    private static readonly string[] Properties =
        ["color", "text-indent", "word-spacing", "border-top-width", "text-align", "font-style", "visibility", "display", "width", "left", "position", "font-size", "letter-spacing", "--w"];

    private static readonly OneRender.Text.TextFontProvider Fonts = FontProviders.CreateDefault();

    private static HtmlPageOptions Options() => new(Fonts) { ViewportWidth = 400, ViewportHeight = 300 };

    private static InteractivePage Open(MutableDocument md)
    {
        InteractivePage page = InteractivePage.Create(md, Options());
        page.Flush();
        return page;
    }

    private static string Markup(Random rng)
    {
        var html = new StringBuilder("<!DOCTYPE html><html><head><style>").Append(Sheet).Append("</style></head><body>");
        int id = 0;
        void Box(int depth)
        {
            string cls = rng.Next(3) == 0 ? Classes[rng.Next(Classes.Length)] : rng.Next(3) == 0 ? "i" : "";
            html.Append("<div id=e").Append(id++).Append(" class=\"").Append(cls).Append(rng.Next(2) == 0 ? " p" : "").Append("\">");
            int children = depth >= 3 ? 0 : rng.Next(4);
            if (children == 0)
            {
                html.Append(rng.Next(4) == 0 ? "a much longer run of words that wraps over several lines of the box" : "word");
            }

            for (int i = 0; i < children; i++)
            {
                Box(depth + 1);
            }

            html.Append("</div>");
        }

        for (int i = 2 + rng.Next(5); i > 0; i--)
        {
            Box(0);
        }

        return html.Append("</body></html>").ToString();
    }

    private static MutableNode Body(MutableDocument md) => md.DocumentElement.LastChild;

    private static List<MutableNode> Elements(MutableDocument md)
    {
        var list = new List<MutableNode>();
        var stack = new Stack<MutableNode>();
        stack.Push(Body(md));
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            list.Add(n);
            for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == NodeKind.Element && c.LocalName is not ("style" or "script"))
                {
                    stack.Push(c);
                }
            }
        }

        return list;
    }

    private static string Edit(MutableDocument md, Random rng)
    {
        List<MutableNode> all = Elements(md);
        MutableNode e = all[rng.Next(all.Count)];
        int kind = rng.Next(14);
        switch (kind)
        {
            case 0 or 1:
                e.SetAttribute(rng.Next(2) == 0 ? "data-n" : "aria-label", rng.Next(100).ToString(CultureInfo.InvariantCulture));
                break;
            case 2 or 3 or 4 or 5:
                string style = Styles[rng.Next(Styles.Length)];
                e.SetAttribute("style", style);
                return "style " + style;
            case 6:
                string cls = Classes[rng.Next(Classes.Length)] + (rng.Next(2) == 0 ? " p" : "");
                e.SetAttribute("class", cls);
                return "class " + cls;
            case 7:
                MutableNode made = md.CreateElement(rng.Next(2) == 0 ? "script" : "span");
                made.SetAttribute("class", rng.Next(2) == 0 ? "hide" : "p");
                made.AppendChild(md.CreateTextNode("new words here"));
                e.AppendChild(made);
                return "insert " + made.LocalName;
            case 8:
                MutableNode sheet = md.CreateElement("style");
                string rule = new[] { ".red{color:rgb(5,5,5)}", ".p{color:rgb(6,6,6)}", ".i{width:123px}", ".nothing{width:1px}", "div{left:1px}" }[rng.Next(5)];
                sheet.AppendChild(md.CreateTextNode(rule));
                (rng.Next(2) == 0 ? Body(md) : e).AppendChild(sheet);
                return "sheet " + rule;
            case 9:
                if (e != Body(md))
                {
                    e.Remove();
                }

                break;
            case 10:
                for (MutableNode c = e.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    if (c.Kind == NodeKind.Text)
                    {
                        c.SetData(rng.Next(2) == 0 ? "x" : "a much longer run of words that wraps over several lines of the box and then some more");
                        break;
                    }
                }

                break;
            case 11:
                e.RemoveAttribute("style");
                break;
            case 12:
                e.SetAttribute("data-other", "1");
                break;
            default:
                MutableNode hidden = md.CreateElement("div");
                hidden.SetAttribute("style", "display:none");
                e.InsertBefore(hidden, e.FirstChild);
                return "insert hidden";
        }

        return "edit " + kind.ToString(CultureInfo.InvariantCulture);
    }

    private static string Read(MutableDocument md, DocumentStyles styles, MutableNode element)
    {
        Node node = md.Snapshot().ToNode(element);
        var text = new StringBuilder();
        foreach (PseudoElementKind? pseudo in new PseudoElementKind?[] { null, PseudoElementKind.Before, PseudoElementKind.After, PseudoElementKind.Marker })
        {
            ComputedStyle? s = pseudo is { } k ? styles.GetPseudoStyle(node, k) : styles.GetStyle(node);
            foreach (string p in Properties)
            {
                text.Append(p).Append('=').Append(s is null ? "" : p.StartsWith('-') ? s.TryGetCustomProperty(p, out string? v) ? v : "" : s.GetComputedValue(p)).Append(';');
            }
        }

        return text.ToString();
    }

    [Fact]
    public void RandomEditsAnswerAsAWholeFlushAndAFreshPageDo()
    {
        int withoutLayout = 0, asks = 0, anewCompared = 0, compared = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            var rng = new Random(seed);
            string html = Markup(rng);
            MutableDocument md = MutableDocument.Parse(html), twinDoc = MutableDocument.Parse(html);
            InteractivePage page = Open(md), twin = Open(twinDoc);
            int editSeed = rng.Next();
            Random edits = new(editSeed), twinEdits = new(editSeed);
            var log = new StringBuilder();
            for (int step = 0; step < 30; step++)
            {
                log.Append(Edit(md, edits)).Append(" | ");
                Edit(twinDoc, twinEdits);
                List<MutableNode> all = Elements(md);
                int at = rng.Next(all.Count);
                bool whole = rng.Next(3) == 0;
                DocumentStyles asked = whole ? page.FlushStyles() : page.FlushStylesFor(all[at]);
                asks++;
                if (page.HasPendingChanges)
                {
                    withoutLayout++;
                }

                twin.Flush();
                InteractivePage fresh = Open(md);
                List<MutableNode> twins = Elements(twinDoc);
                for (int i = whole ? 0 : at; i < (whole ? all.Count : at + 1); i++)
                {
                    compared++;
                    string got = Read(md, asked, all[i]);
                    string where = $"seed {seed} step {step} element {i}: {log}\n{html}";
                    string full = Read(twinDoc, twin.FlushStyles(), twins[i]), anew = Read(md, fresh.FlushStyles(), all[i]);
                    Assert.True(got == full, $"{where}\n got  {got}\n full {full}");
                    // Container units can leave two layouts that both hold, one with the viewport's scroll bar and one without it (CSS
                    // Overflow 3 section 3): a page keeps the one it came to, which a fresh page need not choose.
                    if (ViewportWidth(twin) == ViewportWidth(fresh))
                    {
                        Assert.True(got == anew, $"{where}\n got   {got}\n fresh {anew}");
                        anewCompared++;
                    }
                }

                if (rng.Next(6) == 0)
                {
                    page.Flush();
                }
            }

            page.Flush();
            InteractivePage last = Open(md);
            if (ViewportWidth(last) == ViewportWidth(page))
            {
                Assert.True(last.Page.Fragments.Dump() == page.Page.Fragments.Dump(), $"seed {seed}: {log}\nDOC {md.DocumentElement.GetHtml()}");
            }
        }

        // The test is of use only while a good share of the asks take the short way.
        Assert.True(anewCompared > compared * 9 / 10, $"{anewCompared} of {compared} compared with a fresh page");
        Assert.True(withoutLayout > asks / 8, $"{withoutLayout} of {asks} without layout");
    }

    private static double ViewportWidth(InteractivePage page) => page.Page.Fragments.Root.BorderBox.Width;

    [Theory]
    [InlineData("color:blue", "color:red")]
    [InlineData("width:300px", "width:100px")]
    public void WritingDataWhileAnAnimationRunsDoesNotLayOut(string from, string to)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>@keyframes k{from{" + from + "}to{" + to + "}}.c{container-type:inline-size;width:300px;animation:k 10s linear forwards}"
            + "#x{text-indent:10cqw}</style><div class=c><div id=x>e</div></div>");
        InteractivePage page = Open(md);
        page.Advance(0);
        page.Advance(8000);
        md.GetElementById("x").SetAttribute("data-n", "1");
        page.FlushStylesFor(md.GetElementById("x"));
        Assert.True(page.HasPendingChanges);
    }

    // The two pages of 2,000 rows a script writes to and reads from in turn.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WritingWhatMovesNoBoxAndReadingAStyleDoesNotLayOut(bool data)
    {
        var html = new StringBuilder("<!DOCTYPE html><html><head><style>body{container-type:inline-size}</style></head><body>");
        for (int i = 0; i < 2000; i++)
        {
            html.Append("<div id=r").Append(i).Append("><span>row</span></div>");
        }

        MutableDocument md = MutableDocument.Parse(html.Append("</body></html>").ToString());
        InteractivePage page = Open(md);
        HtmlPage held = page.Page;
        int version = held.Fragments.Version;
        for (int i = 0; i < 50; i++)
        {
            MutableNode t = md.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture));
            if (data)
            {
                t.SetAttribute("data-n", "1");
            }
            else
            {
                t.SetAttribute("style", "left:" + i.ToString(CultureInfo.InvariantCulture) + "px");
            }

            page.FlushStylesFor(t);
            Assert.True(page.HasPendingChanges);
        }

        Assert.Equal(version, held.Fragments.Version);
    }
}
