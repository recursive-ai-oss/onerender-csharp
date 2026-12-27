using OneFont;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class InlineWorker
{
    // ------------------------------------------------------------------ font metrics and line-height

    // The room a first line leaves above it for ruby annotation rows and emphasis marks: unlimited in a plain block, whose first line lets
    // them overflow its start (measured in Chrome with margins of 0 and 30 px alike). None when the block has a top border, forms its own
    // formatting context (inline-block, table cell, flex item, float, ...) or has a float beside the line, where the line grows by the rows.
    private double FirstLineRoom()
    {
        ref readonly ComputedValues cv = ref _container.Values;
        bool own = _container.Context != FormattingContext.Block || cv.Floating != FloatKind.None || cv.Position is PositionKind.Absolute or PositionKind.Fixed || cv.IsScrollContainer;
        return own || _besideFloat || cv.BorderTopWidth > 0 ? 0 : double.PositiveInfinity;
    }

    private void FontBox(in ComputedValues v, StyleId style, out double a, out double d, out double gap, out double xh)
    {
        int slot = style.Index & 255;
        int version = _fonts.Catalog.Version;
        long generation = _boxes.Styled.Styles.Generation;
        if (_mcStyle[slot] == style.Index && _mcVersion[slot] == version && _mcGeneration[slot] == generation && style.Index != 0)
        {
            a = _mcA[slot]; d = _mcD[slot]; gap = _mcGap[slot]; xh = _mcXh[slot];
            return;
        }

        FontMetricsInfo m = _fonts.GetMetrics(in v);
        RoundMetrics(m, out a, out d, out gap);
        xh = m.XHeight > 0 ? m.XHeight : v.FontSize * 0.5;
        _mcStyle[slot] = style.Index;
        _mcVersion[slot] = version;
        _mcGeneration[slot] = generation;
        _mcA[slot] = a; _mcD[slot] = d; _mcGap[slot] = gap; _mcXh[slot] = xh;
    }

    // CSS Inline 3 section 6.3 (text-box-edge): where the over and under edges of the line's root inline box lie, for text-box-trim in the
    // block layout. Over is measured down from the top of the line and Under up from its bottom. auto is text, the font's ascent and descent;
    // cap and ex are heights above the baseline, alphabetic is the baseline, ideographic the em box centred on the central baseline.
    private void SetLineEdges(Fragment line, int root, double rb, double lineH)
    {
        ref readonly ComputedValues cv = ref _container.Values;
        TextEdge(_boxes.Make(_flOn ? _flRoot : root), cv.Ext.TextBoxOver, cv.Ext.TextBoxUnder, in _bm[root], out double above, out double below);
        _out.SetLineEdge(line, rb - above, lineH - rb - below);
    }

    // The distances from a box's baseline to its text-box-edge over edge (up) and under edge (down), for the box's first available font.
    private void TextEdge(Box box, byte over, byte under, in BM m, out double above, out double below)
    {
        above = m.A;
        below = m.D;
        if (over is 2 or 3 or 4 or 5 || under is 3 or 4)
        {
            double half = ((m.A - m.D) / 2) + (m.Size / 2);
            if (over == 2)
            {
                double cap = _fonts.GetMetrics(in box.Values).CapHeight * _fit;
                // Cap and ex heights are measured from the alphabetic baseline, which lies Central below the baseline of upright and mixed
                // vertical text (CSS Inline 3 section 3.2).
                above = (cap > 0 ? cap : m.Size * 0.7) - m.Central;
            }
            else if (over == 3)
            {
                above = m.XH - m.Central;
            }
            else if (over is 4 or 5)
            {
                above = half;
            }

            if (under is 3 or 4)
            {
                below = m.Size - half;
            }
        }

        if (under == 2)
        {
            below = m.Central;
        }
    }

    private void RoundMetrics(FontMetricsInfo m, out double a, out double d, out double gap) =>
        RoundMetrics(m, _boxes.Styled.Styles.DevicePixelRatio, out a, out d, out gap);

    /// <summary>The ascent, descent and line gap of a face as the line box uses them: whole device pixels.</summary>
    internal static void RoundMetrics(FontMetricsInfo m, double dpr, out double a, out double d, out double gap)
    {
        // The reference browser works with whole-pixel ascent, descent and line gap; matching it keeps line boxes on its pixel grid
        // (evidence: the inline lab differential). Its pixels are device pixels: it lays out at the scaled font size, so at a ratio of 1.5
        // the ascent of a 14px font is rounded as a 21px one and is a multiple of 1/1.5 px.
        double da = Math.Round(m.Ascent * dpr, MidpointRounding.AwayFromZero);
        double dd = Math.Round(m.Descent * dpr, MidpointRounding.AwayFromZero);
        if (dpr != 1 && dd < m.Descent * dpr && da >= 1)
        {
            // Measured against Chrome 156 (testdata/raster/chrome-line-metrics.tsv): off a ratio of exactly 1, a descent that rounded
            // down takes the pixel from the ascent, so the content area keeps its height and the baseline sits one pixel higher.
            da--;
            dd++;
        }

        a = da / dpr;
        d = dd / dpr;
        gap = Math.Round(m.LineGap * dpr, MidpointRounding.AwayFromZero) / dpr;
    }

    /// <summary>
    /// CSS Inline 3 §4.2 (<c>line-height: normal</c>): the inline box takes the ascent and descent of every font used for its text on
    /// the line, so a fallback font taller than the primary face grows the line. Applies to the owner of a text piece whose own
    /// line-height is normal.
    /// </summary>
    private void WidenForFallback(in Piece p)
    {
        int bi = BmOf(p.Owner);
        Box owner = _boxes.Make(p.Owner == _container.Index && _flOn ? _flRoot : p.Owner);
        // Vertical lines are not widened yet: sideways, mixed and upright text must size a line alike (mongolian-orientation), and the
        // central baseline has no fallback model.
        if (owner.Values.LineHeight.Kind != LengthKind.Normal || owner.Values.WritingMode is not WritingModeKind.HorizontalTb)
        {
            return;
        }

        ShapedText? st = _shaped[p.Elem];
        if (st is null)
        {
            return;
        }

        ReadOnlySpan<ShapedTextSegment> segs = st.Segments;
        if (segs.Length == 0)
        {
            return;
        }

        // The content area (backgrounds, borders) stays that of the first available font (CSS2 section 10.6.1); only the line box grows,
        // so the extra goes into the half-leading above and below.
        ref BM m = ref _bm[bi];
        double top = m.A + m.HL, bottom = m.D + m.HB;
        bool rtl = (_el[p.Elem].Flags & EF.Rtl) != 0;
        int k = st.Clusters.Length;
        int va = rtl ? k - p.Cb : p.Ca;
        int vb = rtl ? k - p.Ca : p.Cb;
        for (int i = 0; i < segs.Length; i++)
        {
            if (segs[i].ClusterStart >= vb || segs[i].ClusterStart + segs[i].ClusterCount <= va)
            {
                continue;
            }

            RoundMetrics(segs[i].Face.GetMetrics(st.Size), out double fa, out double fd, out double fg);
            double fl = Math.Floor((fg * _boxes.Styled.Styles.DevicePixelRatio / 2) + 1e-9) / _boxes.Styled.Styles.DevicePixelRatio;
            top = Math.Max(top, fa + fl);
            bottom = Math.Max(bottom, fd + fg - fl);
        }

        m.HL = top - m.A;
        m.HB = bottom - m.D;
    }

    internal static double LineHeightOf(in ComputedValues v, double a, double d, double gap)
    {
        Length lh = v.LineHeight;
        return lh.Kind switch
        {
            LengthKind.Number => LayoutUnits.NumberLineHeight(lh.Value, v.FontSize),
            LengthKind.Px => LayoutUnits.LengthLineHeight(lh.Value),
            LengthKind.Percent => LayoutUnits.LengthLineHeight(lh.Value / 100 * v.FontSize),
            LengthKind.Calc => LayoutUnits.LengthLineHeight(lh.Resolve(v.FontSize)),
            _ => a + d + gap, // normal
        };
    }

    /// <summary>True when the box's lines are aligned on the central baseline (vertical-rl and vertical-lr with mixed or upright orientation).</summary>
    internal static bool CentralBaseline(in ComputedValues v) =>
        v.WritingMode is WritingModeKind.VerticalRl or WritingModeKind.VerticalLr && v.TextOrientation != TextOrientationKind.Sideways;

    private void InitBoxMetrics(int b, bool isRoot)
    {
        Box bx = _boxes.Make(isRoot && _flOn ? _flRoot : b);
        ref readonly ComputedValues v = ref Fitted(in bx.Values);
        double a, d, gap, xh;
        if (_fit == 1)
        {
            FontBox(in v, bx.Style, out a, out d, out gap, out xh);
        }
        else
        {
            // The cache is by style, and these are metrics of the fitted size.
            FontMetricsInfo scaled = _fonts.GetMetrics(in v);
            RoundMetrics(scaled, out a, out d, out gap);
            xh = scaled.XHeight > 0 ? scaled.XHeight : v.FontSize * 0.5;
        }

        double l = LineHeightOf(in v, a, d, gap);
        ref BM m = ref _bm[b];
        m.Stamp = _stamp;
        m.A = a;
        m.D = d;
        m.Central = 0;
        if (CentralBaseline(in v))
        {
            // CSS Inline 3 §3.2 (dominant-baseline: auto): upright and mixed vertical text sits on the central baseline, the middle of the
            // em box, so a box extends equally to both sides of it and its glyphs' alphabetic baseline lies below it.
            m.A = m.D = (a + d) / 2;
            m.Central = (a - d) / 2;
        }

        // Half-leading: the top half is rounded down to a whole device pixel and the bottom half takes the rest.
        double leading = l - (a + d);
        double dpr = _boxes.Styled.Styles.DevicePixelRatio;
        m.HL = Math.Floor((leading * dpr / 2) + 1e-9) / dpr;
        m.HB = leading - m.HL;
        if (v.Ext.EmphasisShape != 0 && v.OwnFrame != FlowFrame.HorizontalTb)
        {
            // CSS Text Decoration 4 section 3.4: the marks take the place of a ruby annotation. In vertical text the annotation row belongs to
            // the line (in horizontal text it hangs outside, as ruby does), so the line grows by the row: half the font size at line-height 1.
            if (TextExt.EmphasisOver(in v))
            {
                m.HL += v.FontSize / 2;
            }
            else
            {
                m.HB += v.FontSize / 2;
            }
        }
        else if (v.Ext.EmphasisShape != 0)
        {
            // Horizontal text: the mark row sits against the content area, inside the half-leading, so the line grows only by what the row
            // needs beyond it (CSS Text Decoration 4 section 3.4, CSS Ruby 1 section 3.6).
            bool chinese = (v.Ext.EmphasisPosition & TextExt.EmphasisAuto) != 0 && _boxes.Styled.LanguageOf(bx.Node.Index).StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            if (TextExt.EmphasisOver(in v, chinese))
            {
                // The row's bottom edge lies 0.8 em above the baseline (as for a ruby annotation), a little inside the content area, and it
                // may use what the previous line leaves below its text, or overflow a block's start, as ruby annotations do (RubyOverlap).
                double room = _lineFirst ? FirstLineRoom() : Math.Max(0, m.HB);
                m.HL = Math.Max(m.HL, (v.FontSize / 2) - (a - (Math.Round(v.FontSize * 0.8 * dpr, MidpointRounding.AwayFromZero) / dpr)) - room);
            }
            else
            {
                m.HB = Math.Max(m.HB, v.FontSize / 2);
            }
        }

        m.XH = xh;
        m.Size = v.FontSize;
        m.Mode = 0;
        m.Excl = false;
        m.ExclHard = false;
        m.Shift = 0;
        m.Abs = 0;
        m.Parent = -1;
        m.Texty = false;
        m.Bare = _quirks && !isRoot && _boxes.Make(b).Kind == BoxKind.Inline && v.BorderLeftWidth == 0 && v.BorderRightWidth == 0 && v.PaddingLeft.Resolve(0) == 0 && v.PaddingRight.Resolve(0) == 0;
        if (_tn == _touched.Length)
        {
            Array.Resize(ref _touched, _tn * 2);
        }

        _touched[_tn++] = b;
        if (isRoot)
        {
            return;
        }

        int parent = bx.Parent.Index;
        if (_anon >= 0 && parent == _container.Index)
        {
            parent = _anon; // inside the anonymous ::first-line inline box
        }

        m.Parent = parent;
        ref BM p = ref _bm[parent];
        AlignShift(in v, l, m.A, m.D, m.HL, m.HB, ref p, out m.Mode, out m.Shift);
        m.ExclHard = m.Mode != 0 || p.ExclHard;
        m.Excl = m.ExclHard || p.Excl || (bx.Flags & BoxTraits.OutsideRichMarker) != 0;
        m.Abs = p.Abs + m.Shift;
    }

    /// <summary>
    /// CSS2 §10.8.1 <c>vertical-align</c>: where this box's baseline sits relative to its parent's baseline, y down. Boxes aligned to the
    /// line's top or bottom are placed once the line height is known. The shifts for <c>sub</c> and <c>super</c> are the usual
    /// browser values (the spec leaves them to the user agent).
    /// </summary>
    private static void AlignShift(in ComputedValues v, double lineHeight, double a, double d, double hl, double hb, ref BM parent, out byte mode, out double shift)
    {
        mode = 0;
        shift = 0;
        switch (v.VerticalAlign)
        {
            case VerticalAlignKind.Sub:
                shift = parent.Size / 5 + 1;
                break;
            case VerticalAlignKind.Super:
                shift = -(parent.Size / 3 + 1);
                break;
            case VerticalAlignKind.TextTop:
                shift = -parent.A + a + hl;
                break;
            case VerticalAlignKind.TextBottom:
                shift = parent.D - (d + hb);
                break;
            case VerticalAlignKind.Middle:
                // The middle of the box with its half-leading, whose two halves differ where the top one was rounded down.
                shift = -parent.XH / 2 - ((d + hb) - (a + hl)) / 2;
                break;
            case VerticalAlignKind.Top:
                mode = 1;
                break;
            case VerticalAlignKind.Bottom:
                mode = 2;
                break;
            case VerticalAlignKind.Center:
                mode = 3;
                break;
            case VerticalAlignKind.Length:
                shift = -v.VerticalAlignOffset.Resolve(lineHeight);
                break;
            default:
                if (v.VerticalAlignBaselineMiddle)
                {
                    // HTML §15.4.3 align=middle: the box's vertical middle on the parent's baseline.
                    shift = (a - d) / 2;
                }

                break;
        }
    }

    // CSS Positioning 3 §3.1: a percentage top or bottom resolves against the height of the containing block when that height does not
    // depend on its content; for a block container with a length height that is the content box's height. NaN otherwise.
    private double ContainerDefiniteHeight()
    {
        ref readonly ComputedValues cv = ref _container.Values;
        if (cv.Height.Kind != LengthKind.Px || double.IsNaN(cv.Height.Value))
        {
            return double.NaN;
        }

        double h = cv.Height.Value;
        if (cv.BoxSizing == BoxSizingKind.BorderBox)
        {
            if (cv.PaddingTop.Kind != LengthKind.Px || cv.PaddingBottom.Kind != LengthKind.Px)
            {
                return double.NaN;
            }

            h -= cv.BorderTopWidth + cv.BorderBottomWidth + cv.PaddingTop.Value + cv.PaddingBottom.Value;
        }

        return Math.Max(0, h);
    }

    private int _anon = -1;

    private int BmOf(int owner) => _anon >= 0 && owner == _container.Index ? _anon : owner;

    // CSS Pseudo-Elements 4 section 2.1: ::first-line acts as an anonymous inline box around the first line's content, so its
    // vertical-align moves that content (and the box's own strut) relative to the block's strut. The box takes the slot after the last
    // real box in the metrics table.
    private void InitAnonFirstLine()
    {
        _anon = -1;
        if (!_flOn)
        {
            return;
        }

        ref readonly ComputedValues fv = ref _boxes.Make(_flRoot).Values;
        if (fv.VerticalAlign == VerticalAlignKind.Baseline && fv.VerticalAlignOffset.Value == 0)
        {
            return;
        }

        int slot = _boxes.Count;
        ref BM root = ref _bm[_container.Index];
        ref BM m = ref _bm[slot];
        FontBox(in fv, _boxes.Make(_flRoot).Style, out double a, out double d, out double gap, out double xh);
        double l = LineHeightOf(in fv, a, d, gap);
        m = root;
        m.Stamp = _stamp;
        m.Parent = _container.Index;
        m.Bare = false;
        AlignShift(in fv, l, root.A, root.D, root.HL, root.HB, ref root, out m.Mode, out m.Shift);
        m.Excl = m.Mode != 0 || root.Excl;
        m.ExclHard = m.Mode != 0 || root.ExclHard;
        m.Abs = root.Abs + m.Shift;
        if (_tn == _touched.Length)
        {
            Array.Resize(ref _touched, _tn * 2);
        }

        _touched[_tn++] = slot;
        _anon = slot;
    }

    private void EnsureBox(int b)
    {
        if (_bm[b].Stamp == _stamp)
        {
            return;
        }

        int root = _container.Index;
        int cnt = 0;
        int cur = b;
        while (cur != root && _bm[cur].Stamp != _stamp)
        {
            if (cnt == _chain.Length)
            {
                Array.Resize(ref _chain, cnt * 2);
            }

            _chain[cnt++] = cur;
            cur = _boxes.Make(cur).Parent.Index;
        }

        if (cur == root && _bm[root].Stamp != _stamp)
        {
            InitBoxMetrics(root, true);
        }

        while (cnt > 0)
        {
            InitBoxMetrics(_chain[--cnt], false);
        }
    }

    // ------------------------------------------------------------------ one line

    private int Lca(int a, int b)
    {
        while (a != b)
        {
            if (_bdepth[a] > _bdepth[b])
            {
                a = _boxes.Make(a).Parent.Index;
            }
            else if (_bdepth[b] > _bdepth[a])
            {
                b = _boxes.Make(b).Parent.Index;
            }
            else
            {
                a = _boxes.Make(a).Parent.Index;
                b = _boxes.Make(b).Parent.Index;
            }
        }

        return a;
    }

    private const int MaxEdgeFixPieces = 1024;

    /// <summary>
    /// An inline box's margin, border and padding sit on the physical side its own direction starts from (CSS Writing Modes 3 §2, CSS2 §8.1):
    /// the start edge of a right-to-left box is at its right, the end edge at its left, even where the box holds a left-to-right run, where
    /// the bidi order alone would put the start edge at the left. Edges that came out on the wrong side move to the other end of the
    /// contiguous pieces of their box on this line. Skipped for very long lines, where the order is left as the bidi algorithm gave it.
    /// </summary>
    private void PlaceBoxEdges()
    {
        if (_pn > MaxEdgeFixPieces)
        {
            return;
        }

        for (int li = 0; li < _pn; li++)
        {
            ref Piece p = ref _pc[li];
            if (p.Kind is not (PK.Open or PK.Close))
            {
                continue;
            }

            int box = _el[p.Elem].Box;
            bool runRtl = (p.Level & 1) != 0;
            if ((V(box).Direction == DirectionKind.Rtl) == runRtl)
            {
                continue;
            }

            // The box's content lies after an open edge and before a close edge in the reading direction of the run.
            int dir = (p.Kind == PK.Open) != runRtl ? 1 : -1;
            int k = Array.IndexOf(_order, li, 0, _pn);
            int j = k;
            while (j + dir >= 0 && j + dir < _pn && InSubtree(_pc[_order[j + dir]].Owner, box))
            {
                j += dir;
            }

            if (j == k)
            {
                continue;
            }

            if (dir > 0)
            {
                Array.Copy(_order, k + 1, _order, k, j - k);
            }
            else
            {
                Array.Copy(_order, j, _order, j + 1, k - j);
            }

            _order[j] = li;
        }
    }

    /// <summary>
    /// CSS Writing Modes 3 §2.4.5.2: when reordering splits an inline box into fragments with other content between them, the margin, border and
    /// padding of its start edge go on the start-most fragment in visual order and those of its end edge on the end-most, not where the
    /// logical start and end happen to land. The edges of such a box move to the visual ends of its pieces on the line.
    /// </summary>
    private void PlaceSplitBoxEdges()
    {
        if (_pn > MaxEdgeFixPieces)
        {
            return;
        }

        bool mixed = false;
        for (int i = 1; i < _pn && !mixed; i++)
        {
            mixed = _pc[i].Level != _pc[0].Level;
        }

        if (!mixed)
        {
            return;
        }

        for (int li = 0; li < _pn; li++)
        {
            if (_pc[li].Kind is not (PK.Open or PK.Close))
            {
                continue;
            }

            int box = _el[_pc[li].Elem].Box;
            bool seen = false;
            for (int e = 0; e < li && !seen; e++)
            {
                seen = _pc[e].Kind is PK.Open or PK.Close && _el[_pc[e].Elem].Box == box;
            }

            if (seen)
            {
                continue;
            }

            // The extent of the box's own content in visual order, and whether other content stands inside it.
            int first = -1, last = -1;
            for (int k = 0; k < _pn; k++)
            {
                ref Piece q = ref _pc[_order[k]];
                if (!InSubtree(q.Owner, box) || (q.Kind is PK.Open or PK.Close && _el[q.Elem].Box == box))
                {
                    continue;
                }

                first = first < 0 ? k : first;
                last = k;
            }

            if (first < 0)
            {
                continue;
            }

            bool split = false;
            for (int k = first; k <= last && !split; k++)
            {
                split = !InSubtree(_pc[_order[k]].Owner, box);
            }

            if (!split)
            {
                continue;
            }

            // Take the box's own edge pieces out of the order, then put the left edge before the first content piece and the right edge after the last.
            bool rtl = V(box).Direction == DirectionKind.Rtl;
            int open = -1, close = -1, w = 0;
            for (int k = 0; k < _pn; k++)
            {
                int idx = _order[k];
                if (_pc[idx].Kind is PK.Open or PK.Close && _el[_pc[idx].Elem].Box == box)
                {
                    if (_pc[idx].Kind == PK.Open)
                    {
                        open = idx;
                    }
                    else
                    {
                        close = idx;
                    }

                    continue;
                }

                _order[w++] = idx;
            }

            // Recompute the extent in the compacted order.
            first = last = -1;
            for (int k = 0; k < w; k++)
            {
                if (InSubtree(_pc[_order[k]].Owner, box))
                {
                    first = first < 0 ? k : first;
                    last = k;
                }
            }

            int leftEdge = rtl ? close : open, rightEdge = rtl ? open : close;
            // Insert the right edge first so the left insertion does not shift it.
            if (rightEdge >= 0)
            {
                Array.Copy(_order, last + 1, _order, last + 2, w - last - 1);
                _order[last + 1] = rightEdge;
                w++;
            }

            if (leftEdge >= 0)
            {
                Array.Copy(_order, first, _order, first + 1, w - first);
                _order[first] = leftEdge;
                w++;
            }
        }
    }

    private bool InSubtree(int owner, int box)
    {
        while (owner != box)
        {
            if (_bdepth[owner] <= _bdepth[box])
            {
                return false;
            }

            owner = _boxes.Make(owner).Parent.Index;
        }

        return true;
    }

    // A finished segment widens its parent: an inline box's fragment spans the fragments of the boxes inside it.
    private int CloseSeg(int seg)
    {
        int parent = _sg[seg].Parent;
        if (parent >= 0)
        {
            _sg[parent].MinX = Math.Min(_sg[parent].MinX, _sg[seg].MinX);
            _sg[parent].MaxX = Math.Max(_sg[parent].MaxX, _sg[seg].MaxX);
        }

        return parent;
    }

    private int PushSeg(int parent, int box, int depth)
    {
        Ensure(ref _sg, _sgn + 1);
        ref Seg s = ref _sg[_sgn];
        s = default;
        s.Box = box;
        s.Parent = parent;
        s.Depth = depth;
        s.MinX = double.PositiveInfinity;
        s.MaxX = double.NegativeInfinity;
        return _sgn++;
    }

    private static int AlignMode(TextAlignKind k, bool rtl) => k switch
    {
        TextAlignKind.Left => 0,
        TextAlignKind.Right => 1,
        TextAlignKind.Center => 2,
        TextAlignKind.Justify or TextAlignKind.JustifyAll => 3,
        TextAlignKind.End => rtl ? 0 : 1,
        _ => rtl ? 1 : 0, // start, match-parent (resolved when computed)
    };

    /// <summary>
    /// Vertical metrics of the line in <c>_pc</c> (CSS2 §10.8, CSS Inline 3 §4): the box and atomic baselines, the line box height
    /// and the baseline's distance from the line top.
    /// </summary>
    private void VerticalMetrics(out double rb, out double lineH)
    {
        int root = _container.Index;
        _stamp++;
        _tn = 0;
        EnsureBox(root);
        InitAnonFirstLine();

        // ---- vertical metrics (CSS2 §10.8, CSS Inline 3 §4)
        double minTop = double.PositiveInfinity, maxBottom = double.NegativeInfinity, tallAligned = 0, tallBottom = 0;
        for (int i = 0; i < _pn; i++)
        {
            ref Piece p = ref _pc[i];
            EnsureBox(p.Owner);
            if (p.Kind == PK.Text)
            {
                WidenForFallback(in p);
            }

            if (p.Kind != PK.Atomic)
            {
                continue;
            }

            ref Elem el = ref _el[p.Elem];
            Box ab = _boxes.Make(el.Box);
            ref readonly ComputedValues av = ref ab.Values;
            ref BM ob = ref _bm[BmOf(p.Owner)];
            if (!el.RubyMoved && (el.Over > 0 || el.Under > 0) && el.Frag >= 0 && (ab.Flags & BoxTraits.RubyColumn) != 0)
            {
                el.RubyMoved = true;
                // The rows' bottom edge lies 0.8 em above the base baseline; the base font's rounded ascent says how far that is inside its
                // content area. The room above is the previous line's half-leading below its text (FirstLineRoom on a block's first line).
                FontBox(in av, ab.Style, out double ra, out double rd, out double rgap, out _);
                double dpr = _boxes.Styled.Styles.DevicePixelRatio;
                // Only text sets the edge: a base row made taller by an atomic inline has its own top, which the rows sit on.
                Fragment colFrag = _out.Make(el.Frag);
                bool textRow = FindRubyBaseRow(colFrag, out _, out _, out _, out double rowH) && rowH <= Math.Max(ob.A + ob.D + ob.HL + ob.HB, LineHeightOf(in av, ra, rd, rgap)) + 0.001;
                double inset = !textRow || HoldsRubyColumn(colFrag) ? 0 : ra - (Math.Round(av.FontSize * 0.8 * dpr, MidpointRounding.AwayFromZero) / dpr);
                double room = !textRow ? 0 : _lineFirst ? FirstLineRoom() : Math.Max(0, ob.HB);
                RubyOverlap(_out.Make(el.Frag), ob.HL, ob.HB, inset, room, ref el);
                FitUnderAnnotationBoxes(_out.Make(el.Frag));
            }

            double a = el.Base - el.Over, d = el.H - el.Base - el.Under;
            if (!_lineLast && el.RubyUnder > 0)
            {
                // Browsers let an under annotation reach into the line that follows: that line's text starts above the annotation's bottom
                // edge by how far the font's content area is taller than its em (a Liberation Sans 20 px content area is 22 px, so 2 px;
                // Ahem's is exactly its em, so none), inside its own half-leading above the text. So a line with more after it grows by the
                // annotation less the half-leading below the base (already taken off) and less that reach and half-leading. The last line of
                // a block grows by the annotation less the half-leading below only. Measured in Chrome 156 at line-heights 20, 22, 24 and
                // 30 px on 16 and 20 px Liberation Sans and on Ahem.
                FontBox(in av, ab.Style, out double fa, out double fd, out _, out _);
                d -= Math.Min(el.RubyUnder, Math.Max(0, ob.HL + Math.Max(0, fa + fd - av.FontSize)));
            }
            if (el.NoLine)
            {
                // A ruby column with nothing in its base row takes the height of an empty line of the ruby container around it.
                a = ob.A + ob.HL + el.RubyTop;
                d = ob.D + ob.HL;
                el.Base = el.Over + a;
            }

            double l = LineHeightOf(in av, a, d, 0);
            AlignShift(in av, l, a, d, 0, 0, ref ob, out byte mode, out double shift);
            p.VMode = mode;
            p.Shift = shift;
            if (mode != 0)
            {
                tallAligned = Math.Max(tallAligned, el.H);
                if (mode == 2)
                {
                    tallBottom = Math.Max(tallBottom, el.H);
                }
            }
            else if (!ob.ExclHard)
            {
                // An outside marker's text does not size the line, but an image or other atomic box in it does (CSS Lists 3 section 3.1).
                double bs = ob.Abs + shift;
                minTop = Math.Min(minTop, bs - a);
                maxBottom = Math.Max(maxBottom, bs + d);
            }
        }

        // Quirks §3.4: in quirks and limited-quirks mode a block has no strut, so a line whose root box holds no text of its own is as
        // tall as what the other boxes on it need.
        // The line break that ends a line does not count as text of its own: it takes no strut when other boxes are on the line
        // (css-inline br-line-height-inherited-quirks), but a line holding nothing else keeps the strut.
        bool noStrut = _quirks;
        bool rootBr = false, otherPiece = false, onlyExcluded = false;
        for (int i = 0; noStrut && i < _pn; i++)
        {
            ref Piece q = ref _pc[i];
            // CSS Overflow 4 section 4.2: a line whose whole content the block ellipsis displaced has a strut of the root inline box, whatever the document's mode.
            if (q.Owner == root && q.Kind is PK.Text or PK.Tab or PK.Hyphen or PK.Leader or PK.Ellipsis)
            {
                noStrut = false;
            }
            else if (q.Owner == root && q.Kind == PK.Br)
            {
                rootBr = true;
            }
            else if (_bm[BmOf(q.Owner)].Excl)
            {
                // An outside marker does not size the line (CSS Lists 3 §3.1), so a line holding only it is not made of "other boxes".
                onlyExcluded = true;
            }
            else
            {
                otherPiece = true;
            }
        }

        if (noStrut && (rootBr || onlyExcluded) && !otherPiece)
        {
            noStrut = false;
        }

        // Quirks §3.3: in the same modes an inline box without text of its own, and without a border or padding at its sides, does not
        // count towards the line's height either (measured from Chrome 156).
        for (int i = 0; _quirks && i < _pn; i++)
        {
            ref Piece q = ref _pc[i];
            if (q.Kind is PK.Text or PK.Tab or PK.Hyphen or PK.Leader or PK.Ellipsis or PK.Br)
            {
                _bm[BmOf(q.Owner)].Texty = true;
            }
        }

        for (int i = 0; i < _tn; i++)
        {
            ref BM m = ref _bm[_touched[i]];
            if ((noStrut && _touched[i] == root) || (m.Bare && !m.Texty))
            {
                continue;
            }

            if (m.Mode != 0)
            {
                double hgt = m.A + m.D + m.HL + m.HB;
                tallAligned = Math.Max(tallAligned, hgt);
                if (m.Mode == 2)
                {
                    tallBottom = Math.Max(tallBottom, hgt);
                }
            }
            else if (!m.Excl)
            {
                minTop = Math.Min(minTop, m.Abs - (m.A + m.HL));
                maxBottom = Math.Max(maxBottom, m.Abs + m.D + m.HB);
            }
        }

        if (!double.IsFinite(minTop) || !double.IsFinite(maxBottom))
        {
            // Nothing sized the line (every box on it was left out): an empty line, not an infinite one.
            minTop = maxBottom = 0;
        }

        rb = -minTop;
        // CSS Inline 3 §4.2.3 leaves open where the rest of the line sits when a bottom-aligned box is taller than it. In horizontal text browsers
        // grow the line upward for such a box (and downward for a top-aligned one), so the other boxes move down with the baseline;
        // the vertical modes keep the rest of the line at the line-over side.
        double rest = maxBottom - minTop;
        if (double.IsFinite(rest) && tallBottom > rest && _container.Values.WritingMode == WritingModeKind.HorizontalTb)
        {
            rb += tallBottom - rest;
            rest = tallBottom;
        }

        lineH = Math.Max(rest, tallAligned);
        for (int i = 0; i < _tn; i++)
        {
            ref BM m = ref _bm[_touched[i]];
            if (m.Parent >= 0)
            {
                ref BM par = ref _bm[m.Parent];
                m.Abs = m.Mode switch
                {
                    1 => m.A + m.HL - rb,
                    2 => lineH - rb - (m.D + m.HB),
                    3 => (lineH / 2) - ((m.A + m.D + m.HL + m.HB) / 2) + m.A + m.HL - rb,
                    _ => par.Abs + m.Shift,
                };
            }

            m.Base = rb + m.Abs;
        }

        for (int i = 0; i < _pn; i++)
        {
            ref Piece p = ref _pc[i];
            if (p.Kind != PK.Atomic)
            {
                continue;
            }

            ref Elem el = ref _el[p.Elem];
            double d = el.H - el.Base;
            p.Base = p.VMode switch
            {
                1 => el.Base,
                2 => lineH - d,
                3 => (lineH / 2) - (el.H / 2) + el.Base,
                _ => _bm[BmOf(p.Owner)].Base + p.Shift,
            };
        }

    }

    /// <summary>Places the pieces built by <see cref="BuildPieces"/> as one line box and adds its fragments.</summary>
    /// <returns>The line box height.</returns>
    private double EmitLine(in InlineLayoutRequest request, double y, double xOff, double lineW, double indent, bool lastLine, out double baseline)
    {
        ref readonly ComputedValues cv = ref _container.Values;
        bool baseRtl = (_paraLevel & 1) != 0;
        if (cv.UnicodeBidi == UnicodeBidiKind.Plaintext)
        {
            // Each paragraph of a plaintext block aligns by its own direction, so the lines a segment break separates may differ.
            for (int i = 0; i < _pn; i++)
            {
                ref Piece pp = ref _pc[i];
                if (pp.Kind != PK.Text)
                {
                    continue;
                }

                ref Elem pe = ref _el[pp.Elem];
                ReadOnlySpan<GlyphCluster> pcl = _shaped[pp.Elem]!.Clusters;
                int ci = (pe.Flags & EF.Rtl) != 0 ? pcl.Length - 1 - pp.Ca : pp.Ca;
                int pos = ci >= 0 && ci < pcl.Length ? pe.Start + pcl[ci].TextStart : pe.Start;
                if (pos >= 0 && pos < _n && pos < _paraRtl.Length)
                {
                    baseRtl = _paraRtl[pos];
                }

                break;
            }
        }

        int root = _container.Index;
        VerticalMetrics(out double rb, out double lineH);

        // GCPM 3 section 3: leaders share the room the rest of the line leaves, so what follows them ends at the line's end.
        ResolveLeaders(lineW - indent);

        // ---- alignment and justification (CSS Text 3 §7)
        double total = 0;
        int seps = 0;
        int lastTab = -1;
        for (int i = _pn - 1; i >= 0 && lastTab < 0; i--)
        {
            if (_pc[i].Kind == PK.Tab)
            {
                lastTab = i;
            }
        }

        for (int i = 0; i < lastTab; i++)
        {
            // CSS Text 3 section 7.3 and 7.1: tab stops keep lining up when a line is justified, so a tab takes up whatever the text
            // before it would have gained: only the separators after the last tab on the line expand.
            _pc[i].Seps = 0;
        }

        for (int i = 0; i < _pn; i++)
        {
            total += _pc[i].W;
            seps += _pc[i].Seps;
        }

        // Preserved spaces and tabs at the end of a wrapping line hang: they stay but do not count when aligning (CSS Text 4 section 4.3.2).
        int ta;
        if (!lastLine || cv.TextAlign == TextAlignKind.JustifyAll)
        {
            ta = AlignMode(cv.TextAlign, baseRtl);
        }
        else
        {
            ta = cv.TextAlignLast == TextAlignLastKind.Auto
                ? (cv.TextAlign == TextAlignKind.Justify ? AlignMode(TextAlignKind.Start, baseRtl) : AlignMode(cv.TextAlign, baseRtl))
                : cv.TextAlignLast switch
                {
                    TextAlignLastKind.Left => 0,
                    TextAlignLastKind.Right => 1,
                    TextAlignLastKind.Center => 2,
                    TextAlignLastKind.Justify => 3,
                    TextAlignLastKind.End => baseRtl ? 0 : 1,
                    _ => baseRtl ? 1 : 0,
                };
        }

        if (ta == 3 && cv.TextJustify == TextJustifyKind.None)
        {
            ta = baseRtl ? 1 : 0;
        }

        double hang = TrailingHang(total, lineW - indent, lastLine, ref seps, ta == 3);
        if (hang > 0)
        {
            ResetHangLevels(baseRtl);
        }

        if (ta == 3)
        {
            CloseLineToExpansion(ref seps);
        }

        double regionLeft = baseRtl ? 0 : indent;
        double regionW = lineW - indent;
        PunctuationHang(total, hang, regionW, baseRtl, out double hangStart, out double hangEnd);
        double content = total - hang - hangStart - hangEnd;
        double free = regionW - content;
        double extra = 0;
        double x0;
        if (free < 0)
        {
            // CSS Text 3 §7.1: content that does not fit is start-aligned.
            x0 = baseRtl ? regionLeft + free : regionLeft;
        }
        else if (ta == 3)
        {
            if (seps > 0)
            {
                extra = free / seps;
            }

            x0 = regionLeft;
        }
        else
        {
            x0 = regionLeft + (ta == 1 ? free : ta == 2 ? free / 2 : 0);
        }

        // The hanging glyphs lie outside the aligned content: on the left, that is the line's start in left-to-right text and its end otherwise.
        x0 -= baseRtl ? hangEnd : hangStart;
        bool hangInMarker = false;
        bool hangRtlRun = false;
        for (int i = _pn - 1; i >= 0 && hang > 0; i--)
        {
            if (_pc[i].Kind != PK.Close)
            {
                hangInMarker = (_boxes.Make(_pc[i].Owner).Flags & BoxTraits.RichMarker) != 0;
                hangRtlRun = (_pc[i].Level & 1) != 0 && baseRtl;
                break;
            }
        }

        _hangClipLeft = double.NegativeInfinity;
        if (baseRtl && hang > 0 && (hangInMarker || ta == 3 || hangRtlRun))
        {
            // CSS Text 3 section 4.1.3 (the space after an inside marker) and CSS Text 4 section 4.3.2 (justified lines): a hanging space
            // lies past the line end, which in a right-to-left paragraph is its left; the content keeps its aligned place and the space
            // hangs outside it.
            x0 -= hang;
            _hangClipLeft = x0 + hang; // the hanging spaces at the line's left end are not scrollable overflow
        }

        if (extra > 0)
        {
            for (int i = 0; i < _pn; i++)
            {
                _pc[i].W += _pc[i].Seps * extra;
            }
        }

        // ---- bidi reordering of the pieces (UAX #9 rule L2)
        Ensure(ref _order, _pn);
        Ensure(ref _plv, _pn);
        for (int i = 0; i < _pn; i++)
        {
            _plv[i] = _pc[i].Level;
        }

        TextShaping.GetVisualOrder(_plv.AsSpan(0, _pn), _order.AsSpan(0, _pn));
        PlaceBoxEdges();
        PlaceSplitBoxEdges();
        double x = x0;
        for (int k = 0; k < _pn; k++)
        {
            ref Piece p = ref _pc[_order[k]];
            p.X = x;
            x += p.W;
        }

        _maxRight = Math.Max(_maxRight, x);

        // Hanging glyphs and spaces that run past the line's end are ink overflow, not scrollable overflow (CSS Text 4 section 9.2).
        _hangClip = !baseRtl && hang + hangEnd > 0 ? x - hang - hangEnd : double.PositiveInfinity;

        // ---- fragment segments: one box fragment per run of consecutive pieces of an inline box
        _sgn = 0;
        int top = -1;
        bool leading = true;
        for (int k = 0; k < _pn; k++)
        {
            ref Piece p = ref _pc[_order[k]];
            if (leading && p.Kind == PK.Close && p.W == 0 && _el[p.Elem].Outer == 0)
            {
                // An inline box whose last content ended the line above (a forced break right before its end tag) has nothing on this
                // line: browsers give it no fragment here, so its box stays as tall as the lines it has content on.
                p.Seg = -1;
                continue;
            }

            leading = false;
            int owner = p.Owner;
            int curBox = top >= 0 ? _sg[top].Box : root;
            if (curBox != owner)
            {
                int lca = Lca(curBox, owner);
                int lcaDepth = _bdepth[lca];
                while (top >= 0 && _sg[top].Depth > lcaDepth)
                {
                    top = CloseSeg(top);
                }

                int cnt = 0;
                for (int b = owner; b != lca; b = _boxes.Make(b).Parent.Index)
                {
                    Ensure(ref _path, cnt + 1);
                    _path[cnt++] = b;
                }

                for (int q = cnt - 1; q >= 0; q--)
                {
                    top = PushSeg(top, _path[q], _bdepth[_path[q]]);
                }
            }

            p.Seg = top;
            if (top < 0)
            {
                continue;
            }

            ref Seg s = ref _sg[top];
            double lo = p.X, hi = p.X + p.W;
            if (p.Kind == PK.Open)
            {
                s.HasOpen = (_el[p.Elem].Flags & EF.NoEdge) == 0;
                if (V(s.Box).Direction == DirectionKind.Ltr) { lo += _el[p.Elem].Outer; } else { hi -= _el[p.Elem].Outer; }
            }
            else if (p.Kind == PK.Close)
            {
                s.HasClose = (_el[p.Elem].Flags & EF.NoEdge) == 0;
                if (V(s.Box).Direction == DirectionKind.Ltr) { hi -= _el[p.Elem].Outer; } else { lo += _el[p.Elem].Outer; }
            }

            s.MinX = Math.Min(s.MinX, lo);
            s.MaxX = Math.Max(s.MaxX, hi);
        }

        while (top >= 0)
        {
            top = CloseSeg(top);
        }

        // ---- fragments
        Fragment line = _out.AddLine(_parent, new Rect(request.ContentLeft + xOff, request.ContentTop + y, lineW, lineH), rb);
        SetLineEdges(line, root, rb, lineH);
        _lineX = request.ContentLeft + xOff;
        _lineY = request.ContentTop + y;
        _lineH = lineH;
        AddOverflow(0, 0, lineW, lineH);
        Fragment hold = line;
        _holdX = 0;
        _holdY = 0;
        if (_flOn && _boxes.FirstLineBackgroundOf(root) is int bgBox and >= 0 && x > x0)
        {
            // CSS2 section 5.12.1: the background of ::first-line covers the content area of the line's text.
            Fragment bgFrag = _out.AddBox(line, _boxes.Make(bgBox), new Rect(x0, _bm[BmOf(root)].Base - _bm[BmOf(root)].A, x - x0, _bm[BmOf(root)].A + _bm[BmOf(root)].D));
            if (_boxes.Make(bgBox).Values.Opacity < 1.0)
            {
                // CSS Pseudo 4 section 2.1: opacity on ::first-line applies to the line's content as one group, so the content goes inside the box.
                hold = bgFrag;
                _holdX = x0;
                _holdY = _bm[BmOf(root)].Base - _bm[BmOf(root)].A;
            }
        }

        AddOverflow(Math.Max(x0, _hangClipLeft), 0, Math.Max(0, Math.Min(x, _hangClip) - Math.Max(x0, _hangClipLeft)), lineH); // text that runs past the line end
        int cur = -1;
        Fragment curFrag = hold;
        double ox = _holdX, oy = _holdY;
        for (int k = 0; k < _pn; k++)
        {
            ref Piece p = ref _pc[_order[k]];
            int target = p.Seg;
            if (cur != target)
            {
                int a = cur, b = target, cnt = 0;
                while (a != b)
                {
                    int da = a < 0 ? -1 : _sg[a].Depth;
                    int db = b < 0 ? -1 : _sg[b].Depth;
                    if (da > db)
                    {
                        a = _sg[a].Parent;
                    }
                    else
                    {
                        Ensure(ref _path, cnt + 1);
                        _path[cnt++] = b;
                        b = _sg[b].Parent;
                    }
                }

                cur = a;
                curFrag = cur >= 0 ? FragmentOfSeg(cur) : hold;
                for (int q = cnt - 1; q >= 0; q--)
                {
                    curFrag = CreateSegFragment(_path[q], cur, curFrag);
                    cur = _path[q];
                }

                ox = cur >= 0 ? _sg[cur].OriginX : _holdX;
                oy = cur >= 0 ? _sg[cur].OriginY : _holdY;
            }

            switch (p.Kind)
            {
                case PK.Text:
                    EmitText(in p, curFrag, ox, oy, false);
                    break;
                case PK.Hyphen:
                    EmitText(in p, curFrag, ox, oy, true);
                    break;
                case PK.Leader:
                    EmitText(in p, curFrag, ox, oy, false);
                    break;
                case PK.Ellipsis:
                    EmitEllipsis(in p, curFrag, ox, oy);
                    break;
                case PK.Atomic:
                {
                    ref Elem el = ref _el[p.Elem];
                    if (el.Frag >= 0)
                    {
                        Fragment af = _out.Make(el.Frag);
                        Rect bb = af.BorderBox;
                        _out.Reparent(af, curFrag);
                        // CSS2 §9.4.3: an inline-block or replaced box that is relatively positioned is drawn shifted; the line keeps its place.
                        BlockLayoutEngine.RelativeOffset(in _boxes.Make(el.Box).Values, _availW, ContainerDefiniteHeight(), _container.Values.Direction == DirectionKind.Rtl, out double adx, out double ady);
                        _out.SetBorderBox(af, new Rect(p.X + el.Dx + el.Ml - ox + adx, p.Base - el.Base + el.Mt - oy + ady, bb.Width, bb.Height));
                        double ax = p.X + el.Dx + el.Ml + adx, ay = p.Base - el.Base + el.Mt + ady;
                        AddOverflow(ax, ay, bb.Width, bb.Height);
                        // CSS Overflow 3 section 2.2: what an inline-block overflows (text of a zero-width box, say) is scrollable overflow of its container too.
                        Rect aov = af.ScrollableOverflow;
                        ref readonly ComputedValues atv = ref _boxes.Make(el.Box).Values;
                        if (atv.OverflowX == OverflowKind.Visible && atv.OverflowY == OverflowKind.Visible && !atv.ContainsOverflow && _boxes.Make(el.Box).Kind == BoxKind.Container && (_boxes.Make(el.Box).Flags & BoxTraits.CombinedText) == 0
                            && (aov.X < 0 || aov.Y < 0 || aov.X + aov.Width > bb.Width || aov.Y + aov.Height > bb.Height))
                        {
                            AddOverflow(ax + aov.X, ay + aov.Y, aov.Width, aov.Height);
                        }
                    }

                    break;
                }

                case PK.Abs:
                {
                    // CSS2 §10.1 item 4: a positioned inline box is the containing block of the boxes inside it.
                    int cbf = -1;
                    // A fixed box is contained by an inline box only when that box has a filter (or a will-change naming one), not for being positioned.
                    bool fixedBox = V(_el[p.Elem].Box).Position == PositionKind.Fixed;
                    for (int sIdx = p.Seg; sIdx >= 0; sIdx = _sg[sIdx].Parent)
                    {
                        if (fixedBox ? V(_sg[sIdx].Box).CreatesFilterContainingBlockOnInline : (V(_sg[sIdx].Box).Position != PositionKind.Static || V(_sg[sIdx].Box).WillChangePosition || V(_sg[sIdx].Box).CreatesFilterContainingBlockOnInline))
                        {
                            cbf = _segFragIndex[sIdx];
                            break;
                        }
                    }

                    // CSS2 §9.4.3: a relatively positioned inline box is drawn shifted with what it holds, and a box that has no position yet
                    // sits where its place in that content would be drawn: the static position moves by the shift of every such box around it.
                    double sdx = 0, sdy = 0;
                    for (int sIdx = p.Seg; sIdx >= 0; sIdx = _sg[sIdx].Parent)
                    {
                        ref readonly ComputedValues sv = ref V(_sg[sIdx].Box);
                        if (sv.Position == PositionKind.Relative)
                        {
                            BlockLayoutEngine.RelativeOffset(in sv, _availW, ContainerDefiniteHeight(), _container.Values.Direction == DirectionKind.Rtl, out double rdx, out double rdy);
                            sdx += rdx;
                            sdy += rdy;
                        }
                    }

                    // A static position on a line of vertical-lr is turned with the line, over side to the right, so its block shift is mirrored first.
                    QueueAbs(in request, p.Elem, _lineX + p.X, _lineY, cbf, p.InkBefore, (p.Level & 1) == 0, sdx, _container.Values.OwnFrame == FlowFrame.VerticalLr ? -sdy : sdy, lineW);
                    break;
                }

                case PK.Br:
                {
                    ref Elem el = ref _el[p.Elem];
                    if ((el.Flags & EF.Br) != 0)
                    {
                        ref BM ob = ref _bm[BmOf(p.Owner)];
                        _out.AddBox(curFrag, _boxes.Make(el.Box), new Rect(p.X - ox, ob.Base - ob.A - oy, 0, ob.A + ob.D));
                    }

                    break;
                }

                default:
                    break;
            }
        }

        baseline = rb;
        return lineH;
    }

    private void ResolveLeaders(double room)
    {
        int count = 0;
        double used = 0;
        for (int i = 0; i < _pn; i++)
        {
            if (_pc[i].Kind == PK.Leader)
            {
                count++;
            }
            else
            {
                used += _pc[i].W;
            }
        }

        if (count == 0)
        {
            return;
        }

        double share = Math.Max(0, room - used) / count;
        for (int i = 0; i < _pn; i++)
        {
            ref Piece p = ref _pc[i];
            if (p.Kind != PK.Leader)
            {
                continue;
            }

            // Whole pattern clusters only; the piece still takes the whole share, so the text after it is flush with the line end.
            ref Elem el = ref _el[p.Elem];
            ReadOnlySpan<GlyphCluster> cls = _shaped[p.Elem]!.Clusters;
            int k = cls.Length;
            bool rtl = (el.Flags & EF.Rtl) != 0;
            double w = 0;
            int fit = 0;
            while (fit < k)
            {
                GlyphCluster cl = cls[rtl ? k - 1 - fit : fit];
                double adv = ClusterAdvance(in el, in cl, _cf[el.Start + cl.TextStart]);
                if (w + adv > share + Eps)
                {
                    break;
                }

                w += adv;
                fit++;
            }

            p.Ca = 0;
            p.Cb = fit;
            p.W = share;
        }
    }

    private int[] _segFragIndex = new int[16];

    private Fragment FragmentOfSeg(int seg) => _out.Make(_segFragIndex[seg]);

    private double _holdX, _holdY; // origin of the fragment the line's top-level content hangs from (the line, or its first-line opacity box)

    private Fragment CreateSegFragment(int seg, int parentSeg, Fragment parentFrag)
    {
        ref Seg s = ref _sg[seg];
        Box bx = _boxes.Make(s.Box);
        ref readonly ComputedValues v = ref bx.Values;
        ref BM m = ref _bm[s.Box];
        double bw = _availW;
        bool rtl = v.Direction == DirectionKind.Rtl;
        double bt = v.BorderTopWidth, bb = v.BorderBottomWidth;
        double pt = Math.Max(0, Edge(v.PaddingTop, bw)), pb = Math.Max(0, Edge(v.PaddingBottom, bw));
        double pl = Math.Max(0, Edge(v.PaddingLeft, bw)), pr = Math.Max(0, Edge(v.PaddingRight, bw));
        double blw = v.BorderLeftWidth, brw = v.BorderRightWidth;
        bool hasStart = s.HasOpen, hasEnd = s.HasClose;
        double leftB = rtl ? (hasEnd ? blw : 0) : (hasStart ? blw : 0);
        double rightB = rtl ? (hasStart ? brw : 0) : (hasEnd ? brw : 0);
        double leftP = rtl ? (hasEnd ? pl : 0) : (hasStart ? pl : 0);
        double rightP = rtl ? (hasStart ? pr : 0) : (hasEnd ? pr : 0);
        // CSS Inline 3 section 6.2: text-box-trim on an inline box cuts its content edges back to the text-box-edge metrics.
        double ca = m.A, cd = m.D;
        if (v.Ext.TextBoxTrim != 0)
        {
            TextEdge(bx, v.Ext.TextBoxOver, v.Ext.TextBoxUnder, in m, out double ea, out double ed);
            // In vertical-lr the over side is the block-end side (CSS Writing Modes 4 section 7.5), so trim-start cuts the under edge.
            bool swap = _container.Values.OwnFrame == FlowFrame.VerticalLr;
            ca = (v.Ext.TextBoxTrim & (swap ? 2 : 1)) != 0 ? ea : m.A;
            cd = (v.Ext.TextBoxTrim & (swap ? 1 : 2)) != 0 ? ed : m.D;
        }

        double top = m.Base - ca - bt - pt;
        double h = ca + cd + bt + bb + pt + pb;
        double px = parentSeg >= 0 ? _sg[parentSeg].OriginX : _holdX;
        double py = parentSeg >= 0 ? _sg[parentSeg].OriginY : _holdY;
        double minX = double.IsInfinity(s.MinX) ? 0 : s.MinX;
        double maxX = double.IsInfinity(s.MaxX) ? minX : s.MaxX;
        s.OriginX = minX;
        s.OriginY = top;
        if ((bx.Flags & BoxTraits.OutsideRichMarker) == 0)
        {
            AddOverflow(Math.Max(minX, _hangClipLeft), top, Math.Max(0, Math.Min(maxX, _hangClip) - Math.Max(minX, _hangClipLeft)), h);
        }
        else if (maxX > 0)
        {
            // An outside marker hangs beyond the item's start edge (CSS Lists 3 section 3.1). Where that is before the start of the
            // scrollable area (left of the item in a left-to-right list) it is ink only; where it runs past the item's far side
            // (right-to-left) it scrolls like any other overflow (CSS Overflow 3 section 2.2).
            AddOverflow(0, top, maxX, h);
        }

        // CSS2 §9.4.3: a relatively positioned inline box is drawn shifted; its content moves with it and the line does not change.
        BlockLayoutEngine.RelativeOffset(in v, bw, ContainerDefiniteHeight(), _container.Values.Direction == DirectionKind.Rtl, out double relDx, out double relDy);
        Fragment f = _out.AddBox(parentFrag, bx, new Rect(minX - px + relDx, top - py + relDy, maxX - minX, h));
        _out.SetEdges(f, new Insets(bt, rightB, bb, leftB), new Insets(pt, rightP, pb, leftP));
        _out.SetBaseline(f, bt + pt + ca);
        FragmentTraits tr = FragmentTraits.None;
        if (!s.HasOpen)
        {
            tr |= FragmentTraits.ContinuesBefore;
        }

        if (!s.HasClose)
        {
            tr |= FragmentTraits.ContinuesAfter;
        }

        _out.SetTraits(f, tr);
        Ensure(ref _segFragIndex, seg + 1);
        _segFragIndex[seg] = f.Index;
        return f;
    }

    // ------------------------------------------------------------------ glyph runs

    /// <summary>
    /// Adds the text fragments of one piece: one per font face the piece's clusters use. Glyph positions are the shaper's, plus
    /// letter-spacing, word-spacing and justification, and the piece's baseline shift. Everything is in the fragment's own space.
    /// </summary>
    // The block overflow ellipsis (CSS Overflow 4 section 4.2) as a text fragment of the container: generated content that has no source
    // text, so its glyphs map to nothing. It is styled by the container and sits on the container's baseline.
    private void EmitEllipsis(in Piece p, Fragment parent, double ox, double oy)
    {
        // The string was shaped for both paragraph directions; the piece's own level (a plaintext block's paragraph) picks one.
        ShapedText[]? runs = (p.Level & 1) != 0 ? _ellRunsR : _ellRunsL;
        if (runs is null)
        {
            return;
        }

        double off = 0;
        for (int i = 0; i < runs.Length; i++)
        {
            EmitEllipsisRun(in p, parent, ox, oy, runs[i], off);
            off += runs[i].Width;
        }
    }

    private void EmitEllipsisRun(in Piece p, Fragment parent, double ox, double oy, ShapedText st, double off)
    {
        ref BM ob = ref _bm[BmOf(p.Owner)];
        ReadOnlySpan<GlyphCluster> cls = st.Clusters;
        ReadOnlySpan<ShapedTextSegment> segs = st.Segments;
        ReadOnlySpan<int> ids = st.GlyphIds;
        ReadOnlySpan<float> gxs = st.X;
        ReadOnlySpan<float> gys = st.Y;
        int k = cls.Length;
        if (k == 0)
        {
            return;
        }

        bool rtl = st.RightToLeft;
        int g0 = cls[0].GlyphStart;
        int g1 = cls[k - 1].GlyphStart + cls[k - 1].GlyphCount;
        int gn = g1 - g0;
        Ensure(ref _gid, gn);
        Ensure(ref _gx, gn);
        Ensure(ref _gy, gn);
        Ensure(ref _gc, gn);
        Ensure(ref _clx, k + 1);
        double cx = 0;
        double pen = 0;
        for (int v = 0; v < k; v++)
        {
            GlyphCluster cl = cls[v];
            _clx[v] = cx;
            for (int g = cl.GlyphStart; g < cl.GlyphStart + cl.GlyphCount; g++)
            {
                int j = g - g0;
                _gid[j] = ids[g];
                _gx[j] = cx + (gxs[g] - pen);
                _gy[j] = gys[g] + ob.Abs;
                // The ellipsis has no source text; each cluster gets its own ordinal so text-overflow can cut it between clusters.
                _gc[j] = v;
            }

            cx += cl.Advance;
            pen += cl.Advance;
        }

        _clx[k] = cx;
        Box tb = _boxes.Make(p.Owner);
        for (int s = 0; s < segs.Length; s++)
        {
            ShapedTextSegment sg = segs[s];
            int lo = Math.Max(0, sg.ClusterStart);
            int hi = Math.Min(k, sg.ClusterStart + sg.ClusterCount);
            if (lo >= hi)
            {
                continue;
            }

            int gs = cls[lo].GlyphStart - g0;
            int ge = cls[hi - 1].GlyphStart + cls[hi - 1].GlyphCount - g0;
            double x0 = _clx[lo];
            double x1 = _clx[hi];
            for (int j = gs; j < ge; j++)
            {
                _gx[j] -= x0;
            }

            GlyphRunId run = _out.AddGlyphRun(
                sg.Face.Face,
                st.Size * sg.SizeScale,
                0,
                0,
                rtl,
                _gid.AsSpan(gs, ge - gs),
                _gx.AsSpan(gs, ge - gs),
                _gy.AsSpan(gs, ge - gs),
                _gc.AsSpan(gs, ge - gs),
                sg.Face.SyntheticBold,
                sg.Face.SyntheticSlant,
                wait: sg.Face.Wait);
            double ty = ob.Base - ob.A - oy;
            Fragment tf = _out.AddText(parent, tb, 0, 0, new Rect(p.X + off + x0 - ox, ty, x1 - x0, ob.A + ob.D), run);
            if (ob.Central != 0)
            {
                _out.SetBaseline(tf, ob.Central);
            }
        }
    }

    // Characters whose own direction is right to left (Hebrew, Arabic, Syriac, Thaana, N'Ko, Samaritan and Mandaic blocks and the presentation forms).
    private static bool IsStrongRtl(char c) =>
        c is (>= '\u0590' and <= '\u08FF') or (>= '\uFB1D' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFF') || char.IsSurrogate(c);

    private void EmitText(in Piece p, Fragment parent, double ox, double oy, bool hyphen)
    {
        ref Elem el = ref _el[p.Elem];
        ref BM ob = ref _bm[BmOf(p.Owner)];
        int styleBox = hyphen && p.HyBox1 > 0 ? p.HyBox1 - 1 : el.Box;
        Box tb = _boxes.Make(styleBox);
        string hyphenText = hyphen ? HyphenText(in el, styleBox) : string.Empty;
        if (hyphen && hyphenText.Length == 0)
        {
            return;
        }

        ShapedText st = hyphen ? _fonts.Shape(hyphenText, in Fitted(in tb.Values), (el.Flags & EF.Rtl) != 0) : _shaped[p.Elem]!;
        ReadOnlySpan<GlyphCluster> cls = st.Clusters;
        ReadOnlySpan<ShapedTextSegment> segs = st.Segments;
        ReadOnlySpan<int> ids = st.GlyphIds;
        ReadOnlySpan<float> gys = st.Y;
        ReadOnlySpan<float> offs = st.Offsets;
        ReadOnlySpan<float> advs = st.Advances;
        int k = cls.Length;
        bool rtl = (el.Flags & EF.Rtl) != 0;
        int ca = hyphen ? 0 : p.Ca;
        int cb = hyphen ? k : p.Cb;
        int va = rtl ? k - cb : ca;
        int vb = rtl ? k - ca : cb;
        if (va >= vb)
        {
            return;
        }

        double sepExtra = 0;
        if (!hyphen && p.Seps > 0)
        {
            // The width the piece gained from justification, shared among its separators.
            double natural = TextWidth(p.Elem, p.Ca, p.Cb, out _) - p.LsTrim;
            sepExtra = (p.W - natural) / p.Seps;
        }

        int g0 = cls[va].GlyphStart;
        int g1 = cls[vb - 1].GlyphStart + cls[vb - 1].GlyphCount;
        int gn = g1 - g0;
        Ensure(ref _gid, gn);
        Ensure(ref _gx, gn);
        Ensure(ref _gy, gn);
        Ensure(ref _gc, gn);
        Ensure(ref _clx, vb - va + 1);
        double cx = 0;
        double yShift = ob.Abs;
        TextJustifyKind justify = V(el.Box).TextJustify;
        bool between = MayJustify();
        for (int v = va; v < vb; v++)
        {
            GlyphCluster cl = cls[v];
            byte fl = hyphen ? (byte)0 : _cf[el.Start + cl.TextStart];
            double ex = hyphen ? el.Ls : SpacingAfter(in el, fl) + AutoAfter(in el, in cl);
            if ((fl & CfWordSep) != 0)
            {
                ex += el.Ws;
            }

            int logical = rtl ? k - 1 - v : v;
            if (sepExtra != 0 && (p.HangFrom1 == 0 || logical < p.HangFrom1 - 1) && logical != p.NoExpand1 - 1 && Expands(in el, in cl, justify, between))
            {
                ex += sepExtra;
            }

            double trim = 0, shift = 0;
            if (_hasTrim && !hyphen && (trim = TrimOf(in el, in cl)) != 0)
            {
                // The blank half is before an opening mark and on both sides of a centred one.
                int cls0 = _tr[el.Start + cl.TextStart] & TrClassMask;
                shift = cls0 == TrOpen ? -trim : cls0 == TrMiddle ? -trim / 2 : 0;
                ex -= trim;
            }

            _clx[v - va] = cx;
            int srcOff = hyphen ? 0 : _src[el.Start + cl.TextStart];
            // The shaper's positions are floats counted from the start of the shaped text, so their rounding error grows with the distance and
            // differs between two markups that split the same text into different runs. Every glyph is placed from its cluster's exactly
            // accumulated pen instead, plus the offset the font gave it and the advances of the glyphs before it in the cluster.
            double inCluster = 0;
            for (int g = cl.GlyphStart; g < cl.GlyphStart + cl.GlyphCount; g++)
            {
                int j = g - g0;
                _gid[j] = ids[g];
                _gx[j] = cx + inCluster + offs[g] + shift;
                inCluster += advs[g];
                _gy[j] = gys[g] + yShift;
                _gc[j] = srcOff;
            }

            // Kerning with the text of the next inline box narrows or widens the box after the glyph, which stays at the box's start edge.
            cx += cl.Advance + ex + (el.Tail != 0 && !hyphen && cl.TextStart + cl.TextLength >= el.Len ? el.Tail : 0);
        }

        _clx[vb - va] = cx;
        for (int s = 0; s < segs.Length; s++)
        {
            ShapedTextSegment sg = segs[s];
            int lo = Math.Max(va, sg.ClusterStart);
            int hi = Math.Min(vb, sg.ClusterStart + sg.ClusterCount);
            if (lo >= hi)
            {
                continue;
            }

            int gs = cls[lo].GlyphStart - g0;
            int ge = cls[hi - 1].GlyphStart + cls[hi - 1].GlyphCount - g0;
            double x0 = _clx[lo - va];
            double x1 = _clx[hi - va];
            for (int j = gs; j < ge; j++)
            {
                _gx[j] -= x0;
            }

            int tmin = int.MaxValue, tmax = 0;
            if (hyphen)
            {
                tmin = p.Ca;
                tmax = p.Ca + 1;
                // An automatic hyphen that falls at the end of a text box (a word that goes on in the next box) has no soft hyphen of its own to
                // name: its range is the box's last character, so it never points past the text.
                int boxLength = tb.Text.Length;
                if (tmax > boxLength)
                {
                    tmin = Math.Max(0, boxLength - 1);
                    tmax = boxLength;
                }
            }
            else
            {
                for (int v = lo; v < hi; v++)
                {
                    GlyphCluster cl = cls[v];
                    int a = _src[el.Start + cl.TextStart];
                    int b = _src[el.Start + cl.TextStart + Math.Max(1, cl.TextLength) - 1] + 1;
                    tmin = Math.Min(tmin, a);
                    tmax = Math.Max(tmax, b);
                }

                // A word break opportunity of a wbr element is a zero width space that no text holds (HTML rendering, wbr): its box has
                // no text, and the source offset it carries is that of the character before it, which may lie in another box or (after a
                // forced break) in none. The characters it stands for are named by an empty range inside that box's own text.
                int length = tb.Text.Length;
                if (tmin < 0 || tmax > length)
                {
                    tmin = Math.Clamp(tmin, 0, length);
                    tmax = Math.Clamp(tmax, tmin, length);
                    for (int j = gs; j < ge; j++)
                    {
                        _gc[j] = Math.Clamp(_gc[j], 0, length);
                    }
                }
            }

            if (hyphen)
            {
                for (int j = gs; j < ge; j++)
                {
                    _gc[j] = tmin;
                }
            }

            if (sg.IsUpright)
            {
                // An upright glyph's y is its origin's distance from the line's centre; the painter's baseline lies Central below it.
                for (int j = gs; j < ge; j++)
                {
                    _gy[j] -= ob.Central;
                }
            }

            GlyphRunId run = _out.AddGlyphRun(
                sg.Face.Face,
                st.Size * sg.SizeScale,
                tmin,
                tmax - tmin,
                rtl,
                _gid.AsSpan(gs, ge - gs),
                _gx.AsSpan(gs, ge - gs),
                _gy.AsSpan(gs, ge - gs),
                _gc.AsSpan(gs, ge - gs),
                sg.Face.SyntheticBold,
                sg.Face.SyntheticSlant,
                sg.IsUpright,
                sg.Face.Wait);
            double ty = ob.Base - ob.A - oy;
            Fragment tf = _out.AddText(parent, tb, tmin, tmax - tmin, new Rect(p.X + x0 - ox, ty, x1 - x0, ob.A + ob.D), run);
            if (ob.Central != 0)
            {
                _out.SetBaseline(tf, ob.Central);
            }
        }
    }
}
