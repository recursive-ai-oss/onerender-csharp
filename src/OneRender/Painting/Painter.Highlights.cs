using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// Custom highlights (CSS Custom Highlight API 1, CSS Pseudo-Elements 4 section 3). A text fragment a highlight covers gets, bottom layer first, each
// layer's background and shadows, then its text once, each glyph in the color of the topmost layer that sets one, with the text's own decorations in
// that color and each layer's decorations added. `::selection` is the layer above the custom highlights.
public sealed partial class Painter
{
    private const int PartHighlight = 62;
    private const int MaxHighlightSpans = 4096;

    private HighlightView? _highlights;
    private readonly Dictionary<(int Element, int Layer), HighlightPaint?> _highlightPaints = [];

    // The stretches of the fragment being painted that highlights cover, in paint order, as offsets into the fragment's box text.
    private readonly List<(HighlightPaint Paint, int From, int To, int Layer)> _hlSpans = [];
    private readonly List<int> _hlCuts = [];
    private readonly List<(int From, int To, PaintColor Color)> _hlColors = [];
    private HighlightPaint? _hlSelection;
    private PaintColor _hlBaseColor;
    private int _hlItem;
    private bool _hlColored;

    // While set, the decorations painted are those of a highlight, from its values and over one stretch; or the text's own in the highlight's color.
    private HighlightPaint? _decoStyle;
    private PaintColor? _decoForce;
    private bool _decoPiece; // a wave over one stretch starts at the stretch, as the text of an element of its own would draw it

    private void ResolveHighlights(in PaintOptions options)
    {
        _highlights = options.Form?.Highlights;
        _highlightPaints.Clear();
        _hlSpans.Clear();
    }

    private HighlightPaint? PaintOfHighlight(StyledNode element, int layer)
    {
        if (!_highlightPaints.TryGetValue((element.SourceIndex, layer), out HighlightPaint? paint))
        {
            paint = _highlights!.Style(element, layer);
            _highlightPaints[(element.SourceIndex, layer)] = paint;
        }

        return paint;
    }

    // Fills _hlSpans for a text fragment. False when no highlight layer covers any of it, and it paints as usual.
    private bool CollectHighlights(int f)
    {
        _hlSpans.Clear();
        _hlSelection = null;
        HighlightView? view = _highlights;
        if ((view is null && !_selRange) || (FragmentKind)_tree.KindOf(f) != FragmentKind.Text)
        {
            return false;
        }

        StyledNode node = _boxes.Make(_tree.BoxOf(f)).Node;
        if (node.IsNull || node.Kind is not (StyledNodeKind.Text or StyledNodeKind.FirstLetter))
        {
            return false;
        }

        StyledNode element = node.Parent;
        if (element.IsNull)
        {
            return false;
        }

        int layers = view?.Layers.Length ?? 0;
        if (view is not null)
        {
            CollectCustomHighlights(f, node, element, view);
        }

        // The selection alone is painted here in vertical text, when it has decorations or shadows, or gives a color to text that has decorations, which take
        // that color over the selected stretch; else its colors are drawn with the text.
        if (_selRange && SelectedSpan(f, out int selFrom, out int selTo, out _, out SelectionHighlight h)
            && (_hlSpans.Count > 0 || _boxes.Make(_tree.BoxOf(f)).Values.WritingMode is not WritingModeKind.HorizontalTb || h.Paint is { Decorated: true } or { Shadowed: true } || (h.ForegroundSet && CollectDecorators(f) > 0)))
        {
            _hlSelection = h.Paint ?? new HighlightPaint { Background = h.Background, Color = h.ForegroundSet ? h.Foreground : null };
            _hlSpans.Add((_hlSelection, selFrom, selTo, layers));
        }

        return _hlSpans.Count > 0;
    }

