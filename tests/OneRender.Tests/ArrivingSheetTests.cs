using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Style sheets that arrive on a page and bring counter styles and counting are followed without building the page again.</summary>
public class ArrivingSheetTests
{
    private const string Html = "<!DOCTYPE html><html lang=en><head><style>body{margin:0;font:14px Liberation Sans}</style></head><body>" +
        "<h2>One</h2><ol id=o><li>a</li><li>b</li></ol><ul id=u><li>c</li></ul><h2>Two</h2><p class=n>text</p><h2>Three</h2><div class=d>plain</div></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 500 };

    [Theory]
    [InlineData("@counter-style unused{system:cyclic;symbols:'x';}", "@counter-style other{system:cyclic;symbols:'y'}")]
    [InlineData("@counter-style star{system:cyclic;symbols:'*'} .absent{list-style-type:star}", "#o{list-style-type:star}")]
    [InlineData("body{counter-reset:s} h2{counter-increment:s} h2::before{content:counter(s) '. '}", "p{counter-increment:s} p::after{content:' ' counter(s,upper-roman)}")]
    [InlineData(".absent{display:list-item}", ".absent2{counter-increment:x}")]
    [InlineData(".x::after{content:'list-item'}", "ol{counter-reset:list-item 4}")]
    [InlineData("@counter-style pip{system:cyclic;symbols:'o'} ul{list-style:pip}", ".d::before{content:counter(z,pip)}")]
    public void TheyAreFollowedInPlace(string first, string second)
    {
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        HtmlPage page = p.Page;
        MutableNode head = md.Root.QuerySelector("head");
        var added = new List<MutableNode>();
        foreach (string css in new[] { first, second })
        {
            MutableNode style = md.CreateElement("style");
            style.AppendChild(md.CreateTextNode(css));
            head.AppendChild(style);
            added.Add(style);
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, css, Options());
            Assert.True(ReferenceEquals(page, p.Page), css + ": " + p.LastMutationRebuildReason);
        }

