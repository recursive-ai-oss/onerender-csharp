using System.IO;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Spellchecking of editable text: what is asked of the host, when, what is drawn, and replacing a word through the editing path.</summary>
public class SpellingTests
{
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase) { "hello", "world", "the", "cat", "sat", "on", "a", "mat", "this", "is", "fine", "one", "two", "three", "don't" };

    // Checks synchronously against a word list, or holds the requests so a test can answer them when it likes.
    private sealed class Host : ISpellingHost
    {
        public readonly List<string> Asked = [];
        public readonly List<string> Languages = [];
        public readonly List<SpellCheckRequest> Held = [];
        public bool Hold;
        public bool Decline;
        public InteractivePage? Page;
        public List<string> Suggestions = ["hello", "help"];

        public bool RequestCheck(SpellCheckRequest request)
        {
            Asked.Add(request.Text);
            Languages.Add(request.Language);
            if (Decline)
            {
                return false;
            }

            if (Hold)
            {
                Held.Add(request);
                return true;
            }

            Page!.CompleteSpellCheck(request, Misspelled(request));
            return true;
        }

        public bool RequestSuggestions(SpellSuggestionRequest request)
        {
            request.Complete(Suggestions);
            return true;
        }
    }

    private static List<SpellRange> Misspelled(SpellCheckRequest r)
    {
        var list = new List<SpellRange>();
        foreach (SpellWord w in r.Words)
        {
            if (!Known.Contains(r.Text.Substring(w.Start, w.Length)))
            {
                list.Add(new SpellRange(w.Start, w.Length));
            }
        }

        return list;
    }

    private static (InteractivePage P, Host H) Fields(string body)
    {
        InteractivePage p = Ix.Page(body, 400, 300, "body{font:16px Liberation Sans}textarea,input{font:16px Liberation Sans;margin:0}");
        var h = new Host { Page = p };
        p.SpellingHost = h;
        return (p, h);
    }

    private static void Type(InteractivePage p, string text)
    {
        foreach (char c in text)
        {
            p.HandleKey(Ix.Key(c.ToString()));
            p.HandleKey(Ix.Key(c.ToString(), down: false));
        }
    }

    // With ONERENDER_DUMP set, writes what the page shows to a PNG there, for reading.
    private static void Dump(InteractivePage p, string name)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is not { Length: > 0 } dir)
        {
            return;
        }

        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(400, 300) { Fonts = FontProviders.CreateDefault() });
        File.WriteAllBytes(Path.Combine(dir, name), DisplayListRasterizer.Render(list.Current, 400, 300, new RasterOptions()).ToPng());
    }

    private static int RedWaves(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        int n = 0;
        for (int i = 0; i < list.Count; i++)
        {
            // The squiggle is the only red path on these pages.
            if (list[i].Kind == ItemKind.FillPath && list[i].Paint.Color is { R: > 0.9f, G: < 0.1f, B: < 0.1f, A: > 0.5f })
            {
                n++;
            }
        }

        return n;
    }

    private static Misspelling? Find(InteractivePage p, double y, double maxX = 390)
    {
        for (double x = 0; x < maxX; x += 2)
        {
            if (p.TryGetMisspellingAt(x, y, out Misspelling? m))
            {
                return m;
            }
        }

        return null;
    }

    // A host that segments for itself marks every run it does not know, Han characters included.
    private sealed class MarkEverything : ISpellingHost
    {
        public InteractivePage? Page;
        public int Asked;

        public bool RequestCheck(SpellCheckRequest request)
        {
            Asked++;
            Page!.CompleteSpellCheck(request, [new SpellRange(0, request.Text.Length)]);
            return true;
        }
    }

    [Fact]
    public void TextInScriptsWithoutSpacesIsNeitherListedNorMarked()
    {
        InteractivePage p = Ix.Page("<input id=i value='\u4f60\u597d \u3053\u3093\u306b\u3061\u306f \U00020000'><input id=j value='\u4f60\u597d'>", 400, 100, "input{font:16px Liberation Sans;margin:0;display:block}");
        var h = new MarkEverything { Page = p };
        p.SpellingHost = h;
        p.Focus(Ix.Id(p, "j"), FocusReason.Script);
        Assert.Equal(0, h.Asked); // no word to ask about
        p.Focus(Ix.Id(p, "i"), FocusReason.Script);
        Assert.Equal(0, h.Asked);
        Assert.Equal(0, RedWaves(p));

        // A Latin word beside Han text is listed, and a mark over the Han text next to it is dropped.
        InteractivePage q = Ix.Page("<input id=i value='zzqx \u4f60\u597d'>", 400, 100, "input{font:16px Liberation Sans;margin:0}");
        var h2 = new Host { Page = q, Hold = true };
        q.SpellingHost = h2;
        q.Focus(Ix.Id(q, "i"), FocusReason.Script);
        SpellCheckRequest r = Assert.Single(h2.Held);
        Assert.Equal([new SpellWord(0, 4)], r.Words);
        q.CompleteSpellCheck(r, [new SpellRange(0, r.Text.Length)]);
        Assert.Equal(1, RedWaves(q));
        Assert.Equal("zzqx", Find(q, 10)?.Word);
    }

    [Fact]
    public void TheLanguageOfAFieldIsItsNearestAncestorsEvenWithBoxlessElementsBeforeIt()
    {
        // The style and script elements have no box, so the field's styled index is smaller than its source index.
        (InteractivePage p, Host h) = Fields("<style>.x{}</style><script></script><div lang=fr><style>.y{}</style><textarea id=t rows=2 cols=30>hello</textarea></div>"
            + "<p lang=de><span hidden>x</span><input id=i value=hello></p>");
        p.Focus(Ix.Id(p, "t"));
        Assert.Equal("fr", h.Languages[^1]);
        h.Languages.Clear();
        p.Focus(Ix.Id(p, "i"));
        Assert.Equal("de", h.Languages[^1]);
    }

    [Fact]
    public void ATextareaIsCheckedWhenFocusedAndAfterEachEditAndOnlyTheEditedLineIsAskedAgain()
    {
        (InteractivePage p, Host h) = Fields("<textarea id=t rows=4 cols=30>one wrld\ntwo cta\nthree</textarea>");
        Assert.Empty(h.Asked);
        p.Focus(Ix.Id(p, "t"));
        Assert.Equal(["one wrld", "two cta", "three"], h.Asked);
        Assert.Equal(2, RedWaves(p));

        h.Asked.Clear();
        p.HandleKey(Ix.Key("ArrowDown"));
        p.HandleKey(Ix.Key("End"));
        Type(p, "x");
        Assert.Equal("two ctax", h.Asked[^1]);
        Assert.DoesNotContain("one wrld", h.Asked);
        Assert.DoesNotContain("three", h.Asked);
    }

    [Fact]
    public void AWordThatTheCaretIsInIsNotMarkedUntilTheCaretLeavesIt()
    {
        (InteractivePage p, Host h) = Fields("<textarea id=t rows=2 cols=30></textarea>");
        p.Focus(Ix.Id(p, "t"));
        Type(p, "hello wrld");
        Assert.Equal(0, RedWaves(p));
        Type(p, " ");
        Assert.Equal(1, RedWaves(p));
        Type(p, "cat");
        Assert.Equal(1, RedWaves(p));
        Type(p, "z");
        Assert.Equal(2 - 1, RedWaves(p));
        Type(p, " ");
        Assert.Equal(2, RedWaves(p));
    }

    [Fact]
    public void AWordLeftUnmarkedForTheCaretIsMarkedWhenTheFieldLosesFocus()
    {
        (InteractivePage p, _) = Fields("<textarea id=t rows=2 cols=30></textarea>");
        p.Focus(Ix.Id(p, "t"));
        Type(p, "wrld");
        Assert.Equal(0, RedWaves(p));
        p.Blur();
        Assert.Equal(1, RedWaves(p));
    }

    [Fact]
    public void ThePageDrawsNothingAndAsksNothingWithoutAHost()
    {
        InteractivePage p = Ix.Page("<textarea id=t>helo</textarea>");
        p.Focus(Ix.Id(p, "t"));
        p.HandleKey(Ix.Key("End"));
        Type(p, " wrld ");
        Assert.Equal(0, RedWaves(p));
        var h = new Host { Page = p };
        p.SpellingHost = h;
        Assert.Equal(["helo wrld "], h.Asked);
        Assert.Equal(2, RedWaves(p));
        p.SpellingHost = null;
        Assert.Equal(0, RedWaves(p));
    }

    [Theory]
    [InlineData("<textarea id=t spellcheck=false>helo</textarea>", false)]
    [InlineData("<div spellcheck=false><textarea id=t>helo</textarea></div>", false)]
    [InlineData("<div spellcheck=false><textarea id=t spellcheck=true>helo</textarea></div>", true)]
    [InlineData("<div spellcheck=false><textarea id=t spellcheck>helo</textarea></div>", true)]
    [InlineData("<textarea id=t readonly>helo</textarea>", false)]
    [InlineData("<textarea id=t readonly spellcheck=true>helo</textarea>", true)]
    [InlineData("<textarea id=t disabled spellcheck=true>helo</textarea>", false)]
    [InlineData("<input id=t value=helo>", true)]
    [InlineData("<input id=t type=search value=helo>", true)]
    [InlineData("<input id=t type=email value=helo>", false)]
    [InlineData("<input id=t type=url value=helo>", false)]
    [InlineData("<input id=t type=password value=helo>", false)]
    [InlineData("<input id=t type=password value=helo spellcheck=true>", false)]
    [InlineData("<input id=t type=email value=helo spellcheck=true>", true)]
    public void TheSpellcheckAttributeAndTheKindOfFieldDecideWhatIsChecked(string body, bool checkedText)
    {
        (InteractivePage p, Host h) = Fields(body);
        p.Focus(Ix.Id(p, "t"));
        Assert.Equal(checkedText, h.Asked.Count > 0);
        Assert.Equal(checkedText ? 1 : 0, RedWaves(p));
    }

    [Fact]
    public void AnAnswerForTextThatChangedMeanwhileIsIgnoredAndAMarkOutsideTheEditStaysPut()
    {
        (InteractivePage p, Host h) = Fields("<textarea id=t rows=2 cols=40>wrld ok</textarea>");
        h.Hold = true;
        p.Focus(Ix.Id(p, "t"));
        SpellCheckRequest first = Assert.Single(h.Held);
        p.HandleKey(Ix.Key("End"));
        Type(p, " ");
        Assert.Equal(2, h.Held.Count);
        Assert.Equal(InputOutcome.None, p.CompleteSpellCheck(first, [new SpellRange(0, 4)]));
        Assert.Equal(0, RedWaves(p));
        Assert.Equal(InputOutcome.EditChanged, p.CompleteSpellCheck(h.Held[1], [new SpellRange(0, 4), new SpellRange(100, 3), new SpellRange(2, 0), new SpellRange(-1, 2)]));
        Assert.Equal(1, RedWaves(p));

        // The mark before an edit survives it while the new answer is awaited.
        Type(p, "x");
        Assert.Equal(1, RedWaves(p));
    }

    [Fact]
    public void ADeclinedParagraphIsNotAskedAgainUntilItsTextChangesOrTheMarksAreInvalidated()
    {
        (InteractivePage p, Host h) = Fields("<textarea id=t>wrld</textarea>");
        h.Decline = true;
        p.Focus(Ix.Id(p, "t"));
        p.Blur();
        p.Focus(Ix.Id(p, "t"));
        Assert.Single(h.Asked);
        h.Decline = false;
        p.InvalidateSpelling();
        Assert.Equal(2, h.Asked.Count);
        Assert.Equal(1, RedWaves(p));
    }

    [Fact]
    public void ReplacingAWordIsAnInsertReplacementTextEditThatUndoes()
    {
        (InteractivePage p, Host h) = Fields("<input id=t value='helo wrld'><p id=out></p>");
        var log = new List<string>();
        foreach (string type in new[] { "beforeinput", "input" })
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "t")), type, e => log.Add(type + " " + ((InputEvent)e).InputType + ":" + ((InputEvent)e).Data), new EventListenerOptions());
        }

        p.Focus(Ix.Id(p, "t"));
        p.HandleKey(Ix.Key("Home"));
        Misspelling m = Find(p, 8)!;
        Assert.NotNull(m);
        Assert.Equal("helo", m.Word);

        IReadOnlyList<string>? got = null;
        Assert.True(p.RequestSuggestions(m, s => got = s));
        Assert.Equal(["hello", "help"], got);

        Dump(p, "replace-before.png");
        log.Clear();
        p.ReplaceMisspelling(m, "hello");
        Dump(p, "replace-after.png");
        Assert.Equal("hello wrld", p.GetValue(Ix.Id(p, "t")));
        Assert.Equal(["beforeinput insertReplacementText:hello", "input insertReplacementText:hello"], log);
        Assert.Equal(1, RedWaves(p));
        p.Undo();
        Assert.Equal("helo wrld", p.GetValue(Ix.Id(p, "t")));
        Assert.Equal(2, RedWaves(p));
    }

    [Fact]
    public void AReplacementIsRefusedWhenTheTextChangedUnderIt()
    {
        (InteractivePage p, _) = Fields("<input id=t value='helo wrld'>");
        p.Focus(Ix.Id(p, "t"));
        Misspelling m = Find(p, 8)!;
        p.SetValue(Ix.Id(p, "t"), "xxxx wrld");
        Assert.Equal(InputOutcome.None, p.ReplaceMisspelling(m, "hello"));
        Assert.Equal("xxxx wrld", p.GetValue(Ix.Id(p, "t")));
    }

    // ------------------------------------------------------------------ editing hosts

    private static (MutableDocument Md, InteractivePage P, Host H) Hosts(string body)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}p,div{margin:0;height:20px}</style></head><body>" + body + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        var h = new Host { Page = p };
        p.SpellingHost = h;
        return (md, p, h);
    }

    private static MutableNode ById(MutableDocument md, string id)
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

    [Fact]
    public void AnEditingHostIsCheckedByBlockAndOnlyTheEditedBlockIsAskedAgain()
    {
        (MutableDocument md, InteractivePage p, Host h) = Hosts("<div id=ed contenteditable><p>hello wrld</p><p>the <b>cta</b> sat</p><p>fine</p></div>");
        MutableNode ed = ById(md, "ed");
        p.Focus(ed, FocusReason.Script);
        p.CollapseSelection(ed.FirstChild.FirstChild, 0);
        Assert.Equal(["hello wrld", "the cta sat", "fine"], h.Asked);
        Assert.Equal(2, RedWaves(p));

        h.Asked.Clear();
        p.CollapseSelection(ed.FirstChild.NextSibling.NextSibling.FirstChild, 4);
        Type(p, "x");
        Assert.Equal(["finex"], h.Asked);
    }

    [Fact]
    public void AMarkAcrossInlineElementsIsDrawnOnEachTextNodeAndSpellcheckFalseOnABlockOptsOut()
    {
        (MutableDocument md, InteractivePage p, Host h) = Hosts("<div id=ed contenteditable><p>the c<b>t</b>a sat</p><p spellcheck=false>wrld</p></div>");
        MutableNode ed = ById(md, "ed");
        p.Focus(ed, FocusReason.Script);
        p.CollapseSelection(ed.FirstChild.FirstChild, 0);
        Assert.Equal(["the cta sat"], h.Asked);
        Assert.Equal(3, RedWaves(p));
    }

    [Fact]
    public void AReplacementInAnEditingHostFiresInsertReplacementTextAndUndoes()
    {
        (MutableDocument md, InteractivePage p, Host h) = Hosts("<div id=ed contenteditable><p>the cta sat</p></div>");
        MutableNode ed = ById(md, "ed");
        var log = new List<string>();
        foreach (string type in new[] { "beforeinput", "input" })
        {
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(ed)), type, e => log.Add(type + " " + ((InputEvent)e).InputType + ":" + ((InputEvent)e).Data), new EventListenerOptions());
        }

        p.Focus(ed, FocusReason.Script);
        p.CollapseSelection(ed.FirstChild.FirstChild, 0);
        Misspelling m = Find(p, 8)!;
        Assert.NotNull(m);
        Assert.Equal("cta", m.Word);
        p.ReplaceMisspelling(m, "cat");
        Assert.Equal("the cat sat", ed.FirstChild.FirstChild.Data);
        Assert.Equal(["beforeinput insertReplacementText:cat", "input insertReplacementText:cat"], log);
        Assert.Equal(0, RedWaves(p));
        p.Undo();
        Assert.Equal("the cta sat", ed.FirstChild.FirstChild.Data);
        Assert.Equal(1, RedWaves(p));
    }

    [Fact]
    public void AuthorStylesOfSpellingErrorReplaceTheWave()
    {
        InteractivePage p = Ix.Page("<textarea id=t>helo</textarea>", 400, 300, "textarea::spelling-error{background-color:#ffff00;text-decoration:underline dotted #0000ff}");
        p.SpellingHost = new Host { Page = p };
        p.Focus(Ix.Id(p, "t"));
        var list = new DisplayList();
        p.Page.Paint(list);
        bool yellow = false, blueLine = false;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && it.Paint.Color is { R: > 0.9f, G: > 0.9f, B: < 0.1f })
            {
                yellow = true;
            }

            if (it.Kind == ItemKind.Border && it.BorderTop.Color is { B: > 0.9f, R: < 0.1f })
            {
                blueLine = true;
            }
        }

        Assert.True(yellow, "the background of ::spelling-error");
        Assert.True(blueLine, "the dotted underline of ::spelling-error");
        Assert.Equal(0, RedWaves(p));
    }

    [Fact]
    public void SpellingErrorColorShadowAndThicknessApplyToTheRangeOnly()
    {
        InteractivePage p = Ix.Page("<textarea id=t>helo</textarea>", 400, 300,
            "textarea::spelling-error{color:#00ff00;text-shadow:2px 3px 0 #0000ff;text-decoration:underline solid #ff00ff;text-decoration-thickness:3px}");
        p.SpellingHost = new Host { Page = p };
        p.Focus(Ix.Id(p, "t"));
        var list = new DisplayList();
        p.Page.Paint(list);
        int green = 0, blue = 0, thick = 0;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.GlyphRun && it.GlyphRun.Color is { G: > 0.9f, R: < 0.1f, B: < 0.1f })
            {
                green++;
            }

            if (it.Kind == ItemKind.GlyphRun && it.GlyphRun.Color is { B: > 0.9f, R: < 0.1f, G: < 0.1f })
            {
                blue++;
            }

            if (it.Kind == ItemKind.FillRect && it.Paint.Color is { R: > 0.9f, B: > 0.9f, G: < 0.1f } && it.Rect.Height >= 2.9f)
            {
                thick++;
            }
        }

        Assert.True(green > 0, "the range's text color");
        Assert.True(blue > 0, "the range's text shadow");
        Assert.True(thick > 0, "the range's decoration thickness");
        Assert.Equal(0, RedWaves(p));
    }

    // The squiggle against Chrome's own (testdata/spelling, a probe page typed into with "helo wrld ok "): the band under the first line of text (below the glyphs, which are the font code's),
    // mean absolute difference per channel, under 2.5 (Chrome anti-aliases the wave; ours is whole pixels with a faint fringe). Glyphs, the frame, the focus ring and the caret are not compared here.
    [Theory]
    [InlineData("ta", "chrome-ta.png", 14, 28, 84, 6)]
    [InlineData("in", "chrome-in.png", 14, 81, 84, 5)]
    [InlineData("ce", "chrome-ce.png", 14, 116, 84, 6)]
    [InlineData("ta", "chrome-ta.png", 14, 28, 84, 6, true)]
    [InlineData("in", "chrome-in.png", 14, 81, 84, 5, true)]
    [InlineData("ce", "chrome-ce.png", 14, 116, 84, 6, true)]
    public void TheSquiggleLooksLikeChromes(string id, string reference, int x, int y, int w, int h, bool blurred = false)
    {
        string html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "spelling", "probe.html"));
        MutableDocument md = MutableDocument.Parse(html);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 340, ViewportHeight = 150 });
        p.SpellingHost = new Host { Page = p };
        Node field = p.Page.Document.GetElementById(id);
        p.Focus(field);
        Type(p, "helo wrld ok ");
        if (blurred)
        {
            // The marks stay when the field loses focus.
            p.Blur();
        }

        var painter = new Painter();
        var list = new RetainedDisplayList();
        p.Repaint(painter, list, new PaintOptions(340, 150) { Fonts = FontProviders.CreateDefault() });
        RgbaImage ours = DisplayListRasterizer.Render(list.Current, 340, 150, new RasterOptions());
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, "ours-" + reference), ours.ToPng());
        }

        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", "spelling", reference));
        OneImage.Rgba32[] px = chrome.ToArray<OneImage.Rgba32>();
        double sum = 0;
        for (int row = y; row < y + h; row++)
        {
            for (int col = x; col < x + w; col++)
            {
                int i = (row * 340) + col;
                sum += Math.Abs(px[i].R - ours.Pixels[i * 4]) + Math.Abs(px[i].G - ours.Pixels[(i * 4) + 1]) + Math.Abs(px[i].B - ours.Pixels[(i * 4) + 2]);
            }
        }

        double mean = sum / (w * h * 3);
        Assert.True(mean < 2.5, reference + " mean difference " + mean);
    }

    // The wave scales with the page: Chrome's at 1.5 and 2 (testdata/spelling/dpr-probe.html typed into with "helo wrld ") against ours, over the band under the first line
    // of text where the red rows are; mean absolute difference per channel, under 18 (the zigzag lines up with Chrome's to a pixel, but Chrome anti-aliases its stroke and ours is whole pixels; an unscaled 1x wave measured 19 to 23 here).
    [Theory]
    [InlineData(1.5, 18, 36, 112, 12)]
    [InlineData(2.0, 24, 48, 148, 16)]
    public void TheSquiggleScalesWithTheDevicePixelRatioLikeChromes(double dpr, int x, int y, int w, int h)
    {
        string html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "spelling", "dpr-probe.html"));
        MutableDocument md = MutableDocument.Parse(html);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 100, DevicePixelRatio = dpr });
        p.SpellingHost = new Host { Page = p };
        p.Focus(p.Page.Document.GetElementById("t"));
        Type(p, "helo wrld ");
        var painter = new Painter();
        var list = new RetainedDisplayList();
        p.Repaint(painter, list, new PaintOptions(300, 100) { Fonts = FontProviders.CreateDefault(), DevicePixelRatio = dpr });
        int width = (int)(300 * dpr), height = (int)(100 * dpr);
        RgbaImage ours = DisplayListRasterizer.Render(list.Current, width, height, new RasterOptions { DevicePixelRatio = (float)dpr });
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, "ours-dpr-" + dpr.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".png"), ours.ToPng());
        }

        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", "spelling", "chrome-dpr-" + dpr.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + ".png"));
        OneImage.Rgba32[] px = chrome.ToArray<OneImage.Rgba32>();
        double sum = 0;
        for (int row = y; row < y + h; row++)
        {
            for (int col = x; col < x + w; col++)
            {
                int i = (row * width) + col;
                sum += Math.Abs(px[i].R - ours.Pixels[i * 4]) + Math.Abs(px[i].G - ours.Pixels[(i * 4) + 1]) + Math.Abs(px[i].B - ours.Pixels[(i * 4) + 2]);
            }
        }

        double mean = sum / (w * h * 3);
        Assert.True(mean < 18, "DPR " + dpr + " mean difference " + mean);
    }
}
