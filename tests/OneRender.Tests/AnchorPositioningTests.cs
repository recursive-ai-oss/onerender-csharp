using OneRender.Layout;
using OneRender.Style;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Anchor Positioning 1: anchor(), anchor-size(), position-area, fallbacks and position-visibility.</summary>
public class AnchorPositioningTests
{
    private const string Anchor = "<div id=anc style='anchor-name:--a;position:absolute;left:100px;top:50px;width:60px;height:40px'></div>";

    [Fact]
    public void AnchorFunctionsPlaceTheBoxAgainstTheAnchorEdges()
    {
        PositioningTests.Lay l = PositioningTests.Run(Anchor + "<div id=t style='position:absolute;position-anchor:--a;left:anchor(right);bottom:anchor(top);width:20px;height:10px'></div>");
        Assert.Equal(new Rect(160, 40, 20, 10), l["t"]);
    }

    [Fact]
    public void ABoxOutsideTheColumnsMeasuresTheBoundingBoxOfAFragmentedAnchor()
    {
        // Anchor Positioning 1 §2: outside the fragmentation context the anchor is the bounding rectangle of its fragments, while a box inside
        // it sees the anchor unfragmented.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:relative'><div style='columns:2;column-gap:10px;column-fill:auto;width:170px;height:50px'>" +
            "<div style='height:30px'></div><div style='anchor-name:--a;height:40px'></div>" +
            "<div id=t style='position:absolute;left:anchor(--a left);top:anchor(--a top);width:anchor-size(--a width);height:anchor-size(--a height)'></div>" +
            "</div></div>");
        Assert.Equal(new Rect(0, 0, 170, 50), l["t"]);
    }

    [Fact]
    public void AnchorSizeSizesTheBoxFromTheAnchor()
    {
        PositioningTests.Lay l = PositioningTests.Run(Anchor + "<div id=t style='position:absolute;position-anchor:--a;left:0;top:0;width:anchor-size(width);height:calc(anchor-size(height) + 5px)'></div>");
        Assert.Equal(new Rect(0, 0, 60, 45), l["t"]);
    }

    [Fact]
    public void PositionAreaPlacesTheBoxInTheSelectedGridCell()
    {
        PositioningTests.Lay l = PositioningTests.Run(Anchor + "<div id=t style='position:absolute;position-anchor:--a;position-area:top right;width:20px;height:10px'></div>");
        Assert.Equal(160, l["t"].X);
        Assert.Equal(40, l["t"].Y);
    }

    [Fact]
    public void FallbackIsUsedWhenTheFirstOptionOverflows()
    {
        PositioningTests.Lay l = PositioningTests.Run(Anchor + "<div id=t style='position:absolute;position-anchor:--a;position-area:left;position-try-fallbacks:flip-inline;width:150px;height:10px'></div>");
        Assert.Equal(160, l["t"].X);
    }

    [Theory]
    [InlineData(150)]
    [InlineData(20)]
    public void AFlexBoxInsideABoxWithFallbacksKeepsItsContent(int width)
    {
        PositioningTests.Lay l = PositioningTests.Run(Anchor + "<div style='position:absolute;position-anchor:--a;position-area:left;position-try-fallbacks:flip-inline;width:" + width +
            "px;height:10px'><div style='display:flex'><div id=c style='width:15px;height:5px'></div></div></div>");
        Assert.Equal(15, l["c"].Width);
    }

    [Fact]
    public void PositionVisibilityHidesAnOverflowingBox()
    {
        PositioningTests.Lay l = PositioningTests.Run("<div id=t style='position:absolute;position-visibility:no-overflow;left:0;top:0;width:900px;height:10px'></div>");
        Assert.True((l.Frag("t").Traits & FragmentTraits.Hidden) != 0);
    }

    // A box whose writing mode crosses the containing block's, centered on its anchor with one inset given: its lines fit what the
    // inset leaves (CSS Anchor Positioning 1 §4.2, CSS Position 3 §5.3).
    [Theory]
    [InlineData("horizontal-tb", "vertical-rl", "align-self:anchor-center;right:anchor(left);width:20px;top:20px", 20, 80)]
    [InlineData("vertical-rl", "horizontal-tb", "justify-self:anchor-center;top:anchor(bottom);height:20px;left:20px", 80, 20)]
    public void AnOrthogonalAnchorCenteredBoxFitsBetweenItsInsets(string containing, string own, string style, double width, double height)
    {
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:relative;width:100px;height:100px;writing-mode:" + containing + "'>" +
            "<div style='anchor-name:--a;position:absolute;left:40px;top:40px;width:50px;height:50px'></div>" +
            "<div id=t style='position:absolute;position-anchor:--a;writing-mode:" + own + ";" + style + "'>aaaa aaaa aaaa aaaa aaaa aaaa aaaa aaaa</div></div>");
        Rect box = l["t"];
        Assert.Equal(containing == "horizontal-tb" ? height : width, containing == "horizontal-tb" ? box.Height : box.Width);
    }

    [Fact]
    public void APopoverIsAnchoredToItsInvoker()
    {
        PositioningTests.Lay l = PositioningTests.Run(
            "<button id=inv popovertarget=pop style='position:absolute;left:100px;top:50px;width:60px;height:40px;margin:0;padding:0;border:0'></button>" +
            "<div id=pop popover style='position:absolute;inset:auto;margin:0;padding:0;border:0;width:20px;height:10px;position-area:bottom right'></div>",
            "[popover]{display:block !important}");
        Assert.Equal(160, l["pop"].X);
        Assert.Equal(90, l["pop"].Y);
    }

    [Fact]
    public void AnchorPropertiesReadBackAsComputedText()
    {
        PositioningTests.Lay l = PositioningTests.Run("<div id=t style='anchor-name:--a, --b;position-area:top span-all;position-try-fallbacks:flip-block, --x;position-visibility:no-overflow'></div>");
        ComputedValues v = l.P.Boxes.PrincipalBox(l.P.Styled.FindBySource(l.P.Document.GetElementById("t").Index)).Values;
        Assert.Equal("--a, --b", ComputedValueText.Get(PropertyId.AnchorName, in v));
        Assert.Equal("flip-block, --x", ComputedValueText.Get(PropertyId.PositionTryFallbacks, in v));
        Assert.Equal("no-overflow", ComputedValueText.Get(PropertyId.PositionVisibility, in v));
        Assert.Equal("top", ComputedValueText.Get(PropertyId.PositionArea, in v));
    }

    [Theory]
    [InlineData("bottom left", "left bottom")]
    [InlineData("span-all x-end", "x-end")]
    [InlineData("span-right span-all", "span-right")]
    [InlineData("inline-end block-start", "start end")]
    [InlineData("self-block-end self-inline-end", "self-end")]
    [InlineData("block-start span-all", "block-start")]
    [InlineData("center inline-start", "center start")]
    [InlineData("block-end center", "end center")]
    [InlineData("start span-all", "block-start")]
    [InlineData("span-all self-end", "self-inline-end")]
    [InlineData("start start", "start")]
    [InlineData("end start", "end start")]
    [InlineData("center top", "center top")]
    [InlineData("left center", "left center")]
    [InlineData("center span-all", "center span-all")]
    [InlineData("span-all span-all", "span-all")]
    public void APositionAreaReadsBackInItsShortestForm(string written, string computed)
    {
        PositioningTests.Lay l = PositioningTests.Run("<div id=t style='position:absolute;position-area:" + written + "'></div>");
        ComputedValues v = l.P.Boxes.PrincipalBox(l.P.Styled.FindBySource(l.P.Document.GetElementById("t").Index)).Values;
        Assert.Equal(computed, ComputedValueText.Get(PropertyId.PositionArea, in v));
    }

    [Fact]
    public void ATransformedAnchorIsMeasuredByItsTransformedBoundingBox()
    {
        // Anchor Positioning 1 §2.2: the anchor is the bounding box of its transformed border box, in the positioned box's containing block.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='padding-left:200px;padding-top:100px'>" +
            "<div style='width:50px;height:25px;transform:translate(-200px,-100px) scale(2);transform-origin:0 0;anchor-name:--a'></div>" +
            "<div id=t style='position:absolute;position-anchor:--a;position-area:bottom center;width:anchor-size(width);height:10px'></div></div>");
        Assert.Equal(new Rect(0, 50, 100, 10), l["t"]);
    }

    [Fact]
    public void AnAnchorInsideANestedPositionedBoxIsFoundWhateverTheQueueOrder()
    {
        // Anchor Positioning 1 §2.3: the anchor is laid out before the box that uses it, so a positioned box holding it is placed first.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:fixed;left:30px;top:20px'><div style='position:fixed;left:40px;top:25px'>" +
            "<div style='anchor-name:--a;width:100px;height:70px'></div></div></div>" +
            "<div id=t style='position:fixed;position-anchor:--a;left:0;top:0;width:anchor-size(width);height:anchor-size(height)'></div>");
        Assert.Equal(new Rect(0, 0, 100, 70), l["t"]);
    }

    [Fact]
    public void ABoxTooWideForItsAreaShiftsToStayInsideTheContainingBlock()
    {
        // Box Alignment 3 §4.4.1.2: it covers the inset-modified containing block and stays within the original containing block.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:relative;width:200px;height:100px'>" +
            "<div style='anchor-name:--a;position:absolute;left:150px;top:0;width:40px;height:20px'></div>" +
            "<div id=t style='position:absolute;position-anchor:--a;position-area:bottom right;width:100px;height:10px'></div></div>");
        Assert.Equal(100, l["t"].X);
    }

    [Fact]
    public void SafeNormalIsAValidSelfAlignment()
    {
        PositioningTests.Lay l = PositioningTests.Run("<div id=t style='place-self:safe normal'></div>");
        ComputedValues v = l.P.Boxes.PrincipalBox(l.P.Styled.FindBySource(l.P.Document.GetElementById("t").Index)).Values;
        Assert.Equal(AlignOverflowKind.Safe, v.AlignSelfOverflow);
    }

    [Fact]
    public void RelayoutOfAnchoredBoxesAllocatesNothingAndRepeatsTheResult()
    {
        // Anchors under a transform, a position area and anchor-size(), none with fallbacks, as a steady-state frame of an anchored page.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:relative;width:300px;height:200px'><div style='transform:scale(2);transform-origin:0 0;width:30px;height:20px'>" +
            "<div style='anchor-name:--a;width:30px;height:20px'></div></div>" +
            "<div style='position:absolute;position-anchor:--a;position-area:bottom right;width:anchor-size(width);height:10px'></div>" +
            "<div style='position:absolute;position-anchor:--a;position-area:top;place-self:anchor-center;width:20px;height:10px'></div></div>");
        var input = new LayoutInput(800, 600, OneRender.Image.FontProviders.ForCurrentThread());
        string dump = l.F.Dump();
        TestSupport.Allocation.AssertZero(() => l.Engine.Layout(l.P.Boxes, input, l.F), "relayout of anchored boxes");
        Assert.Equal(dump, l.F.Dump());
    }

    [Fact]
    public void APositionAreaInAVerticalContainerNamesPageSides()
    {
        // Anchor Positioning 1 §3.1: `top left` are the page's sides, whatever way the containing block flows. The box is aligned toward the
        // anchor, so it ends at the anchor's left and top edges.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:relative;writing-mode:vertical-rl;width:300px;height:300px'>" +
            "<div style='anchor-name:--a;position:absolute;left:100px;top:50px;width:60px;height:40px'></div>" +
            "<div id=t style='position:absolute;position-anchor:--a;position-area:top left;width:20px;height:10px'></div></div>");
        Assert.Equal(new Rect(80, 40, 20, 10), l["t"]);
    }

    [Fact]
    public void LogicalPositionAreaKeywordsFollowTheContainingBlocksFlow()
    {
        // In vertical-rl the block axis runs from the right edge to the left, so `block-start` is the right-hand side and `inline-end` the bottom.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:relative;writing-mode:vertical-rl;width:300px;height:300px'>" +
            "<div style='anchor-name:--a;position:absolute;left:100px;top:50px;width:60px;height:40px'></div>" +
            "<div id=t style='position:absolute;position-anchor:--a;position-area:block-start inline-end;width:20px;height:10px'></div></div>");
        Assert.Equal(160, l["t"].X);
        Assert.Equal(90, l["t"].Y);
    }

    [Fact]
    public void MatchParentFollowsTheParentOnlyWhenPositionAnchorAppliesToIt()
    {
        const string Anchor = "<div style='anchor-name:--a;position:absolute;left:100px;top:50px;width:60px;height:40px'></div>";
        const string Probe = "<div id=t style='position:fixed;position-anchor:match-parent;position-area:bottom right;width:20px;height:10px'></div>";
        PositioningTests.Lay applies = PositioningTests.Run(Anchor + "<div style='position:fixed;inset:0;position-anchor:--a'>" + Probe + "</div>");
        Assert.Equal(new Rect(160, 90, 20, 10), applies["t"]);

        // A relatively positioned parent is not a box position-anchor applies to, so there is no anchor to match.
        PositioningTests.Lay none = PositioningTests.Run(Anchor + "<div style='position:relative;position-anchor:--a'>" + Probe + "</div>");
        Assert.NotEqual(160, none["t"].X);
    }

    [Fact]
    public void AnInlineAnchorSplitByABlockCoversTheBlocksAndTheContainerWidth()
    {
        // The pieces of the inline box and the anonymous block holding the block between them make one anchor box, as wide as the container.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:relative;width:200px'>aa <span style='anchor-name:--a'>x<div style='width:50px;height:30px'>b</div>y</span>" +
            "<div id=t style='position:absolute;position-anchor:--a;position-area:bottom center;width:10px;height:10px'></div></div>");
        Assert.Equal(95, l["t"].X);
    }

    [Fact]
    public void ABoxInsideAnInlineContainingBlockFindsAnAnchorInsideTheInline()
    {
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='width:100px'><span style='position:relative'><div><div style='anchor-name:--a;width:50px;height:20px'></div></div>" +
            "<div id=t style='position:absolute;position-anchor:--a;left:anchor(right);top:anchor(top);width:10px;height:10px'></div></span></div>");
        Assert.Equal(new Rect(50, 0, 10, 10), l["t"]);
    }

    [Fact]
    public void ADeclaredUnsetInATryRuleRemovesTheBoxsOwnInset()
    {
        // `left: unset` in the rule drops the inset that pushed the box out of its area; the box then fits and is aligned toward the anchor.
        HtmlPage page = HtmlPage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0}" +
            "@position-try --noinset{left:unset}" +
            "#c{position:relative;width:100px;height:100px}" +
            "#a{position:absolute;anchor-name:--a;left:50px;top:25px;width:25px;height:25px}" +
            "#t{position:absolute;position-anchor:--a;position-area:top left;left:100px;position-try-fallbacks:--noinset;width:15px;height:15px}" +
            "</style></head><body><div id=c><div id=a></div><div id=t></div></div></body></html>",
            new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300 });
        Assert.True(page.Fragments.TryGetBorderBox(page.Document.GetElementById("t"), out Rect r));
        Assert.Equal(new Rect(35, 10, 15, 15), r);
    }

    [Fact]
    public void ATryRuleCanChangeMinHeightOfAnAutoHeightBox()
    {
        // The box is laid out from the style of the option that is used, so a smaller min-height lets it fit the room above the anchor.
        HtmlPage page = HtmlPage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0}" +
            "@position-try --small{min-height:50px}" +
            "#c{position:relative;width:100px;height:100px}" +
            "#a{position:absolute;anchor-name:--a;left:0;top:60px;width:100px;height:20px}" +
            "#t{position:absolute;position-anchor:--a;position-area:top;width:100px;min-height:150px;position-try-fallbacks:--small}" +
            "</style></head><body><div id=c><div id=a></div><div id=t></div></div></body></html>",
            new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300 });
        Assert.True(page.Fragments.TryGetBorderBox(page.Document.GetElementById("t"), out Rect r));
        Assert.Equal(50, r.Height);
    }

    [Fact]
    public void SelfAlignmentOtherThanStretchMakesAnAutoSizeFitTheContent()
    {
        // Position 3 §5.3: with both insets given, `normal` stretches the box and `center` fits it and centres it in the room between them.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:relative;width:100px;height:100px'>" +
            "<div id=s style='position:absolute;inset:0;border:5px solid'></div>" +
            "<div id=c style='position:absolute;inset:0;border:5px solid;place-self:center'></div></div>");
        Assert.Equal(new Rect(0, 0, 100, 100), l["s"]);
        Assert.Equal(new Rect(45, 45, 10, 10), l["c"]);
    }

    [Fact]
    public void OverflowPastTheStartEdgeOfARightToLeftRootIsNotScrollable()
    {
        PositioningTests.Lay l = PositioningTests.Run("<div style='position:absolute;left:700px;width:300px;height:10px'></div>", "body{direction:rtl}");
        Assert.True(l.F.OverflowOf(0).Right <= 800);
    }

    [Fact]
    public void ADescendantThatInheritsASizeSeesTheFallbackOptionsValue()
    {
        // Cascade 5 §7.3: `height: inherit` takes the parent's value, which under a fallback option is the option's.
        HtmlPage page = HtmlPage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0}" +
            "#container{position:relative}#anchor{anchor-name:--a1;width:0;height:100px}" +
            "#anchored{position-area:left center;position:absolute;position-anchor:--a1;position-try-fallbacks:--f1;width:100px}" +
            "#child{height:inherit}@position-try --f1{position-area:right center;height:100px}" +
            "</style></head><body><div id=container><div id=anchor></div><div id=anchored><div id=child></div></div></div></body></html>",
            new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300 });
        Assert.True(page.Fragments.TryGetBorderBox(page.Document.GetElementById("child"), out Rect r));
        Assert.Equal(100, r.Height);
    }

    private static Rect BorderBoxOfElement(HtmlPage page, string id)
    {
        Assert.True(page.Fragments.TryGetBorderBox(page.Document.GetElementById(id), out Rect r));
        return r;
    }

    [Fact]
    public void AnAnchorNameInAShadowTreeIsNotVisibleOutsideIt()
    {
        // CSS Scoping 1 §3.1: a reference does not see names of a tree below it, so the fallback length is used.
        HtmlPage page = HtmlPage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0}#t{position:absolute;left:anchor(--n right, 37px);top:0;width:10px;height:10px}</style></head><body>" +
            "<div style='margin-left:50px'><template shadowrootmode=open><style>div{anchor-name:--n;width:100px;height:20px}</style><div></div></template></div>" +
            "<div id=t></div></body></html>",
            new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300 });
        Assert.Equal(37, BorderBoxOfElement(page, "t").X);
    }

    [Fact]
    public void AnchorScopeAndPartNamesAreScopedToTheTreeThatDeclaresThem()
    {
        // The document's ::part rule scopes the document's names only, so the box inside the shadow tree still finds the tree's own anchor.
        HtmlPage page = HtmlPage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0}#h::part(s){anchor-scope:all}#h::part(named){anchor-name:--p}" +
            "#t{position:absolute;left:anchor(--p right,37px);top:100px;width:10px;height:10px}</style></head><body><div id=h>" +
            "<template shadowrootmode=open><style>.a{anchor-name:--n;width:100px;height:20px}.q{position:absolute;top:anchor(--n bottom,1px);height:5px;width:5px}" +
            "</style><div class=a></div><div part=s><div class=q id=q></div></div><div part=named style='width:60px;height:10px'></div></template></div>" +
            "<div id=t></div></body></html>",
            new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300 });
        Assert.Equal(60, BorderBoxOfElement(page, "t").X);
        var q = page.Document.GetElementById("h").ShadowRoot.FirstChild;
        while (!q.IsElement || q.GetAttribute("part") != "s")
        {
            q = q.NextSibling;
        }

        Assert.True(page.Fragments.TryGetBorderBox(q.FirstChild, out Rect r));
        Assert.Equal(20, r.Y);
    }

    [Fact]
    public void AnAnchorNameFromAHigherTreeIsVisibleInAShadowTree()
    {
        HtmlPage page = HtmlPage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0}#h{anchor-name:--n;width:100px;height:20px;margin-left:50px}</style></head><body>" +
            "<div id=h><template shadowrootmode=open><style>div{position:absolute;left:anchor(--n right, 37px);top:0;width:10px;height:10px}</style><div></div></template></div>" +
            "</body></html>",
            new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300 });
        Assert.True(page.Fragments.TryGetBorderBox(page.Document.GetElementById("h"), out Rect host));
        Assert.Equal(150, host.Right);
        RenderedLeft(page, 150);
    }

    [Fact]
    public void TwoShadowTreesWithTheSameStyleSheetKeepTheirAnchorNamesApart()
    {
        const string Tree = "<template shadowrootmode=open><style>div{width:100px;height:100px}#a{anchor-name:--a}" +
            "#t{position:fixed;left:anchor(--a left);top:anchor(--a bottom)}</style><div id=a></div><div id=t></div></template>";
        HtmlPage page = HtmlPage.Create(
            "<!DOCTYPE html><style>body{margin:0}.h{width:100px;height:100px}#two{margin-left:200px}</style><div class=h id=one>" + Tree + "</div><div class=h id=two>" + Tree + "</div>",
            new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        foreach ((string host, double x, double y) in new[] { ("one", 0.0, 100.0), ("two", 200.0, 200.0) })
        {
            var t = page.Document.GetElementById(host).ShadowRoot.FirstChild;
            while (!t.IsElement || t.GetAttribute("id") != "t")
            {
                t = t.NextSibling;
            }

            Assert.True(page.Fragments.TryGetBorderBox(t, out Rect r));
            Assert.Equal((x, y), (r.X, r.Y));
        }
    }

    private static void RenderedLeft(HtmlPage page, double left)
    {
        // The shadow tree's only box that is positioned is the one anchored to the host; find it among the fragments.
        bool found = false;
        for (int i = 0; i < page.Fragments.Count; i++)
        {
            Fragment f = new(page.Fragments, i);
            if (f.BorderBox.Width == 10 && f.BorderBox.Height == 10)
            {
                Assert.Equal(left, page.Fragments.AbsoluteBorderBox(f).X);
                found = true;
            }
        }

        Assert.True(found);
    }

    private const string ScrollerCss =
        ".scroller{overflow:hidden;position:relative;width:80px;height:80px;margin:10px;border:solid 3px;padding:10px}" +
        ".filler{background:orange;min-width:180px;min-height:180px}.translate{translate:50px}.relative{position:relative;left:20px;top:40px}" +
        ".anchor{anchor-name:--a;width:50px;height:50px;position:relative;left:60px;top:60px}" +
        ".target{position:absolute;position-anchor:--a;place-self:stretch}";

    // Checks the target's offset from the scroller's padding edge and its size.
    private static void CheckTarget(string scrollerStyle, string fillerClass, string targetStyle, double x, double y, double w, double h)
    {
        HtmlPage page = HtmlPage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0}" + ScrollerCss + "</style></head><body>" +
            "<div id=s class=scroller style='" + scrollerStyle + "'><div class='filler " + fillerClass + "'><div class=anchor></div></div>" +
            "<div id=t class=target style='" + targetStyle + "'></div></div></body></html>",
            new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400 });
        Rect s = BorderBoxOfElement(page, "s"), t = BorderBoxOfElement(page, "t");
        Assert.Equal(new Rect(x, y, w, h), new Rect(t.X - s.X - 3, t.Y - s.Y - 3, t.Width, t.Height));
    }

    [Theory]
    [InlineData("", "", 0, 0)]
    [InlineData("", "relative", 0, 0)]
    [InlineData("", "translate", 0, 0)]
    [InlineData("display:flex", "", 0, 0)]
    [InlineData("display:flex", "relative", 0, 0)]
    [InlineData("display:flex", "translate", 0, 0)]
    [InlineData("display:grid", "", 0, 0)]
    [InlineData("display:grid", "relative", 0, 0)]
    [InlineData("display:grid", "translate", 0, 0)]
    [InlineData("display:flex;flex-direction:column-reverse", "", 0, -100)]
    [InlineData("display:flex;flex-direction:row-reverse", "", -100, 0)]
    [InlineData("direction:rtl", "", -100, 0)]
    public void ThePaddingEdgeOfAScrollableContainingBlockIsItsScrollableOverflow(string scrollerStyle, string fillerClass, double x, double y)
    {
        // Anchor Positioning 1 §3.1.1 / Position 3 §3: an anchored box in a scroll container's containing block is sized against the
        // scrollable overflow rectangle, whatever shifted the content.
        CheckTarget(scrollerStyle, fillerClass, "inset:0", x, y, 200, 200);
    }

    [Theory]
    [InlineData("position-area:top", 0, 0, 200, 70)]
    [InlineData("position-area:right", 120, 0, 80, 200)]
    [InlineData("position-area:bottom", 0, 120, 200, 80)]
    [InlineData("position-area:left", 0, 0, 70, 200)]
    public void APositionAreaInAScrollableContainingBlockSpansTheScrollableOverflow(string target, double x, double y, double w, double h)
    {
        CheckTarget("", "", target, x, y, w, h);
    }
}