    // The stretches of a text fragment the custom highlights cover, bottom layer first.
    private void CollectCustomHighlights(int f, StyledNode node, StyledNode element, HighlightView view)
    {
        (int source, int cut) = _boxes.Styled.TextOriginOf(node.Index);
        if ((uint)source >= (uint)view.Ordinal.Length || view.Ordinal[source] < 0)
        {
            return;
        }

        int ordinal = view.Ordinal[source];
        int start = _tree.TextStartOf(f), end = start + _tree.TextLengthOf(f);
        long first = HighlightView.Position(ordinal, cut + start), last = HighlightView.Position(ordinal, cut + end);
        for (int layer = 0; layer < view.Layers.Length; layer++)
        {
            HighlightView.Interval[] stretches = view.Layers[layer];
            for (int i = HighlightView.FirstEndingAfter(stretches, first); i < stretches.Length && stretches[i].Start < last && _hlSpans.Count < MaxHighlightSpans; i++)
            {
                if (PaintOfHighlight(element, layer) is not { } paint)
                {
                    break;
                }

                int from = stretches[i].Start <= first ? start : (int)(uint)stretches[i].Start - cut;
                int to = stretches[i].End >= last ? end : (int)(uint)stretches[i].End - cut;
                if (to > from)
                {
                    _hlSpans.Add((paint, from, to, layer));
                }
            }
        }
    }

    // Splits the fragment where any stretch starts or ends and finds the text color of each piece.
    private void ColorHighlightPieces(int f, PaintColor baseColor)
    {
        _hlBaseColor = baseColor;
        _hlColored = false;
        _hlItem = 0;
        int start = _tree.TextStartOf(f), end = start + _tree.TextLengthOf(f);
        _hlCuts.Clear();
        _hlCuts.Add(start);
        _hlCuts.Add(end);
        foreach (var span in _hlSpans)
        {
            _hlCuts.Add(span.From);
            _hlCuts.Add(span.To);
        }

        _hlCuts.Sort();
        _hlColors.Clear();
        for (int i = 1; i < _hlCuts.Count; i++)
        {
            int from = _hlCuts[i - 1], to = _hlCuts[i];
            if (to > from)
            {
                _hlColors.Add((from, to, HighlightColorAt(from, int.MaxValue)));
            }
        }
    }

    // The text color in effect at an offset once the layers up to and including one have applied.
    private PaintColor HighlightColorAt(int offset, int upTo)
    {
        PaintColor color = _hlBaseColor;
        foreach (var span in _hlSpans)
        {
            if (span.Layer <= upTo && span.From <= offset && offset < span.To && span.Paint.Color is { } set)
            {
                color = set;
                _hlColored = true;
            }
        }

        return color;
    }

    private RectF HighlightRect(int f, in TextGeometry g, int from, int to, double top, double height)
    {
        double x0 = _absX[f] + g.LocalX(f, from), x1 = _absX[f] + g.LocalX(f, to);
        return SnapRect(Math.Min(x0, x1), top, Math.Abs(x1 - x0), height);
    }

