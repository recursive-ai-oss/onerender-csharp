using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>user-select (CSS UI 4 §6.1): the cascade, getComputedStyle, and the used value a host reads.</summary>
public class UserSelectTests
{
    private static InteractivePage Page(string body, string css = "") => Ix.Page(body, 400, 300, css);

    private static string Computed(InteractivePage p, string id) => p.GetResolvedValue(Ix.Id(p, id), "user-select")!;

    private static UserSelectKind Used(InteractivePage p, string id) => p.Layout.GetUsedUserSelect(Ix.Id(p, id));

    [Theory]
    [InlineData("auto")]
    [InlineData("text")]
    [InlineData("none")]
    [InlineData("contain")]
    [InlineData("all")]
    public void EveryKeywordIsComputedAsWritten(string keyword)
    {
        InteractivePage p = Page("<div id=t></div>", "#t{user-select:" + keyword + "}");
        Assert.Equal(keyword, Computed(p, "t"));
    }

    [Fact]
    public void TheInitialValueIsAutoAndUppercaseKeywordsParse()
    {
        InteractivePage p = Page("<div id=a></div><div id=b style='user-select:NONE'></div>");
        Assert.Equal("auto", Computed(p, "a"));
        Assert.Equal("none", Computed(p, "b"));
    }

    [Fact]
    public void AnInvalidDeclarationIsDroppedAndTheEarlierOneStands()
    {
        InteractivePage p = Page("<div id=a></div><div id=b></div>", "#a{user-select:none;user-select:bogus}#b{user-select:none;user-select:text all}");
        Assert.Equal("none", Computed(p, "a"));
        Assert.Equal("none", Computed(p, "b"));
    }

    [Fact]
    public void TheCascadeOrdersAuthorInlineSpecificityAndImportant()
    {
        InteractivePage p = Page(
            "<div id=spec class=c></div><div id=later class=c></div><div id=inline class=c style='user-select:all'></div>" +
            "<div id=imp class=c style='user-select:all'></div><div id=ua></div>",
            ".c{user-select:none}#spec{user-select:text}.c{user-select:contain}#imp{user-select:none !important}");
        Assert.Equal("text", Computed(p, "spec"));
        Assert.Equal("contain", Computed(p, "later"));
        Assert.Equal("all", Computed(p, "inline"));
        Assert.Equal("none", Computed(p, "imp"));
        Assert.Equal("auto", Computed(p, "ua"));
    }

    [Fact]
    public void TheUserAgentSheetMakesASelectUnselectableAndAuthorsOverrideIt()
    {
        InteractivePage p = Page("<select id=s><option>o</option></select><select id=t><option>o</option></select>", "#t{user-select:text}");
        Assert.Equal("none", Computed(p, "s"));
        Assert.Equal("text", Computed(p, "t"));
    }

    [Fact]
    public void TheWebkitSpellingIsAnAliasAndTheLaterDeclarationWins()
    {
        InteractivePage p = Page(
            "<div id=a></div><div id=b></div><div id=c></div>",
            "#a{-webkit-user-select:none}#b{-webkit-user-select:none;user-select:text}#c{user-select:text;-webkit-user-select:none}");
        Assert.Equal("none", Computed(p, "a"));
        Assert.Equal("text", Computed(p, "b"));
        Assert.Equal("none", Computed(p, "c"));
        Assert.Equal("none", p.GetResolvedValue(Ix.Id(p, "a"), "-webkit-user-select"));
        Assert.Equal(UserSelectKind.None, Used(p, "a"));
    }

    [Fact]
    public void ThePropertyIsNotInheritedUnlessAskedTo()
    {
        InteractivePage p = Page(
            "<div id=outer><div id=kid></div></div><div id=o2><div id=k2></div></div>",
            "#outer{user-select:none}#o2{user-select:all}#k2{user-select:inherit}");
        Assert.Equal("auto", Computed(p, "kid"));
        Assert.Equal("all", Computed(p, "k2"));
    }

