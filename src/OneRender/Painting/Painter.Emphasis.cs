using System.Globalization;
using System.Text;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Text;

namespace OneRender.Painting;

public sealed partial class Painter
{
    private const int PartEmphasis = 46;

    private ClipPathSink? _emphasisSink;

    // CSS Text Decoration 3 §3: one mark per typographic character unit of the run, centered on the unit's advance, in a lane of the mark
    // font's content height (half the text size) on the over or under side of the text. Spaces, controls and punctuation get none (§3.2).
    // The marks are filled outlines, not text: they are no part of the text content, so extraction and the structure tree see none.
    private void PaintEmphasis(int f, in ComputedValues v, in GlyphRun run, int kept, int first, ReadOnlySpan<double> xs, float ox, float oy, ReadOnlySpan<char> text, PaintColor textColor)
    {
        TextExt ext = v.Ext;
        if (ext.EmphasisShape == 0 || _fonts is null || kept <= 0)
        {
            return;
        }

        string mark = EmphasisMark(in ext, v.OwnFrame != FlowFrame.HorizontalTb);
        if (mark.Length == 0)
        {
            return;
        }

        ComputedValues mv = v;
        mv.FontSize = v.FontSize / 2;
        mv.LetterSpacing = Length.Zero;
        mv.WordSpacing = Length.Zero;
        ShapedText st = _fonts.Shape(mark, in mv, false);
        if (st.MissingGlyphCount > 0 || st.GlyphCount == 0)
        {
            return;
        }

        FontMetricsInfo m = _fonts.GetMetrics(in v);
        double a = Math.Round(m.Ascent * _dpr, MidpointRounding.AwayFromZero) / _dpr;
        double d = Math.Round(m.Descent * _dpr, MidpointRounding.AwayFromZero) / _dpr;
        bool over = TextExt.EmphasisOver(in v);
        // The lane lies outside the text's content area: its inner edge is the ascent line (over) or the descent line (under); the mark
        // font's own ascent or descent then puts the marks' baseline inside the lane.
        double markBaseline = over ? oy - a - (d / 2) : oy + d + (a / 2);
        PaintColor color = ToColor(ext.EmphasisColor, textColor);
        if (color.IsTransparent)
        {
            return;
        }

        _emphasisSink ??= new ClipPathSink();
        ClipPathSink sink = _emphasisSink;
        int index = 0;
        int count = first + kept;
        int k = first;
        while (k < count)
        {
            int cluster = _gc[k - first];
            int k2 = k + 1;
            while (k2 < count && _gc[k2 - first] == cluster)
            {
                k2++;
            }

            double x0 = xs[k];
            double x1 = k2 < xs.Length ? xs[k2] : _tree.BorderBoxOf(f).Width;
            bool draw = (uint)cluster < (uint)text.Length && Rune.DecodeFromUtf16(text.Slice(cluster), out Rune r, out _) == System.Buffers.OperationStatus.Done && !(Rune.IsWhiteSpace(r) || Rune.IsControl(r) || Rune.IsSeparator(r) || Rune.IsPunctuation(r));
            if (draw)
            {
                sink.Verbs.Clear();
                sink.Coords.Clear();
                double originX = ox + ((x0 + x1) / 2) - (st.Width / 2);
                for (int s = 0; s < st.Segments.Length; s++)
                {
                    ShapedTextSegment seg = st.Segments[s];
                    for (int g = 0; g < seg.GlyphCount; g++)
                    {
                        int gi = seg.GlyphStart + g;
                        OneFont.FontFace face = seg.Face.Face;
                        if (st.GlyphIds[gi] == 0)
                        {
                            continue;
                        }

                        OneFont.GlyphOutline outline = face.GetOutline(st.GlyphIds[gi]);
                        if (outline.IsEmpty)
                        {
                            continue;
                        }

                        float sc = st.Size / Math.Max(1, face.UnitsPerEm);
                        outline.Write(sink, new System.Numerics.Matrix3x2(sc, 0, 0, -sc, C(originX + st.X[gi]), C(markBaseline + st.Y[gi])));
                    }
                }

                if (sink.Verbs.Count > 0 && sink.Verbs.Count < 4096)
                {
                    _list.FillPath(Id2(f, PartEmphasis, index), System.Runtime.InteropServices.CollectionsMarshal.AsSpan(sink.Verbs), System.Runtime.InteropServices.CollectionsMarshal.AsSpan(sink.Coords), Paint.FromColor(color));
                    index++;
                }
            }

            k = k2;
        }

    }

    // §3.1: the character of a style; a shape alone is filled, and neither gives the shape the writing mode prefers (dot, or sesame in
    // vertical text). A string mark is its first typographic character unit.
    private static string EmphasisMark(in TextExt e, bool vertical)
    {
        if (e.EmphasisShape == 6)
        {
            string s = e.EmphasisString ?? string.Empty;
            return s.Length == 0 ? s : s.Substring(0, StringInfo.GetNextTextElementLength(s));
        }

        int shape = e.EmphasisShape == 7 ? (vertical ? 5 : 1) : e.EmphasisShape;
        bool open = e.EmphasisOpen;
        return shape switch
        {
            1 => open ? "\u25E6" : "\u2022",
            2 => open ? "\u25CB" : "\u25CF",
            3 => open ? "\u25CE" : "\u25C9",
            4 => open ? "\u25B3" : "\u25B2",
            _ => open ? "\uFE46" : "\uFE45",
        };
    }
}