    // Each layer's background over its stretches, then its shadows over that background (CSS Pseudo-Elements 4 sections 3.6.1 and 3.6.2).
    private void PaintHighlightBackgrounds(int f, in GlyphRun run, float ox, float oy, double gridOrigin, int first, int kept, int start, int length)
    {
        var g = new TextGeometry(_tree, default, default, 0, false);
        bool turned = _vertWidth >= 0;
        double top = turned ? _turnedTop : _absY[f], height = turned ? _tree.BorderBoxOf(f).Width : _tree.BorderBoxOf(f).Height;
        ReadOnlySpan<int> clusters = _tree.GlyphClusters(in run);
        foreach (var span in _hlSpans)
        {
            foreach (var piece in _hlColors)
            {
                if (piece.From < span.From || piece.To > span.To)
                {
                    continue;
                }

                PaintColor current = HighlightColorAt(piece.From, span.Layer);
                PaintColor fill = span.Paint.BackgroundIsCurrent ? current : span.Paint.Background;
                if (!fill.IsTransparent)
                {
                    // The selection covers what it covers on text without highlights; the others the text's own box.
                    (double y, double tall) = !turned && ReferenceEquals(span.Paint, _hlSelection) ? SelectionExtent(f, top, height) : (top, height);
                    _list.FillRect(Id2(f, PartHighlight, _hlItem++), HighlightRect(f, in g, piece.From, piece.To, y, tall), fill);
                }

                if (!span.Paint.Shadowed)
                {
                    continue;
                }

                if (!GlyphsOf(clusters, first, kept, start, piece.From, piece.To, out int g0, out int g1))
                {
                    continue;
                }

                ShadowList shadows = span.Paint.Values.TextShadow;
                for (int s = shadows.Count - 1; s >= 0; s--)
                {
                    ShadowSpec sh = shadows.Items[s];
                    PaintColor color = ToColor(sh.Color, current);
                    if (color.IsTransparent)
                    {
                        continue;
                    }

                    double sx = _shadowTurn == 1 ? sh.OffsetY : _shadowTurn == 2 ? -sh.OffsetY : sh.OffsetX;
                    double sy = _shadowTurn == 1 ? -sh.OffsetX : _shadowTurn == 2 ? sh.OffsetX : sh.OffsetY;
                    DrawGlyphWindow(Id2(f, PartHighlight, _hlItem++), in run, f, ox + C(sx), oy + C(sy), gridOrigin, g0, g1, start, length, color, C(Math.Max(0, sh.Blur)), true);
                }
            }
        }
    }

    // The first run of glyphs of [first, first + kept) whose text starts in [from, to).
    private static bool GlyphsOf(ReadOnlySpan<int> clusters, int first, int kept, int start, int from, int to, out int g0, out int g1)
    {
        g0 = g1 = 0;
        for (int i = first; i < first + kept; i++)
        {
            int c = clusters[i] - start + start;
            if (c >= from && c < to)
            {
                g0 = i;
                g1 = i + 1;
                while (g1 < first + kept && clusters[g1] >= from && clusters[g1] < to)
                {
                    g1++;
                }

                return true;
            }
        }

        return false;
    }

    // The glyphs once, in stretches of one color.
    private void PaintHighlightedGlyphs(int f, in GlyphRun run, float ox, float oy, double gridOrigin, int first, int kept, int start, int length)
    {
        ReadOnlySpan<int> clusters = _tree.GlyphClusters(in run);
        int g0 = first;
        while (g0 < first + kept)
        {
            PaintColor color = PieceColor(clusters[g0]);
            int g1 = g0 + 1;
            while (g1 < first + kept && PieceColor(clusters[g1]).Equals(color))
            {
                g1++;
            }

            DrawGlyphWindow(Id2(f, PartHighlight, _hlItem++), in run, f, ox, oy, gridOrigin, g0, g1, start, length, color);
            g0 = g1;
        }

        // The window drawing used the glyph buffers for its own runs; what follows reads the whole run again.
        ReadOnlySpan<double> xs = _tree.GlyphX(in run);
        ReadOnlySpan<double> ys = _tree.GlyphY(in run);
        for (int k = 0; k < kept; k++)
        {
            _gx[k] = C(Q4096(_absX[f] + xs[first + k]) - gridOrigin);
            _gy[k] = C(ys[first + k]);
            _gc[k] = Math.Clamp(clusters[first + k] - start, 0, length);
        }
    }

    private PaintColor PieceColor(int offset)
    {
        foreach (var piece in _hlColors)
        {
            if (offset < piece.To)
            {
                return piece.Color;
            }
        }

        return _hlBaseColor;
    }

