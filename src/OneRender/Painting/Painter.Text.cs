using OneFont;
using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Painting;

// Text paint: shadows, decorations, list markers and replaced images.
public sealed partial class Painter
{
    private const int MaxDecorators = 16;
    private static readonly string[] RomanSymbols = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
    private readonly int[] _decorators = new int[MaxDecorators];
    private readonly int[] _decoratorBoxes = new int[MaxDecorators]; // the box whose style declares decorator d; its fragment is not always an ancestor of the text
    private byte[] _wavVerbs = new byte[64];
    private float[] _wavCoords = new float[256];

    private void PaintTextCore(int f)
    {
        FlowFrame frame = _boxes.Make(_tree.BoxOf(f)).Values.OwnFrame;
        if (frame == FlowFrame.HorizontalTb)
        {
            double squeeze = CombinedTextScale(f, out double cellLeft);
            if (squeeze < 1)
            {
                // CSS Writing Modes 4 §9.1.1: text wider than the one-em cell is compressed horizontally to fit it.
                // The text's left edge lands on the cell's content edge, so text that overflows its start side (a right-to-left override) fits too.
                double x0 = _absX[f];
                _list.PushTransform(Id2(f, 42, 0), new System.Numerics.Matrix3x2((float)squeeze, 0, 0, 1, C(cellLeft - (x0 * squeeze)), 0));
                _scopes++;
                PaintTextHorizontal(f);
                _list.PopTransform();
                _scopes--;
                return;
            }

            PaintTextHorizontal(f);
            return;
        }

        // Vertical text is laid out as horizontal text in the box's flow frame; the whole run is drawn there and turned onto the page by
        // a transform, so shadows and decorations follow without knowing (CSS Writing Modes 4 §5.1: sideways glyphs are rotated a quarter turn).
        Rect bb = _tree.BorderBoxOf(f);
        double baseX = _baseY[f], top = _absY[f];
        double savedX = _absX[f], savedBase = _baseY[f];
        System.Numerics.Matrix3x2 m = TurnMatrix(frame, baseX, top, bb.Height);
        _absX[f] = 0;
        double central = _tree.BaselineOf(f);
        _baseY[f] = double.IsNaN(central) ? 0 : central;
        _list.PushTransform(Id2(f, 40, 0), m);
        _scopes++;
        _vertWidth = bb.Height;
        // Where the box's block-start side is in the turned frame, for what is painted over the box rather than from the baseline.
        _turnedTop = frame == FlowFrame.SidewaysLr ? savedX - m.M31 : m.M31 - savedX - bb.Width;
        _shadowTurn = frame == FlowFrame.SidewaysLr ? 2 : 1;
        PaintTextHorizontal(f);
        _shadowTurn = 0;
        _vertWidth = -1;
        _list.PopTransform();
        _scopes--;
        _absX[f] = savedX;
        _baseY[f] = savedBase;
    }

    // The transform that turns what is drawn in a vertical line's own frame (x along the line) onto the page, for a text fragment whose
    // baseline is at physical x baseX and which starts at top and is length long.
    private System.Numerics.Matrix3x2 TurnMatrix(FlowFrame frame, double baseX, double top, double length)
    {
        float x = C(Math.Round(baseX * _dpr, MidpointRounding.AwayFromZero) / _dpr);
        return frame == FlowFrame.SidewaysLr
            ? new System.Numerics.Matrix3x2(0, -1, 1, 0, x, C(top + length))
            : new System.Numerics.Matrix3x2(0, 1, -1, 0, x, C(top));
    }

    private static bool IsMarkerText(Box box) =>
        (!box.Node.IsNull && box.Node.Kind == StyledNodeKind.Marker) || (!box.Parent.IsNull && !box.Parent.Node.IsNull && box.Parent.Node.Kind == StyledNodeKind.Marker);

    // Whether nothing follows the fragment on its line (up through the inline boxes that hold it).
    private bool IsLastOnLine(int f)
    {
        int cur = f;
        for (int up = 0; up < 64 && cur >= 0; up++)
        {
            if (_tree.NextSiblingOf(cur) >= 0)
            {
                return false;
            }

            int parent = _tree.ParentOf(cur);
            if (parent >= 0 && _tree.KindOf(parent) == (byte)FragmentKind.Line)
            {
                return true;
            }

            cur = parent;
        }

        return false;
    }

    private bool _decoInkRange;
    private double _vertWidth = -1;
    private double _turnedTop;
    private int _shadowTurn; // 1 when the text is painted in a frame turned like vertical-rl, 2 like sideways-lr

    // The factor that fits a run into the combined-text cell around it (1 when it is not in one, or already fits).
    private double CombinedTextScale(int f, out double cellLeft)
    {
        cellLeft = _absX[f];
        int a = _tree.ParentOf(f);
        for (int depth = 0; a >= 0 && depth < 8; depth++, a = _tree.ParentOf(a))
        {
            if (_tree.KindOf(a) != (byte)FragmentKind.Box)
            {
                continue;
            }

            Box b = _boxes.Make(_tree.BoxOf(a));
            if (b.Kind != BoxKind.Container)
            {
                continue;
            }

            if ((b.Flags & BoxTraits.CombinedText) == 0)
            {
                return 1;
            }

            Rect cell = _tree.BorderBoxOf(a);
            Insets bd = _tree.BorderOf(a), pd = _tree.PaddingOf(a);
            double room = cell.Width - bd.Left - bd.Right - pd.Left - pd.Right;
            double w = _tree.BorderBoxOf(f).Width;
            cellLeft = _absX[a] + bd.Left + pd.Left;
            return w > room && w > 0 && room > 0 ? room / w : 1;
        }

        return 1;
    }

    private void PaintTextHorizontal(int f)
    {
        Box own = _boxes.Make(_tree.BoxOf(f));
        _paletteName = own.Values.Ext.FontPalette;
        _paletteFamilies = own.Values.FontFamily;
        PaintTextHorizontalCore(f);
        _paletteName = null;
        _paletteFamilies = null;
    }

    private string? _paletteName;
    private FontFamilyList? _paletteFamilies;
    private readonly int[] _layerGlyph = new int[1];

    private void PaintTextHorizontalCore(int f)
    {
        Observer?.Content(_tree.Make(f), _list.Count);
        Box box = _boxes.Make(_tree.BoxOf(f));
        ref readonly ComputedValues v = ref box.Values;
        if (v.Visibility != VisibilityKind.Visible)
        {
            return;
        }

        GlyphRun run = _tree.GetGlyphRun(_tree.GlyphRunOf(f));
        int count = run.GlyphCount;
        if (count == 0)
        {
            return;
        }

        // text-overflow: the line may keep only part of this run, and the ellipsis is drawn once per line.
        int first = 0, kept = count;
        bool trimmed = false;
        if (_elAny && !_recolor)
        {
            int line = LineOf(f);
            if (line >= 0 && EllipsisFor(line))
            {
                TextKeep(f, out first, out int end, out _);
                kept = end - first;
                trimmed = kept != count;
                if (kept <= 0)
                {
                    if (f == _elLast)
                    {
                        DrawEllipsisOnce(f);
                    }

                    return;
                }
            }
        }

        if (_recolor && _hlFrom >= 0)
        {
            // A highlighted range (::spelling-error) draws only its own glyphs, so colour and shadows apply to the range and nothing else.
            ReadOnlySpan<int> cl = _tree.GlyphClusters(in run);
            int tstart = Math.Clamp(_tree.TextStartOf(f), 0, box.Text.Length);
            int lo = -1, hi = -1;
            for (int g = 0; g < count; g++)
            {
                int c = cl[g] - tstart;
                if (c >= _hlFrom && c < _hlTo)
                {
                    lo = lo < 0 ? g : lo;
                    hi = g;
                }
            }

            if (lo < 0)
            {
                return;
            }

            first = lo;
            kept = hi - lo + 1;
        }

        if (_gx.Length < count)
        {
            int size = Math.Max(count, _gx.Length * 2);
            _gx = new float[size];
            _gy = new float[size];
            _gc = new int[size];
        }

        ReadOnlySpan<double> xs = _tree.GlyphX(in run);
        ReadOnlySpan<double> ys = _tree.GlyphY(in run);
        ReadOnlySpan<int> clusters = _tree.GlyphClusters(in run);
        ReadOnlySpan<char> all = box.Text;
        int start = Math.Clamp(_tree.TextStartOf(f), 0, all.Length);
        int length = Math.Clamp(_tree.TextLengthOf(f), 0, all.Length - start);
        ReadOnlySpan<char> text = all.Slice(start, length);
        // A glyph's page position is the run origin plus its offset, added in single-precision floats by the backends. The same text split
        // into different runs (another inline markup around it) would otherwise land its glyphs a few millionths of a pixel apart, enough to
        // flip the rasterizer's rounding. Both parts are put on the 1/4096 px grid so the float sum is exact and depends only on the glyph's
        // exact position (and is exact while the position is under 4096 px).
        double gridOrigin = Q4096(_absX[f]);
        for (int k = 0; k < kept; k++)
        {
            _gx[k] = C(Q4096(_absX[f] + xs[first + k]) - gridOrigin);
            _gy[k] = C(ys[first + k]);
            // Clusters are offsets into the box's text; the list wants them relative to the run's text.
            _gc[k] = Math.Clamp(clusters[first + k] - start, 0, length);
        }

        double decoX0 = 0, decoX1 = 0;
        if (trimmed)
        {
            // Only the text that is still drawn stays the run's source text (and so its extracted text).
            int tmin = int.MaxValue, tmax = 0;
            for (int k = 0; k < kept; k++)
            {
                tmin = Math.Min(tmin, _gc[k]);
                tmax = Math.Max(tmax, _gc[k]);
            }

            int tend = length;
            for (int k = 0; k < count; k++)
            {
                int c = Math.Clamp(clusters[k] - start, 0, length);
                if (c > tmax && c < tend)
                {
                    tend = c;
                }
            }

            for (int k = 0; k < kept; k++)
            {
                _gc[k] -= tmin;
            }

            text = text.Slice(tmin, Math.Max(0, tend - tmin));
            decoX0 = _absX[f] + xs[first];
            decoX1 = _absX[f] + (first + kept < count ? xs[first + kept] : _tree.BorderBoxOf(f).Width);
        }

        // The mask of `background-clip: text` is the shape of the text and of everything painted as part of it (decorations, emphasis
        // marks, the ellipsis): all of it opaque, whatever its color, and without shadows (Backgrounds 4, background-clip).
        PaintColor color = _maskText ? PaintColor.Black : new(v.Color.R, v.Color.G, v.Color.B, v.Color.A);
        float ox = C(gridOrigin), oy = C(_baseY[f]);
        if (_recolor)
        {
            // Editing: the selected glyphs again in the ::selection color, clipped to the highlight by the caller.
            if (_recolorShadows is { } rs)
            {
                for (int k = rs.Length - 1; k >= 0; k--)
                {
                    DrawRun(Id2(f, 9, k), in run, ox + C(rs[k].OffsetX), oy + C(rs[k].OffsetY), rs[k].Color, kept, text, C(rs[k].Blur), first);
                }
            }

            if (_recolorColor.A > 0f)
            {
                DrawRun(_recolorId, in run, ox, oy, _recolorColor, kept, text, 0f, first);
            }

            return;
        }

        // Text Decoration 4 section 2.10.3 (text-decoration-skip-spaces, initial start end): spaces at the end of a line are not decorated. Only the
        // text of a list marker keeps spaces there (its white-space is pre), so that is where it shows.
        bool skipTail = false;
        if (!trimmed && _vertWidth < 0 && count > 0 && length > 0 && text[^1] == ' ' && v.Direction == DirectionKind.Ltr && IsMarkerText(box) && IsLastOnLine(f))
        {
            int tail = length;
            while (tail > 0 && text[tail - 1] == ' ')
            {
                tail--;
            }

            for (int k = 0; k < count; k++)
            {
                if (clusters[k] - start >= tail)
                {
                    skipTail = true;
                    decoX0 = _absX[f];
                    decoX1 = _absX[f] + xs[k];
                    break;
                }
            }
        }

        int decorators = CollectDecorators(f);
        _decoOverride = trimmed || skipTail || _vertWidth >= 0;
        _decoInkRange = skipTail && !trimmed; // only the trailing spaces are left out, so the ink skipping still sees the whole run
        _decoX = trimmed || skipTail ? decoX0 : 0;
        _decoW = trimmed || skipTail ? decoX1 - decoX0 : _vertWidth;
        // Text Decoration 4 §4: shadows first (the first one on top), then underline and overline, the text, then line-through. A shadow is
        // cast by the text and its decorations together.
        ShadowList shadows = v.TextShadow;
        for (int s = _maskText ? -1 : shadows.Count - 1; s >= 0; s--)
        {
            ShadowSpec sh = shadows.Items[s];
            PaintColor sc = ToColor(sh.Color, color);
            if (sc.IsTransparent)
            {
                continue;
            }

            // A shadow's offset is in the page's axes (CSS Text Decoration 4 §4), so inside the turned frame of vertical text it is turned back.
            double sx = _shadowTurn == 1 ? sh.OffsetY : _shadowTurn == 2 ? -sh.OffsetY : sh.OffsetX;
            double sy = _shadowTurn == 1 ? -sh.OffsetX : _shadowTurn == 2 ? sh.OffsetX : sh.OffsetY;
            if (decorators > 0)
            {
                PaintDecorationShadow(f, s, in run, decorators, under: true, sx, sy, sc, Math.Max(0, sh.Blur));
            }

            DrawRun(Id2(f, 7, s), in run, ox + C(sx), oy + C(sy), sc, kept, text, C(Math.Max(0, sh.Blur)), first, shadow: true);
            if (decorators > 0)
            {
                PaintDecorationShadow(f, s, in run, decorators, under: false, sx, sy, sc, Math.Max(0, sh.Blur));
            }
        }

        bool highlighted = !_recolor && !_maskText && CollectHighlights(f);
        if (highlighted)
        {
            ColorHighlightPieces(f, ToColor(v.Ext.FillColor, color));
            PaintHighlightBackgrounds(f, in run, ox, oy, gridOrigin, first, kept, start, length);
            PaintHighlightDecorations(f, in run, decorators, color, true);
        }
        else if (decorators > 0)
        {
            PaintDecorations(f, in run, decorators, color, true);
        }

        if (highlighted)
        {
            PaintHighlightedGlyphs(f, in run, ox, oy, gridOrigin, first, kept, start, length);
        }
        else if (_selFgFrom >= 0 && !_maskText && !trimmed && SelectedGlyphWindow(in run, first, kept, start, out int selLo, out int selHi))
        {
            // Selected text (::selection { color }): the glyphs inside the highlight are drawn in its color instead of the text's, and the rest as usual,
            // so no glyph is drawn twice and no edge of the text's own color shows around the selected one.
            PaintColor fill = ToColor(v.Ext.FillColor, color);
            DrawGlyphWindow(Id(f, 2), in run, f, ox, oy, gridOrigin, first, selLo, start, length, fill);
            DrawGlyphWindow(Id2(f, 44, 0), in run, f, ox, oy, gridOrigin, selLo, selHi + 1, start, length, _selFg);
            DrawGlyphWindow(Id2(f, 44, 1), in run, f, ox, oy, gridOrigin, selHi + 1, first + kept, start, length, fill);
            for (int k = 0; k < kept; k++)
            {
                _gx[k] = C(Q4096(_absX[f] + xs[first + k]) - gridOrigin);
                _gy[k] = C(ys[first + k]);
                _gc[k] = Math.Clamp(clusters[first + k] - start, 0, length);
            }
        }
        else
        {
            DrawRun(_maskText ? Id2(f, PartTextMask, _maskLayer) : Id(f, 2), in run, ox, oy, _maskText ? color : ToColor(v.Ext.FillColor, color), kept, text, 0f, first);
        }

        PaintControlCharacters(f, v.FontSize, in run, text, kept, first, xs, ox, oy, color);
        if (v.Ext.EmphasisShape != 0 && run.Wait is not { Blocked: true })
        {
            // text-fit draws the run at a used size: the marks are sized from it, as the text is.
            ComputedValues used = v;
            if (v.Ext.TextFit != 0)
            {
                used.FontSize = run.FontSize;
            }

            PaintEmphasis(f, in used, in run, kept, first, xs, ox, oy, text, color);
        }

        if (highlighted)
        {
            PaintHighlightDecorations(f, in run, decorators, color, false);
        }
        else if (decorators > 0)
        {
            PaintDecorations(f, in run, decorators, color, false);
        }

        _decoOverride = false;
        if (_elAny && f == _elLast && _elActive && !_recolor)
        {
            // The ellipsis follows the last content of the line, so it comes last in the list too.
            DrawEllipsisOnce(f);
        }
    }

