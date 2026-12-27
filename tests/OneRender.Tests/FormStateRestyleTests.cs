using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A page whose controls have state takes a document change without making its live cascade again. Its styles, generated boxes included,
/// stay those of a fresh cascade under the page's state.
/// </summary>
public class FormStateRestyleTests
{
    private const string Html =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:14px Liberation Sans}div{min-height:8px}" +
        "input:checked+span::before{content:'on '}input:checked~div{color:rgb(1,2,3)}input:indeterminate+span::after{content:'?'}" +
        "div:hover::after{content:'h'}div:hover{color:rgb(0,100,0)}input:focus+span{color:rgb(4,0,0)}div:focus-within::before{content:'w'}" +
        "input:placeholder-shown+span::after{content:'empty'}.a::before{content:'a'}.b div::after{content:'b'}.b+div{width:90px}" +
        "body:has(input:checked) .c::before{content:'any'}.k{container-type:inline-size;width:200px}.k.n{width:80px}" +
        "@container (min-width:150px){.q::before{content:'wide'}.q{color:rgb(9,9,9)}}@media (min-width:500px){.c{height:20px}.c::after{content:'m'}}" +
        "</style></head><body><div id=o class=k><div id=q class=q>q</div></div><div id=f><input id=c type=checkbox><span>s</span>" +
        "<input id=t value=hello placeholder=p><span>s</span><div>d</div></div><div id=g class=c>g</div></body></html>";

    private static readonly string[] Classes = ["a", "b", "c", "n"];

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 400 };

    private static MutableNode Find(MutableDocument md, string id) => StructuralEditEqualityTests.Find(md, id);

    private static Node Now(MutableDocument md, MutableNode n) => md.Snapshot().ToNode(n);

    private static void AssertFresh(InteractivePage p, MutableDocument md, (MutableNode Box, MutableNode Text) controls, string where)
    {
        p.Flush();
        DocumentStyles styles = p.FlushStyles();
        StyleContext context = p.StyleContext;
        DocumentStyles fresh = HtmlPage.CreateStyles(styles.Document, p.Page.Options, default).WithContext(context);
        StyleFlushTests.AssertSameStyles(styles, fresh, where);

        // What the controls hold is what the cascade reads.
        if (md.Snapshot().Contains(controls.Box))
        {
            Node box = Now(md, controls.Box);
            Assert.True(p.IsChecked(box) == (context.FormState.GetChecked(box) ?? box.HasAttribute("checked")), where + ": checkedness");
        }

        if (md.Snapshot().Contains(controls.Text))
        {
            Node text = Now(md, controls.Text);
            Assert.True(p.GetValue(text) == (context.FormState.GetValue(text) ?? text.GetAttribute("value") ?? ""), where + ": value");
        }
    }

    [Fact]
    public void RandomChangesOnAPageWithControlStateEqualAFreshCascade()
    {
        for (int seed = 1; seed <= 40; seed++)
        {
            MutableDocument md = MutableDocument.Parse(Html);
            InteractivePage p = InteractivePage.Create(md, Options());
            var rng = new Random(seed);
            MutableNode box = Find(md, "c"), text = Find(md, "t"), form = Find(md, "f");
            MutableNode[] divs = [Find(md, "o"), Find(md, "q"), form, Find(md, "g")];
            var added = new List<MutableNode>();
            p.SetChecked(Now(md, box), true);
            p.SetValue(Now(md, text), "typed");
            for (int step = 0; step < 40; step++)
            {
                int op = rng.Next(12);
                MutableNode div = divs[rng.Next(divs.Length)];
                switch (op)
                {
                    case 0: div.ClassList.Toggle(Classes[rng.Next(4)]); break;
                    case 1:
                        MutableNode n = md.CreateElement("div");
                        n.SetAttribute("class", rng.Next(2) == 0 ? "q c" : "a");
                        div.AppendChild(n);
                        added.Add(n);
                        break;
                    case 2 when added.Count > 0: added[rng.Next(added.Count)].Remove(); break;
                    case 3:
                        MutableNode control = rng.Next(2) == 0 ? box : text;
                        if (md.Snapshot().Contains(control))
                        {
                            control.Remove();
                        }
                        else
                        {
                            form.InsertBefore(control, form.FirstChild);
                        }

                        break;
                    case 4 when md.Snapshot().Contains(box): p.SetChecked(Now(md, box), rng.Next(2) == 0); break;
                    case 5 when md.Snapshot().Contains(text): p.SetValue(Now(md, text), rng.Next(2) == 0 ? "" : "v" + step); break;
                    case 6: p.Focus(md.Snapshot().Contains(text) && rng.Next(2) == 0 ? Now(md, text) : default); break;
                    case 7: p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 20, Y = rng.Next(120), Time = step, PointerType = "mouse" }); break;
                    case 8: p.Resize(rng.Next(2) == 0 ? 400 : 600, 400); break;
                    case 9:
                        MutableNode sheet = md.CreateElement("style");
                        sheet.AppendChild(md.CreateTextNode(rng.Next(2) == 0 ? ".q::after{content:'sheet'}" : "input:checked+span{width:5px}"));
                        div.AppendChild(sheet);
                        added.Add(sheet);
                        break;
                    case 10: div.SetAttribute("title", "t" + step); break;
                    default:
                        MutableNode line = md.CreateElement("div");
                        line.AppendChild(md.CreateTextNode("x"));
                        form.AppendChild(line);
                        added.Add(line);
                        break;
                }

                AssertFresh(p, md, (box, text), $"seed {seed} step {step} op {op}");
            }
        }
    }

    [Fact]
    public void ADocumentChangeOnAPageWithControlStateKeepsNoEarlierStyles()
    {
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, Options());
        WeakReference[] earlier = Change(md, p);
        for (int i = 0; i < 3; i++)
        {
            Find(md, "g").SetAttribute("title", "t" + i);
            p.Flush();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(earlier[0].IsAlive, "document");
        Assert.False(earlier[1].IsAlive, "styles");
        Assert.True(p.IsChecked(Now(md, Find(md, "c"))));

        // A method of its own, so that no local of the test holds what is watched.
        static WeakReference[] Change(MutableDocument md, InteractivePage p)
        {
            p.SetChecked(Now(md, Find(md, "c")), true);

            // Not one of the first documents, which the page keeps. No rule names these classes, so no box is made again.
            foreach (string name in (string[])["x", "y", "z"])
            {
                Find(md, "g").SetAttribute("class", name);
                p.Flush();
            }

            DocumentStyles styles = p.FlushStyles();
            return [new WeakReference(styles.Document), new WeakReference(styles)];
        }
    }
}
