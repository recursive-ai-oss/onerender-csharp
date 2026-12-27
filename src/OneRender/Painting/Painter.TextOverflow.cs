using OneRender.Layout;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Painting;

// CSS Overflow 3 §3 text-overflow. Layout is untouched (boxes, scroll extents and hit tests keep the full text); the painter decides, per
// line, whether the inline content passes the line's inline-end edge and, if so, draws only the whole clusters that leave room for the
// ellipsis and then the ellipsis itself. A page that uses it always repaints in full, so the incremental paint paths never see it.
public sealed partial class Painter
{
    private const int PartEllipsis = 17;
    private const double EllipsisEpsilon = 0.01;
    private static readonly System.Buffers.SearchValues<char> Breaks = System.Buffers.SearchValues.Create("\n\r\t \u2028\u2029");

    private bool _elAny;
    private int _elLine = -1;
    private int _elLast = -1;
    private int _elStart = -1;
    private bool _elActive;
    private bool _elDrawn;
    private bool _elHiddenBlock;
    private bool _elRtl;
    private int _elBlock;
    private bool _elFirstLine;
    private double _elCut;
    private double _elAnchor;
    private double _elBase;
    private double _elWidth;
    private readonly List<ShapedText> _elRuns = new();
    private List<BidiRun>? _elBidi;
    private byte[]? _elLevels;
    private bool _elVert;
    private bool _elFlip;
    private bool _decoOverride;
    private double _decoX;
    private double _decoW;

    // Position of a fragment's inline-start (physical-left) edge on the line's axis, and its extent. Horizontal text runs along x. Vertical
    // text runs down the page, so the axis is y; sideways-lr runs up, so it is negated (CSS Writing Modes 4 section 7.1) and the axis keeps
    // increasing along the text's own x in the frame it is drawn in.
    private double ElPos(int i)
    {
        if (!_elVert)
        {
            return _absX[i];
        }

        return _elFlip ? -(_absY[i] + _tree.BorderBoxOf(i).Height) : _absY[i];
    }

    private double ElExt(int i) => _elVert ? _tree.BorderBoxOf(i).Height : _tree.BorderBoxOf(i).Width;

    // The line a fragment sits on, or -1 when an atomic inline box or a block lies between (their own lines answer for their text).
    private int LineOf(int f)
    {
        int p = _tree.ParentOf(f);
        for (int steps = 0; p >= 0 && steps < 4096; steps++, p = _tree.ParentOf(p))
        {
            FragmentKind k = (FragmentKind)_tree.KindOf(p);
            if (k == FragmentKind.Line)
            {
                return p;
            }

            if (k != FragmentKind.Box)
            {
                return -1;
            }

            Box b = _boxes.Make(_tree.BoxOf(p));
            if (b.Level != BoxLevel.Inline || b.IsAtomicInline)
            {
                return -1;
            }
        }

        return -1;
    }

    // Pre-order walk of the items on a line: text runs and atomic inline boxes. Inline boxes are entered; atomic inlines and
    // out-of-flow boxes are not.
    private int NextInLine(int line, int cur)
    {
        bool descend = cur == line || IsInlineContainer(cur);
        while (true)
        {
            if (descend)
            {
                int c = _tree.FirstChildOf(cur);
                if (c >= 0)
                {
                    cur = c;
                    if (IsLineItem(cur))
                    {
                        return cur;
                    }

                    descend = IsInlineContainer(cur);
                    continue;
                }
            }

            while (true)
            {
                if (cur == line)
                {
                    return -1;
                }

                int s = _tree.NextSiblingOf(cur);
                if (s >= 0)
                {
                    cur = s;
                    break;
                }

                cur = _tree.ParentOf(cur);
            }

            if (IsLineItem(cur))
            {
                return cur;
            }

            descend = IsInlineContainer(cur);
        }
    }

    private bool IsLineItem(int i)
    {
        FragmentKind k = (FragmentKind)_tree.KindOf(i);
        if (k == FragmentKind.Text)
        {
            return _tree.GlyphRunOf(i).IsValid;
        }

        return k == FragmentKind.Box && IsAtomicInlineFragment(i);
    }