    // The glyphs of the run's window [first, first + kept) whose text the selection colors, as indexes into the run: false when they are not one stretch.
    private bool SelectedGlyphWindow(in GlyphRun run, int first, int kept, int start, out int lo, out int hi)
    {
        ReadOnlySpan<int> clusters = _tree.GlyphClusters(in run);
        lo = hi = -1;
        int matches = 0;
        for (int g = first; g < first + kept; g++)
        {
            int c = clusters[g] - start;
            if (c >= _selFgFrom && c < _selFgTo)
            {
                lo = lo < 0 ? g : lo;
                hi = g;
                matches++;
            }
        }

        return matches > 0 && hi - lo + 1 == matches;
    }

    // Draws the glyphs g0 to g1 (exclusive) of a run as one item that carries only their part of the text.
    private void DrawGlyphWindow(ItemId id, in GlyphRun run, int f, float ox, float oy, double gridOrigin, int g0, int g1, int start, int length, PaintColor color, float blur = 0f, bool shadow = false)
    {
        int n = g1 - g0;
        if (n <= 0)
        {
            return;
        }

        ReadOnlySpan<double> xs = _tree.GlyphX(in run);
        ReadOnlySpan<double> ys = _tree.GlyphY(in run);
        ReadOnlySpan<int> clusters = _tree.GlyphClusters(in run);
        int tmin = int.MaxValue, tmax = 0;
        for (int k = 0; k < n; k++)
        {
            _gx[k] = C(Q4096(_absX[f] + xs[g0 + k]) - gridOrigin);
            _gy[k] = C(ys[g0 + k]);
            int c = Math.Clamp(clusters[g0 + k] - start, 0, length);
            _gc[k] = c;
            tmin = Math.Min(tmin, c);
            tmax = Math.Max(tmax, c);
        }

        int tend = length;
        for (int k = 0; k < clusters.Length; k++)
        {
            int c = Math.Clamp(clusters[k] - start, 0, length);
            if (c > tmax && c < tend)
            {
                tend = c;
            }
        }

        for (int k = 0; k < n; k++)
        {
            _gc[k] -= tmin;
        }

        ReadOnlySpan<char> all = _boxes.Make(_tree.BoxOf(f)).Text;
        int s0 = Math.Clamp(start, 0, all.Length);
        ReadOnlySpan<char> text = all.Slice(s0, Math.Clamp(length, 0, all.Length - s0)).Slice(tmin, Math.Max(0, tend - tmin));
        DrawRun(id, in run, ox, oy, color, n, text, blur, g0, shadow);
    }

    // CSS Text 3 §4.1.1: a control character other than a tab or a segment break is not removed or hidden; it is shown. A face has no
    // glyph worth showing for it, so a hollow box the width of its advance stands for it.
    private void PaintControlCharacters(int f, double fontSize, in GlyphRun run, ReadOnlySpan<char> text, int kept, int first, ReadOnlySpan<double> xs, float ox, float oy, PaintColor color)
    {
        if (run.Wait is { Blocked: true })
        {
            return;
        }

        // Most text has nothing to show: a quick look at the run's text for anything below a space or above DEL saves testing every glyph.
        bool any = false;
        foreach (char ch in text)
        {
            if (ch < ' ' || ch >= '\u007F')
            {
                any = true;
                break;
            }
        }

        if (!any)
        {
            return;
        }

        int index = 0;
        for (int k = 0; k < kept; k++)
        {
            int c = _gc[k];
            if ((uint)c >= (uint)text.Length || !(IsShownControl(text[c]) || (text[c] == '\uFFFD' && _tree.GlyphIds(in run)[first + k] == 0)) || (k > 0 && _gc[k - 1] == c))
            {
                continue;
            }

            double x0 = xs[first + k];
            double x1 = first + k + 1 < xs.Length ? xs[first + k + 1] : x0 + (fontSize * 0.5);
            double w = Math.Max(x1 - x0, fontSize * 0.25);
            float size = (float)fontSize;
            var r = new RectF(ox + C(x0) + (size * 0.05f), oy - (size * 0.7f), (float)w - (size * 0.1f), size * 0.7f);
            if (r.IsEmpty)
            {
                continue;
            }

            var side = new BorderSide(1f, BorderStyle.Solid, color);
            _list.DrawBorder(Id2(f, 40, index++), r, CornerRadii.Zero, side, side, side, side);
        }
    }

    private static bool IsShownControl(char c) => (c < ' ' && c is not ('\t' or '\n' or '\r')) || (c >= '\u007F' && c <= '\u009F');

    // Chrome 156 paints a horizontal text run with its baseline on a whole device pixel row (the grid tests that spread free space as thirds
    // of a pixel need it: 17.33 + 8 paints at 25). Whole-pixel baselines are unchanged. The row is a device pixel row, so at a device pixel
    // ratio of 2 the baseline may stand on a half CSS pixel (a bitmap glyph strike is drawn on exactly those rows).
    private float SnapBaseline(float oy) => (float)(Math.Round(oy * _dpr, MidpointRounding.AwayFromZero) / _dpr);

    private void DrawRun(ItemId id, in GlyphRun run, float ox, float oy, PaintColor color, int count, ReadOnlySpan<char> text, float blur, int firstGlyph = 0, bool shadow = false)
    {
        // A run drawn at size 0 (font-size-adjust: 0, CSS Fonts 5 §2.5) has no ink and the list refuses it.
        if (!(run.FontSize > 0))
        {
            return;
        }

        // Text waiting for a font in its block period has no ink, shadows included (CSS Fonts 4 section 4.9).
        if (run.Wait is { Blocked: true })
        {
            return;
        }

        // A face with colour layers (COLR version 0) draws each glyph as its layers, in the palette font-palette selects.
        if (shadow && (ColorGlyphLayers.For(run.Face) is not null || ColorBitmapGlyphs.HasBitmaps(run.Face)))
        {
            DrawColorShadow(id, in run, ox, oy, color, blur, count, text, firstGlyph);
            return;
        }

        if (blur <= 0f && ColorGlyphLayers.For(run.Face) is { } layers)
        {
            DrawColorRun(id, in run, layers, ox, oy, color, count, text, firstGlyph);
            return;
        }

        // The list refuses a blur beyond its coordinate range; a blur that wide paints nothing visible anyway, so it is cut to the limit.
        blur = Math.Min(blur, 1e6f);
        if (run.Upright && _shadowTurn == 1 && _scopes + 2 < MaxScopes)
        {
            DrawUprightRun(id, in run, ox, oy, color, count, text, blur, firstGlyph);
            return;
        }

        if ((run.SyntheticSlant > 0f) && blur <= 0f && _scopes + 2 < MaxScopes)
        {
            DrawSyntheticRun(id, in run, ox, oy, color, count, text, firstGlyph);
            return;
        }

        _list.DrawGlyphRun(
            id,
            run.Face,
            (float)run.FontSize,
            ox,
            SnapBaseline(oy),
            color,
            _tree.GlyphIds(in run).Slice(firstGlyph, count),
            _gx.AsSpan(0, count),
            _gy.AsSpan(0, count),
            _gc.AsSpan(0, count),
            text,
            run.RightToLeft,
            blur,
            run.SyntheticBold);
    }

