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
        // A string mark stands upright in vertical text (CSS Text Decoration 4 section 3.1: marks are set as ruby annotations with text-orientation upright).
        if (ext.EmphasisShape == 6)
        {
            mv.TextOrientation = TextOrientationKind.Upright;
        }

        ShapedText st = _fonts.Shape(mark, in mv, false);
        if (st.MissingGlyphCount > 0 || st.GlyphCount == 0)
        {
            return;
        }

        FontMetricsInfo m = _fonts.GetMetrics(in v);
        double a = Math.Round(m.Ascent * _dpr, MidpointRounding.AwayFromZero) / _dpr;
        double d = Math.Round(m.Descent * _dpr, MidpointRounding.AwayFromZero) / _dpr;
        bool chinese = (ext.EmphasisPosition & TextExt.EmphasisAuto) != 0 && _boxes.Styled.LanguageOf(_boxes.Make(_tree.BoxOf(f)).Node.Index).StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        bool over = TextExt.EmphasisOver(in v, chinese);
        // CSS Text Decoration 4 section 3.4: the marks are drawn as if each character had the mark as its ruby annotation. The annotation
        // row lies outside the box's inline box (its line-height, half-leading included), has the mark font's line-height of 1 and
        // centers the mark's own ascent and descent in it.
        FontMetricsInfo mm = _fonts.GetMetrics(in mv);
        double ma = Math.Round(mm.Ascent * _dpr, MidpointRounding.AwayFromZero) / _dpr, md = Math.Round(mm.Descent * _dpr, MidpointRounding.AwayFromZero) / _dpr;
        double rowHeight = mv.FontSize;
        double lineHeight = v.LineHeight.Kind switch
        {
            LengthKind.Number => Math.Floor(v.LineHeight.Value * v.FontSize),
            LengthKind.Px => Math.Floor(v.LineHeight.Value),
            LengthKind.Percent => Math.Floor(v.LineHeight.Value / 100 * v.FontSize),
            LengthKind.Calc => Math.Floor(v.LineHeight.Resolve(v.FontSize)),
            _ => a + d + m.LineGap,
        };
        double leading = lineHeight - (a + d);
        double halfTop = Math.Floor((leading * _dpr / 2) + 1e-9) / _dpr;
        double halfBottom = leading - halfTop;
        double inRow = (Math.Floor(((rowHeight - (ma + md)) * _dpr / 2) + 1e-9) / _dpr) + ma;
        // The row sits directly against the content area of the characters, inside the half-leading (as a ruby annotation does); in vertical
        // text the row belongs to the line and lies outside the line-height box.
        bool horizontal = v.OwnFrame == FlowFrame.HorizontalTb;
        // As a ruby annotation row does in browsers, an over row in horizontal text ends 0.8 em above the baseline rather than at the content area.
        double inset = over && horizontal ? a - (Math.Round(v.FontSize * 0.8 * _dpr, MidpointRounding.AwayFromZero) / _dpr) : 0;
        double markBaseline = over ? oy - a - (horizontal ? 0 : halfTop) - rowHeight + inRow + inset : oy + d + (horizontal ? 0 : halfBottom) + inRow;
        PaintColor color = _maskText ? PaintColor.Black : ToColor(ext.EmphasisColor, textColor);
        if (color.IsTransparent)
        {
            return;
        }

        _emphasisSink ??= new ClipPathSink();
        ClipPathSink sink = _emphasisSink;
        double letterSpacing = v.LetterSpacing.Kind == LengthKind.Px ? v.LetterSpacing.Value : v.LetterSpacing.Kind == LengthKind.Percent ? v.LetterSpacing.Value / 100 * v.FontSize : 0;
        int index = 0;
        // An upright glyph's position is where its outline's origin lies, which is the pen position moved along the line by the font's
        // vertical origin; the first glyph's pen is at the run's start, so its position is the shift to take out (CSS Text Decoration 4 section 3.1
        // centres a mark on the character's advance, not on its ink).
        double penShift = run.Upright && xs.Length > 0 ? xs[0] : 0;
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

            double x0 = xs[k] - penShift;
            double x1 = (k2 < xs.Length ? xs[k2] - penShift : _vertWidth >= 0 ? _vertWidth : _tree.BorderBoxOf(f).Width) - letterSpacing; // CSS Text Decoration 4 section 3.1: marks center on the character, not on the character and its letter-spacing
            bool draw = (uint)cluster < (uint)text.Length && Rune.DecodeFromUtf16(text.Slice(cluster), out Rune r, out _) == System.Buffers.OperationStatus.Done && !(Rune.IsWhiteSpace(r) || Rune.IsControl(r) || Rune.IsSeparator(r) || Rune.IsPunctuation(r) || Rune.GetUnicodeCategory(r) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.OtherNotAssigned);
            if (draw)
            {
                sink.Verbs.Clear();
                sink.Coords.Clear();
                // The outline is kept around the glyph's origin and the position is carried by a transform, as a glyph run of the same
                // mark would be rasterized, so a mark and the character it stands for come out alike.
                bool hasBase = false;
                double baseX = 0, baseY = 0;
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
                        if (seg.IsUpright)
                        {
                            // A mark that stands upright in a vertical line (a geometric shape, as in the annotation a ruby would give it): its
                            // outline point (u, v) lies at frame offset (-v, -u) times the scale from its origin, which sits on the central
                            // baseline of the row, half the row's ascent less descent above the alphabetic one.
                            double centralY = markBaseline - ((ma - md) / 2);
                            double gx = Q4096(originX + st.X[gi]), gy = Q4096(centralY + st.Y[gi]);
                            if (!hasBase)
                            {
                                hasBase = true;
                                baseX = gx;
                                baseY = gy;
                            }

                            outline.Write(sink, new System.Numerics.Matrix3x2(0, -sc, -sc, 0, C(horizontal ? gx : gx - baseX), C(horizontal ? gy : gy - baseY)));
                        }
                        else
                        {
                            double gx = Q4096(originX + st.X[gi]), gy = Q4096(markBaseline + st.Y[gi]);
                            if (horizontal)
                            {
                                // The raster draws a glyph whose origin is within an eighth of a device pixel of a whole one on that pixel; a
                                // mark drawn as a shape goes where the same character would be drawn.
                                double dx = gx * _dpr, dy = gy * _dpr;
                                if (Math.Abs(dx - Math.Round(dx)) <= 0.125)
                                {
                                    gx = Math.Round(dx) / _dpr;
                                }

                                // The row's baseline is snapped to a whole device pixel, as the baseline of a text run is.
                                gy = Math.Round(dy, MidpointRounding.AwayFromZero) / _dpr;
                            }

                            if (!hasBase)
                            {
                                hasBase = true;
                                baseX = gx;
                                baseY = gy;
                            }

                            outline.Write(sink, new System.Numerics.Matrix3x2(sc, 0, 0, -sc, C(horizontal ? gx : gx - baseX), C(horizontal ? gy : gy - baseY)));
                        }
                    }
                }

                if (sink.Verbs.Count > 0 && sink.Verbs.Count < 4096)
                {
                    if (!horizontal)
                    {
                        _list.PushTransform(Id2(f, PartEmphasis, index + 4096), new System.Numerics.Matrix3x2(1, 0, 0, 1, C(baseX), C(baseY)));
                    }

                    _list.FillPath(Id2(f, PartEmphasis, index), sink.Verbs.ToArray(), sink.Coords.ToArray(), OneRender.Painting.Paint.FromColor(color));
                    if (!horizontal)
                    {
                        _list.PopTransform();
                    }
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
