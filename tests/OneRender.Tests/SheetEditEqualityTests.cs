using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Inserting, removing, editing and disabling style sheets leave a page that follows a mutable document exactly as a page built from the
/// same document is, and do not build the page again where computed styles are all that changed.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class SheetEditEqualityTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}</style></head><body>";

    private const string Body =
        "<div id=a class=box>alpha beta</div><div id=b><span class=s>gamma</span> delta <em>eps</em></div>" +
        "<ul id=list><li>one</li><li class=s>two</li><li>three</li></ul><input id=i placeholder=hint><button class=box>go</button>" +
        "<table id=tab><tbody><tr><td class=s>a</td><td>b</td></tr></tbody></table>" +
        "<div id=sc style=\"height:40px;overflow:auto\"><div class=box>x<br>y<br>z<br>w</div></div>" +
        "<svg id=g width=20 height=20><rect class=s width=10 height=10></rect></svg><div id=hid class=h>hidden</div></body></html>";

    // Sheets a page takes in place.
    private static readonly string[] Plain =
    [
        ".s{color:#a00;font-weight:bold}",
        ".box{width:200px;border:2px solid #333;padding:3px}",
        ":root{--gap:6px}#a,#b{margin:var(--gap)}",
        "#b{display:flex;gap:4px}",
        ".h{display:none}#b>em{display:block}",
        "#hid{display:block!important}",
        "#list{display:contents}",
        ".box::before{content:'[';color:#00a}.box::after{content:']'}",
        "li::marker{color:#0a0}input::placeholder{color:#f0a}",
        "@media (min-width:100px){#a{font-size:22px}}",
        "html{font-size:20px}.s{padding-left:1rem}",
        "rect{fill:#0f0}",
        "select::picker(select){color:#123}::checkmark{color:#321}.s{color:#456}",
        "#tab td{border:3px solid #999;padding:5px}",
        "#sc::-webkit-scrollbar{width:4px}",
        "#a{position:relative;top:4px;opacity:.5;transform:translateX(3px)}",
        "@keyframes unused{from{opacity:0}to{opacity:1}}.s{letter-spacing:1px}",
        "head,style{display:block}style{height:3px}",
        "body{background:#eee;writing-mode:horizontal-tb}",
        "@position-try --below{top:30px;left:0}@position-try --right{left:40px}.s{color:#246}",
        "@property --w{syntax:'<length>';inherits:false;initial-value:77px}#a{width:var(--w)}",
        "@property --w{syntax:'<length>';inherits:true;initial-value:120px}#b{--w:90px}#b>span,#a{display:block;width:var(--w)}",
        "@property --gap{syntax:'*';inherits:false;initial-value:9px}.box{margin-left:var(--gap,2px)}.box::before{content:'+';padding-right:var(--gap)}",
    ];

    // Sheets that may need the page built again.
    private static readonly string[] Hard =
    [
        "li{counter-increment:n}li::before{content:counter(n)}",
        ".s::first-letter{font-size:30px}",
        "@font-face{font-family:x;src:local('Liberation Mono')}#a{font-family:x}",
        "#a{animation:k 10s linear}@keyframes k{from{width:10px}to{width:90px}}",
        "@keyframes k{from{width:40px}to{width:90px}}",
        "#tab{display:block}#b{display:list-item}",
        "#b{position:relative;height:30px}#b>em{position:absolute;top:-500px;width:50px;position-try-fallbacks:--up}@position-try --up{top:5px}",
        "@position-try --up{top:9px;left:9px}",
        "#b>span{position:absolute;top:-900px;position-try-fallbacks:--up}",
    ];

    private static readonly Dictionary<string, string> Files = new(StringComparer.Ordinal)
    {
        ["https://example.test/0.css"] = ".s{text-decoration:underline}",
        ["https://example.test/1.css"] = "#a{height:60px;background:#ccf}",
    };

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault())
    {
        ViewportWidth = 500,
        ViewportHeight = 700,
        BaseUrl = "https://example.test/",
        StylesheetBytes = url => Files.TryGetValue(url, out string? css) ? Encoding.UTF8.GetBytes(css) : null,
    };

    private static (MutableDocument, InteractivePage) Make()
    {
        MutableDocument md = MutableDocument.Parse(Head + Body);
        return (md, InteractivePage.Create(md, Options()));
    }

    private static MutableNode Sheet(MutableDocument md, string css)
    {
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode(css));
        return style;
    }

    private static void Same(InteractivePage p, MutableDocument md, string where) => StructuralEditEqualityTests.AssertSameAsFresh(p, md, where, Options());

    [Fact]
    public void AddingEditingAndRemovingASheetIsAppliedInPlace()
    {
        foreach (string css in Plain)
        {
            (MutableDocument md, InteractivePage p) = Make();
            MutableNode head = md.DocumentElement.FirstChild;
            MutableNode style = Sheet(md, css);
            head.AppendChild(style);
            Same(p, md, "added " + css);
            style.FirstChild.SetData(css + " #a{color:#070}");
            Same(p, md, "edited " + css);
            head.RemoveChild(style);
            Same(p, md, "removed " + css);
            Assert.True(p.MutationRebuildCount == 0, css + ": " + p.LastMutationRebuildReason);
        }
    }

    // `<link rel=preload as=style onload="this.rel='stylesheet'">`, the common way to load a sheet late.
    [Fact]
    public void ARelThatChangesIsAppliedInPlace()
    {
        MutableDocument md = MutableDocument.Parse(Head.Replace("</head>", "<link rel=preload as=style href=1.css></head>", StringComparison.Ordinal) + Body.Replace("</body>", "<a href=x rel=next>link</a></body>", StringComparison.Ordinal));
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode link = md.DocumentElement.FirstChild.LastChild, anchor = md.DocumentElement.LastChild.LastChild;
        foreach (string rel in (string[])["stylesheet", "preload", "stylesheet", "alternate stylesheet", ""])
        {
            link.SetAttribute("rel", rel);
            Same(p, md, "link rel " + rel);
            anchor.SetAttribute("rel", "nofollow " + rel);
            Same(p, md, "a rel " + rel);
        }

        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    // `<link rel=stylesheet media=print onload="this.media='all'">`, another common way to load a sheet late.
    [Fact]
    public void AMediaThatChangesOnALinkOrAStyleIsAppliedInPlace()
    {
        HtmlPageOptions Late() => new(FontProviders.CreateDefault())
        {
            ViewportWidth = 500,
            ViewportHeight = 700,
            BaseUrl = "https://example.test/",
            StylesheetBytes = url => Encoding.UTF8.GetBytes("#a{width:80px;color:#070}"),
        };
        MutableDocument md = MutableDocument.Parse(Head.Replace("</head>", "<link rel=stylesheet media=print href=late.css><style media=print>#b{padding:9px}</style></head>", StringComparison.Ordinal) + Body);
        InteractivePage p = InteractivePage.Create(md, Late());
        MutableNode style = md.DocumentElement.FirstChild.LastChild, link = style.PreviousSibling;
        foreach (string media in (string[])["all", "print", "screen", "(min-width: 900px)", ""])
        {
            link.SetAttribute("media", media);
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "link media " + media, Late());
            style.SetAttribute("media", media);
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "style media " + media, Late());
        }

        link.RemoveAttribute("media");
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "link without media", Late());
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void PositionOptionRulesKeepThePageUnlessABoxNamesTheChangedOne()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode head = md.DocumentElement.FirstChild;
        head.AppendChild(Sheet(md, "#a{position:absolute;top:-300px;width:80px;position-try-fallbacks:--low}@position-try --low{top:4px}"));
        Same(p, md, "a box that names a rule");
        int rebuilds = p.MutationRebuildCount;
        MutableNode other = Sheet(md, "@position-try --other{top:8px}.s{color:#135}");
        head.AppendChild(other);
        Same(p, md, "another rule added");
        head.AppendChild(Sheet(md, ".box{padding:2px}"));
        Same(p, md, "rules unchanged");
        head.RemoveChild(other);
        Same(p, md, "another rule removed");
        Assert.True(p.MutationRebuildCount == rebuilds, p.LastMutationRebuildReason);

        head.AppendChild(Sheet(md, "@position-try --low{top:44px}"));
        Same(p, md, "the named rule changed");
        Assert.Equal("position-try rules", p.LastMutationRebuildReason);
    }

    // A page built from the document alone holds no dialog open, so it is shown on that page too.
    private static void SameModal(InteractivePage p, MutableDocument md, string where) => StructuralEditEqualityTests.AssertSameAsFresh(p, md, where, Options(), x =>
    {
        if (!ReferenceEquals(x, p))
        {
            x.CloseDialog(Ix.Id(x, "d"));
            x.ShowModal(Ix.Id(x, "d"));
            x.Flush();
        }
    });

    [Fact]
    public void SheetAndClassEditsUnderAnOpenModalDialogReachItsBackdrop()
    {
        string[] behind =
        [
            "dialog::backdrop{background:rgba(200,0,0,.5)}",
            "#d{color:#00f}#d::backdrop{background:currentColor;opacity:.3}",
            ".warn{color:#060}dialog.warn::backdrop{background:green}",
        ];
        foreach (string css in (string[])[.. Plain, .. behind])
        {
            MutableDocument md = MutableDocument.Parse(Head + Body.Replace("</body>", "<dialog id=d>in <span class=s>dialog</span><button>ok</button></dialog></body>", StringComparison.Ordinal));
            InteractivePage p = InteractivePage.Create(md, Options());
            p.ShowModal(Ix.Id(p, "d"));
            SameModal(p, md, "shown");
            MutableNode head = md.DocumentElement.FirstChild;
            MutableNode style = Sheet(md, css);
            head.AppendChild(style);
            SameModal(p, md, "added " + css);
            MutableNode dialog = md.GetElementById("d");
            dialog.SetAttribute("class", "warn");
            SameModal(p, md, "class " + css);
            dialog.SetAttribute("style", "color:#909");
            SameModal(p, md, "inline style " + css);
            head.RemoveChild(style);
            SameModal(p, md, "removed " + css);
        }
    }

    [Fact]
    public void ABackdropThatGoesBuildsThePageAgain()
    {
        MutableDocument md = MutableDocument.Parse(Head + "<dialog id=d>x</dialog></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.ShowModal(Ix.Id(p, "d"));
        MutableNode style = Sheet(md, "#d::backdrop{display:none}");
        md.DocumentElement.FirstChild.AppendChild(style);
        SameModal(p, md, "backdrop gone");
        md.DocumentElement.FirstChild.RemoveChild(style);
        SameModal(p, md, "backdrop back");
        md.GetElementById("d").SetAttribute("style", "display:flex");
        SameModal(p, md, "dialog display");
    }

    [Fact]
    public void AClassEditThatMovesOnlyTheBackdropReachesIt()
    {
        MutableDocument md = MutableDocument.Parse(Head + "<style>dialog.warn::backdrop{background:green}</style><dialog id=d>x</dialog></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.ShowModal(Ix.Id(p, "d"));
        SameModal(p, md, "shown");
        md.GetElementById("d").SetAttribute("class", "warn");
        SameModal(p, md, "class added");
        md.GetElementById("d").RemoveAttribute("class");
        SameModal(p, md, "class removed");
    }

    [Fact]
    public void AnInheritedCustomPropertyFewElementsUseDoesNotLayThePageOutAgain()
    {
        var rows = new StringBuilder();
        for (int i = 0; i < 2100; i++)
        {
            rows.Append("<div><span>r</span></div>");
        }

        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html data-m=a><head><style>:root{--c:#000;--w:40px}[data-m=b]{--c:#000;--w:40px;--other:1}[data-m=c]{--c:#a00;--w:40px}[data-m=d]{--c:#a00;--w:90px}"
            + "#u{color:var(--c);width:var(--w)}</style></head><body><div id=u>used</div>" + rows + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        foreach ((string mode, bool laidOut) in new[] { ("b", false), ("c", false), ("d", true), ("a", true) })
        {
            md.DocumentElement.SetAttribute("data-m", mode);
            Same(p, md, mode);
            Assert.True(p.Page.LastRestyleRelaid == laidOut, mode + " relaid " + p.Page.LastRestyleRelaid);
            Assert.Equal(mode == "a" ? "#000" : mode == "d" ? "90px" : mode == "b" ? "1" : "#a00", p.GetResolvedValue(Ix.Id(p, "u"), mode == "d" ? "--w" : mode == "b" ? "--other" : "--c"));
        }

        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void AThemeThatMovesMoreElementsThanTheChangeListHoldsIsShown()
    {
        var rows = new StringBuilder();
        for (int i = 0; i < 2100; i++)
        {
            rows.Append("<div><span>r</span></div>");
        }

        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html data-m=a><head><style>:root{--c:#000}[data-m=b]{--c:#a00}div,span{border-color:var(--c);color:var(--c)}</style></head><body>" + rows + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        foreach (string mode in new[] { "b", "a" })
        {
            md.DocumentElement.SetAttribute("data-m", mode);
            Same(p, md, mode);
        }

        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void KeyframesThatArriveAfterTheRuleNamingThemStartTheAnimationInPlace()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode head = md.DocumentElement.FirstChild;
        head.AppendChild(Sheet(md, "#a{animation:late 10s linear}"));
        Same(p, md, "named");
        head.AppendChild(Sheet(md, "@keyframes late{from{width:20px}to{width:60px}}"));
        Same(p, md, "keyframes added");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void ALinkedSheetThatArrivesLateAsTheElementsOwnSheetIsAppliedInPlace()
    {
        const string Css = ".s{color:#a00;font-size:24px}#a{height:50px}";
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        HtmlPageOptions LateOptions() => new(FontProviders.CreateDefault())
        {
            ViewportWidth = 500,
            ViewportHeight = 700,
            BaseUrl = "https://example.test/",
            StylesheetBytes = url => files.GetValueOrDefault(url),
        };
        MutableDocument md = MutableDocument.Parse(Head.Replace("<head>", "<head><link rel=stylesheet href=late.css>", StringComparison.Ordinal) + Body);
        InteractivePage p = InteractivePage.Create(md, LateOptions());
        files["https://example.test/late.css"] = Encoding.UTF8.GetBytes(Css);
        MutableNode link = md.DocumentElement.FirstChild.FirstChild;
        link.OwnSheet = new ElementSheet(new StylesheetResource(Css));
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "arrived", LateOptions());
        Assert.Equal(1, p.MutationFlushCount);
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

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
    public void SeededRandomSheetEditsEqualAFreshPage(int seed)
    {
        var rng = new Random(seed);
        var styles = new Random(~seed);
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode head = md.DocumentElement.FirstChild, body = head.NextSibling;
        var added = new List<MutableNode>();
        var links = new List<MutableNode>();
        var log = new StringBuilder();
        for (int step = 0; step < 40; step++)
        {
            int what = rng.Next(8);
            log.Append(what).Append(' ');
            
            string css = rng.Next(6) == 0 ? Hard[rng.Next(Hard.Length)] : Plain[rng.Next(Plain.Length)];
            switch (what)
            {
                case 0 or 1:
                    MutableNode style = Sheet(md, css);
                    added.Add(style);
                    (rng.Next(4) == 0 ? body : head).AppendChild(style);
                    break;
                case 2 when added.Count > 0:
                    int gone = rng.Next(added.Count);
                    added[gone].Parent.RemoveChild(added[gone]);
                    added.RemoveAt(gone);
                    break;
                case 3 when added.Count > 0:
                    added[rng.Next(added.Count)].FirstChild.SetData(css);
                    break;
                case 4 when links.Count < 2:
                    MutableNode link = md.CreateElement("link");
                    link.SetAttribute("rel", "stylesheet");
                    link.SetAttribute("href", links.Count + ".css");
                    links.Add(link);
                    head.InsertBefore(link, head.FirstChild);
                    break;
                case 5 when links.Count > 0:
                    MutableNode l = links[rng.Next(links.Count)];
                    if (l.GetAttribute("disabled") is null)
                    {
                        l.SetAttribute("disabled", "");
                    }
                    else
                    {
                        l.RemoveAttribute("disabled");
                    }

                    break;
                case 6 when added.Count > 0:
                    added[rng.Next(added.Count)].SetAttribute("media", rng.Next(2) == 0 ? "print" : "screen");
                    break;
                default:
                    MutableNode target = StructuralEditEqualityTests.Find(md, rng.Next(2) == 0 ? "a" : "b");
                    MutableNode child = md.CreateElement("span");
                    child.SetAttribute("class", rng.Next(2) == 0 ? "s" : "box");
                    child.AppendChild(md.CreateTextNode("n" + step));
                    target.AppendChild(child);
                    break;
            }

            // Some steps only ask for the styles, so that several edits and calls come before the next whole flush.
            StyleFlushTests.MaybeFlushStyles(p, md, styles, Options(), $"seed {seed} styles at step {step} ({log}) {css}");
            if (step == 39 || styles.Next(3) > 0)
            {
                Same(p, md, $"seed {seed} step {step} ({log}) {css}");
            }
        }
    }
}