    // CSS Fonts 4 §9: the palette a text run uses. normal is the font's first palette; light and dark the first it marks for that background;
    // a dashed name the base-palette of the @font-palette-values rule for the family, with its override-colors laid over it.
    private int ResolvePalette(ColorGlyphLayers layers, OneFont.FontFace face, out PaletteRule? rule)
    {
        rule = null;
        string? name = _paletteName;
        if (name is null)
        {
            return 0;
        }

        if (name == "light" || name == "dark")
        {
            return layers.FirstPaletteFor(name == "dark");
        }

        rule = _fonts?.Catalog.FindPaletteRule(name, _paletteFamilies, _fonts.Catalog.FamilyOfFace(face));
        if (rule is null)
        {
            return 0;
        }

        int b = rule.BasePalette;
        if (b == PaletteRule.BaseLight || b == PaletteRule.BaseDark)
        {
            return layers.FirstPaletteFor(b == PaletteRule.BaseDark);
        }

        return b >= 0 && b < layers.PaletteCount ? b : 0;
    }

    private void DrawColorRun(ItemId id, in GlyphRun run, ColorGlyphLayers layers, float ox, float oy, PaintColor color, int count, ReadOnlySpan<char> text, int firstGlyph)
    {
        int palette = ResolvePalette(layers, run.Face, out PaletteRule? rule);
        ReadOnlySpan<int> ids = _tree.GlyphIds(in run).Slice(firstGlyph, count);
        if (_zeroClusters.Length < 1)
        {
            _zeroClusters = new int[64];
        }

        for (int j = 0; j < count; j++)
        {
            // The glyph's own text, so extraction still reads it once; the layers after the first carry none.
            int from = _gc[j];
            int to = j + 1 < count ? _gc[j + 1] : text.Length;
            ReadOnlySpan<char> own = from >= 0 && to >= from && to <= text.Length ? text.Slice(from, to - from) : default;
            if (layers.HasPaints && TryDrawPaintGraph(id, in run, layers, ids[j], _gx[j], _gy[j], ox, oy, color, palette, rule, j))
            {
                // The graph draws no glyph, so a clear run keeps the text for extraction (PDF /ToUnicode, /ActualText, search).
                if (own.Length > 0)
                {
                    _layerGlyph[0] = ids[j];
                    var carrier = new ItemId(unchecked((id.Value ^ 0x5F00000000000000UL) + ((ulong)(uint)j * 0x9E3779B97F4A7C15UL)));
                    // Drawn at opacity 0: nothing shows, and the PDF keeps it as selectable text.
                    // Not the carrier's neighbour (xor 1): the carrier of the next fragment of the box is exactly that value.
                    _list.PushGroup(new ItemId(carrier.Value ^ 0x0500000000000000UL), 0f);
                    _list.DrawGlyphRun(carrier, run.Face, (float)run.FontSize, ox, oy, color, _layerGlyph, _gx.AsSpan(j, 1), _gy.AsSpan(j, 1), _zeroClusters.AsSpan(0, 1), own, run.RightToLeft, 0f, run.SyntheticBold);
                    _list.PopGroup();
                }

                continue;
            }

            bool baseLayers = layers.TryGetLayers(ids[j], out int first, out int n);
            for (int k = 0; k < (baseLayers ? n : 1); k++)
            {
                int glyph = ids[j];
                PaintColor c = color;
                if (baseLayers)
                {
                    layers.GetLayer(first + k, out glyph, out int entry);
                    if (entry != 0xFFFF)
                    {
                        c = PaletteColor(layers, palette, rule, entry, color);
                    }
                }

                if (c.IsTransparent)
                {
                    continue;
                }

                _layerGlyph[0] = glyph;
                // Mixed, not xor-ed in the low bits: the ids of two runs of one text differ in exactly those bits.
                var layerId = new ItemId(unchecked((id.Value ^ 0x5C00000000000000UL) + ((ulong)(uint)j * 0x9E3779B97F4A7C15UL) + ((ulong)(uint)k * 0xBF58476D1CE4E5B9UL)));
                _list.DrawGlyphRun(layerId, run.Face, (float)run.FontSize, ox, oy, c, _layerGlyph, _gx.AsSpan(j, 1), _gy.AsSpan(j, 1), _zeroClusters.AsSpan(0, 1), k == 0 ? own : default, run.RightToLeft, 0f, run.SyntheticBold);
            }
        }
    }

    // What tells the items around one colour shadow apart from the run that names it. Only the top byte differs: the low bits are the shadow's
    // place in text-shadow, so changing those would give one shadow the ids of another.
    private const ulong ShadowBlurId = 0x5D00000000000000UL, ShadowMaskId = 0x5900000000000000UL,
        ShadowLayerId = 0x5700000000000000UL, ShadowFillId = 0x5400000000000000UL;

    // CSS Text Decoration 4 section 4: a text shadow is the glyphs' shape in the shadow color, whatever colors the glyphs themselves have. A colour
    // glyph is drawn as the coverage of a mask, and the shadow color fills the mask, so overlapping layers do not add up and a bitmap glyph (whose
    // pixels the backend draws) gets the same silhouette as one built of paints. The blur (a standard deviation of half the radius) is a filter over it.
    private void DrawColorShadow(ItemId id, in GlyphRun run, float ox, float oy, PaintColor color, float blur, int count, ReadOnlySpan<char> text, int firstGlyph)
    {
        if (_scopes + 6 >= MaxScopes || count <= 0)
        {
            return;
        }

        int before = _scopes;
        if (blur > 0f)
        {
            _list.PushFilter(new ItemId(unchecked(id.Value ^ ShadowBlurId)), [new FilterOp(FilterOpKind.Blur, Math.Min(blur, 1e6f) / 2f)]);
            _scopes++;
        }

        _list.PushMask(new ItemId(unchecked(id.Value ^ ShadowMaskId)));
        _scopes++;
        _list.PushMaskLayer(new ItemId(unchecked(id.Value ^ ShadowLayerId)), MaskLayerMode.Alpha, MaskCompositeOp.Add);
        _scopes++;
        DrawRun(id, in run, ox, oy, new PaintColor(0, 0, 0, 1), count, text, 0f, firstGlyph);
        _list.PopMaskLayer();
        _scopes--;

        // The box the glyphs can reach: from a little before the first to a little after the last, and from above the ascent to below the descent.
        float em = (float)run.FontSize, x0 = float.MaxValue, x1 = float.MinValue;
        for (int i = 0; i < count; i++)
        {
            x0 = Math.Min(x0, _gx[i]);
            x1 = Math.Max(x1, _gx[i]);
        }

        _list.FillRect(new ItemId(unchecked(id.Value ^ ShadowFillId)), new RectF(ox + x0 - em, oy - (1.6f * em), (x1 - x0) + (3f * em), 2.4f * em), OneRender.Painting.Paint.FromColor(color));
        _list.PopMask();
        _scopes--;
        if (_scopes > before)
        {
            _list.PopFilter();
            _scopes--;
        }
    }

    private static PaintColor PaletteColor(ColorGlyphLayers layers, int palette, PaletteRule? rule, int entry, PaintColor fallback)
    {
        if (rule is not null)
        {
            for (int i = rule.Overrides.Count - 1; i >= 0; i--)
            {
                if (rule.Overrides[i].Entry == entry)
                {
                    return rule.Overrides[i].Color;
                }
            }
        }

        return layers.TryGetColor(palette, entry, out byte r, out byte g, out byte b, out byte a)
            ? new PaintColor(r / 255f, g / 255f, b / 255f, a / 255f)
            : fallback;
    }

    private int[] _zeroClusters = new int[64];
    private float[] _ux = new float[64], _uy = new float[64];

    // CSS Writing Modes 4 section 5.1: glyphs that stand upright in a vertical line. The line is laid out and drawn in a frame turned a
    // quarter turn, so the glyphs are drawn at their page offsets from the run's origin and the frame's turn is undone around that origin:
    // a glyph at frame offset (x, y) lies at page offset (-y, x), and the transform maps it back to the frame, leaving the shape unturned.
    private void DrawUprightRun(ItemId id, in GlyphRun run, float ox, float oy, PaintColor color, int count, ReadOnlySpan<char> text, float blur, int firstGlyph)
    {
        if (_ux.Length < count)
        {
            _ux = new float[Math.Max(count, _ux.Length * 2)];
            _uy = new float[_ux.Length];
        }

        for (int k = 0; k < count; k++)
        {
            _ux[k] = -_gy[k];
            _uy[k] = _gx[k];
        }

        // A synthetic oblique of an upright glyph (a negative angle too, unlike a horizontal line) is a vertical skew of the page about the
        // line's axis through the run's origin. In the turned frame that is the same matrix as a horizontal line's slant, applied outside the
        // quarter turn that stands the glyphs up.
        bool slant = run.SyntheticSlant != 0f && _scopes + 3 < MaxScopes;
        if (slant)
        {
            float k = (float)Math.Tan(run.SyntheticSlant * Math.PI / 180);
            // The shear holds still the glyphs' central baseline, midway between the face's ascent and descent, which lies that far above
            // the alphabetic baseline the run's origin is on.
            FontFaceMetrics(run.Face, out double upem, out double asc, out _, out _, out _, out _);
            double desc = Math.Abs(run.Face.Metrics.Descender);
            float centre = (float)((asc - desc) / 2 * run.FontSize / upem);
            _list.PushTransform(new ItemId(id.Value ^ 0x5600000000000000UL), new System.Numerics.Matrix3x2(1, 0, -k, 1, k * (oy - centre), 0));
            _scopes++;
        }

        _list.PushTransform(new ItemId(id.Value ^ 0x5500000000000000UL), new System.Numerics.Matrix3x2(0, -1, 1, 0, ox - oy, oy + ox));
        _scopes++;
        _list.DrawGlyphRun(id, run.Face, (float)run.FontSize, ox, oy, color, _tree.GlyphIds(in run).Slice(firstGlyph, count), _ux.AsSpan(0, count), _uy.AsSpan(0, count), _gc.AsSpan(0, count), text, run.RightToLeft, blur, run.SyntheticBold);
        _list.PopTransform();
        _scopes--;
        if (slant)
        {
            _list.PopTransform();
            _scopes--;
        }
    }

    // CSS Fonts 4 §5.2 synthesis, as Chrome 156 does it: an oblique shear of tan(14 degrees) about the baseline, and bold by
    // emboldening the outline by 1/24 of the size at 9 px and below down to 1/32 at 36 px and above. Bold is a flag on the run; the
    // backend draws it, so the text is in the list once and extraction sees it exactly once.
    private void DrawSyntheticRun(ItemId id, in GlyphRun run, float ox, float oy, PaintColor color, int count, ReadOnlySpan<char> text, int firstGlyph)
    {
        bool slant = run.SyntheticSlant > 0f;
        if (slant)
        {
            float k = (float)Math.Tan(run.SyntheticSlant * Math.PI / 180);
            _list.PushTransform(new ItemId(id.Value ^ 0x5300000000000000UL), new System.Numerics.Matrix3x2(1, 0, -k, 1, k * oy, 0));
            _scopes++;
        }

        _list.DrawGlyphRun(id, run.Face, (float)run.FontSize, ox, oy, color, _tree.GlyphIds(in run).Slice(firstGlyph, count), _gx.AsSpan(0, count), _gy.AsSpan(0, count), _gc.AsSpan(0, count), text, run.RightToLeft, 0f, run.SyntheticBold);
        if (slant)
        {
            _list.PopTransform();
            _scopes--;
        }
    }

