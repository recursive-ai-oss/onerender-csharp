using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// The page's selected text (CSS Pseudo-Elements 4 section 3, `::selection`): each selected stretch of text is filled with the highlight and its glyphs
// are drawn in the highlight's color, selected images are tinted, and a line the selection runs past is extended by a space, as browsers draw it.
public sealed partial class Painter
{
    private bool _selRange;
    private int _selStartSource, _selStartOffset, _selEndSource, _selEndOffset;
    private readonly Dictionary<int, SelectionHighlight> _selHighlights = [];

    // The glyphs of the fragment being painted that are drawn in the highlight's color instead of the text's own: a range of the fragment's text, and the color.
    private int _selFgFrom = -1, _selFgTo;
    private PaintColor _selFg;

    // What the last paint or patch drew: the range, to find what a changed range touches.
    private bool _jsRange;

    // The last text the range takes in before the node it ends at; looked for once a paint, when a fragment asks.
    private (int Source, int End) _selLast;
    private int _jsStartSource, _jsStartOffset, _jsEndSource, _jsEndOffset;

    private const int PageSelectionPart = 25;
    private const int MaxSelectionPatch = 256;

    // Called while the options are resolved: reads the range from the host view.
    private void ResolvePageSelection(HostEditView? v)
    {
        _selRange = v is { HasSelectionRange: true } && v.Highlights is not null;
        _selHighlights.Clear();
        _selLast = (-1, 0);
        if (_selRange)
        {
            _selStartSource = v!.RangeStartSource;
            _selStartOffset = v.RangeStartOffset;
            _selEndSource = v.RangeEndSource;
            _selEndOffset = v.RangeEndOffset;
        }
    }

    private void SnapshotPageSelection()
    {
        _jsRange = _selRange;
        _jsStartSource = _selStartSource;
        _jsStartOffset = _selStartOffset;
        _jsEndSource = _selEndSource;
        _jsEndOffset = _selEndOffset;
    }

    private SelectionHighlight HighlightOf(StyledNode element)
    {
        if (!_selHighlights.TryGetValue(element.SourceIndex, out SelectionHighlight h))
        {
            h = _hostEdit!.Highlights!(element);
            _selHighlights[element.SourceIndex] = h;
        }

        return h;
    }

    // The part of fragment f's text the range covers, or false when it covers none of it or the text cannot be selected.
    private bool SelectedSpan(int f, out int from, out int to, out bool continues, out SelectionHighlight highlight)
    {
        from = to = 0;
        continues = false;
        highlight = default;
        Box box = _boxes.Make(_tree.BoxOf(f));
        StyledNode node = box.Node;
        if (node.IsNull || node.Kind is not (StyledNodeKind.Text or StyledNodeKind.FirstLetter))
        {
            return false;
        }

        (int source, int cut) = _boxes.Styled.TextOriginOf(node.Index);
        if (source < _selStartSource || source > _selEndSource)
        {
            return false;
        }

        int start = _tree.TextStartOf(f), end = start + _tree.TextLengthOf(f);
        from = Math.Max(source == _selStartSource ? _selStartOffset - cut : 0, start);
        to = Math.Min(source == _selEndSource ? _selEndOffset - cut : int.MaxValue, end);
        if (to <= from)
        {
            return false;
        }

        StyledNode parent = node.Parent;
        if (parent.IsNull)
        {
            return false;
        }

        highlight = HighlightOf(parent);
        continues = source == _selEndSource ? _selEndOffset > end + cut : _selEndOffset > 0 || TextFollows(source, end + cut);
        return highlight.Selectable;
    }

    // Whether the range, which ends before a node, takes in text after the fragment: a line break is selected only then. A range that ends
    // after the last text of a block does not run on into the next line.
    private bool TextFollows(int source, int end)
    {
        if (_selLast.Source < 0)
        {
            _selLast = (0, 0);
            for (int f = 0; f < _n; f++)
            {
                if ((FragmentKind)_tree.KindOf(f) != FragmentKind.Text)
                {
                    continue;
                }

                int node = _boxes.NodeIndexOf(_tree.BoxOf(f));
                if (node < 0)
                {
                    continue;
                }

                (int source_, int cut) = _boxes.Styled.TextOriginOf(node);
                (int Source, int End) at = (source_, cut + _tree.TextStartOf(f) + _tree.TextLengthOf(f));
                if (at.Source < _selEndSource && at.CompareTo(_selLast) > 0)
                {
                    _selLast = at;
                }
            }
        }

        return (source, end).CompareTo(_selLast) < 0;
    }