    [Fact]
    public void ComputedValuesCarryTheKeywordForAHost()
    {
        InteractivePage p = Page("<div id=a></div><div id=b></div>", "#b{user-select:contain}");
        StyledNode a = p.Page.Styled.FindBySource(Ix.Id(p, "a").Index);
        StyledNode b = p.Page.Styled.FindBySource(Ix.Id(p, "b").Index);
        Assert.Equal(UserSelectKind.Auto, a.Values.UserSelect);
        Assert.Equal(UserSelectKind.Contain, b.Values.UserSelect);
    }

    [Fact]
    public void GeneratedContentComputesAutoByDefaultAndTakesAnAuthorValue()
    {
        InteractivePage p = Page("<div id=a></div><div id=b></div>", "#a::before{content:'x'}#b::after{content:'y';user-select:all}");
        Assert.Equal("auto", p.GetResolvedValue(Ix.Id(p, "a"), "user-select", PseudoElementTarget.Before));
        Assert.Equal("all", p.GetResolvedValue(Ix.Id(p, "b"), "user-select", PseudoElementTarget.After));
    }

    [Fact]
    public void AutoUsesTheParentsAllOrNoneAndTextOtherwise()
    {
        InteractivePage p = Page(
            "<div id=plain><span id=plainkid>k</span></div>" +
            "<div id=none><div id=nonekid><span id=nonegrandkid>k</span></div><div id=nonetext style='user-select:text'><span id=textunder>k</span></div></div>" +
            "<div id=all><span id=allkid>k</span></div>" +
            "<div id=contain><span id=containkid>k</span></div>" +
            "<div id=text>t</div>",
            "#none{user-select:none}#all{user-select:all}#contain{user-select:contain}#text{user-select:text}");
        Assert.Equal(UserSelectKind.Text, Used(p, "plain"));
        Assert.Equal(UserSelectKind.Text, Used(p, "plainkid"));
        Assert.Equal(UserSelectKind.None, Used(p, "none"));
        Assert.Equal(UserSelectKind.None, Used(p, "nonekid"));
        Assert.Equal(UserSelectKind.None, Used(p, "nonegrandkid"));
        Assert.Equal(UserSelectKind.Text, Used(p, "nonetext"));
        Assert.Equal(UserSelectKind.Text, Used(p, "textunder"));
        Assert.Equal(UserSelectKind.All, Used(p, "all"));
        Assert.Equal(UserSelectKind.All, Used(p, "allkid"));
        // contain written on a non-editable element is used as written, and does not pass down.
        Assert.Equal(UserSelectKind.Contain, Used(p, "contain"));
        Assert.Equal(UserSelectKind.Text, Used(p, "containkid"));
        Assert.Equal(UserSelectKind.Text, Used(p, "text"));
    }

    [Fact]
    public void ATextNodeReadsItsParentElement()
    {
        InteractivePage p = Page("<div id=n style='user-select:none'>abc</div><div id=a style='user-select:all'>abc<b>x</b></div>");
        Assert.Equal(UserSelectKind.None, p.Layout.GetUsedUserSelect(Ix.Id(p, "n").FirstChild));
        Assert.Equal(UserSelectKind.All, p.Layout.GetUsedUserSelect(Ix.Id(p, "a").FirstChild));
    }