    // Text Decoration 4 §2.1: a decoration is drawn by the box that declares it across all of its in-flow inline text, and by no
    // box further out; it does not reach into inline-blocks, floats or absolutely positioned boxes, which become decorating boxes
    // of their own only through their own style. Walking up from the text, every box up to and including the first block
    // container (anonymous wrappers excepted) contributes.
    private int CollectDecorators(int f)
    {
        int n = 0;
        int p = _tree.ParentOf(f);
        for (int steps = 0; p >= 0 && steps < 4096 && n < MaxDecorators; steps++, p = _tree.ParentOf(p))
        {
            if ((FragmentKind)_tree.KindOf(p) != FragmentKind.Box)
            {
                continue;
            }

            Box b = _boxes.Make(_tree.BoxOf(p));
            // CSS Ruby 1 section 3 and Text Decoration 4 section 2.1: a ruby column is part of the text around it, so decorations reach
            // its base text; its annotations take none from outside.
            if ((b.Flags & BoxTraits.RubyColumn) != 0)
            {
                continue;
            }

            if (b.Context == FormattingContext.TableRow && (b.Flags & (BoxTraits.RubyPart | BoxTraits.RubyBaseRow)) == BoxTraits.RubyPart)
            {
                break;
            }

            if (b.Values.TextDecorationLine != TextDecorationLines.None)
            {
                _decoratorBoxes[n] = b.Index;
                _decorators[n++] = p;
            }

            // A block inside an inline box splits the inline around it; the inline's fragments are not ancestors of the block's, but its
            // decoration still reaches the block's text (Text Decoration 3 section 2: every in-flow child of the decorating box).
            if (b.Kind == BoxKind.Container && !b.IsAtomicInline && (b.Flags & BoxTraits.RubyPart) == 0 && b.Values.Floating == FloatKind.None && b.Values.Position is not (PositionKind.Absolute or PositionKind.Fixed))
            {
                // Walk the styled parents: the inline elements the block sits in, whose pieces are in sibling anonymous blocks.
                StyledNode boxParent = b.Parent.IsNull ? default : b.Parent.Node;
                StyledNode sn = b.Node.IsNull ? default : b.Node.Parent;
                for (int up = 0; !sn.IsNull && (boxParent.IsNull || sn.Index != boxParent.Index) && up < 256 && n < MaxDecorators; up++, sn = sn.Parent)
                {
                    Box a = _boxes.PrincipalBox(sn);
                    if (a.IsNull || a.Kind != BoxKind.Inline)
                    {
                        break;
                    }

                    if (a.Values.TextDecorationLine != TextDecorationLines.None)
                    {
                        _decoratorBoxes[n] = a.Index;
                        _decorators[n++] = p;
                    }
                }
            }

            // Text Decoration 3 §2: a decoration propagates to every in-flow descendant box, block-level ones included, but not into
            // floats, absolutely positioned boxes or atomic inlines such as inline blocks.
            if (b.IsAtomicInline || b.Values.Floating != FloatKind.None || b.Values.Position is PositionKind.Absolute or PositionKind.Fixed)
            {
                break;
            }
        }

        return n;
    }

    // The decorations of one run as one of its text shadows: moved, in the shadow's color, and blurred as it is.
    private double _decoShadowX, _decoShadowY;
    private PaintColor _decoShadowColor;
    private int _decoShadow; // the shadow's place in the list, plus one; 0 outside a shadow

    private void PaintDecorationShadow(int f, int shadow, in GlyphRun run, int decorators, bool under, double x, double y, PaintColor color, double blur)
    {
        (_decoShadow, _decoShadowX, _decoShadowY, _decoShadowColor) = (shadow + 1, x, y, color);
        if (blur > 0)
        {
            _list.PushFilter(Id2(f, 46, (shadow * 2) + (under ? 0 : 1)), [new FilterOp(FilterOpKind.Blur, (float)Math.Min(blur, 1e6) / 2f)]);
        }

        PaintDecorations(f, in run, decorators, color, under);
        if (blur > 0)
        {
            _list.PopFilter();
        }

        _decoShadow = 0;
    }

    private void PaintDecorations(int f, in GlyphRun run, int decorators, PaintColor textColor, bool under)
    {
        FontFaceMetrics(run.Face, out double runUpem, out double runAsc, out double runUlPos, out double runUlThick, out _, out _);
        double fsRun = run.FontSize;
        double ownFs = _boxes.Make(_tree.BoxOf(f)).Values.FontSize;
        double runAdjust = ownFs > 0 && fsRun > 0 ? fsRun / ownFs : 1;
        double x = _decoOverride ? _decoX : _absX[f];
        double w = _decoOverride ? _decoW : _tree.BorderBoxOf(f).Width;
        if (!(w > 0))
        {
            return;
        }

        // CSS Text Decoration 3 section 2: a block's decoration reaches the lines of a block inside it through that block's root inline box,
        // whose font then gives the line its size and position.
        int lineBlock = _tree.ParentOf(f);
        for (int steps = 0; lineBlock >= 0 && steps < 4096 && ((FragmentKind)_tree.KindOf(lineBlock) != FragmentKind.Box || _boxes.Make(_tree.BoxOf(lineBlock)).Kind != BoxKind.Container); steps++)
        {
            lineBlock = _tree.ParentOf(lineBlock);
        }

        // The outermost box's lines are painted first, so an inner box's lie on top of them (CSS Text Decoration 4 section 2).
        for (int d = decorators - 1; d >= 0; d--)
        {
            Box b = _boxes.Make(_decoratorBoxes[d]);
            ref readonly ComputedValues dv = ref (_decoStyle is null ? ref b.Values : ref _decoStyle.Values);
            ref readonly ComputedValues metrics = ref _decoStyle is null && b.Kind == BoxKind.Container && lineBlock >= 0 && _decorators[d] != lineBlock ? ref _boxes.Make(_tree.BoxOf(lineBlock)).Values : ref dv;

            // Text Decoration 3 §2.2: the decorations of one decorating box share one thickness and position on a line, those of its own
            // font and baseline, however small or raised the text they run under.
            double fs = metrics.FontSize > 0 ? metrics.FontSize : fsRun;

            // Text Decoration 3 §2.2: the thickness and position come from the decorating box's primary font, so a run drawn in a fallback face
            // (an emoji among Latin text) continues the same line instead of having one of its own.
            double upem = runUpem, asc = runAsc, ulPos = runUlPos, ulThick = runUlThick;
            double adjust = runAdjust;
            if (FormMetrics.PrimaryFace(_fonts, in metrics) is { } primary && !ReferenceEquals(primary, run.Face))
            {
                FontFaceMetrics(primary, out upem, out asc, out ulPos, out ulThick, out _, out _);
                adjust = 1;
            }

            // A line of a given thickness under text-fit with a factor per line stays where the decorating block's computed size puts it; otherwise
            // position and thickness follow the size the text is used at.
            if (dv.Ext.TextFit >> 2 != 0 && dv.FontSize > 0 && dv.TextDecorationThickness.Kind == LengthKind.Px)
            {
                adjust = 1;
            }

            // The font's own measures (thickness, position, glyph outlines) are those of the size the glyphs are drawn at, which differs from the
            // decorating box's font size by the face's size-adjust and by font-size-adjust (CSS Fonts 5 §2.5, CSS Fonts 4 size-adjust); em and
            // percentage lengths still follow the font size itself.
            double scale = fs * adjust / upem;
            double baseline = DecoratorBaseline(f, in run, _decorators[d]);
            _waveOrigin = _decoStyle is null && !_decoPiece ? _absX[_decorators[d]] : _decoX;
            PaintColor color = _maskText ? PaintColor.Black : _decoForce ?? ToColor(dv.TextDecorationColor, new PaintColor(dv.Color.R, dv.Color.G, dv.Color.B, dv.Color.A));
            if (color.IsTransparent)
            {
                continue;
            }

            TextDecorationLines lines = dv.TextDecorationLine;
            double lx = x, lw = w;
            bool inset = !(IsZeroLength(dv.Ext.InsetStart) && IsZeroLength(dv.Ext.InsetEnd));
            double thick = dv.TextDecorationThickness.Kind switch
            {
                LengthKind.Px => dv.TextDecorationThickness.Value,
                LengthKind.Percent => dv.TextDecorationThickness.Value / 100 * fs,
                LengthKind.Calc => dv.TextDecorationThickness.Resolve(fs),
                _ => 0,
            };
            if (!(thick > 0))
            {
                // from-font: the font's own thickness, at least a device pixel (Text Decoration 4 §2.3). auto: Chrome 156 draws a tenth of
                // the font size, in whole CSS px (probed at 15, 28, 30 and 32 px: 1, 2, 3 and 3 px, where the font's thickness would give 1, 2, 2
                // and 2), and not less than the font's own.
                double fromFont = Math.Max(ulThick * scale, 1.0 / _dpr);
                thick = dv.TextDecorationThickness.Kind == LengthKind.Normal
                    ? Math.Max(1, Math.Round(ulThick * scale * _dpr, MidpointRounding.AwayFromZero)) / _dpr
                    : Math.Max(fromFont, Math.Floor(fs * adjust / 10));
            }
            else
            {
                // CSS Values 4 section 6.4: a line's thickness is whole device pixels, and a thickness that is not zero is at least one.
                thick = Math.Max(1, Math.Round(thick * _dpr, MidpointRounding.AwayFromZero)) / _dpr;
            }

            if (inset)
            {
                ApplyDecorationInset(f, _decorators[d], in dv, x, w, thick, out lx, out lw);
                if (!(lw > 0))
                {
                    continue;
                }
            }

            // Text Decoration 4 §3.3: in vertical text `left` and `right` pick the side of the text the underline is on. Text is drawn in a
            // frame turned a quarter turn, whose under side is the page's left; the other side is the frame's over
            // side, and there the overline takes the under side.
            bool flipSides = false;
            bool verticalMode = false;
            bool autoSide = false;
            if (_vertWidth >= 0 && dv.WritingMode is WritingModeKind.VerticalRl or WritingModeKind.VerticalLr && dv.TextOrientation != TextOrientationKind.Sideways)
            {
                // Vertical typographic mode. Left and right are "treated as auto" elsewhere (sideways text is set on the alphabetic baseline). Auto
                // is the under side, the left, except for the languages that underline vertical text on its right: Japanese, Korean and
                // Mongolian (as the css-text-decor tests ask; Chinese and unmarked text keep the left).
                TextUnderlinePositionKind sideWanted = dv.TextUnderlinePosition & (TextUnderlinePositionKind.Left | TextUnderlinePositionKind.Right);
                if (sideWanted == TextUnderlinePositionKind.Auto)
                {
                    autoSide = true;
                    string lang = _boxes.Styled.LanguageOf(_boxes.Make(_decoratorBoxes[d]).Node.Index);
                    bool rightHanded = lang.StartsWith("ja", StringComparison.OrdinalIgnoreCase) || lang.StartsWith("ko", StringComparison.OrdinalIgnoreCase) || lang.StartsWith("mn", StringComparison.OrdinalIgnoreCase);
                    sideWanted = rightHanded ? TextUnderlinePositionKind.Right : TextUnderlinePositionKind.Left;
                }

                flipSides = sideWanted == TextUnderlinePositionKind.Right;
                verticalMode = true;
            }

            if (under && (lines & TextDecorationLines.Underline) != 0)
            {
                double top;
                // Left and right place the underline only in upright or mixed vertical text (CSS Text Decoration 4 section 2.8).
                ref readonly ComputedValues v0 = ref _boxes.Make(_tree.BoxOf(f)).Values;
                Length off = dv.TextUnderlineOffset;
                double offPx = off.Kind == LengthKind.Px ? off.Value : off.Kind == LengthKind.Calc ? off.Resolve(fs) : off.Kind == LengthKind.Percent ? off.Value / 100 * fs * (v0.Ext.TextFit != 0 && v0.FontSize > 0 ? fsRun / v0.FontSize : 1) : 0; // a percentage is of the size the text is used at
                if (flipSides)
                {
                    // Aligned as `under` but to the over edge of the text: just outside the ascent line, the offset moving it further out.
                    top = baseline - (asc * scale) - thick - offPx;
                }
                else if (off.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc)
                {
                    top = baseline + offPx;
                }
                else if ((dv.TextUnderlinePosition & TextUnderlinePositionKind.Under) != 0 && !verticalMode)
                {
                    // In a vertical typographic mode `under` is the left or right side itself, which the sides above already place.
                    top = baseline + (asc > 0 ? Math.Abs(fs * 0.2) : 0);
                }
                else
                {
                    // In a vertical typographic mode a wider line grows away from the text, from the position the font's own thickness would
                    // have centred it at; in horizontal text the centred form is what Chrome 156 draws.
                    double centred = verticalMode ? Math.Max(ulThick * scale, 1.0 / _dpr) : thick;
                    top = baseline - (ulPos * scale) - (centred / 2);
                    if (!verticalMode && (dv.TextUnderlinePosition & TextUnderlinePositionKind.FromFont) != 0)
                    {
                        // CSS Text Decoration 4 section 2.8: the position the font's own metrics give, the top of its underline.
                        top = baseline - (FromFontUnderlinePosition(run.Face, in metrics) * scale);
                    }
                    else if (!verticalMode && dv.TextDecorationThickness.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc)
                    {
                        // A line of a given thickness starts half of it below the baseline and grows away from the text (Chrome 156, probed
                        // with the packaged fonts at sizes 10 to 96 px).
                        top = baseline + (Math.Max(1, Math.Ceiling(thick * _dpr / 2)) / _dpr);
                    }
                    if (verticalMode && autoSide && !run.Upright)
                    {
                        // With the side left to auto, sideways glyphs in vertical text have the under side of their own frame: the line goes at the edge of the em box
                        // (the descent line), outside the glyphs, as it does when the font's underline lies beyond the ink.
                        top = Math.Max(top, baseline - (2 * ulPos * scale));
                    }
                }

                DrawInkLine(f, d * 3, in run, in dv, lx, top, lw, thick, baseline, scale, color);
            }

            if (under && (lines & TextDecorationLines.Overline) != 0)
            {
                // Chrome 156 (probes at 15 and 28 px): the line sits above the ascent, its bottom edge on the ascent line.
                // When the underline is on the right the overline takes the left, where an underline would sit (Text Decoration 4 section 3.3).
                DrawInkLine(f, (d * 3) + 1, in run, in dv, lx, flipSides ? baseline - (ulPos * scale) - (thick / 2) : baseline - (asc * scale) - thick, lw, thick, baseline, scale, color);
            }

            if (!under && (lines & TextDecorationLines.LineThrough) != 0)
            {
                // Chrome 156 measured at 15 and 28 px with Liberation Sans: a line-through has the underline's thickness and its center
                // lies about 0.36 of the ascent above the baseline; the font's strikeout record is not used.
                double top = baseline - (asc * scale * 0.36) - (thick / 2);
                DrawDecorationLine(f, (d * 3) + 2, lx, top, lw, thick, dv.TextDecorationStyle, color);
            }
        }

        _waveOrigin = double.NaN;
        _ = textColor;
    }