    // Paints a text fragment the range touches: the highlight under the glyphs and the glyphs in the highlight's color. False for a fragment it does
    // not touch, which paints as usual.
    private bool PaintSelectedText(int f)
    {
        // Text a custom highlight also covers is painted by the highlight layers, the selection on top of them.
        if (!SelectedSpan(f, out int from, out int to, out bool continues, out SelectionHighlight h) || CollectHighlights(f))
        {
            return false;
        }

        Box box = _boxes.Make(_tree.BoxOf(f));
        if (box.Values.WritingMode is not WritingModeKind.HorizontalTb)
        {
            return false;
        }

        var g = new TextGeometry(_tree, default, default, 0, false);
        Rect bb = _tree.AbsoluteBorderBox(_tree.Make(f));
        int start = _tree.TextStartOf(f), end = start + _tree.TextLengthOf(f);
        double x0 = bb.X + g.LocalX(f, from), x1 = bb.X + g.LocalX(f, to);
        double left = Math.Min(x0, x1), right = Math.Max(x0, x1);
        bool rtl = box.Values.Direction == DirectionKind.Rtl;
        if (to == end && continues && EndsLine(f))
        {
            // The line break is selected too, and shows as the width of a space.
            double space = SpaceWidth(f);
            if (rtl)
            {
                left -= space;
            }
            else
            {
                right += space;
            }
        }

        // The highlight covers the whole line, not just the height of the glyphs' box.
        (double top, double height) = SelectionExtent(f, bb.Y, bb.Height);

        if (!h.Background.IsTransparent)
        {
            _list.FillRect(ControlId(f, PageSelectionPart), SnapRect(left, top, right - left, height), h.Background);
        }

        if (h.ForegroundSet)
        {
            _selFgFrom = from - start;
            _selFgTo = to - start;
            _selFg = h.Foreground;
        }

        PaintTextSpelled(f);
        _selFgFrom = -1;
        return true;
    }

    // Where the selection of a fragment's text begins and how tall it is. It covers at least the text's own box and reaches to the edges of
    // the line (CSS Pseudo-Elements 4 section 3, highlight bounds): a line-height smaller than the font does not cut it, and a taller line or
    // neighbour extends it. A line within a pixel of the text's box counts as that box, so that rounding does not set the two apart.
    private (double Top, double Height) SelectionExtent(int f, double top, double height)
    {
        for (int a = _tree.ParentOf(f), up = 0; a >= 0 && up < 16; a = _tree.ParentOf(a), up++)
        {
            if (_tree.KindOf(a) == (byte)FragmentKind.Line)
            {
                Rect line = _tree.AbsoluteBorderBox(_tree.Make(a));
                if (Math.Abs(line.Height - height) < 1)
                {
                    return (top, height);
                }

                double from = Math.Min(top, line.Y);
                return (from, Math.Max(top + height, line.Y + line.Height) - from);
            }
        }

        return (top, height);
    }