    private bool IsAtomicInlineFragment(int i)
    {
        Box b = _boxes.Make(_tree.BoxOf(i));
        return b.Level == BoxLevel.Inline && b.IsAtomicInline && b.Values.Floating == FloatKind.None
            && b.Values.Position is not (PositionKind.Absolute or PositionKind.Fixed);
    }

    private bool IsInlineContainer(int i)
    {
        if ((FragmentKind)_tree.KindOf(i) != FragmentKind.Box)
        {
            return false;
        }

        Box b = _boxes.Make(_tree.BoxOf(i));
        return b.Level == BoxLevel.Inline && !b.IsAtomicInline && b.Values.Floating == FloatKind.None
            && b.Values.Position is not (PositionKind.Absolute or PositionKind.Fixed);
    }

    // CSS Overflow 3 section 3.1 and CSS Text 4 section 4.1: the string is white space processed in the style of the block, so with the
    // default white-space-collapse a line feed, tab or run of spaces in it is one space, and with preserve-spaces a line feed is a space.
    // Hangul is left out on purpose: CSS Text 3 §4.1.2 keeps the space when either side of the break is Hangul (Korean separates words by spaces).
    private static bool IsEastAsianWide(char c) =>
        c is >= '\u2E80' and <= '\uA4CF' or >= '\uF900' and <= '\uFAFF' or >= '\uFE30' and <= '\uFE6F' or >= '\uFF00' and <= '\uFF60' or >= '\uFFE0' and <= '\uFFE6';

    private static string EllipsisString(string s, in ComputedValues v)
    {
        WhiteSpaceCollapseKind k = v.WhiteSpaceCollapse;
        if (k is WhiteSpaceCollapseKind.Preserve or WhiteSpaceCollapseKind.PreserveBreaks || s.AsSpan().IndexOfAny(Breaks) < 0)
        {
            return s;
        }

        var sb = new System.Text.StringBuilder(s.Length);
        bool lastSpace = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '\n' or '\r' or '\u2028' or '\u2029' && i > 0 && i + 1 < s.Length && IsEastAsianWide(s[i - 1]) && IsEastAsianWide(s[i + 1]))
            {
                // CSS Text 3 §4.1.2 segment break transformation: a break between two East Asian Wide characters is removed.
                continue;
            }