    private double FromFontUnderlinePosition(FontFace run, in ComputedValues decorating)
    {
        FontFace face = FormMetrics.PrimaryFace(_fonts, in decorating) ?? run;
        return face.Metrics.UnderlinePosition * (double)run.Metrics.UnitsPerEm / Math.Max(1, (int)face.Metrics.UnitsPerEm);
    }

    private static double Q4096(double v) => Math.Round(v * 4096) / 4096;

    private double DecoratorBaseline(int f, in GlyphRun run, int decorator)
    {
        // A block decorates along the baseline of each line; an inline box along its own, which is the text's unless it is raised or
        // lowered by a descendant's vertical-align.
        if (_boxes.Make(_tree.BoxOf(decorator)).Kind != BoxKind.Inline)
        {
            if (_vertWidth >= 0)
            {
                // Vertical text is drawn in its own turned frame, where the line's page-space baseline means nothing; the run's is set.
                return _baseY[f];
            }

            for (int p = _tree.ParentOf(f), steps = 0; p >= 0 && steps < 4096; p = _tree.ParentOf(p), steps++)
            {
                if ((FragmentKind)_tree.KindOf(p) == FragmentKind.Line)
                {
                    return _baseY[p];
                }
            }

            return _baseY[f];
        }

        int best = f;
        for (int p = _tree.ParentOf(f), steps = 0; p >= 0 && p != decorator && steps < 4096; p = _tree.ParentOf(p), steps++)
        {
            if ((FragmentKind)_tree.KindOf(p) != FragmentKind.Box)
            {
                continue;
            }

            // The text sits on the baseline of the decorator's own box when no box in between moves it; find the first text fragment
            // of the decorator that no box in between moves.
            Box inner = _boxes.Make(_tree.BoxOf(p));
            if (inner.Values.VerticalAlign != VerticalAlignKind.Baseline)
            {
                best = -1;
                break;
            }
        }

        // Glyph positions carry the raise or lowering of the box they belong to; a box between the text and the decorator that moved it is not
        // the decorator's concern. Single glyphs also have offsets of their own (marks and cursive joining move them off the baseline), so the
        // offset most of the glyphs share is the text's.
        ReadOnlySpan<double> ys = _tree.GlyphY(in run);
        if (best != f || ys.Length == 0)
        {
            return _baseY[f];
        }

        double shared = ys[0];
        for (int i = 0, votes = 0; i < ys.Length; i++)
        {
            if (votes == 0)
            {
                shared = ys[i];
            }

            votes += ys[i] == shared ? 1 : -1;
        }

        return _baseY[f] + shared;
    }

    private static bool IsZeroLength(Length l) => l.Kind == LengthKind.Px && l.Value == 0;

    // Text Decoration 4 §2.9: positive insets trim the endpoints of the decorating box's lines and negative ones extend them; with the
    // default slice only the first fragment's start and the last fragment's end move, with clone every fragment's. The piece being drawn
    // is the first or last of the box when it touches that edge of the box's content.
    private void ApplyDecorationInset(int f, int decorator, in ComputedValues dv, double x, double w, double thick, out double lx, out double lw)
    {
        lx = x;
        lw = w;

        // The pieces the box's decoration is drawn over: its whole content when it is an inline box, one line of it when it is a block.
        int scope = decorator;
        bool block = _boxes.Make(_tree.BoxOf(decorator)).Kind != BoxKind.Inline;
        if (block)
        {
            int p = _tree.ParentOf(f);
            while (p >= 0 && p != decorator && (FragmentKind)_tree.KindOf(p) != FragmentKind.Line)
            {
                p = _tree.ParentOf(p);
            }

            scope = p >= 0 ? p : decorator;
        }

        int first = -1, last = -1;
        int node = scope;
        for (int steps = 0; node >= 0 && steps < 1 << 20; steps++)
        {
            if ((FragmentKind)_tree.KindOf(node) == FragmentKind.Text)
            {
                first = first < 0 ? node : first;
                last = node;
            }

            int child = _tree.FirstChildOf(node);
            if (child >= 0)
            {
                node = child;
                continue;
            }

            while (node >= 0 && node != scope && _tree.NextSiblingOf(node) < 0)
            {
                node = _tree.ParentOf(node);
            }

            node = node < 0 || node == scope ? -1 : _tree.NextSiblingOf(node);
        }

        if (first < 0)
        {
            return;
        }

        double cx0 = _absX[first];
        double cx1 = _absX[last] + _tree.BorderBoxOf(last).Width;
        var traits = (FragmentTraits)_tree.TraitsOf(decorator);
        bool clone = block || dv.BoxDecorationBreak == BoxDecorationBreakKind.Clone;
        double basis = Math.Max(0, cx1 - cx0);
        double start = InsetPx(dv.Ext.InsetStart, basis, thick), end = InsetPx(dv.Ext.InsetEnd, basis, thick);
        double insL = dv.Direction == DirectionKind.Rtl ? end : start;
        double insR = dv.Direction == DirectionKind.Rtl ? start : end;
        bool firstOfBox = clone || (traits & FragmentTraits.ContinuesBefore) == 0;
        bool lastOfBox = clone || (traits & FragmentTraits.ContinuesAfter) == 0;
        double a = x, b = x + w;
        double lineL = cx0 + insL, lineR = cx1 - insR;
        if (firstOfBox)
        {
            a = f == first ? lineL : Math.Max(a, lineL);
        }

        if (lastOfBox)
        {
            b = f == last ? lineR : Math.Min(b, lineR);
        }

        lx = a;
        lw = b - a;
    }

    private static double InsetPx(Length l, double basis, double thick) => l.Kind switch
    {
        LengthKind.Px => l.Value,
        LengthKind.Auto => thick,
        _ => l.Resolve(basis),
    };

    // An underline or overline, interrupted around the glyphs' ink (Text Decoration 4 section 2.10.4 applies skip-ink to both). The
    // section names the decorating box's value; a list marker's text takes its own (css-pseudo marker-text-decoration-skip-ink sets it on
    // ::marker and expects it to apply to the decoration under the marker).
    private void DrawInkLine(int f, int index, in GlyphRun run, in ComputedValues dv, double x, double top, double w, double thick, double baseline, double scale, PaintColor color)
    {
        Box textBox = _boxes.Make(_tree.BoxOf(f));
        byte skipInk = IsMarkerText(textBox) ? textBox.Values.Ext.SkipInk : dv.Ext.SkipInk;
        // Glyphs that are not painted leave no ink to skip.
        if (skipInk != 1 && run.Wait is not { Blocked: true } && (_vertWidth >= 0 || !_decoOverride || _decoInkRange) && dv.TextDecorationStyle == TextDecorationStyleKind.Solid)
        {
            DrawSkippingInk(f, index, in run, x, top, w, thick, baseline, scale, color, skipInk == 2);
        }
        else
        {
            DrawDecorationLine(f, index, x, top, w, thick, dv.TextDecorationStyle, color);
        }
    }

    private static void FontFaceMetrics(FontFace face, out double upem, out double ascent, out double ulPos, out double ulThick, out double stPos, out double stThick)
    {
        OneFont.FontMetrics m = face.Metrics;
        upem = Math.Max(1, m.UnitsPerEm);
        ascent = m.Ascender;
        // Measured against Chrome 156 with the packaged fonts (tools/snap/probe.py, sizes 10 to 48 px): the underline's center sits half
        // the descent below the baseline (a negative number here), not where the post table's underlinePosition says. The OS/2 table
        // gives the top of the strike.
        ulPos = m.Descender != 0 ? -Math.Abs(m.Descender) / 2.0 : -upem * 0.1;
        ulThick = m.UnderlineThickness > 0 ? m.UnderlineThickness : upem / 14;
        stPos = m.StrikeoutPosition > 0 ? m.StrikeoutPosition - (m.StrikeoutSize / 2.0) : upem * 0.3;
        stThick = m.StrikeoutSize > 0 ? m.StrikeoutSize : ulThick;
    }

    private double[] _inkGaps = new double[32];

    // Text Decoration 4 section 3.2 (text-decoration-skip-ink: auto): an underline stops where it would cross a glyph's ink, with a margin of
    // one line thickness (capped) on each side. The glyph outlines come from the face (intercepts of the line's band); the line is drawn in the
    // pieces between the gaps.
    private GlyphColumnInk? _columnInk;

