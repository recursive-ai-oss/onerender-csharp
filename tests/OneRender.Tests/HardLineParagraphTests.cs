using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A long preformatted paragraph (a textarea's text) is laid out again after an edit only where it changed. Whatever the edit, the
/// fragments must be those of a page that was given the same text from the start.
/// </summary>
public class HardLineParagraphTests
{
    private static readonly string[] Words =
    [
        "alpha", "beta", "gamma", "delta", "wrapping", "words", "that", "need", "several", "lines", "when", "the", "box", "is", "narrow",
        "שלום", "עולם", "مرحبا", "بالعالم", "abc\tdef", "\tindented", "x", "  ", "   spaced   ", "日本語のテキスト", "e\u0301", "fi", "AVAVAV",
    ];

    private static string Html(string value, string css) =>
        "<!DOCTYPE html><html><head><style>body{margin:0}textarea{" + css + "}</style></head><body><textarea id=ta>\n" + System.Net.WebUtility.HtmlEncode(value) + "</textarea></body></html>";

    private static readonly OneRender.Layout.IFontProvider Fonts = FontProviders.CreateDefault();

    private static InteractivePage Make(string html) =>
        InteractivePage.Create(html, new HtmlPageOptions(Fonts) { ViewportWidth = 800, ViewportHeight = 600 });

    private static string RandomLine(Random rng)
    {
        var sb = new StringBuilder();
        int words = rng.Next(0, 14);
        for (int i = 0; i < words; i++)
        {
            sb.Append(Words[rng.Next(Words.Length)]).Append(rng.Next(3) == 0 ? "  " : " ");
        }

        return sb.ToString().TrimEnd(' ');
    }

    private static string RandomText(Random rng, int lines)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < lines; i++)
        {
            sb.Append(RandomLine(rng));
            if (i < lines - 1 || rng.Next(2) == 0)
            {
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    // Everything layout wrote for the two pages must be equal, fragment by fragment, including the glyphs and the offsets into the text.
    private static void AssertSameFragments(FragmentTree expected, FragmentTree actual, string context)
    {
        // A box laid out on its own that came out with other fragments leaves free slots behind and moves nothing else, so the trees are compared as they are read.
        bool walked = actual.DeadCount > 0;
        int[] eo = Order(expected), ao = walked ? Order(actual) : eo;
        Assert.True(eo.Length == ao.Length, $"{context}: fragment count {ao.Length}, fresh {eo.Length}");
        if (!walked)
        {
            Assert.True(expected.Count == actual.Count, $"{context}: fragment count {actual.Count}, fresh {expected.Count}");
        }

        for (int n = 0; n < eo.Length; n++)
        {
            int i = eo[n], j = ao[n];
            string at = $"{context}: fragment {i}";
            Assert.True(expected.KindOf(i) == actual.KindOf(j), at + " kind");
            if (!walked)
            {
                Assert.True(expected.ParentOf(i) == actual.ParentOf(j) && expected.FirstChildOf(i) == actual.FirstChildOf(j) && expected.LastChildOf(i) == actual.LastChildOf(j)
                    && expected.NextSiblingOf(i) == actual.NextSiblingOf(j) && expected.PreviousSiblingOf(i) == actual.PreviousSiblingOf(j), at + " links");
            }

            Assert.True(expected.BorderBoxOf(i).Equals(actual.BorderBoxOf(j)), at + $" rect {actual.BorderBoxOf(j)} fresh {expected.BorderBoxOf(i)}");
            Assert.True(expected.BaselineOf(i).Equals(actual.BaselineOf(j)), at + " baseline");
            Assert.True(expected.LineEdgeOf(i).Equals(actual.LineEdgeOf(j)), at + " line edge");
            Assert.True(expected.BorderOf(i).Equals(actual.BorderOf(j)) && expected.PaddingOf(i).Equals(actual.PaddingOf(j)), at + " edges");
            Assert.True(expected.OverflowOf(i).Equals(actual.OverflowOf(j)), at + $" overflow {actual.OverflowOf(j)} fresh {expected.OverflowOf(i)}");
            Assert.True(expected.TextStartOf(i) == actual.TextStartOf(j) && expected.TextLengthOf(i) == actual.TextLengthOf(j), at + $" text range {actual.TextStartOf(j)}+{actual.TextLengthOf(j)} fresh {expected.TextStartOf(i)}+{expected.TextLengthOf(i)}");
            GlyphRunId re = expected.GlyphRunOf(i), ra = actual.GlyphRunOf(j);
            Assert.True((re.Index < 0) == (ra.Index < 0), at + " run presence");
            if (re.Index < 0)
            {
                continue;
            }

            GlyphRun e = expected.GetGlyphRun(re), a = actual.GetGlyphRun(ra);
            Assert.True(ReferenceEquals(e.Face, a.Face) && e.FontSize == a.FontSize && e.TextStart == a.TextStart && e.TextLength == a.TextLength && e.RightToLeft == a.RightToLeft
                && e.SyntheticBold == a.SyntheticBold && e.SyntheticSlant == a.SyntheticSlant && e.Upright == a.Upright, at + " run");
            Assert.True(expected.GlyphIds(in e).SequenceEqual(actual.GlyphIds(in a)), at + " glyph ids");
            Assert.True(expected.GlyphX(in e).SequenceEqual(actual.GlyphX(in a)), at + " glyph x");
            Assert.True(expected.GlyphY(in e).SequenceEqual(actual.GlyphY(in a)), at + " glyph y");
            Assert.True(expected.GlyphClusters(in e).SequenceEqual(actual.GlyphClusters(in a)), at + " glyph clusters");
        }
    }

    // The fragments in tree order (document order of the fragment tree), without the free slots.
    private static int[] Order(FragmentTree t)
    {
        var list = new List<int>();
        int i = 0;
        while (i >= 0 && t.Count > 0)
        {
            list.Add(i);
            int c = t.FirstChildOf(i);
            if (c >= 0)
            {
                i = c;
                continue;
            }

            while (i >= 0 && t.NextSiblingOf(i) < 0)
            {
                i = t.ParentOf(i);
            }

            i = i < 0 ? -1 : t.NextSiblingOf(i);
        }

        return list.ToArray();
    }

    private static void Key(InteractivePage p, string key)
    {
        p.HandleKey(new KeyInput { Down = true, Key = key, Code = key });
        p.HandleKey(new KeyInput { Down = false, Key = key, Code = key });
    }

    [Theory]
    [InlineData("width:300px;height:200px;font:13px monospace", 1)]
    [InlineData("width:140px;height:200px;font:14px sans-serif", 2)]
    [InlineData("width:700px;height:200px;font:13px serif;white-space:pre", 3)]
    [InlineData("width:220px;height:200px;font:15px sans-serif;white-space:pre-line", 4)]
    [InlineData("width:180px;height:200px;font:13px monospace;white-space:break-spaces;tab-size:2", 5)]
    [InlineData("width:260px;height:200px;font:13px sans-serif;direction:rtl;text-align:justify", 6)]
    [InlineData("width:260px;height:200px;font:13px sans-serif;text-indent:20px;line-height:1.7;letter-spacing:1px;word-spacing:3px", 7)]
    [InlineData("width:200px;height:200px;font:13px sans-serif;overflow-wrap:anywhere;padding:7px;border:3px solid #333;hyphens:auto", 8)]
    public void EditingTheTextGivesTheFragmentsOfAFreshPage(string css, int seed)
    {
        // pre-line collapses spaces, so its text does not map one to one onto the source: the offsets are compared and shifted, not assumed.
        bool windowed = true;
        var rng = new Random(seed);
        string text = RandomText(rng, 140);
        InteractivePage p = Make(Html(text, css));
        var host = p.Page.Document.Root.QuerySelectorAll("textarea")[0];
        p.Focus(host);
        long before = HardLineMemo.Windowed;
        for (int step = 0; step < 40; step++)
        {
            string value = p.GetValue(host);
            int a = rng.Next(value.Length + 1);
            int b = rng.Next(4) == 0 ? Math.Min(value.Length, a + rng.Next(40)) : a;
            p.SetSelection(host, a, b);
            string what;
            switch (rng.Next(6))
            {
                case 0:
                    what = "insert";
                    p.InsertText(Words[rng.Next(Words.Length)]);
                    break;
                case 1:
                    what = "enter";
                    Key(p, "Enter");
                    break;
                case 2:
                    what = "backspace";
                    Key(p, "Backspace");
                    break;
                case 3:
                    what = "delete";
                    Key(p, "Delete");
                    break;
                case 4:
                    what = "paste lines";
                    p.InsertText(RandomText(rng, rng.Next(1, 5)));
                    break;
                default:
                    what = "paste many";
                    p.InsertText(RandomText(rng, rng.Next(20, 60)) + "\n");
                    break;
            }

            InteractivePage fresh = Make(Html(p.GetValue(host), css));
            AssertSameFragments(fresh.Page.Fragments, p.Page.Fragments, $"{css} step {step} {what} at {a}-{b}");
        }

        Assert.True(!windowed || HardLineMemo.Windowed > before, "the edits should have been laid out from the earlier lines");
    }

    // A long single-line input is shaped in pieces cut at places the text decides (after a space), so a keystroke leaves the pieces after it as
    // they were. Cutting there must not change what is laid out: after each edit the fragments equal a fresh page's.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void EditingALongInputGivesTheFragmentsOfAFreshPage(int seed)
    {
        var rng = new Random(seed);
        string Value(int words) => string.Join(" ", Enumerable.Range(0, words).Select(i => Words[rng.Next(Words.Length)].Replace('\t', ' ').Replace('\n', ' ') + i));
        string Page(string v) => "<!DOCTYPE html><html><head><style>body{margin:0}input{width:500px;font:13px sans-serif}</style></head><body><input id=ta value=\"" + System.Net.WebUtility.HtmlEncode(v) + "\"></body></html>";
        InteractivePage p = Make(Page(Value(900)));
        var host = p.Page.Document.Root.QuerySelectorAll("input")[0];
        p.Focus(host);
        for (int step = 0; step < 24; step++)
        {
            string value = p.GetValue(host);
            int a = rng.Next(value.Length + 1);
            p.SetSelection(host, a, rng.Next(5) == 0 ? Math.Min(value.Length, a + rng.Next(30)) : a);
            switch (rng.Next(4))
            {
                case 0:
                    p.InsertText(Words[rng.Next(Words.Length)].Replace('\t', ' ').Replace('\n', ' '));
                    break;
                case 1:
                    Key(p, "Backspace");
                    break;
                case 2:
                    Key(p, "Delete");
                    break;
                default:
                    p.InsertText(" paste " + rng.Next(1000) + " words ");
                    break;
            }

            InteractivePage fresh = Make(Page(p.GetValue(host)));
            AssertSameFragments(fresh.Page.Fragments, p.Page.Fragments, $"input step {step}");
        }
    }

    // Typing, moving and selecting in a textarea rewrite its text items in place; whatever happens, the list must equal one painted from scratch.
    [Theory]
    [InlineData("")]
    [InlineData(";white-space:pre-line")]
    [InlineData(";white-space:pre")]
    public void TypingInATextareaRewritesTheListInPlaceAndItEqualsAFreshPaint(string extra)
    {
        // Item by item, so nothing is left out of either list (leaving out what is far from the visible lines is covered by ScrollCullTests).
        Painter.DisableCulling = true;
        try
        {
            TypingInATextareaCore(extra);
        }
        finally
        {
            Painter.DisableCulling = false;
        }
    }

    private static void TypingInATextareaCore(string extra)
    {
        string text = string.Join("\n", Enumerable.Range(0, 120).Select(i => "Line " + i + ": the quick brown fox jumps over the lazy dog"));
        InteractivePage p = Make(Html(text, "width:300px;height:200px;font:13px monospace" + extra));
        var host = p.Page.Document.Root.QuerySelectorAll("textarea")[0];
        p.Focus(host);
        p.SetSelection(host, 1500, 1500);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(800, 600) { Fonts = Fonts, Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, options);
        double t = 100;
        int patchedAtStart = painter.PatchedPaints;
        string[] steps = ["blink", "type", "type", "blink", "left", "shift-right", "shift-right", "shift-down", "type", "back", "type", "enter", "type", "blink", "delete", "up", "type", "home", "type", "end", "back", "paste", "type", "enter", "enter", "paste", "type"];
        foreach (string step in steps)
        {
            switch (step)
            {
                case "blink":
                    t += 600;
                    p.Advance(t);
                    break;
                case "type":
                    p.InsertText("q", t += 30);
                    break;
                case "left":
                    p.HandleKey(Ix.Key("ArrowLeft"));
                    break;
                case "shift-right":
                    p.HandleKey(Ix.Key("ArrowRight", true, KeyModifiers.Shift));
                    break;
                case "shift-down":
                    p.HandleKey(Ix.Key("ArrowDown", true, KeyModifiers.Shift));
                    break;
                case "back":
                    p.HandleKey(Ix.Key("Backspace"));
                    break;
                case "delete":
                    p.HandleKey(Ix.Key("Delete"));
                    break;
                case "enter":
                    p.HandleKey(Ix.Key("Enter"));
                    break;
                case "paste":
                    p.InsertText("pasted  line\n  another one\n", t += 30);
                    break;
                case "up":
                    p.HandleKey(Ix.Key("ArrowUp"));
                    break;
                case "home":
                    p.HandleKey(Ix.Key("Home"));
                    break;
                case "end":
                    p.HandleKey(Ix.Key("End"));
                    break;
            }

            painter.PatchScroll(retained); // a host does this whenever an input reports the control scrolled
            p.Repaint(painter, retained, options);
            var full = new DisplayList();
            PaintOptions framed = options with { Form = p.Page.Form, Editing = p.Page.Form.ActiveView, HostEditing = p.Page.Form.HostView, Frames = p.Page.NestedFrames };
            new Painter().Paint(p.Page.Fragments, full, framed);
            DisplayList mine = retained.Current;
            Assert.Equal(full.Count, mine.Count);
            var bad = new List<string>();
            for (int k = 0; k < full.Count; k++)
            {
                if (!(full[k].Id == mine[k].Id && full[k].ContentHash == mine[k].ContentHash && full[k].RootBounds == mine[k].RootBounds) && bad.Count < 8)
                {
                    bad.Add($"{k}:{full[k].Kind}/{mine[k].Kind}");
                }
            }

            Assert.True(bad.Count == 0, "step " + step + " differing items " + string.Join(" ", bad));
            for (int k = 0; k < full.Count; k++)
            {
                Assert.True(full[k].Id == mine[k].Id && full[k].ContentHash == mine[k].ContentHash && full[k].RootBounds == mine[k].RootBounds, "step " + step + " item " + k + $" id {mine[k].Id.Equals(full[k].Id)} hash {mine[k].ContentHash == full[k].ContentHash} bounds {mine[k].RootBounds} fresh {full[k].RootBounds} patched {painter.PatchedPaints - patchedAtStart}");
            }
        }

        Assert.True(painter.PatchedPaints - patchedAtStart >= 5, "patched " + (painter.PatchedPaints - patchedAtStart) + " of " + steps.Length + " steps");
    }
}