    [Fact]
    public void EditingHostsAndTextControlsUseContainWhenAuto()
    {
        InteractivePage p = Page(
            "<div id=ce contenteditable=true>e<span id=cekid>k</span></div><div id=plainonly contenteditable=plaintext-only></div>" +
            "<div id=off contenteditable=false></div><div id=bad contenteditable=maybe></div>" +
            "<input id=inp><input id=pw type=password><textarea id=ta></textarea><input id=ro readonly><input id=dis disabled><input id=cb type=checkbox>" +
            "<div id=noneouter style='user-select:none'><input id=noneinp style='user-select:auto'><div id=nonece contenteditable=true></div></div>" +
            "<div id=ceexplicit contenteditable=true style='user-select:text'></div>" +
            "<div id=cefalse contenteditable=true><div id=inner contenteditable=false><span id=innerkid></span></div></div>");
        Assert.Equal(UserSelectKind.Contain, Used(p, "ce"));
        // Only the editing host itself is contain; what is inside it follows the parent rule (CSS UI 4 §6.1, auto).
        Assert.Equal(UserSelectKind.Text, Used(p, "cekid"));
        Assert.Equal(UserSelectKind.Contain, Used(p, "plainonly"));
        Assert.Equal(UserSelectKind.Text, Used(p, "off"));
        Assert.Equal(UserSelectKind.Text, Used(p, "bad"));
        Assert.Equal(UserSelectKind.Contain, Used(p, "inp"));
        Assert.Equal(UserSelectKind.Contain, Used(p, "pw"));
        Assert.Equal(UserSelectKind.Contain, Used(p, "ta"));
        Assert.Equal(UserSelectKind.Text, Used(p, "ro"));
        Assert.Equal(UserSelectKind.Text, Used(p, "dis"));
        Assert.Equal(UserSelectKind.Text, Used(p, "cb"));
        Assert.Equal(UserSelectKind.Contain, Used(p, "noneinp"));
        Assert.Equal(UserSelectKind.Contain, Used(p, "nonece"));
        Assert.Equal(UserSelectKind.Text, Used(p, "ceexplicit"));
        Assert.Equal(UserSelectKind.Text, Used(p, "inner"));
        Assert.Equal(UserSelectKind.Text, Used(p, "innerkid"));
    }

    [Fact]
    public void GeneratedContentIsNoneWhenAutoAndAsWrittenOtherwise()
    {
        InteractivePage p = Page("<div id=a>x</div><div id=b>y</div>", "#a::before{content:'q'}#b::before{content:'r';user-select:all}");
        StyledNode Before(string id)
        {
            for (StyledNode c = p.Page.Styled.FindBySource(Ix.Id(p, id).Index).FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == StyledNodeKind.Before)
                {
                    return c;
                }
            }

            return default;
        }