    // Underlines and overlines (under the text) or line-throughs (over it): the text's own, then those of each layer (section 3.6.3).
    private void PaintHighlightDecorations(int f, in GlyphRun run, int decorators, PaintColor textColor, bool under)
    {
        var g = new TextGeometry(_tree, default, default, 0, false);
        bool savedOverride = _decoOverride, savedInk = _decoInkRange;
        double savedX = _decoX, savedW = _decoW;
        if (decorators > 0)
        {
            if (!_hlColored)
            {
                PaintDecorations(f, in run, decorators, textColor, under);
            }
            else
            {
                // A highlight that sets a color draws the text's own decorations in it, over its stretch.
                foreach (var piece in _hlColors)
                {
                    DecorateOver(f, in g, piece.From, piece.To);
                    _decoForce = piece.Color.Equals(_hlBaseColor) ? null : piece.Color;
                    PaintDecorations(f, in run, decorators, textColor, under);
                }

                _decoForce = null;
            }
        }

        // A layer's decorations belong to the box of the text it covers: the inline box around it, or the text itself in a block's own line.
        int parent = _tree.ParentOf(f);
        int own = parent >= 0 && (FragmentKind)_tree.KindOf(parent) == FragmentKind.Box ? parent : f;
        bool replaced = false;
        foreach (var span in _hlSpans)
        {
            if (!span.Paint.Decorated)
            {
                continue;
            }

            foreach (var piece in _hlColors)
            {
                if (piece.From < span.From || piece.To > span.To)
                {
                    continue;
                }

                DecorateOver(f, in g, piece.From, piece.To);
                _decorators[0] = own;
                _decoratorBoxes[0] = _tree.BoxOf(own);
                replaced = true;
                _decoStyle = span.Paint;
                _decoForce = span.Paint.DecorationColored && !span.Paint.Values.TextDecorationColor.IsCurrentColor ? null : HighlightColorAt(piece.From, span.Layer);
                PaintDecorations(f, in run, 1, textColor, under);
                _decoStyle = null;
                _decoForce = null;
            }
        }

        // The text's own decorators are wanted again after the glyphs.
        if (replaced && decorators > 0)
        {
            CollectDecorators(f);
        }

        _decoOverride = savedOverride;
        _decoInkRange = savedInk;
        _decoPiece = false;
        _decoX = savedX;
        _decoW = savedW;
    }

    private void DecorateOver(int f, in TextGeometry g, int from, int to)
    {
        double x0 = g.LocalX(f, from), x1 = g.LocalX(f, to);
        _decoOverride = true;
        _decoPiece = true;
        _decoInkRange = true;
        _decoX = _absX[f] + Math.Min(x0, x1);
        _decoW = Math.Abs(x1 - x0);
    }

    // A highlighted image is painted over with each layer's background, which hides it when opaque, or with a wash of its text color when
    // it has none (section 3.6.4).
    private void PaintHighlightedReplaced(int f, Box box, in BoxGeometry g)
    {
        HighlightView? view = _highlights;
        if (view is null || box.Node.Replaced != ReplacedKind.Image || box.Node.Kind != StyledNodeKind.Element || g.Content.IsEmpty)
        {
            return;
        }

        int source = box.Node.SourceIndex;
        if ((uint)source >= (uint)view.Ordinal.Length || view.Ordinal[source] < 0)
        {
            return;
        }

        long at = HighlightView.Position(view.Ordinal[source], 0), end = HighlightView.Position(view.After[source], 0);
        PaintColor current = new(box.Values.Color.R, box.Values.Color.G, box.Values.Color.B, box.Values.Color.A);
        int item = 0;
        for (int layer = 0; layer < view.Layers.Length; layer++)
        {
            HighlightView.Interval[] stretches = view.Layers[layer];
            int i = HighlightView.FirstEndingAfter(stretches, at);
            if (i >= stretches.Length || stretches[i].Start > at || stretches[i].End < end || PaintOfHighlight(box.Node, layer) is not { } paint)
            {
                continue;
            }

            current = paint.Color ?? current;
            PaintColor wash = paint.BackgroundIsCurrent ? current : paint.Background;
            if (wash.IsTransparent)
            {
                if (paint.Color is not { } set)
                {
                    continue;
                }

                wash = set with { A = set.A < 1f ? set.A : 0.8f };
            }

            _list.FillRect(Id2(f, PartHighlight, item++), SnapRect(g.Content.X, g.Content.Y, g.Content.Width, g.Content.Height), wash);
        }
    }
}
