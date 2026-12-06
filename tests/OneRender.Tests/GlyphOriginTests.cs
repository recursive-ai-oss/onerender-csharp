using System;
using System.Collections.Generic;
using OneRender.Image;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>A glyph's page position in the display list does not depend on how the same text is split into inline boxes and runs.</summary>
public class GlyphOriginTests
{
    private static readonly List<string> Detail = [];

    private static List<float> Positions(string body)
    {
        HtmlPage page = HtmlPage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:31.7px 'Liberation Mono'}</style></head><body>" + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 3000, ViewportHeight = 300 });
        var retained = new RetainedDisplayList();
        new Painter().Paint(page.Fragments, retained, new PaintOptions(3000, 300) { Scroll = page.Scroll });
        DisplayList l = retained.Current;
        var xs = new List<float>();
        Detail.Clear();
        for (int i = 0; i < l.Count; i++)
        {
            if (l[i].Kind == ItemKind.GlyphRun)
            {
                GlyphRunView r = l[i].GlyphRun;
                foreach (float x in r.X)
                {
                    xs.Add(r.OriginX + x);
                    Detail.Add($"{r.OriginX:R}+{x:R}");
                }
            }
        }

        return xs;
    }

    [Fact]
    public void SplittingTextIntoSpansLeavesEveryGlyphPositionBitForBit()
    {
        // Under 4096 px, where a float holds the 1/4096 px grid exactly.
        string text = "Text with subscript letters, kerning AVATAR To. Wavy fjords quickly jumped over the lazy brown dog 0123456789 ";
        List<float> a = Positions("<div style='white-space:nowrap'>" + text + "</div>");
        List<string> da = [.. Detail];
        foreach (int step in new[] { 3, 7, 10, 13 })
        {
            string split = "";
            for (int i = 0; i < text.Length; i += step)
            {
                split += string.Concat("<span>", text.AsSpan(i, Math.Min(step, text.Length - i)), "</span>");
            }

            List<float> b = Positions("<div style='white-space:nowrap'>" + split + "</div>");
            Assert.Equal(a.Count, b.Count);
            for (int i = 0; i < a.Count; i++)
            {
                Assert.True(a[i] == b[i], $"step {step} glyph {i}: {a[i]:R} vs {b[i]:R} ({da[i]} vs {Detail[i]})");
            }
        }
    }
}