            if (c is '\n' or '\r' or '\t' or ' ' or '\u2028' or '\u2029')
            {
                if (!lastSpace || k == WhiteSpaceCollapseKind.PreserveSpaces)
                {
                    sb.Append(' ');
                }

                lastSpace = k != WhiteSpaceCollapseKind.PreserveSpaces;
            }
            else
            {
                sb.Append(c);
                lastSpace = false;
            }
        }

        return sb.ToString();
    }

    // The ellipsis string as shaped runs in visual order, and their total width. CSS Overflow 3 §3.1 puts a custom string in an isolate
    // inside the line's paragraph, so its own right-to-left text (Hebrew, Arabic) is reordered by UAX #9 on the block's direction.
    private double ShapeEllipsis(string text, in ComputedValues v, bool rtl)
    {
        _elRuns.Clear();
        if (text.Length == 0 || _fonts is null)
        {
            return 0;
        }

        if (v.TextOverflow == TextOverflowKind.Ellipsis)
        {
            ShapedText one = _fonts.Shape(text, in v, rtl);
            if (one.MissingGlyphCount > 0)
            {
                one = _fonts.Shape("...", in v, rtl);
            }

            _elRuns.Add(one);
            return one.Width;
        }

        _elBidi ??= new List<BidiRun>();
        _elBidi.Clear();
        TextAnalysis.GetBidiRuns(text, rtl ? OneFont.TextDirection.RightToLeft : OneFont.TextDirection.LeftToRight, _elBidi, ref _elLevels, out _);
        BidiRun[] bruns = _elBidi.ToArray();
        var order = new int[bruns.Length];
        var scratch = new byte[bruns.Length];
        TextAnalysis.GetVisualOrder(bruns, order, scratch);
        double total = 0;
        for (int i = 0; i < order.Length; i++)
        {
            BidiRun br = bruns[order[i]];
            ShapedText st = _fonts.Shape(text.AsSpan(br.Start, br.Length), in v, br.RightToLeft);
            _elRuns.Add(st);
            total += st.Width;
        }

        return total;
    }

    // CSS Writing Modes 3 §2.4 (unicode-bidi: plaintext): the paragraph's direction comes from its first strong character, here the first one
    // among the line's text, and the ellipsis follows it rather than the direction property. UAX #9 rules P2 and P3.
    private bool PlaintextIsRtl(int line, bool fallback)
    {
        for (int i = NextInLine(line, line); i >= 0; i = NextInLine(line, i))
        {
            if ((FragmentKind)_tree.KindOf(i) != FragmentKind.Text)
            {
                continue;
            }

            ReadOnlySpan<char> all = _boxes.Make(_tree.BoxOf(i)).Text;
            int start = Math.Clamp(_tree.TextStartOf(i), 0, all.Length);
            ReadOnlySpan<char> t = all.Slice(start, Math.Clamp(_tree.TextLengthOf(i), 0, all.Length - start));
            foreach (char c in t)
            {
                if (c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF')
                {
                    return true;
                }

                if (char.IsLetter(c))
                {
                    return false;
                }
            }
        }

        return fallback;
    }

    // Whether no other line precedes this one in its parent.
    private bool IsFirstLineOfBlock(int line)
    {
        int parent = _tree.ParentOf(line);
        for (int c = parent >= 0 ? _tree.FirstChildOf(parent) : -1; c >= 0 && c != line; c = _tree.NextSiblingOf(c))
        {
            if ((FragmentKind)_tree.KindOf(c) == FragmentKind.Line)
            {
                return false;
            }
        }

        return parent >= 0;
    }

    private bool EllipsisFor(int line)
    {
        if (line != _elLine)
        {
            ComputeEllipsis(line);
        }

        return _elActive;
    }

    private void ComputeEllipsis(int line)
    {
        _elLine = line;
        _elLast = -1;
        _elActive = false;
        _elDrawn = false;
        if (_fonts is null)
        {
            return;
        }

        // The block container is the line's parent; anonymous wrappers stand in for the element that made them.
        int p = _tree.ParentOf(line);
        for (int steps = 0; p >= 0 && steps < 64; steps++)
        {
            if ((FragmentKind)_tree.KindOf(p) != FragmentKind.Box)
            {
                return;
            }

            if (!_boxes.Make(_tree.BoxOf(p)).IsAnonymous)
            {
                break;
            }

            p = _tree.ParentOf(p);
            if (p >= 0 && (FragmentKind)_tree.KindOf(p) == FragmentKind.Box
                && _boxes.Make(_tree.BoxOf(p)).Context is FormattingContext.Flex or FormattingContext.Grid)
            {
                // CSS Flexbox 1 §4 / Grid 2 §6: text wrapped in an anonymous flex or grid item has an item of its own, and
                // text-overflow is not inherited, so the item uses the initial value (clip); the container's value has no effect.
                return;
            }
        }

        if (p < 0)
        {
            return;
        }

        Box blk = _boxes.Make(_tree.BoxOf(p));
        ref readonly ComputedValues v = ref blk.Values;
        FlowFrame bframe = v.OwnFrame;
        _elVert = bframe != FlowFrame.HorizontalTb;
        _elFlip = bframe == FlowFrame.SidewaysLr;
        OverflowKind inlineOverflow = _elVert ? v.OverflowY : v.OverflowX;
        // A field being edited shows its text as it is, scrolled to the caret, with no ellipsis, as browsers do.
        if (v.TextOverflow == TextOverflowKind.Clip || inlineOverflow == OverflowKind.Visible || blk.Kind == BoxKind.Inline || (_edit is not null && blk.Index == _editControlBox))
        {
            return;
        }

        Rect bb = _tree.BorderBoxOf(p);
        Insets bd = _tree.BorderOf(p), pd = _tree.PaddingOf(p);
        double cl, cr;
        if (!_elVert)
        {
            cl = _absX[p] + bd.Left + pd.Left;
            cr = _absX[p] + bb.Width - bd.Right - pd.Right;
            // CSS Overflow 3 §3.1: the ellipsis goes at the edge of the line box, which a float beside the line pulls in from the block's edge.
            Rect lb = _tree.BorderBoxOf(line);
            if (lb.Width > 0)
            {
                cl = Math.Max(cl, _absX[line]);
                cr = Math.Min(cr, _absX[line] + lb.Width);
            }
        }
        else if (!_elFlip)
        {
            cl = _absY[p] + bd.Top + pd.Top;
            cr = _absY[p] + bb.Height - bd.Bottom - pd.Bottom;
        }
        else
        {
            cl = -(_absY[p] + bb.Height - bd.Bottom - pd.Bottom);
            cr = -(_absY[p] + bd.Top + pd.Top);
        }

        // CSS Overflow 3 §3 and CSS2 §9.5: the ellipsis goes at the edge of the line box, which a float beside the line moves in from the
        // block container's content edge.
        if (!_elVert)
        {
            Rect lb = _tree.BorderBoxOf(line);
            double lineTop = _absY[line], lineBottom = lineTop + lb.Height;
            for (int lvl = line, guard = 0; lvl >= 0 && guard < 64; lvl = lvl == p ? -1 : _tree.ParentOf(lvl), guard++)
            {
                for (int sib = _tree.FirstChildOf(lvl); sib >= 0; sib = _tree.NextSiblingOf(sib))
                {
                    if (sib == line || (FragmentKind)_tree.KindOf(sib) != FragmentKind.Box || _boxes.Make(_tree.BoxOf(sib)).Values.Floating == FloatKind.None)
                    {
                        continue;
                    }

                    Rect fb = _tree.BorderBoxOf(sib);
                    // The float may not have been visited yet when its line is painted, so its place comes from its parent's.
                    double fTop = _absY[lvl] + fb.Y, fLeft = _absX[lvl] + fb.X;
                    if (fTop >= lineBottom || fTop + fb.Height <= lineTop || fb.Width <= 0)
                    {
                        continue;
                    }

                    if (fLeft + (fb.Width / 2) < (cl + cr) / 2)
                    {
                        cl = Math.Max(cl, fLeft + fb.Width);
                    }
                    else
                    {
                        cr = Math.Min(cr, fLeft);
                    }
                }
            }
        }

        bool rtl = v.UnicodeBidi == UnicodeBidiKind.Plaintext ? PlaintextIsRtl(line, v.Direction == DirectionKind.Rtl) : v.Direction == DirectionKind.Rtl;

        // Does any item pass the inline-end edge?
        bool over = false;
        double minLeft = double.MaxValue, maxRight = double.MinValue;
        int firstItem = -1, lastWide = -1;
        for (int i = NextInLine(line, line); i >= 0; i = NextInLine(line, i))
        {
            _elLast = i;
            double left = ElPos(i);
            double right = left + ElExt(i);
            // A run with no width (the collapsed content a block overflow ellipsis left behind) is not the line's first character.
            if (ElExt(i) > 0)
            {
                lastWide = i;
                if (firstItem < 0)
                {
                    firstItem = i;
                }
            }

            minLeft = Math.Min(minLeft, left);
            maxRight = Math.Max(maxRight, right);
            over |= rtl ? left < cl - EllipsisEpsilon : right > cr + EllipsisEpsilon;
        }

        if (!over)
        {
            _elLast = -1;
            return;
        }

        // The string: U+2026, or three full stops when no face has it (CSS Overflow 3 §3.1).
        string text = v.TextOverflow == TextOverflowKind.Custom ? EllipsisString(v.TextOverflowString ?? string.Empty, in v) : "\u2026";
        double w = ShapeEllipsis(text, in v, rtl);

        // CSS Overflow 3 §3.1: the first character or atomic inline of a line is clipped, never replaced by the ellipsis.
        _elStart = rtl ? lastWide : firstItem;
        _elBlock = p;
        _elFirstLine = IsFirstLineOfBlock(line);
        // CSS Overflow 3 §3.1: the ellipsis is part of the block's own rendering, so with visibility other than visible it still takes room but isn't drawn.
        _elHiddenBlock = v.Visibility != VisibilityKind.Visible;
        _elRtl = rtl;
        _elWidth = w;
        _elBase = _baseY[line];
        _elCut = rtl ? Math.Min(cl + w, cr) : Math.Max(cr - w, cl);
        _elActive = true;

        // Where the ellipsis goes: against the last whole content that is kept; at the line's start when nothing is.
        double anchor = rtl ? maxRight : minLeft;
        bool any = false;
        for (int i = NextInLine(line, line); i >= 0; i = NextInLine(line, i))
        {
            double left = ElPos(i);
            double right = left + ElExt(i);
            double edge;
            if ((FragmentKind)_tree.KindOf(i) == FragmentKind.Text)
            {
                if (right - left <= 0 || !TextKeep(i, out int first, out int end, out edge) || end <= first)
                {
                    continue;
                }
            }
            else if (i == _elStart || (rtl ? left >= _elCut - EllipsisEpsilon : right <= _elCut + EllipsisEpsilon))
            {
                edge = rtl ? left : right;
            }
            else
            {
                continue;
            }

            anchor = !any ? edge : rtl ? Math.Min(anchor, edge) : Math.Max(anchor, edge);
            any = true;
        }

        if (any && !rtl && !_elVert && text.Length > 0)
        {
            anchor += AutospaceBeforeEllipsis(line, text, anchor, in v);
        }

        _elAnchor = anchor;
    }

    // CSS Text 4 section 8.4: the ellipsis string sits against the kept content as the text that follows it would, so between a letter or numeral
    // and an ideograph (either order) it gets the automatic space of the element that holds the boundary: the ellipsis belongs to the block, so its style decides.
    private double AutospaceBeforeEllipsis(int line, string text, double anchor, in ComputedValues blockStyle)
    {
        int lastItem = -1;
        for (int i = NextInLine(line, line); i >= 0; i = NextInLine(line, i))
        {
            if ((FragmentKind)_tree.KindOf(i) == FragmentKind.Text && ElExt(i) > 0 && TextKeep(i, out int f0, out int e0, out double edge) && e0 > f0 && Math.Abs(edge - anchor) <= EllipsisEpsilon)
            {
                lastItem = i;
            }
        }

        if (lastItem < 0)
        {
            return 0;
        }

        TextKeep(lastItem, out _, out int end, out _);
        GlyphRun run = _tree.GetGlyphRun(_tree.GlyphRunOf(lastItem));
        ReadOnlySpan<int> cl = _tree.GlyphClusters(in run);
        Box tb = _boxes.Make(_tree.BoxOf(lastItem));
        ReadOnlySpan<char> src = tb.Text;
        if (end < 1 || end > cl.Length)
        {
            return 0;
        }

        int at = run.TextStart + cl[end - 1];
        if (at < 0 || at >= src.Length || char.IsSurrogate(src[at]) || char.IsSurrogate(text[0]))
        {
            return 0;
        }

        int before = InlineWorker.AutospaceClass(src[at]);
        int after = InlineWorker.AutospaceClass(text[0]);
        if (before == InlineWorker.AsNone || after == InlineWorker.AsNone || (before == InlineWorker.AsIdeograph) == (after == InlineWorker.AsIdeograph))
        {
            return 0;
        }

        ref readonly ComputedValues kv = ref blockStyle;
        int other = before == InlineWorker.AsIdeograph ? after : before;
        if (_fonts is null || (other == InlineWorker.AsLetter && (kv.Ext.Autospace & 1) != 0) || (other == InlineWorker.AsNumeral && (kv.Ext.Autospace & 2) != 0)
            || (kv.LetterSpacing.Kind is LengthKind.Px or LengthKind.Percent && kv.LetterSpacing.Value != 0))
        {
            return 0;
        }

        double ic = _fonts.GetMetrics(in kv).IdeographicAdvance;
        return 0.125 * (ic > 0 ? ic : kv.FontSize);
    }

    // The glyphs of a text run that stay: [first, end) in the run's visual order, cut on cluster boundaries. edge is the visual edge of the
    // kept part that faces the cut (its right edge going left to right, its left edge going right to left), in page coordinates.
    private bool TextKeep(int f, out int first, out int end, out double edge)
    {
        GlyphRun run = _tree.GetGlyphRun(_tree.GlyphRunOf(f));
        int count = run.GlyphCount;
        ReadOnlySpan<double> xs = _tree.GlyphX(in run);
        ReadOnlySpan<int> cl = _tree.GlyphClusters(in run);
        double left = ElPos(f);
        double w = ElExt(f);
        first = 0;
        end = count;
        edge = _elRtl ? left : left + w;
        if (count == 0)
        {
            return false;
        }

        if (!_elRtl)
        {
            if (left + w <= _elCut + EllipsisEpsilon)
            {
                return true;
            }

            int k = 0;
            while (k < count)
            {
                int g = k + 1;
                while (g < count && cl[g] == cl[k])
                {
                    g++;
                }

                double right = left + (g < count ? xs[g] : w);
                if (right > _elCut + EllipsisEpsilon)
                {
                    break;
                }

                k = g;
            }

            if (k == 0 && f == _elStart)
            {
                k = 1;
                while (k < count && cl[k] == cl[0])
                {
                    k++;
                }
            }

            end = k;
            edge = k == 0 ? left : left + (k < count ? xs[k] : w);
            return true;
        }

        if (left >= _elCut - EllipsisEpsilon)
        {
            return true;
        }

        int s = count;
        while (s > 0)
        {
            int g = s - 1;
            while (g > 0 && cl[g - 1] == cl[s - 1])
            {
                g--;
            }

            if (left + xs[g] < _elCut - EllipsisEpsilon)
            {
                break;
            }

            s = g;
        }

        if (s == count && f == _elStart)
        {
            s = count - 1;
            while (s > 0 && cl[s - 1] == cl[count - 1])
            {
                s--;
            }
        }

        first = s;
        edge = s == count ? left + w : left + xs[s];
        return true;
    }

    // An atomic inline that crosses the cut is hidden whole, and the line's ellipsis is drawn if no text has drawn it yet.
    private bool AtomicHiddenByEllipsis(int f)
    {
        if (!IsAtomicInlineFragment(f))
        {
            return false;
        }

        int line = LineOf(f);
        if (line < 0 || !EllipsisFor(line))
        {
            return false;
        }

        double left = ElPos(f);
        bool hidden = f != _elStart && (_elRtl ? left < _elCut - EllipsisEpsilon : left + ElExt(f) > _elCut + EllipsisEpsilon);
        if (hidden || f == _elLast)
        {
            DrawEllipsisOnce(f);
        }

        return hidden;
    }

    private void DrawEllipsisOnce(int f)
    {
        if (_elDrawn)
        {
            return;
        }

        _elDrawn = true;
        Box blk = _boxes.Make(_tree.BoxOf(_elBlock));
        ref readonly ComputedValues v = ref blk.Values;
        if (_elRuns.Count == 0 || _fonts is null || _elHiddenBlock)
        {
            return;
        }

        // CSS Pseudo-Elements 4 §2.1: the ellipsis is part of the line, so on a styled ::first-line it takes that style's colour.
        int twin = _elFirstLine ? _boxes.TwinOf(_tree.BoxOf(_elBlock)) : -1;
        Box twinBox = _boxes.Make(twin >= 0 ? twin : _tree.BoxOf(_elBlock));
        ref readonly ComputedValues cv = ref twinBox.Values;
        PaintColor color = _maskText ? PaintColor.Black : new(cv.Color.R, cv.Color.G, cv.Color.B, cv.Color.A);
        OneFont.FontFace? face = null;
        // Vertical lines: the ellipsis is drawn in the frame the line's text is drawn in (turned onto the page by a transform), at the
        // text's own x offset along the axis. Inside a text run's frame already, that frame is used; otherwise one is set up from a text
        // run of the line (a line of only atomic inlines has none and shows no ellipsis).
        bool pushed = false;
        double shift = 0, baseline = _elBase;
        double savedVert = _vertWidth;
        int savedTurn = _shadowTurn;
        int refF = f;
        if (_elVert)
        {
            if (_vertWidth < 0)
            {
                refF = -1;
                for (int i = NextInLine(_elLine, _elLine); i >= 0; i = NextInLine(_elLine, i))
                {
                    if ((FragmentKind)_tree.KindOf(i) == FragmentKind.Text)
                    {
                        refF = i;
                        break;
                    }
                }

                if (refF < 0)
                {
                    return;
                }

                Rect rb = _tree.BorderBoxOf(refF);
                double central = _tree.BaselineOf(refF);
                System.Numerics.Matrix3x2 m = _elFlip
                    ? new System.Numerics.Matrix3x2(0, -1, 1, 0, C(_baseY[refF]), C(_absY[refF] + rb.Height))
                    : new System.Numerics.Matrix3x2(0, 1, -1, 0, C(_baseY[refF]), C(_absY[refF]));
                _list.PushTransform(Id2(refF, 43, 0), m);
                _scopes++;
                pushed = true;
                _vertWidth = rb.Height;
                _shadowTurn = _elFlip ? 2 : 1;
                baseline = double.IsNaN(central) ? 0 : central;
            }
            else
            {
                baseline = _baseY[f];
            }

            shift = ElPos(refF);
        }

        double startX = (_elRtl ? _elAnchor - _elWidth : _elAnchor) - shift;
        double runOffset = 0;
        for (int r = 0; r < _elRuns.Count; r++)
        {
            ShapedText st = _elRuns[r];
            double originX = startX + runOffset;
            runOffset += st.Width;
            ReadOnlySpan<ShapedTextSegment> segs = st.Segments;
            for (int s = 0; s < segs.Length; s++)
            {
                ShapedTextSegment seg = segs[s];
                int count = seg.GlyphCount;
                if (count == 0)
                {
                    continue;
                }

                face ??= seg.Face.Face;
                if (seg.Face.Wait is { Blocked: true })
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
                // The same 1/4096 px grid as ordinary text runs, so a glyph's page position is the float sum of two exact parts.
                double gridOrigin = Q4096(originX + x0);
                for (int k = 0; k < count; k++)
                {
                    _gx[k] = C(Q4096(originX + sx[seg.GlyphStart + k]) - gridOrigin);
                    _gy[k] = sy[seg.GlyphStart + k];
                    _gc[k] = Math.Clamp(cl[seg.GlyphStart + k] - seg.TextStart, 0, seg.TextLength);
                }

                _list.DrawGlyphRun(
                    Id2(f, PartEllipsis, (r * 16) + s),
                    seg.Face.Face,
                    st.Size,
                    C(gridOrigin),
                    C(baseline),
                    color,
                    st.GlyphIds.Slice(seg.GlyphStart, count),
                    _gx.AsSpan(0, count),
                    _gy.AsSpan(0, count),
                    _gc.AsSpan(0, count),
                    st.Text.Slice(seg.TextStart, seg.TextLength),
                    st.RightToLeft);
            }
        }

        double originX0 = startX;
        // Text Decoration 4 §2.1: the block container's own decorations run under the ellipsis too.
        if (face is not null && v.TextDecorationLine != TextDecorationLines.None)
        {
            var run = new GlyphRun(face, _elRuns[0].Size, 0, 0, 0, 0, _elRtl);
            _decorators[0] = _elBlock;
            _decoratorBoxes[0] = _tree.BoxOf(_elBlock);
            _decoOverride = true;
            _decoX = originX0;
            _decoW = _elWidth;
            PaintDecorations(refF, in run, 1, color, true);
            PaintDecorations(refF, in run, 1, color, false);
            _decoOverride = false;
        }

        if (pushed)
        {
            _list.PopTransform();
            _scopes--;
            _vertWidth = savedVert;
            _shadowTurn = savedTurn;
        }
    }
}