        md.Root.QuerySelector("#o").AppendChild(md.CreateElement("li"));
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "new item", Options());

        // Taking the sheets away again may build the page again, and gives what a build gives.
        foreach (MutableNode style in added)
        {
            style.Remove();
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "removed", Options());
        }
    }

    [Theory]
    [InlineData("#o{list-style-type:star}", "@counter-style star{system:cyclic;symbols:'*'}")]
    [InlineData(".n::before{content:counter(q,star)}", "@counter-style star{system:cyclic;symbols:'*'}")]
    [InlineData("#o{list-style-type:star} @counter-style star{system:extends dot} @counter-style dot{system:cyclic;symbols:'.'}", "@counter-style dot{system:cyclic;symbols:'+'}")]
    [InlineData("p{color:red}", "@counter-style lower-alpha{system:cyclic;symbols:'*'}")]
    public void ACounterStyleInUseShows(string first, string second)
    {
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode head = md.Root.QuerySelector("head");
        foreach (string css in new[] { first, second })
        {
            MutableNode style = md.CreateElement("style");
            style.AppendChild(md.CreateTextNode(css));
            head.AppendChild(style);
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, css, Options());
        }
    }

    private static readonly string[] Rules =
    [
        ".a{color:#900}", ".b{padding:3px 7px}", "p{font-size:17px}", "div>span{display:block}", ".a{display:none}", "li{display:block}", ":root{--w:120px}", ".w{width:var(--w)}", ".w{--w:200px}",
        "h2::before{content:'# '}", ".a::after{content:' end';color:green}", ".b::before{content:attr(id);display:block}", "li::marker{color:red;content:'> '}",
        "p::first-letter{font-size:30px;float:left}", "p::first-line{color:blue}", ".a::first-letter{color:red}",
        "input::placeholder{color:red;font-size:18px}", "input[type=range]::-webkit-slider-thumb{width:30px}",
        "input[type=range]{appearance:none}", "details::details-content{padding:11px;background:#eef}", "summary::marker{color:red}",
        "::-webkit-scrollbar{width:22px}", ".s::-webkit-scrollbar-thumb{background:red}", "::selection{color:red}", "dialog::backdrop{background:#0006}",
        "@layer x, y; @layer y{.b{color:teal}} @layer x{.b{color:olive}}", "@layer x{p{margin:9px}}", ".c{container-type:inline-size}", "@container (min-width:100px){.c span{font-weight:bold}}",
        "@property --p{syntax:'<length>';inherits:false;initial-value:7px} .b{margin-left:var(--p)}", "@keyframes k{from{width:40px}to{width:80px}} .d{animation:k 10s -5s linear paused}",
        "div:has(> .a){border:2px solid}", "body:has(input:placeholder-shown) h2{letter-spacing:2px}", ".b:nth-child(odd){background:#ddd}",
        "textarea{font-size:20px}", ".s{height:40px;overflow:scroll}", "html{color:#333;line-height:1.7}", "*{box-sizing:border-box}", "@media (min-width:100px){.d{position:relative;left:9px;z-index:2}}",
    ];

    private const string Body = "<h2>Head</h2><p class=a>First paragraph of text <span>span</span></p><div class=b id=one><span class=a>inside</span> text</div>" +
        "<div class=c><span>contained</span></div><ul><li class=a>one</li><li>two</li></ul><input placeholder=type><input type=range><textarea placeholder=more></textarea>" +
        "<details open><summary>sum</summary><p>held</p></details><div class=\"s w\"><p>tall</p><p class=b>tall</p></div><div class=d>moving</div>";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    public void RandomSheetEditsEqualABuild(int seed)
    {
        var random = new Random(seed);
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html lang=en><head><style>body{margin:0;font:13px Liberation Sans}</style></head><body><div id=host></div>" + Body + "</body></html>");
        MutableNode host = md.GetElementById("host");
        MutableNode shadow = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        shadow.SetInnerHtml(Body);
        MutableNode head = md.Root.QuerySelector("head");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        var sheets = new List<MutableNode>();
        var log = new List<string>();
        for (int step = 0; step < 30; step++)
        {
            string Rule() => Rules[random.Next(Rules.Length)];
            int what = random.Next(sheets.Count < 2 ? 3 : 10);
            MutableNode at = random.Next(3) == 0 ? shadow : head;
            if (what <= 2)
            {
                MutableNode style = md.CreateElement("style");
                string css = Rule() + " " + Rule();
                style.AppendChild(md.CreateTextNode(css));
                at.AppendChild(style);
                sheets.Add(style);
                log.Add($"{step}: add {(at == shadow ? "shadow " : "")}{css}");
            }
            else
            {
                int i = random.Next(sheets.Count);
                MutableNode style = sheets[i];
                if (what == 3)
                {
                    style.Remove();
                    sheets.RemoveAt(i);
                    log.Add($"{step}: remove sheet {i}");
                }
                else if (what == 4)
                {
                    string media = style.GetAttribute("media") == "print" ? "all" : "print";
                    style.SetAttribute("media", media);
                    log.Add($"{step}: sheet {i} media {media}");
                }
                else if (what == 5)
                {
                    string css = Rule();
                    style.SetTextContent(css);
                    log.Add($"{step}: sheet {i} is {css}");
                }
                else if (what == 6)
                {
                    style.SetTextContent(style.TextContent);
                    log.Add($"{step}: sheet {i} replaced by itself");
                }
                else if (what == 7)
                {
                    string css = Rule();
                    MutableNode on = random.Next(3) == 0 ? shadow : md.Root;
                    on.AdoptedStyleSheets = random.Next(3) == 0 ? [] : [ConstructedStyleSheet.Create(css, null, false)];
                    log.Add($"{step}: adopted {(on == shadow ? "shadow " : "")}{css}");
                }
                else
                {
                    var spans = new List<MutableNode>();
                    for (MutableNode c = (random.Next(3) == 0 ? shadow : md.Root.QuerySelector("body")).FirstChild; !c.IsNull; c = c.NextSibling)
                    {
                        spans.Add(c);
                    }

                    MutableNode e = spans[random.Next(spans.Count)];
                    if (e.Kind == NodeKind.Element && e.LocalName != "style")
                    {
                        string name = random.Next(2) == 0 ? "a" : "b";
                        e.SetAttribute("class", e.GetAttribute("class") == name ? "" : name);
                        log.Add($"{step}: class {name} on {e.LocalName}");
                    }
                }
            }

            // A copy of the document has no adopted sheets: the fresh page is made from the document itself.
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "\n" + string.Join("\n", log), Options(), fresh: InteractivePage.Create(md, Options()));
        }
    }

    [Theory]
    [InlineData("input::file-selector-button{padding:9px;background:#0a0}")]
    [InlineData("input::placeholder{color:red}")]
    [InlineData("::-webkit-scrollbar{width:30px}")]
    [InlineData("p::first-letter{font-size:40px;float:left}")]
    [InlineData("input[type=range]{appearance:none} input::-webkit-slider-thumb{appearance:none;width:30px;height:30px;background:red}")]
    public void ARuleForAPartArrivesAndLeaves(string css)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>div{height:40px;overflow:scroll;width:200px}</style><p>Paragraph</p><input type=file><input placeholder=type><input type=range><div><p>a</p><p>b</p><p>c</p></div>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        HtmlPage page = p.Page;
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode(css));
        md.Root.QuerySelector("head").AppendChild(style);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "added", Options());
        style.Remove();
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "removed", Options());
        // A first letter is split off its text when boxes are made: that rule builds the page.
        Assert.True(css.Contains("first-letter", StringComparison.Ordinal) || ReferenceEquals(page, p.Page), p.LastMutationRebuildReason);
    }
}