        Assert.Equal(UserSelectKind.None, p.Layout.GetUsedUserSelect(Before("a")));
        Assert.Equal(UserSelectKind.All, p.Layout.GetUsedUserSelect(Before("b")));
    }

    [Fact]
    public void ANodeNoPageShowsGivesNone()
    {
        InteractivePage p = Page("<div id=a></div>");
        Assert.Equal(UserSelectKind.None, p.Layout.GetUsedUserSelect(default(Node)));
        Assert.Equal(UserSelectKind.None, p.Layout.GetUsedUserSelect(default(StyledNode)));
        Assert.Equal(UserSelectKind.None, p.Layout.GetUsedUserSelect(default(MutableNode)));
    }

    [Fact]
    public void ADeepTreeDoesNotRecurse()
    {
        var sb = new System.Text.StringBuilder("<div style='user-select:none'>");
        for (int i = 0; i < 3000; i++)
        {
            sb.Append("<span>");
        }

        sb.Append("<b id=deep>x</b>");
        InteractivePage p = Page(sb.ToString());
        Assert.Equal(UserSelectKind.None, Used(p, "deep"));
    }

    // ------------------------------------------------------------------ a document that changes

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

    private static (MutableDocument Doc, InteractivePage Page) Mutable(string body, string css)
    {
        MutableDocument md = MutableDocument.Parse(Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + body + "</body></html>");
        return (md, InteractivePage.Create(md, new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 }));
    }

    [Fact]
    public void ClassAndInlineStyleEditsOfAMutablePageShowInTheComputedAndUsedValues()
    {
        (MutableDocument md, InteractivePage p) = Mutable("<div id=box><span id=kid>k</span></div>", ".n{user-select:none}.a{user-select:all}");
        MutableNode box = Find(md, "box");
        MutableNode kid = Find(md, "kid");
        Assert.Equal(UserSelectKind.Text, p.Layout.GetUsedUserSelect(kid));
        box.SetAttribute("class", "n");
        Assert.Equal(UserSelectKind.None, p.Layout.GetUsedUserSelect(box));
        Assert.Equal(UserSelectKind.None, p.Layout.GetUsedUserSelect(kid));
        Assert.Equal("none", p.GetResolvedValue(p.Page.Document.GetElementById("box"), "user-select"));
        box.SetAttribute("class", "a");
        Assert.Equal(UserSelectKind.All, p.Layout.GetUsedUserSelect(kid));
        box.RemoveAttribute("class");
        Assert.Equal(UserSelectKind.Text, p.Layout.GetUsedUserSelect(kid));
        kid.SetAttribute("style", "user-select:contain");
        Assert.Equal(UserSelectKind.Contain, p.Layout.GetUsedUserSelect(kid));
        Assert.Equal("contain", p.GetResolvedValue(p.Page.Document.GetElementById("kid"), "user-select"));
        kid.SetAttribute("style", "-webkit-user-select:none");
        Assert.Equal(UserSelectKind.None, p.Layout.GetUsedUserSelect(kid));
        kid.RemoveAttribute("style");
        Assert.Equal("auto", p.GetResolvedValue(p.Page.Document.GetElementById("kid"), "user-select"));
    }

    [Fact]
    public void MovingAnElementUnderANewParentChangesItsUsedValue()
    {
        (MutableDocument md, InteractivePage p) = Mutable("<div id=n style='user-select:none'></div><div id=t></div><span id=kid>k</span>", string.Empty);
        MutableNode kid = Find(md, "kid");
        Assert.Equal(UserSelectKind.Text, p.Layout.GetUsedUserSelect(kid));
        Find(md, "n").AppendChild(kid);
        Assert.Equal(UserSelectKind.None, p.Layout.GetUsedUserSelect(kid));
        Find(md, "t").AppendChild(kid);
        Assert.Equal(UserSelectKind.Text, p.Layout.GetUsedUserSelect(kid));
    }

    [Fact]
    public void TogglingContenteditableChangesTheUsedValueAndDesignModeMakesTheRootTheHost()
    {
        (MutableDocument md, InteractivePage p) = Mutable("<div id=d>text</div>", string.Empty);
        MutableNode d = Find(md, "d");
        Assert.Equal(UserSelectKind.Text, p.Layout.GetUsedUserSelect(d));
        d.SetAttribute("contenteditable", "true");
        Assert.Equal(UserSelectKind.Contain, p.Layout.GetUsedUserSelect(d));
        d.SetAttribute("contenteditable", "false");
        Assert.Equal(UserSelectKind.Text, p.Layout.GetUsedUserSelect(d));
        d.RemoveAttribute("contenteditable");
        p.DesignMode = true;
        Assert.Equal(UserSelectKind.Contain, p.Layout.GetUsedUserSelect(md.DocumentElement));
        Assert.Equal(UserSelectKind.Text, p.Layout.GetUsedUserSelect(d));
        p.DesignMode = false;
        Assert.Equal(UserSelectKind.Text, p.Layout.GetUsedUserSelect(md.DocumentElement));
    }

    // ------------------------------------------------------------------ a styled tree without a document

    [Fact]
    public void ABuilderTreeResolvesTheSameWayAndCountsItsTextControlsAsEditable()
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", GameUiScene.Declaration("display:block;width:200px;user-select:none"));
        StyledNode kid = tree.AddElement(root, "div", GameUiScene.Declaration("display:block;height:10px"));
        StyledNode input = tree.AddElement(root, "input", GameUiScene.Declaration("display:block;height:10px"));
        StyledNode text = tree.AddElement(root, "div", GameUiScene.Declaration("display:block;height:10px;user-select:text"));
        tree.SetControl(input, OneRender.Forms.ControlKind.TextField, OneRender.Forms.ControlStates.None, 0);
        var page = new LivePage(tree, new LivePageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 220, ViewportHeight = 80 });
        page.Flush();
        var hits = new HitTester(page.Fragments, page.Scroll, 220, 80);
        hits.Rebuild();
        var q = new LayoutQueries(page, hits);
        Assert.Equal(UserSelectKind.None, q.GetUsedUserSelect(kid));
        Assert.Equal(UserSelectKind.Contain, q.GetUsedUserSelect(input));
        Assert.Equal(UserSelectKind.Text, q.GetUsedUserSelect(text));
        Assert.Equal("none", ComputedStyleSerializer.Get(root, "user-select"));
        Assert.Equal("auto", ComputedStyleSerializer.Get(kid, "user-select"));
    }
}
