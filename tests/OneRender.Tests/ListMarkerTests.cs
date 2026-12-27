using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Tree;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>List item numbering and markers as text: reversed lists, value attributes, counter properties, quotes and the marker's own white space.</summary>
public class ListMarkerTests
{
    private static string Texts(string body, string style = "", bool animated = false)
    {
        var list = new DisplayList();
        if (animated)
        {
            // A page rendered once, as a reftest does: the animations are at their time-0 state.
            HtmlPage.Create(Ix.Head.Replace("</style>", style + "</style>", StringComparison.Ordinal) + body + "</body></html>",
                new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 }).Paint(list);
        }
        else
        {
            Ix.Page(body, 400, 300, style).Page.Paint(list);
        }

        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.GlyphRun)
            {
                if (sb.Length > 0)
                {
                    sb.Append('|');
                }

                sb.Append(list[i].GlyphRun.Text);
            }
        }

        return sb.ToString();
    }

    [Theory]
    [InlineData(20, 6, 13)]
    [InlineData(32, 10, 16)]
    [InlineData(64, 19, 26)]
    public void ADiscSitsWhereTheMeasuredBrowserPutsIt(int fontSize, int diameter, int gapToItem)
    {
        // A disc is a third of the ascent wide and ends floor(ascent / 3 + 7) px before its item.
        InteractivePage p = Ix.Page("<ul style='margin:0;padding:0 0 0 100px;font:" + fontSize + "px/" + (2 * fontSize) + "px Liberation Sans'><li style='height:" + (2 * fontSize) + "px'></li></ul>", 300, 200, "body{margin:0}");
        var list = new DisplayList();
        p.Page.Paint(list);
        bool found = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.FillRoundedRect)
            {
                RectF r = list[i].Rect;
                Assert.Equal(diameter, r.Width, 0.01);
                Assert.Equal(100 - gapToItem, r.Right, 0.01);
                found = true;
            }
        }

        Assert.True(found);
    }

    private static RectF DiscOf(string body)
    {
        InteractivePage p = Ix.Page(body, 300, 200, "body{margin:0}");
        var list = new DisplayList();
        p.Page.Paint(list);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.FillRoundedRect)
            {
                return list[i].Rect;
            }
        }

        Assert.Fail("no disc was painted");
        return default;
    }

    [Fact]
    public void AnOutsideDiscAt120PxSitsWhereTheMeasuredBrowserPutsIt()
    {
        // Measured in Liberation Sans at 120 px: the line is 109 + 25 + 4 px with half the gap above, so the baseline is at 111; the disc is 36 px
        // wide, 43 px before the item, and its top 54 px above the baseline. An outside marker's own box is taller (1.2 em), so the baseline
        // cannot come from it.
        RectF r = DiscOf("<ul style='margin:0;padding:0 0 0 120px;list-style:none;font:120px Liberation Sans'><li style='list-style:disc outside'></li></ul>");
        Assert.Equal(36, r.Width, 0.01);
        Assert.Equal(36, r.Height, 0.01);
        Assert.Equal(120 - 43, r.Right, 0.01);
        Assert.Equal(57, r.Y, 0.01);
    }

    [Fact]
    public void AnInsideDiscBesideMonospaceTextAt120PxSitsWhereTheMeasuredBrowserPutsIt()
    {
        // Liberation Mono at 120 px: ascent 100, no line gap, baseline at 100; a 33 px disc whose top is 51 px down.
        RectF r = DiscOf("<ul style='margin:0;padding:0;list-style:none;font:120px Liberation Mono'><li style='list-style:disc inside'>x</li></ul>");
        Assert.Equal(33, r.Width, 0.01);
        Assert.Equal(0, r.X, 0.01);
        Assert.Equal(51, r.Y, 0.01);
    }

    [Fact]
    public void AReversedListCountsDownFromItsItemCount()
    {
        Assert.Equal("3. |a|2. |b|1. |c", Texts("<ol reversed><li>a<li>b<li>c</ol>"));
    }

    [Fact]
    public void AReversedListWithStartCountsDownFromIt()
    {
        Assert.Equal("5. |a|4. |b", Texts("<ol reversed start=5><li>a<li>b</ol>"));
    }

    [Fact]
    public void AValueAttributeSetsTheNumberAndTheItemsAfterItContinue()
    {
        Assert.Equal("4. |a|5. |b|9. |c|10. |d", Texts("<ol><li value=4>a<li>b<li value=9>c<li>d</ol>"));
        Assert.Equal("7. |a|6. |b|5. |c", Texts("<ol reversed><li>a<li value=6>b<li>c</ol>"));
    }

    [Fact]
    public void StyleContainmentScopesTheListItemCounterOfItsSubtree()
    {
        // CSS Containment 2 section 4.5: items inside a contained subtree count on their own and do not move the outer list.
        Assert.Equal("4. |A|3. |B|1. |X|2. |Y|2. |C|1. |D",
            Texts("<ol reversed><li>A</li><li>B</li><div style='contain:style'><li>X</li><li>Y</li></div><li>C</li><li>D</li></ol>"));
    }

    [Theory]
    [InlineData(10, "simp-chinese-formal", "壹拾")]
    [InlineData(101, "simp-chinese-formal", "壹佰零壹")]
    [InlineData(10, "simp-chinese-informal", "十")]
    [InlineData(1000, "trad-chinese-informal", "一千")]
    [InlineData(0, "simp-chinese-informal", "零")]
    public void ChineseLonghandHasNoLeadingZeroDigit(int n, string style, string expected)
    {
        var sb = new System.Text.StringBuilder();
        OneRender.Tree.CounterStyles.Append(sb, n, style);
        Assert.Equal(expected, sb.ToString());
    }

    [Fact]
    public void AContentImageTheHostCannotSizeGeneratesNothing()
    {
        string with = Texts("<p>x</p>", "p::before{content:url(missing.png)}");
        Assert.Equal(Texts("<p>x</p>"), with);
    }

    [Fact]
    public void AContentListMixesStringsAndImagesInOrder()
    {
        string t = Texts("<p>x</p>", "p::before{content:'a' url(i.png) 'b'}");
        Assert.Equal("a|b|x", t);
    }

    [Fact]
    public void ACloseQuoteAtDepthZeroDrawsNothing()
    {
        Assert.Equal("x", Texts("<p>x</p>", "p::after{content:close-quote}"));
    }

    [Fact]
    public void QuotesInsideAStyleContainedElementDoNotChangeTheDepthOutside()
    {
        Assert.Equal("A|Z|Z", Texts("<div><span></span></div>",
            "div{quotes:'A' 'Z' '1' '9'} div::before{content:open-quote} div::after,span::after{content:close-quote} span{contain:style}"));
    }

    [Fact]
    public void ACounterMadeByAStyleContainedElementItselfIsOutsideItsSubtree()
    {
        // CSS Containment 2 section 4.5: the descendants make counters of their own instead of changing the one the element made.
        Assert.Equal("1|2", Texts("<div><span></span><span></span></div>",
            "div{contain:style;counter-increment:c 123} span{counter-increment:c} span::before{content:counter(c)}"));
    }

    [Fact]
    public void NestedStyleContainedElementsKeepCountingTheirSiblings()
    {
        Assert.Equal("1|2|2", Texts("<div id=a><div id=b></div><div id=c></div></div><div id=d></div>",
            "div{contain:style;counter-increment:c} div::before{content:counter(c)} #a::before{content:none} #a{counter-increment:c} #d::before{content:counter(c)}"));
    }

    [Fact]
    public void StyleContainedListItemsNestedLikeTheSpecExample()
    {
        Assert.Equal("[1] |A1|[1] |B1|[2] |B2|[2] |A2|[3] |A3", Texts("<div class=l>A1<div class=l>B1</div><div class=l>B2</div></div><div class=l>A2</div><div class=l>A3</div>",
            ".l{contain:style;counter-increment:n} .l::before{content:'[' counter(n, decimal) '] '}"));
    }

    [Fact]
    public void AnAnimatedListStyleTypeNamesAnAuthorCounterStyle()
    {
        // The animated value is a counter style the document defines itself; the marker follows it.
        string style = "@counter-style lower-roman{system:cyclic;symbols:'X'} @counter-style upper-roman{system:cyclic;symbols:'O'} " +
            "@keyframes k{from{list-style-type:lower-roman}to{list-style-type:upper-roman}} #a{animation:k 2s -0.9s linear paused} #b{animation:k 2s -1s linear paused}";
        Assert.Equal("X. |a|O. |b", Texts("<ul id=a><li>a</ul><ul id=b><li>b</ul>", style, true));
    }

    [Fact]
    public void AnAnimatedListStyleTypeChangesTheMarker()
    {
        string style = "@keyframes k{from{list-style-type:lower-roman}to{list-style-type:upper-roman}} #a{animation:k 2s -0.9s linear paused} #b{animation:k 2s -1s linear paused}";
        Assert.Equal("i. |a|I. |b", Texts("<ul id=a><li>a</ul><ul id=b><li>b</ul>", style, true));
    }

    [Fact]
    public void AnAnimatedListStyleTypeInAWholeDocument()
    {
        string html = "<!DOCTYPE html>\n<title>t</title>\n<style>\n/* Overrides */\n@counter-style lower-roman {\n  system: cyclic;\n  symbols: 'X';\n}\n@counter-style upper-roman {\n  system: cyclic;\n  symbols: 'O';\n}\n" +
            "@keyframes list-style-type-anim {\n  from { list-style-type: lower-roman; }\n  to { list-style-type: upper-roman; }\n}\n#target1 {\n  animation: list-style-type-anim 2s -0.9s linear paused;\n}\n#target2 {\n  animation: list-style-type-anim 2s -1s linear paused;\n}\n</style>\n" +
            "<ul id=\"target1\">\n  <li>List marker should be X\n</ul>\n\n<ul id=\"target2\">\n  <li>List marker should be O\n</ul>\n";
        var list = new DisplayList();
        HtmlPage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 }).Paint(list);
        var sb = new System.Text.StringBuilder();
        var ys = new List<float>();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.GlyphRun)
            {
                sb.Append(list[i].GlyphRun.Text).Append('|');
                ys.Add(list[i].GlyphRun.OriginY);
            }
        }

        Assert.StartsWith("X. |List marker should be X", sb.ToString().Replace("\n", string.Empty));
        // The marker sits on the baseline of the item's first line.
        Assert.Equal(ys[1], ys[0]);
    }

    [Fact]
    public void AnItemThatResetsTheListItemCounterCountsItself()
    {
        Assert.Equal("2|1", Texts("<div style='counter-reset: reversed(list-item)'><span style='display:list-item;counter-reset:reversed(list-item)'></span><span style='display:list-item'></span></div>",
            "span::before{content:counter(list-item)}"));
    }

    [Fact]
    public void AResetOverAnInheritedCounterIsScopedToItsElementAndDescendants()
    {
        // CSS Lists 3 section 4.4: the counter made beside the ancestor's is not inherited by the following siblings.
        Assert.Equal("1|2|99|3", Texts("<div id=t><span></span><span></span><span style='counter-reset:c 98'></span><span></span></div>",
            "#t{counter-reset:c} #t span{counter-increment:c} span::before{content:counter(c)}"));
    }

    [Fact]
    public void ACounterIncrementOnAnotherElementMovesTheListItemCounter()
    {
        Assert.Equal("4. |Four", Texts("<ol start=2><div style='counter-increment: list-item 2'></div><li>Four</ol>"));
    }

    [Fact]
    public void ACollapsibleSpaceAfterAnOutsideMarkerIsStillAtTheLineStart()
    {
        // The marker sits apart from the line, so the item's leading space must not be kept after it.
        Assert.Equal("1. |One.", Texts("<ol><li> One.</li></ol>"));
    }

    [Fact]
    public void AMalformedCounterCallGeneratesNothing()
    {
        // CSS Lists 3 section 8.1: none is not a counter style name, so counter(c, none) is invalid and the box has no content.
        Assert.Equal("", Texts("<div id=t><span></span><span></span></div>",
            "#t{counter-reset:c} #t span{counter-increment:c} span::before{content:counter(c,none) 'z'}"));
        Assert.Equal("1z|2z", Texts("<div id=t><span></span><span></span></div>",
            "#t{counter-reset:c} #t span{counter-increment:c} span::before{content:counter(c,decimal) 'z'}"));
    }

    [Fact]
    public void ListStyleTypeStringsAndTheMarkerPseudoElementAreText()
    {
        Assert.Equal("[x] |a", Texts("<ul><li style='list-style-type:\"[x] \"'>a</ul>"));
        Assert.Equal("(1) |a", Texts("<ol><li>a</ol>", "li::marker{content:\"(\" counter(list-item) \") \"}"));
    }

    [Fact]
    public void QuotesFollowTheLanguageOfTheirElement()
    {
        string en = Texts("<p lang=en><q>a</q></p>");
        string fr = Texts("<p lang=fr><q>a</q></p>");
        Assert.StartsWith("\u201c", en);
        Assert.StartsWith("\u00ab", fr);
        Assert.Equal("<|a|>", Texts("<q style='quotes:\"<\" \">\"'>a</q>"));
    }

    [Fact]
    public void ABlockAfterAnInsideMarkerStartsANewLineBelowIt()
    {
        // CSS Lists 3 section 3.1: an inside marker is an inline box at the start of the item, so a block child cannot share its line.
        InteractivePage p = Ix.Page("<ol style='margin:0;padding:0'><li id=i style='list-style-position:inside;font-size:20px;line-height:20px'><div id=d>x</div></ol>", 400, 300, "");
        var list = new DisplayList();
        p.Page.Paint(list);
        double markerY = double.NaN, textY = double.NaN;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.GlyphRun)
            {
                if (double.IsNaN(markerY)) { markerY = list[i].RootBounds.Y; } else { textY = list[i].RootBounds.Y; }
            }
        }

        Assert.True(textY >= markerY + 19, "marker y " + markerY + ", text y " + textY + "\n" + p.Page.Fragments.Dump());
    }

    [Fact]
    public void AnInlineListItemKeepsItsMarkerInsideAndOnTheLineOfItsFirstWord()
    {
        // CSS Lists 3 section 3.1: an inline-level item has no block to hang an outside marker from, so the marker is its first
        // inline, and no line break may separate it from the content that follows: the item moves to the next line as a whole.
        InteractivePage p = Ix.Page("<div style='width:100px;margin:0;font:20px/20px Liberation Mono'>aaaa <ol style='display:inline;margin:0;padding:0'><li style='display:inline list-item'>bb</li></ol></div>", 400, 300, "body{margin:0}");
        string frags = p.Page.Fragments.Dump();
        Assert.Contains("box marker [0, 0, 36.01 x 23]", frags);
        Assert.Contains("text [0..2] [36.01, 0, 24 x 23]", frags);
    }

    [Fact]
    public void APseudoElementThatIsAListItemCountsAndHasAMarkerBeforeItsText()
    {
        // CSS Lists 3 section 3: display: list-item on ::before makes a list item; it takes the next number and a marker of its own.
        string texts = Texts("<ol><li>x</ol>", "li::before{display:list-item;content:'b'}");
        Assert.Contains("2. |b", texts);
    }

    [Fact]
    public void AListWhoseAuthorResetNamesAnotherCounterContinuesTheCounterOfTheListBeforeIt()
    {
        // CSS Lists 3 section 4.4.1: the list-item counter is reset by the user agent's counter-reset on ol; an author counter-reset
        // replaces it, so the items of the second list count on in the scope of the first list's counter.
        Assert.Equal("1. |a|2. |b", Texts("<ol><li>a</ol><ol class=n><li>b</ol>", "ol.n{counter-reset:blah}"));
    }

    [Fact]
    public void ACounterStyleRuleDefinesTheMarkerText()
    {
        // CSS Counter Styles 3 section 3: the rule's system, symbols and suffix give the marker.
        const string Rule = "@counter-style ab{system:cyclic;symbols:'a' 'b';suffix:') '} ol{list-style-type:ab}";
        Assert.Equal("a) |x|b) |y|a) |z", Texts("<ol><li>x<li>y<li>z</ol>", Rule));
    }

    [Fact]
    public void ACounterStyleRuleMayRedefineAPredefinedStyle()
    {
        // Section 2: a rule named like a predefined style other than decimal replaces it.
        Assert.Equal("Z. |x", Texts("<ol style='list-style-type:lower-alpha'><li>x</ol>", "@counter-style lower-alpha{system:cyclic;symbols:Z}"));
    }

    [Fact]
    public void AReversedCounterStartsAtTheIncrementsOfItsScopeIncludingPseudoElements()
    {
        // CSS Lists 3 section 4.4.2: two items whose ::before and ::after count -1 and -2 start the counter at 3 + 3 + 2.
        Assert.Equal("B7|A5|B4|A2", Texts(
            "<div class=list><div class=item></div><div class=item></div></div>",
            ".list{counter-reset:reversed(foo)}.item::before{counter-increment:foo -1;content:'B' counter(foo)}.item::after{counter-increment:foo -2;content:'A' counter(foo)}"));
    }

    [Fact]
    public void AReversedCounterWithAStartValueTakesPlainIncrementsAsWritten()
    {
        Assert.Equal("1|2|3", Texts("<div style='counter-reset:reversed(n) 0'><i></i><i></i><i></i></div>", "i{counter-increment:n}i::before{content:counter(n)}"));
    }

    [Fact]
    public void CounterPropertiesDoNothingOnDisplayContents()
    {
        Assert.Equal("7", Texts("<div><span style='counter-reset:x 6'></span><span style='display:contents;counter-reset:x 666;counter-increment:x'></span><span id=r style='counter-increment:x'></span></div>", "#r::before{content:counter(x)}"));
    }

    [Fact]
    public void AnIncrementThatLeavesThe32BitRangeIsNotApplied()
    {
        Assert.Equal("2100000000|2100000000", Texts("<div style='counter-reset:c 2050000000'><i></i><i></i><i></i></div>", "i{counter-increment:c 50000000}i:nth-child(n+2)::before{content:counter(c)}"));
    }

    [Fact]
    public void TheMarkerOfAListItemPseudoElementTakesItsOwnContent()
    {
        Assert.Equal("B|x|A|y", Texts("<div></div>", "div::before{content:'x';display:list-item;list-style-position:inside}div::after{content:'y';display:list-item;list-style-position:inside}div::before::marker{content:'B'}div::after::marker{content:'A'}"));
    }
}