    private void DrawSkippingInk(int f, int index, in GlyphRun run, double x, double top, double w, double thick, double baseline, double scale, PaintColor color, bool all)
    {
        ReadOnlySpan<double> xs = _tree.GlyphX(in run);
        ReadOnlySpan<int> ids = _tree.GlyphIds(in run);
        double ox = _absX[f];
        float bandBottom = (float)((baseline - (top + thick)) / scale);
        float bandTop = (float)((baseline - top) / scale);
        // The gap extends only a small distance from the ink (Text Decoration 4 section 3.2): one line thickness, but never more than
        // a twelfth of the font size, so a very thick line does not erase itself.
        double margin = Math.Min(thick, run.FontSize / 12);
        int n = 0;
        Span<float> iv = stackalloc float[32];
        ReadOnlySpan<double> ys = _tree.GlyphY(in run);
        for (int g = 0; g < ids.Length; g++)
        {
            if (run.Upright)
            {
                // An upright glyph stands on the page while the line is drawn in the turned frame: the glyph's point (u, v) lies at frame
                // offset (-v, -u) times the scale from its origin. The line's band across the glyph is a band of u; the ink along the line
                // is the v range found there.
                double gy = _baseY[f] + (g < ys.Length ? ys[g] : 0);
                float uLo = (float)((gy - top - thick) / scale), uHi = (float)((gy - top) / scale);
                int got;
                try
                {
                    got = (_columnInk ??= new GlyphColumnInk()).Intercepts(run.Face.GetOutline(ids[g]), uLo, uHi, iv);
                }
                catch (OneFont.FontFormatException)
                {
                    continue;
                }

                for (int k = 0; k + 1 < got; k += 2)
                {
                    if (n + 2 > _inkGaps.Length)
                    {
                        Array.Resize(ref _inkGaps, _inkGaps.Length * 2);
                    }

                    _inkGaps[n++] = ox + xs[g] - (iv[k + 1] * scale) - margin;
                    _inkGaps[n++] = ox + xs[g] - (iv[k] * scale) + margin;
                }

                continue;
            }

            int need = run.Face.GetGlyphIntercepts(ids[g], bandBottom, bandTop, iv);
            if (need == 0 || need > iv.Length)
            {
                continue;
            }

            for (int k = 0; k + 1 < need; k += 2)
            {
                if (n + 2 > _inkGaps.Length)
                {
                    Array.Resize(ref _inkGaps, _inkGaps.Length * 2);
                }

                _inkGaps[n++] = ox + xs[g] + (iv[k] * scale) - margin;
                _inkGaps[n++] = ox + xs[g] + (iv[k + 1] * scale) + margin;
            }
        }

        if (n == 0)
        {
            DrawDecorationLine(f, index, x, top, w, thick, TextDecorationStyleKind.Solid, color);
            return;
        }

        // Sort the gaps by start (insertion sort: the count is small), then draw what lies between them.
        for (int i = 2; i < n; i += 2)
        {
            double a = _inkGaps[i], b = _inkGaps[i + 1];
            int j = i - 2;
            while (j >= 0 && _inkGaps[j] > a)
            {
                _inkGaps[j + 2] = _inkGaps[j];
                _inkGaps[j + 3] = _inkGaps[j + 1];
                j -= 2;
            }

            _inkGaps[j + 2] = a;
            _inkGaps[j + 3] = b;
        }

        // auto only "may" interrupt the line (Text Decoration 4 section 3.2): when the ink would leave nothing of a line as thick as a
        // quarter of the font size (a bar, not an underline), it is drawn whole.
        double reach = x;
        bool any = false;
        for (int i = 0; i < n && reach < x + w; i += 2)
        {
            any |= _inkGaps[i] > reach + 0.01;
            reach = Math.Max(reach, _inkGaps[i + 1]);
        }

        if (!all && thick >= run.FontSize / 4 && !any && reach >= x + w - 0.01)
        {
            DrawDecorationLine(f, index, x, top, w, thick, TextDecorationStyleKind.Solid, color);
            return;
        }

        double pos = x, end = x + w;
        int piece = 0;
        for (int i = 0; i < n && pos < end; i += 2)
        {
            if (_inkGaps[i] > pos)
            {
                FillInkPiece(f, index, piece++, pos, Math.Min(_inkGaps[i], end) - pos, top, thick, color);
            }

            pos = Math.Max(pos, _inkGaps[i + 1]);
        }

        if (pos < end)
        {
            FillInkPiece(f, index, piece, pos, end - pos, top, thick, color);
        }
    }

    private void FillInkPiece(int f, int index, int piece, double x, double w, double top, double thick, PaintColor color)
    {
        RectF r = SnapRect(x, top, w, thick);
        if (!r.IsEmpty)
        {
            _list.FillRect(Id2(f, 8, (index * 4) + (piece * 64)), r, color);
        }
    }

    private void DrawDecorationLine(int f, int index, double x, double top, double w, double thick, TextDecorationStyleKind style, PaintColor color)
    {
        if (_decoShadow != 0)
        {
            (x, top, color) = (x + _decoShadowX, top + _decoShadowY, _decoShadowColor);
            index += _decoShadow * 1024;
        }

        switch (style)
        {
            case TextDecorationStyleKind.DoubleLine:
            {
                RectF a = SnapRect(x, top, w, thick);
                RectF b = SnapRect(x, top + (2 * thick), w, thick);
                _list.FillRect(Id2(f, 8, index * 4), a, color);
                _list.FillRect(Id2(f, 8, (index * 4) + 1), b, color);
                break;
            }

            case TextDecorationStyleKind.Dotted:
            case TextDecorationStyleKind.Dashed:
            {
                RectF r = SnapRect(x, top, w, thick);
                if (r.IsEmpty)
                {
                    break;
                }

                BorderStyle bs = style == TextDecorationStyleKind.Dotted ? BorderStyle.Dotted : BorderStyle.Dashed;
                float t = r.Height;
                _list.DrawBorder(Id2(f, 8, index * 4), r, CornerRadii.Zero, new BorderSide(t, bs, color), default, default, default);
                break;
            }

            case TextDecorationStyleKind.Wavy:
                DrawWave(f, index, x, top, w, thick, color);
                break;
            default:
            {
                RectF r = SnapRect(x, top, w, thick);
                if (!r.IsEmpty)
                {
                    _list.FillRect(Id2(f, 8, index * 4), r, color);
                }

                break;
            }
        }
    }

    private double _waveOrigin = double.NaN;

    // A smooth wave band. Text Decoration 4 §2.4 does not fix its shape; Chrome 156 draws a stroke of the line's thickness whose
    // centerline rises and falls by about 3.2 thicknesses with a period of about 8 thicknesses (measured at 15 and 28 px), the top of
    // the wave on the row an underline would occupy.
    private void DrawWave(int f, int index, double x, double top, double w, double thick, PaintColor color)
    {
        double period = 8 * thick;
        double amp = 3.2 * thick;
        double step = Math.Max(period / 6, w / 1000);
        int n = (int)Math.Min(1000, Math.Ceiling(w / step));
        if (n < 1)
        {
            return;
        }

        int points = (n + 1) * 2;
        if (_wavVerbs.Length < points + 1)
        {
            _wavVerbs = new byte[points + 1];
            _wavCoords = new float[(points + 1) * 2];
        }

        // The wave is the decorating box's: its phase runs from that box's edge, so pieces drawn for one inline element after another join.
        double origin = double.IsNaN(_waveOrigin) ? x : _waveOrigin;
        int c = 0;
        for (int i = 0; i <= n; i++)
        {
            double px = Math.Min(x + w, x + (i * step));
            WaveEdge(px - origin, period, amp, thick, top, true, out double py);
            _wavVerbs[c / 2] = (byte)(i == 0 ? PathVerb.Move : PathVerb.Line);
            _wavCoords[c++] = C(px);
            _wavCoords[c++] = C(py);
        }

        int v = c / 2;
        for (int i = n; i >= 0; i--)
        {
            double px = Math.Min(x + w, x + (i * step));
            WaveEdge(px - origin, period, amp, thick, top, false, out double py);
            _wavVerbs[v++] = (byte)PathVerb.Line;
            _wavCoords[c++] = C(px);
            _wavCoords[c++] = C(py);
        }

        _wavVerbs[v++] = (byte)PathVerb.Close;
        _list.FillPath(Id2(f, 8, index * 4), _wavVerbs.AsSpan(0, v), _wavCoords.AsSpan(0, c), color);
    }

    // The upper or lower edge of the wave at distance d along it: the centerline plus or minus half the stroke measured across the
    // curve, which is half the thickness over the cosine of the slope vertically.
    private static void WaveEdge(double d, double period, double amp, double thick, double top, bool upper, out double y)
    {
        double phase = 2 * Math.PI * d / period;
        double center = top + (thick / 2) + (amp * (1 - Math.Cos(phase)) / 2);
        double slope = amp * Math.PI / period * Math.Sin(phase);
        double half = (thick / 2) * Math.Sqrt(1 + (slope * slope));
        y = upper ? center - half : center + half;
    }

    // ------------------------------------------------------------------ list markers