    // Whether nothing but forced breaks follows the fragment on its line.
    private bool EndsLine(int f)
    {
        int cur = f;
        for (int up = 0; up < 64 && cur >= 0; up++)
        {
            for (int s = _tree.NextSiblingOf(cur); s >= 0; s = _tree.NextSiblingOf(s))
            {
                int b = _tree.BoxOf(s);
                if (b < 0 || _boxes.Make(b).Node is not { IsNull: false, Kind: StyledNodeKind.Element } n || n.TagName != "br")
                {
                    return false;
                }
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

    private double SpaceWidth(int f)
    {
        GlyphRunId id = _tree.GlyphRunOf(f);
        if (!id.IsValid)
        {
            return 0;
        }

        GlyphRun run = _tree.GetGlyphRun(id);
        int glyph = run.Face.GetGlyphIndex(' ');
        int upem = Math.Max(run.Face.Metrics.UnitsPerEm, 1);
        return glyph == 0 ? 0 : run.Face.GetAdvance(glyph) * run.FontSize / upem;
    }

    // A selected image is covered by the highlight color, as a browser tints it so that it shows as selected.
    private void PaintSelectedReplaced(int f, Box box, in BoxGeometry g)
    {
        if (!_selRange || box.Node.Replaced != ReplacedKind.Image || box.Node.Kind != StyledNodeKind.Element || g.Content.IsEmpty)
        {
            return;
        }

        int source = box.Node.SourceIndex;
        if (source < _selStartSource || source >= _selEndSource)
        {
            return;
        }

        SelectionHighlight h = HighlightOf(box.Node);
        if (!h.Selectable || h.Background.IsTransparent)
        {
            return;
        }

        // The image shows through the tint: an opaque highlight covers it four fifths, a translucent one as much as its alpha. The unstyled highlight tints a little
        // darker than it fills text.
        PaintColor c = h.Default ? new PaintColor(0f, 65 / 255f, 197 / 255f, 1f) : h.Background;
        _list.FillRect(ControlId(f, PageSelectionPart + 1), SnapRect(g.Content.X, g.Content.Y, g.Content.Width, g.Content.Height), c with { A = c.A < 1f ? c.A : 0.8f });
    }

    // The last text source before a node, or the node itself when there is none.
    private int TextBefore(int source)
    {
        int last = -1;
        for (int f = 0; f < _n; f++)
        {
            if ((FragmentKind)_tree.KindOf(f) == FragmentKind.Text && _boxes.NodeIndexOf(_tree.BoxOf(f)) is int node and >= 0
                && _boxes.Styled.TextSourceOf(node) is int text && text < source && text > last)
            {
                last = text;
            }
        }

        return last < 0 ? source : last;
    }

    // Marks the fragments whose selected state may differ between the last paint and this one: the text and images between the old and the new start
    // and between the old and the new end, or all of the old or the new range when the other is none.
    private bool MarkPageSelection()
    {
        bool had = _jsRange, has = _selRange;
        if (!had && !has)
        {
            return true;
        }

        int a0, a1, b0, b1;
        if (had && has)
        {
            if (_jsStartSource == _selStartSource && _jsStartOffset == _selStartOffset && _jsEndSource == _selEndSource && _jsEndOffset == _selEndOffset)
            {
                return true;
            }

            a0 = Math.Min(_jsStartSource, _selStartSource);
            a1 = Math.Max(_jsStartSource, _selStartSource);
            b0 = Math.Min(_jsEndSource, _selEndSource);
            b1 = Math.Max(_jsEndSource, _selEndSource);
        }
        else
        {
            a0 = b0 = had ? _jsStartSource : _selStartSource;
            a1 = b1 = had ? _jsEndSource : _selEndSource;
        }

        // Where a range ends before a node, the text before it shows its line break or not (TextFollows).
        if ((had && _jsEndOffset == 0) || (has && _selEndOffset == 0))
        {
            b0 = TextBefore(b0);
        }

        int marked = 0;
        for (int f = 0; f < _n; f++)
        {
            int box = _tree.BoxOf(f);
            if (box < 0 || ((FragmentKind)_tree.KindOf(f) != FragmentKind.Text && _boxes.KindOf(box) != (byte)BoxKind.Replaced))
            {
                continue;
            }

            int node = _boxes.NodeIndexOf(box);
            if (node < 0)
            {
                continue;
            }

            int source = (FragmentKind)_tree.KindOf(f) == FragmentKind.Text ? _boxes.Styled.TextOriginOf(node).Source : _boxes.Styled.SourceIndexOf(node);
            if ((source >= a0 && source <= a1) || (source >= b0 && source <= b1))
            {
                Mark(f);
                marked++;
            }
        }

        // Each fragment that now paints another number of items splices its range, and a splice walks the fragments; past a few hundred the page is painted again.
        return marked <= MaxSelectionPatch && _rCount <= _n / 2;
    }
}
