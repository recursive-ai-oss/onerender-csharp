using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Edits to the light tree of a page that has a shadow root somewhere else are shown in place, equal to a fresh page, also when the
/// shadow tree's keyframes make the cascade compute every style again.
/// </summary>
public class ShadowDocumentEditTests
{
    private const string Style =
        "html,body{margin:0}*{box-sizing:border-box}body{font:14px Liberation Sans}" +
        "#list{width:300px}li{display:block;height:14px;background:#9c9}li:first-child{background:#c99}" +
        "li:nth-child(even){width:200px}li+li{margin-top:2px}li:last-child::after{content:' end';color:red}" +
        "#list:empty{height:9px;background:#000}.off{display:none}.wide{width:260px}" +
        ".none::first-letter{color:red}input[type=file]::-webkit-file-upload-button{color:red}dialog::backdrop{background:#000}";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 600 };

    private static (MutableDocument, InteractivePage) Make(string shadowStyle)
    {
        MutableDocument md = MutableDocument.Parse(
            "<!DOCTYPE html><html><head><style>" + Style + "</style></head><body><div id=host><template shadowrootmode=open><style>"
            + shadowStyle + "span{color:green}</style><span>shadow</span><slot></slot></template><b id=slotted>slotted</b></div>"
            + "<ul id=list><li>one</li><li>two</li></ul><p id=tail>tail</p></body></html>");
        return (md, InteractivePage.Create(md, Options()));
    }

    private static string Describe(InteractivePage p) => p.Page.Styled.Dump() + "\n--\n" + p.Page.Boxes.Dump() + "\n--\n" + p.Page.Fragments.Dump();

    private static void AssertSameAsFresh(InteractivePage p, MutableDocument md, string where)
    {
        p.Flush();
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
        Assert.True(Describe(fresh) == Describe(p), where + "\n" + Describe(p) + "\n== fresh ==\n" + Describe(fresh));
        var a = new DisplayList();
        var b = new DisplayList();
        p.Page.Paint(a);
        fresh.Page.Paint(b);
        Assert.True(a.Count == b.Count, where + ": display list length");
        for (int k = 0; k < a.Count; k++)
        {
            Assert.True(a[k].Kind == b[k].Kind && a[k].ContentHash == b[k].ContentHash && a[k].RootBounds == b[k].RootBounds, where + ": item " + k);
        }
    }

    private static MutableNode Item(MutableDocument md, string text)
    {
        MutableNode li = md.CreateElement("li");
        li.AppendChild(md.CreateTextNode(text));
        return li;
    }

    [Theory]
    [InlineData("")]
    [InlineData("@keyframes k{to{opacity:0}}")]
    public void RandomLightTreeEditsAreShownInPlace(string shadowStyle)
    {
        for (int seed = 1; seed <= 4; seed++)
        {
            var rng = new Random(seed);
            (MutableDocument md, InteractivePage p) = Make(shadowStyle);
            MutableNode list = md.GetElementById("list");
            for (int step = 0; step < 24; step++)
            {
                var items = new List<MutableNode>();
                for (MutableNode c = list.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    items.Add(c);
                }

                int op = items.Count == 0 ? 0 : rng.Next(5);
                switch (op)
                {
                    case 0:
                        list.InsertBefore(Item(md, "n" + step), items.Count == 0 ? default : items[rng.Next(items.Count)]);
                        break;
                    case 1:
                        items[rng.Next(items.Count)].Remove();
                        break;
                    case 2:
                        list.AppendChild(items[rng.Next(items.Count)]);
                        break;
                    case 3:
                        items[rng.Next(items.Count)].SetAttribute("class", rng.Next(2) == 0 ? "off" : "wide");
                        break;
                    default:
                        items[rng.Next(items.Count)].AppendChild(md.CreateTextNode("t" + step));
                        break;
                }

                AssertSameAsFresh(p, md, $"seed {seed} step {step} op {op}");
                Assert.True(p.MutationRebuildCount == 0, $"seed {seed} step {step} op {op}: {p.LastMutationRebuildReason}");
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("@keyframes k{to{opacity:0}}")]
    public void EditsUnderAHostOrInItsShadowTreeStayEqualToAFreshPage(string shadowStyle)
    {
        (MutableDocument md, InteractivePage p) = Make(shadowStyle);
        MutableNode host = md.GetElementById("host");
        host.AppendChild(md.CreateElement("i")).AppendChild(md.CreateTextNode("late"));
        AssertSameAsFresh(p, md, "a child of the host");
        host.ShadowRoot.AppendChild(md.CreateElement("span")).AppendChild(md.CreateTextNode("more"));
        AssertSameAsFresh(p, md, "into the shadow tree");
        md.GetElementById("slotted").Remove();
        AssertSameAsFresh(p, md, "a slotted child leaves");
    }

    [Theory]
    [InlineData("::first-letter")]
    [InlineData("::first-line")]
    public void AClassThatStartsOrStopsAFirstLineOrLetterRuleIsShown(string pseudo)
    {
        MutableDocument md = MutableDocument.Parse(
            "<!DOCTYPE html><style>html,body{margin:0}body{font:14px Liberation Sans}.on p" + pseudo + "{color:red;font-size:30px}</style>"
            + "<div id=d><p>words in a paragraph</p></div>");
        InteractivePage p = InteractivePage.Create(md, Options());
        md.GetElementById("d").SetAttribute("class", "on");
        AssertSameAsFresh(p, md, "starts");
        md.GetElementById("d").SetAttribute("class", "off");
        AssertSameAsFresh(p, md, "stops");
    }

    [Fact]
    public void ARuleThatNowSplitsAFirstLetterBuildsThePageAgain()
    {
        (MutableDocument md, InteractivePage p) = Make("@keyframes k{to{opacity:0}}");
        md.GetElementById("tail").SetAttribute("class", "none");
        md.GetElementById("list").AppendChild(Item(md, "three"));
        AssertSameAsFresh(p, md, "first letter appears");
        md.GetElementById("list").AppendChild(Item(md, "four"));
        AssertSameAsFresh(p, md, "with a split letter");
    }

    [Theory]
    [InlineData("")]
    [InlineData(".nothing::first-letter{color:red}dialog::backdrop{background:#000}input::-webkit-file-upload-button{color:red}")]
    public void StateChangesUnderInteractivePseudoRulesAreShownInPlace(string extra)
    {
        MutableDocument md = MutableDocument.Parse(
            "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:14px Liberation Sans}div{height:20px}"
            + "div:hover::before{content:'>'}input:checked + span::after{content:' on';color:red}div:hover{background:#9c9}" + extra
            + "</style></head><body><div id=a>row</div><input type=checkbox id=c><span id=s>state</span></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        HtmlPage built = p.Page;

        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 10, Y = 10, Time = 1 });
        AssertSameAsState(p, md, hover: true, isChecked: false);
        p.Click(p.Page.Document.GetElementById("c"), 2);
        AssertSameAsState(p, md, hover: true, isChecked: true);
        Assert.Same(built, p.Page);
    }

    // A fresh page given the same interaction is what the kept page has to equal.
    private static void AssertSameAsState(InteractivePage p, MutableDocument md, bool hover, bool isChecked)
    {
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
        if (isChecked)
        {
            fresh.Click(fresh.Page.Document.GetElementById("c"), 1);
        }

        if (hover)
        {
            fresh.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 10, Y = 10, Time = 2 });
        }

        Assert.Equal(fresh.Page.Fragments.Dump(), p.Page.Fragments.Dump());
        var a = new DisplayList();
        var b = new DisplayList();
        p.Page.Paint(a);
        fresh.Page.Paint(b);
        Assert.Equal(b.Count, a.Count);
        for (int k = 0; k < a.Count; k++)
        {
            Assert.True(a[k].ContentHash == b[k].ContentHash && a[k].RootBounds == b[k].RootBounds, "item " + k);
        }
    }

    [Fact]
    public void AnUnknownAttributeOfACustomElementDoesNotBuildThePageAgain()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>x-a{display:block}x-a[busy]{height:30px}</style><x-a id=x>a</x-a><p>b</p>");
        InteractivePage p = InteractivePage.Create(md, Options());
        md.GetElementById("x").SetAttribute("busy", "");
        AssertSameAsFresh(p, md, "busy");
        md.GetElementById("x").SetAttribute("format", "relative");
        AssertSameAsFresh(p, md, "format");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }
}