    // CSS Lists 3 §3: the marker is painted inside the box layout reserved for it. Shapes for the symbolic styles, text for the others.
    private void PaintMarker(int f, Box box, in ComputedValues v, in BoxGeometry g)
    {
        SyncTags(f, true);
        RectF r = g.Border;
        if (_tags)
        {
            // A marker may be a vector shape, which a tagged PDF treats as decoration, or content that only exists when its glyphs fit; the
            // empty anchor gives the label element (ISO 32000-2 14.8.4.3.3, Lbl) something to exist for in every case.
            _list.FillRect(Id2(f, 11, 0), new RectF(C(r.X), C(r.Y), Math.Max(1f, C(r.Width)), Math.Max(1f, C(r.Height))), PaintColor.Transparent);
        }

        int parent = _tree.ParentOf(f);
        int index = parent >= 0 ? Math.Max(1, _listIndex[parent]) : 1;
        double fs = v.FontSize;
        double asc = fs * 0.8, desc = fs * 0.2;
        if (_fonts is not null)
        {
            FontMetricsInfo mi = _fonts.GetMetrics(in v);
            asc = mi.Ascent;
            desc = mi.Descent;
        }

        double baseline = r.Y + ((r.Height - (asc + desc)) / 2) + asc;
        PaintColor color = ToColor(v.Ext.FillColor, new PaintColor(v.Color.R, v.Color.G, v.Color.B, v.Color.A));

        ImageSpec li = v.ListStyleImage;
        if (li.Kind == ImageSourceKind.Url && TryImage(li.Url!, out ImageInfo info, v.ImageOrientationNone, v.Zoom) && info.Width > 0 && info.Height > 0)
        {
            double iw = info.Width / li.Resolution, ih = info.Height / li.Resolution;
            // Chrome 156 leaves 7 px between an outside image marker and the item (measured with a 20 px font and a 4 px image).
            double ix = v.ListStylePosition == ListStylePositionKind.Outside ? r.Right - iw - 7 : r.X;
            _list.DrawImage(Id2(f, 9, 0), info.Handle, default, new RectF(C(ix), C(baseline - ih), C(iw), C(ih)), SamplingOf(in v));
            return;
        }

        if (v.ListStyleTypeIsString)
        {
            DrawMarkerText(f, in v, v.ListStyleType, r, baseline, color);
            return;
        }

        string type = v.ListStyleType;
        if (type.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return; // an image that did not load leaves a style of none with no marker
        }

        // Chrome 156 draws the three symbols as shapes sized from the font's ascent (measured at 10 to 64 px in Liberation Sans): a disc or
        // square of a third of the ascent rounded to whole pixels, whose right edge lies floor(ascent / 3 + 7) px before the item, and a
        // circle as a 1 px ring centred on the same box and one pixel larger. CSS Lists 3 §5 leaves the shapes to the user agent.
        double third = asc / 3;
        double d = Math.Max(1.0, Math.Round(third, MidpointRounding.AwayFromZero));
        bool outside = v.ListStylePosition == ListStylePositionKind.Outside;
        double gap = Math.Floor(third + 7);
        // A right-to-left item has its marker on the right: the symbol's edge toward the item lies `gap` beyond the item's start edge, which is
        // the marker box's left edge for an outside marker, and an inside marker sits against the box's right edge.
        bool rtl = v.Direction == DirectionKind.Rtl;
        double cx = outside ? (rtl ? r.X + gap + (d / 2) : r.Right - gap - (d / 2)) : (rtl ? r.Right - (d / 2) : r.X + (d / 2));
        double sp = _boxes.Styled.Styles.DevicePixelRatio;
        double symAsc = Math.Round(asc * sp, MidpointRounding.AwayFromZero) / sp;
        double lineBaseline = Math.Round(baseline * sp, MidpointRounding.AwayFromZero) / sp;
        if (outside && _fonts is not null && !(v.LineHeight.Kind is LengthKind.Number or LengthKind.Px or LengthKind.Percent or LengthKind.Calc))
        {
            // An outside marker's box is as tall as the placeholder line (1.2 em), not the line the item really has. With line-height: normal
            // that line is the font's rounded ascent, descent and line gap, with half the gap above the text, rounded down.
            double rg = Math.Round(_fonts.GetMetrics(in v).LineGap * sp, MidpointRounding.AwayFromZero) / sp;
            lineBaseline = r.Y + (Math.Floor((rg / 2) * sp) / sp) + symAsc;
        }

        if (v.LineHeight.Kind is LengthKind.Number or LengthKind.Px or LengthKind.Percent or LengthKind.Calc)
        {
            // With a line height of its own the baseline lies the rounded ascent below half of what the line leaves over the rounded ascent and
            // descent, rounded down (measured from Chrome's captures of 16 px items in 20 px lines, inside and outside, left to right and not).
            double rdesc = Math.Round(desc * sp, MidpointRounding.AwayFromZero) / sp;
            lineBaseline = r.Y + (Math.Floor((r.Height - (symAsc + rdesc)) / 2 * sp) / sp) + symAsc;
        }

        // Chrome 156 sets the symbol's top a quarter of the rounded ascent and three quarters of its size above the baseline, rounded up to a
        // whole pixel (measured at 16, 48 and 120 px in Liberation Sans and at 120 px in Liberation Mono, inside and outside).
        double top = Math.Ceiling((lineBaseline - (symAsc / 4) - (d * 3 / 4)) * sp) / sp;
        double cy = top + (d / 2);
        if (type.Equals("disc", StringComparison.OrdinalIgnoreCase))
        {
            _list.FillRoundedRect(Id2(f, 9, 0), new RectF(C(cx - (d / 2)), C(cy - (d / 2)), C(d), C(d)), CornerRadii.Uniform(C(d / 2)), color);
            return;
        }

        if (type.Equals("circle", StringComparison.OrdinalIgnoreCase))
        {
            // A ring of two circles filled with the even-odd rule: a border box snaps to whole pixels, which put the ring a pixel below
            // the disc's centre when that centre lies on a half pixel.
            double od = d + 1;
            const int Steps = 32;
            Span<byte> ringVerbs = stackalloc byte[(2 * (Steps + 1)) + 0];
            Span<float> ringCoords = stackalloc float[4 * Steps];
            int vi = 0;
            for (int ring = 0; ring < 2; ring++)
            {
                double radius = (od / 2) - ring;
                for (int i = 0; i < Steps; i++)
                {
                    double a = 2 * Math.PI * i / Steps;
                    ringCoords[(ring * 2 * Steps) + (i * 2)] = C(cx + (radius * Math.Cos(a)));
                    ringCoords[(ring * 2 * Steps) + (i * 2) + 1] = C(cy + (radius * Math.Sin(a)));
                    ringVerbs[vi++] = (byte)(i == 0 ? PathVerb.Move : PathVerb.Line);
                }

                ringVerbs[vi++] = (byte)PathVerb.Close;
            }

            _list.FillPath(Id2(f, 9, 0), ringVerbs.Slice(0, vi), ringCoords, color, FillRule.EvenOdd);
            return;
        }

        if (type.Equals("square", StringComparison.OrdinalIgnoreCase))
        {
            _list.FillRect(Id2(f, 9, 0), new RectF(C(cx - (d / 2)), C(cy - (d / 2)), C(d), C(d)), color);
            return;
        }

        CounterStyles.UserSet? authorStyles = _boxes.Styled.AuthorCounterStyles;
        if (CounterStyles.IsDisclosure(type) && authorStyles?.Map.ContainsKey(type) != true)
        {
            PaintDisclosureTriangle(f, in v, r, lineBaseline, outside, type.Equals("disclosure-open", StringComparison.OrdinalIgnoreCase), color);
            return;
        }

        // Text markers sit on the baseline of the item's first line, whose ascent and descent are whole device pixels like the inline layout's.
        double dpr = _boxes.Styled.Styles.DevicePixelRatio;
        double ra = Math.Round(asc * dpr, MidpointRounding.AwayFromZero) / dpr;
        double rd = Math.Round(desc * dpr, MidpointRounding.AwayFromZero) / dpr;
        baseline = r.Y + ra;
        _ = rd;

        CounterStyles.UserSet? author = _boxes.Styled.AuthorCounterStyles;
        if (author is not null && author.Map.ContainsKey(type))
        {
            // A style the document defines (possibly under a predefined name): its own prefix, symbols and suffix (CSS Counter Styles 3 section 2).
            author.Mode = (v.Direction == DirectionKind.Rtl ? 1 : 0) | (v.WritingMode != WritingModeKind.HorizontalTb ? 2 : 0) | (v.WritingMode == WritingModeKind.VerticalRl ? 4 : 0);
            _markerText.Clear();
            _markerText.Append(CounterStyles.Prefix(type, author));
            CounterStyles.Append(_markerText, index, type, author);
            _markerText.Append(CounterStyles.Suffix(type, author));
            DrawMarkerText(f, in v, _markerText.ToString(), r, baseline, color);
            return;
        }

        Span<char> buf = stackalloc char[40];
        int n = FormatCounter(type, index, buf);
        buf[n++] = '.';
        buf[n++] = ' ';
        DrawMarkerText(f, in v, string.Empty, r, baseline, color, buf.Slice(0, n));
        _ = box;
    }

    // The disclosure triangle is a shape, not a glyph (measured in Chrome 156 from 16 to 128 px in Liberation Sans): an isosceles triangle whose
    // base is 0.655 em and whose height is 0.573 em, pointing toward where text goes when closed (right, or left in a right-to-left item, and down
    // in a vertical mode) and down when open (toward the block end in a vertical mode: left in vertical-rl, right in vertical-lr). Inside, the
    // triangle starts at the start edge of its box and the text follows 1.05 em in; outside, a closed one starts 8 px plus its base before the
    // item and an open one ends 9 px before it. CSS Lists 3 section 3.1 leaves the shape to the user agent.
    private const double DisclosureBase = 0.655, DisclosureHeight = 0.573;

    internal static double DisclosureInsideAdvance(double fontSize) => fontSize * 1.0525;

    private void PaintDisclosureTriangle(int f, in ComputedValues v, RectF r, double baseline, bool outside, bool open, PaintColor color)
    {
        double fs = v.FontSize;
        double bs = fs * DisclosureBase, ht = fs * DisclosureHeight;
        bool vertical = v.WritingMode != WritingModeKind.HorizontalTb;
        bool rtl = v.Direction == DirectionKind.Rtl && !vertical;
        // The arrow's physical direction: 0 right, 1 left, 2 down.
        int dir = !open ? (vertical ? 2 : rtl ? 1 : 0) : (!vertical ? 2 : v.WritingMode == WritingModeKind.VerticalRl ? 1 : 0);
        // Along the inline axis the ink spans its height when the arrow points along that axis and its base otherwise.
        double extent = (vertical ? dir == 2 : dir != 2) ? ht : bs;
        // The item's start edge, and the ink's span measured from it toward the item's text (negative: before the item).
        double t0 = outside ? (open ? -9 - extent : -8 - bs) : 0;
        double edge = vertical ? (outside ? r.Y + r.Height : r.Y) : rtl ? (outside ? r.X : r.Right) : (outside ? r.Right : r.X);
        double p0 = rtl ? edge - t0 - extent : edge + t0;
        if (!outside && vertical && dir == 2)
        {
            // A closed triangle in a vertical line sits centred in a box as long as the open one's base.
            p0 += (bs - ht) / 2;
        }

        double p1 = p0 + extent;
        // Across the line: the triangle is centred a third of an em above the baseline of a horizontal line, and on the middle of a vertical one.
        if (outside && !vertical && _fonts is not null)
        {
            // An outside marker's box is a stand-in line, so the baseline is the item's first line's: the rounded ascent below half of what the
            // line height leaves over the rounded ascent and descent, rounded down.
            FontMetricsInfo mi = _fonts.GetMetrics(in v);
            double asc = Math.Round(mi.Ascent), desc = Math.Round(mi.Descent);
            baseline = r.Y + Math.Floor((FormMetrics.UsedLineHeight(_fonts, in v) - (asc + desc)) / 2) + asc;
        }

        double c = vertical ? r.X + (r.Width / 2) : baseline - ((outside ? 0.3295 : 0.328) * fs);
        double x0, y0, x1, y1, x2, y2;
        if (!vertical)
        {
            switch (dir)
            {
                case 0:
                    (x0, y0, x1, y1, x2, y2) = (p0, c - (bs / 2), p0, c + (bs / 2), p1, c);
                    break;
                case 1:
                    (x0, y0, x1, y1, x2, y2) = (p1, c - (bs / 2), p1, c + (bs / 2), p0, c);
                    break;
                default:
                    (x0, y0, x1, y1, x2, y2) = (p0, c - (ht / 2), p1, c - (ht / 2), (p0 + p1) / 2, c + (ht / 2));
                    break;
            }
        }
        else
        {
            switch (dir)
            {
                case 0:
                    (x0, y0, x1, y1, x2, y2) = (c - (ht / 2), p0, c - (ht / 2), p1, c + (ht / 2), (p0 + p1) / 2);
                    break;
                case 1:
                    (x0, y0, x1, y1, x2, y2) = (c + (ht / 2), p0, c + (ht / 2), p1, c - (ht / 2), (p0 + p1) / 2);
                    break;
                default:
                    (x0, y0, x1, y1, x2, y2) = (c - (bs / 2), p0, c + (bs / 2), p0, c, p1);
                    break;
            }
        }

        Span<byte> verbs = [(byte)PathVerb.Move, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Close];
        Span<float> coords = [C(x0), C(y0), C(x1), C(y1), C(x2), C(y2)];
        _list.FillPath(Id2(f, 9, 0), verbs, coords, color, FillRule.NonZero);
    }

    private readonly System.Text.StringBuilder _markerText = new();

    private void DrawMarkerText(int f, in ComputedValues v, string literal, RectF r, double baseline, PaintColor color, ReadOnlySpan<char> text = default, float blur = 0f)
    {
        if (_fonts is null)
        {
            return;
        }

        ReadOnlySpan<char> t = text.IsEmpty ? literal.AsSpan() : text;
        if (t.IsEmpty)
        {
            return;
        }

        ShapedText st = _fonts.Shape(t, in v, false);
        double originX = v.ListStylePosition == ListStylePositionKind.Outside ? r.Right - st.Width : r.X;
        ReadOnlySpan<ShapedTextSegment> segs = st.Segments;
        for (int s = 0; s < segs.Length; s++)
        {
            ShapedTextSegment seg = segs[s];
            int count = seg.GlyphCount;
            if (count == 0)
            {
                continue;
            }

            if (_gx.Length < count)
            {
                int size = Math.Max(count, _gx.Length * 2);
                _gx = new float[size];
                _gy = new float[size];
                _gc = new int[size];
            }

            ReadOnlySpan<float> sx = st.X, sy = st.Y;
            ReadOnlySpan<int> cl = st.GlyphClusters;
            float x0 = sx[seg.GlyphStart];
            for (int k = 0; k < count; k++)
            {
                _gx[k] = sx[seg.GlyphStart + k] - x0;
                _gy[k] = sy[seg.GlyphStart + k];
                _gc[k] = Math.Clamp(cl[seg.GlyphStart + k] - seg.TextStart, 0, seg.TextLength);
            }

            _list.DrawGlyphRun(
                Id2(f, 9, s),
                seg.Face.Face,
                st.Size,
                C(originX + x0),
                C(baseline),
                color,
                st.GlyphIds.Slice(seg.GlyphStart, count),
                _gx.AsSpan(0, count),
                _gy.AsSpan(0, count),
                _gc.AsSpan(0, count),
                st.Text.Slice(seg.TextStart, seg.TextLength),
                st.RightToLeft,
                blur);
        }
    }

    // CSS Counter Styles 3 §6: the predefined styles the markers need. Anything else falls back to decimal (§3.1).
    private static int FormatCounter(string type, int value, Span<char> buf)
    {
        if (type.Equals("decimal-leading-zero", StringComparison.OrdinalIgnoreCase))
        {
            return value is >= 0 and < 10 ? WriteInt(value, buf, 2) : WriteInt(value, buf, 1);
        }

        bool lower = type.Equals("lower-alpha", StringComparison.OrdinalIgnoreCase) || type.Equals("lower-latin", StringComparison.OrdinalIgnoreCase);
        bool upper = type.Equals("upper-alpha", StringComparison.OrdinalIgnoreCase) || type.Equals("upper-latin", StringComparison.OrdinalIgnoreCase);
        if ((lower || upper) && value > 0)
        {
            // Bijective base 26: a, b, ..., z, aa, ab, ...
            Span<char> tmp = stackalloc char[16];
            int len = 0;
            int x = value;
            while (x > 0 && len < tmp.Length)
            {
                x--;
                tmp[len++] = (char)((lower ? 'a' : 'A') + (x % 26));
                x /= 26;
            }

            for (int i = 0; i < len; i++)
            {
                buf[i] = tmp[len - 1 - i];
            }

            return len;
        }

        bool lroman = type.Equals("lower-roman", StringComparison.OrdinalIgnoreCase);
        if ((lroman || type.Equals("upper-roman", StringComparison.OrdinalIgnoreCase)) && value is > 0 and < 4000)
        {
            ReadOnlySpan<int> vals = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
            int len = 0;
            int x = value;
            for (int i = 0; i < vals.Length; i++)
            {
                while (x >= vals[i])
                {
                    foreach (char ch in RomanSymbols[i])
                    {
                        buf[len++] = lroman ? char.ToLowerInvariant(ch) : ch;
                    }

                    x -= vals[i];
                }
            }

            return len;
        }

        if (type.Equals("lower-greek", StringComparison.OrdinalIgnoreCase) && value is > 0 and <= 24)
        {
            // alpha .. omega without the final sigma.
            string greek = "\u03b1\u03b2\u03b3\u03b4\u03b5\u03b6\u03b7\u03b8\u03b9\u03ba\u03bb\u03bc\u03bd\u03be\u03bf\u03c0\u03c1\u03c3\u03c4\u03c5\u03c6\u03c7\u03c8\u03c9";
            buf[0] = greek[value - 1];
            return 1;
        }

        return WriteInt(value, buf, 1);
    }

    private static int WriteInt(int value, Span<char> buf, int minDigits)
    {
        Span<char> tmp = stackalloc char[12];
        int len = 0;
        bool neg = value < 0;
        long x = Math.Abs((long)value);
        do
        {
            tmp[len++] = (char)('0' + (x % 10));
            x /= 10;
        }
        while (x > 0);
        while (len < minDigits)
        {
            tmp[len++] = '0';
        }

        int n = 0;
        if (neg)
        {
            buf[n++] = '-';
        }

        for (int i = len - 1; i >= 0; i--)
        {
            buf[n++] = tmp[i];
        }

        return n;
    }

    // ------------------------------------------------------------------ replaced content

    // Images 3 §5.5 and §5.6: object-fit sizes the image within the content box and object-position places it.
    private void PaintReplaced(int f, Box box, in ComputedValues v, in BoxGeometry g)
    {
        if (box.Node.Replaced == ReplacedKind.Video)
        {
            PaintMediaBox(f, box, in v, in g);
            return;
        }

        PaintReplacedCore(f, box, in v, in g, null, 0, 0);
    }

    // A video's picture is its poster until the host supplies a frame (HTML §4.8.9); the frame is drawn like any image, with object-fit.
    private void PaintReplacedCore(int f, Box box, in ComputedValues v, in BoxGeometry g, ImageHandle? frame, int frameWidth, int frameHeight)
    {
        SyncTags(f, true);
        if (box.Node.Replaced == ReplacedKind.Svg)
        {
            // CSS Containment 2 §4: content-visibility: hidden skips the contents of the root svg element as well; the svg is atomic, so it applies.
            if (v.ContentVisibility != ContentVisibilityKind.Hidden)
            {
                PaintSvg(f, box, in v, in g);
            }

            return;
        }

        // HTML Standard §4.8.6-§4.8.7: an embed or object whose resource is an image document shows it like an img; a video with no
        // frame yet shows its poster the same way (§4.8.9, §15.4.2).
        if (box.Node.Replaced != ReplacedKind.Image && box.Node.Replaced != ReplacedKind.Canvas && box.Node.Replaced != ReplacedKind.Embedded && box.Node.Replaced != ReplacedKind.Video)
        {
            return;
        }

        if (box.Node.Replaced == ReplacedKind.Embedded && PaintNestedFrame(f, box, in v, in g))
        {
            return;
        }

        // A frame the host runs shows only what the frame host or a document supplies: its address is never looked up as a picture.
        if (box.Node.Replaced == ReplacedKind.Embedded && v.ContentImage.Kind == ImageSourceKind.None && box.Node.Tree is { HostRunsFrames: true }
            && box.Node.TagName.Equals("iframe", StringComparison.Ordinal))
        {
            return;
        }

        string? src = box.Node.ReplacedSource;
        RectF cr = g.Content;
        if (v.ContentImage.Kind == ImageSourceKind.Gradient && !cr.IsEmpty)
        {
            // content: <gradient> has no size of its own and fills the content box (CSS Generated Content 3 section 2, CSS Images 3 section 5.3).
            PaintColor curColor = new(v.Color.R, v.Color.G, v.Color.B, v.Color.A);
            _list.FillRect(Id2(f, 12, 0), cr, MakeGradient(v.ContentImage.Gradient!, cr.X, cr.Y, cr.Width, cr.Height, curColor));
            return;
        }

        if (v.ContentImage.Kind == ImageSourceKind.Paint && !cr.IsEmpty && TryPaintImage(f, v.ContentImage, cr.Width, cr.Height, in v, out ImageInfo drawn))
        {
            _list.DrawImage(Id2(f, 12, 0), drawn.Handle, default, cr, SamplingOf(in v));
        }

        if (v.ContentImage.Kind == ImageSourceKind.CrossFade && !cr.IsEmpty)
        {
            // CSS Images 4 section 2.6.2: each argument is rescaled to the size of the box the image fills.
            PaintCrossFade(f, 0, v.ContentImage, in cr, new PaintColor(v.Color.R, v.Color.G, v.Color.B, v.Color.A), v.ImageOrientationNone, SamplingOf(in v));
            return;
        }

        ImageInfo info;
        bool hostFrame = false;
        if (box.Node.Replaced == ReplacedKind.Canvas)
        {
            // HTML §4.12.5: the bitmap is as large as the width and height attributes say, which is the canvas's natural size.
            if (cr.IsEmpty || box.Node.Tree is not { } styled || !styled.TryGetCanvasHandle(box.Node.Index, out ImageHandle bitmap))
            {
                return;
            }

            info = new ImageInfo(bitmap, box.Node.WholeNaturalWidth, box.Node.WholeNaturalHeight);
        }
        else if (frame is { } frameHandle && frameWidth > 0 && frameHeight > 0 && !cr.IsEmpty)
        {
            info = new ImageInfo(frameHandle, frameWidth, frameHeight);
        }
        else if (box.Node.Replaced == ReplacedKind.Video && !cr.IsEmpty && box.Node.Tree is { } tree && tree.TryGetCanvasHandle(box.Node.Index, out ImageHandle picture))
        {
            // The image source's frame takes the poster's place (HTML §4.8.9); it is as large as the video's natural size.
            info = new ImageInfo(picture, box.Node.WholeNaturalWidth, box.Node.WholeNaturalHeight);
            hostFrame = true;
        }
        else if (string.IsNullOrEmpty(src) || cr.IsEmpty || !(v.BrokenImage is 1 or 2
            ? TryBrokenImage(src, out info, v.ImageOrientationNone, v.Zoom)
            : TryImage(src, out info, v.ImageOrientationNone && box.Node.Replaced == ReplacedKind.Image, v.Zoom)))
        {
            if (v.BrokenImage is 1 or 2 && !cr.IsEmpty)
            {
                PaintBrokenImage(f, in v, cr);
            }

            return;
        }

        if (box.Node.Replaced != ReplacedKind.Canvas && !hostFrame && frame is null && src is not null && _images is not null && _images.TryGetImageRatio(src, out double onlyRatio) && onlyRatio > 0)
        {
            // CSS Images 3 §5.3: an image with a ratio and no size of its own has the concrete size of the largest box of that ratio the
            // element's content box holds; the size the host reported for it only stands for the ratio.
            double fit = Math.Min(cr.Width / onlyRatio, cr.Height);
            info = info with { Width = fit * onlyRatio, Height = fit };
        }

        double nw = info.Width > 0 ? info.Width : cr.Width, nh = info.Height > 0 ? info.Height : cr.Height;
        // With a view box the box's part of the picture is fitted and placed, and the rest of the picture lies around it.
        Rect view = default;
        // Content without a natural size of its own has nothing a view box could be a part of.
        bool viewed = box.Node.WholeNaturalWidth is > 0 and < double.PositiveInfinity && v.ObjectViewBox.TryResolve(nw, nh, out view);
        (double wholeW, double wholeH) = (nw, nh);
        if (viewed)
        {
            (nw, nh) = (view.Width, view.Height);
        }

        double dw, dh;
        double sx = cr.Width / nw, sy = cr.Height / nh;
        bool imageDocument = box.Node.Replaced == ReplacedKind.Embedded && box.Node.TagName.Equals("iframe", StringComparison.Ordinal);
        // An image shown as a document (iframe) sits centered at its natural size, shrunk to fit; the HTML Standard leaves the rest
        // to the user agent and object-fit does not apply to a frame.
        switch (imageDocument ? ObjectFitKind.ScaleDown : v.ObjectFit)
        {
            case ObjectFitKind.Contain:
                dw = nw * Math.Min(sx, sy);
                dh = nh * Math.Min(sx, sy);
                break;
            case ObjectFitKind.Cover:
                dw = nw * Math.Max(sx, sy);
                dh = nh * Math.Max(sx, sy);
                break;
            case ObjectFitKind.None:
                dw = nw;
                dh = nh;
                break;
            case ObjectFitKind.ScaleDown:
                double k = Math.Min(1.0, Math.Min(sx, sy));
                dw = nw * k;
                dh = nh * k;
                break;
            default:
                dw = cr.Width;
                dh = cr.Height;
                break;
        }

        double dx = cr.X + (imageDocument ? (cr.Width - dw) / 2 : v.ObjectPosition.X.Resolve(cr.Width - dw));
        double dy = cr.Y + (imageDocument ? (cr.Height - dh) / 2 : v.ObjectPosition.Y.Resolve(cr.Height - dh));
        var dest = new RectF(C(dx), C(dy), C(dw), C(dh));
        if (viewed)
        {
            // CSS Images 4, object-view-box: what lies outside the view box is still drawn where the content box has room for it.
            double kx = dw / nw, ky = dh / nh;
            dest = new RectF(C(dx - (view.X * kx)), C(dy - (view.Y * ky)), C(wholeW * kx), C(wholeH * ky));
        }

        bool inside = dest.X >= cr.X - 0.001f && dest.Y >= cr.Y - 0.001f && dest.Right <= cr.Right + 0.001f && dest.Bottom <= cr.Bottom + 0.001f;

        // CSS Overflow 4 section 3: overflow applies to replaced elements, which clip their content unless overflow: visible is declared.
        bool clip = (!inside || !g.ContentRadii.IsZero || g.Shape != 0) && !v.OverflowVisibleDeclared && _scopes < MaxScopes;
        if (clip)
        {
            if (g.Shape != 0)
            {
                PushShapeClip(f, in g, EdgeKind.Content, Id2(f, 10, 0));
            }
            else if (g.ContentRadii.IsZero)
            {
                _list.PushClipRect(Id2(f, 10, 0), cr);
            }
            else
            {
                _list.PushClipRoundedRect(Id2(f, 10, 0), cr, g.ContentRadii);
            }

            _scopes++;
        }

        // The inner contour of concave corners can reach outside the border contour, where the box has nothing to show.
        bool outer = clip && g.Shape == 1 && g.Ks.AnyConcave && _scopes < MaxScopes;
        if (outer)
        {
            PushShapeClip(f, in g, EdgeKind.Border, Id2(f, 10, 1), ShapeBleedInset(f, in v, in g));
            _scopes++;
        }

        _list.DrawImage(Id2(f, 11, 0), info.Handle, default, dest, SamplingOf(in v));
        if (outer)
        {
            _list.PopClip();
            _scopes--;
        }

        if (clip)
        {
            _list.PopClip();
            _scopes--;
        }
    }
}
