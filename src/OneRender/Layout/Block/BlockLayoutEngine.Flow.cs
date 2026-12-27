using OneRender.Forms;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private static double Pad(Length l, double basis)
    {
        if (l.Kind is not (LengthKind.Px or LengthKind.Percent or LengthKind.Calc))
        {
            return 0;
        }

        double v = l.Resolve(basis);
        return double.IsNaN(v) || v < 0 ? 0 : v;
    }

    private static double MarginPx(Length l, double basis)
    {
        if (l.Kind is not (LengthKind.Px or LengthKind.Percent or LengthKind.Calc))
        {
            return 0;
        }

        double v = l.Resolve(basis);
        return double.IsNaN(v) ? 0 : v;
    }

    // The top and bottom sides are cut to the layout grid (docs/layout-conventions.md): they add up down a page. The left and right
    // sides are not, because text advances beside them are not on the grid.
    private static double BlockPad(Length l, double basis) => LayoutUnits.Cut(Pad(l, basis));

    private static double BlockMargin(Length l, double basis) => LayoutUnits.Cut(MarginPx(l, basis));

    /// <summary>CSS2 §9.4.1 and CSS Display 3 §2.1: whether a box is the root of a new block formatting context.</summary>
    private bool EstablishesBfc(Box c, in ComputedValues v, bool parentIsRoot) =>
        parentIsRoot
        || c.Context != FormattingContext.Block
        || v.Floating != FloatKind.None
        // CSS Writing Modes 4 §3.1: a box whose writing-mode differs from its containing block's is an independent formatting context,
        // also when the two modes share a frame (vertical-rl and sideways-rl).
        || (c.Kind == BoxKind.Container && !c.Parent.IsNull && c.Parent.Values.WritingMode != v.WritingMode)
        || (v.IsMulticol && c.Context is FormattingContext.Block or FormattingContext.FlowRoot)
        || v.Position is PositionKind.Absolute or PositionKind.Fixed
        // CSS Containment 2 §3.2 and §3.3: layout and paint containment make the box an independent formatting context.
        || ((v.HasLayoutOrPaintContainment || v.IsQueryContainer) && c.Kind == BoxKind.Container && c.Index != _vpSource)
        || (v.IsScrollContainer && c.Index != _vpSource)
        // CSS Box Alignment 3 §7.1: a block container whose align-content is not normal is an independent formatting context.
        || (v.AlignContent != AlignKind.Normal && c.Kind == BoxKind.Container)
        // CSS Rhythm 1 section 2.1: a block-level box with a block-step-size other than none is an independent formatting context.
        || (v.Ext.BlockStepSize > 0 && v.Display.IsBlockLevel && c.Kind == BoxKind.Container)
        // CSS Overflow 4 section 5.3: continue: collapse makes the box an independent formatting context that is a line-clamp container.
        // HTML rendering section, the fieldset element: it is an independent formatting context.
        || v.Control == OneRender.Forms.ControlKind.Fieldset
        || IsLineClamp(c, in v);

    /// <summary>CSS Box 4 section 3.3: margin-trim applies to block containers (and multi-column containers) laid out as block flow.</summary>
    private static bool MarginTrimApplies(Box c, in ComputedValues v) =>
        v.Ext.MarginTrim != 0 && c.Kind == BoxKind.Container && c.Context is FormattingContext.Block or FormattingContext.FlowRoot;

    /// <summary>The box index of the last in-flow child of <paramref name="c"/> that is not an empty box (-1 when every in-flow child is empty).</summary>
    private int LastBoxWithContent(Box c)
    {
        int last = -1;
        for (Box n = c.FirstChild; !n.IsNull; n = n.NextSibling)
        {
            if ((n.Flags & BoxTraits.OutOfFlow) == 0 && n.Kind is BoxKind.Container or BoxKind.Replaced && !CollapsesThrough(n, 0))
            {
                last = n.Index;
            }
        }

        return last;
    }

    /// <summary>
    /// CSS2 §8.3.1 and §8.3.2 as far as the box tree shows them: a block with no height, padding, border, line boxes or clearance whose
    /// in-flow children are all like it has its top and bottom margins adjoining, so they collapse through it. Nesting is followed to a
    /// small depth; deeper boxes count as having content.
    /// </summary>
    private bool CollapsesThrough(Box n, int depth)
    {
        if (n.Kind != BoxKind.Container || n.Context != FormattingContext.Block || depth > 8)
        {
            return false;
        }

        ref readonly ComputedValues v = ref n.Values;
        if (!(n.IsAnonymous || v.Display.IsBlockLevel) || v.Floating != FloatKind.None || v.Clear != ClearKind.None
            || !(v.Height.IsAuto || (v.Height.IsPx && v.Height.Value == 0))
            || !(v.MinHeight.IsAuto || (v.MinHeight.IsPx && v.MinHeight.Value == 0))
            || v.BorderTopWidth != 0 || v.BorderBottomWidth != 0 || BlockPad(v.PaddingTop, 1000) != 0 || BlockPad(v.PaddingBottom, 1000) != 0
            || EstablishesBfc(n, in v, false))
        {
            return false;
        }

        if (n.ChildLayout == ChildLayout.Inline)
        {
            // CSS2 section 9.4.2: a line with no text, no in-flow content and no inline box with margin, border or padding is zero-height.
            return EmptyInlineContent(n, 0);
        }

        for (Box k = n.FirstChild; !k.IsNull; k = k.NextSibling)
        {
            if ((k.Flags & BoxTraits.OutOfFlow) == 0 && !CollapsesThrough(k, depth + 1))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsBlank(ReadOnlySpan<char> text)
    {
        foreach (char ch in text)
        {
            if (ch is not (' ' or '\t' or '\n' or '\r' or '\f'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool EmptyInlineContent(Box n, int depth)
    {
        if (depth > 8)
        {
            return false;
        }

        for (Box k = n.FirstChild; !k.IsNull; k = k.NextSibling)
        {
            if ((k.Flags & BoxTraits.OutOfFlow) != 0)
            {
                continue;
            }

            if (k.Kind == BoxKind.Text && k.Values.WhiteSpaceCollapse == WhiteSpaceCollapseKind.Collapse && IsBlank(k.Text))
            {
                continue; // collapsible white space at a line edge leaves no line
            }

            if (k.Kind != BoxKind.Inline)
            {
                return false;
            }

            ref readonly ComputedValues v = ref k.Values;
            if (v.BorderLeftWidth != 0 || v.BorderRightWidth != 0 || v.BorderTopWidth != 0 || v.BorderBottomWidth != 0
                || Pad(v.PaddingLeft, 1000) != 0 || Pad(v.PaddingRight, 1000) != 0 || MarginPx(v.MarginLeft, 1000) != 0 || MarginPx(v.MarginRight, 1000) != 0
                || !EmptyInlineContent(k, depth + 1))
            {
                return false;
            }
        }

        return true;
    }

    private Fragment FragmentAt(in Frame f) => f.Frag < 0 ? _rootParent : new Fragment(_out, f.Frag);

    private void RecordTop(int pi, Fragment frag, double mt, double mr, double mb, double ml)
    {
        if (_frames[pi].Box < 0)
        {
            _lastFragment = frag;
            _lastMargins = new Insets(mt, mr, mb, ml);
        }
    }

    /// <summary>CSS Lists 3 §3: a stand-in for an outside marker, one em wide and one line high, just outside the list item's start edge.</summary>
    // CSS Lists 3 section 3.1: the marker sits in the first line box of its list item, so an item with no content still has that line and
    // is one line tall (and its margins no longer collapse through it).
    private void GiveEmptyItemALine(int pi)
    {
        ref Frame f = ref _frames[pi];
        if (f.Box < 0)
        {
            return;
        }

        Box item = _boxes.Make(f.Box);
        if ((item.Flags & BoxTraits.ListItem) == 0 || item.FirstChild.IsNull || !item.FirstChild.NextSibling.IsNull)
        {
            return; // only an item whose sole child is the marker has no line of its own
        }

        ResolveStrut();
        f.Cursor = Math.Max(f.Cursor, MarkerLineHeight(in item.Values));
        f.Flags |= FrameFlags.HasContent | FrameFlags.AnyChild;
    }

    // The same holds for an item whose content made no line box at all (empty elements, floats, empty blocks): browsers make the item at
    // least as tall as the marker's line. An editing host with no line and no child box in flow keeps one line too, so that it can be
    // clicked into.
    private void GiveLinelessBoxALine(int ti)
    {
        ref Frame t = ref _frames[ti];
        if (t.Box < 0 || !double.IsNaN(t.FirstBaseline))
        {
            return;
        }

        Box box = _boxes.Make(t.Box);
        // A flex container gives its own line along its own axis (see FlexClose).
        if (!(box.Values.EditingHost ? box.Context != FormattingContext.Flex && HasNoBoxInFlow(box) : IsItemWithMarker(box)))
        {
            return;
        }

        double line = MarkerLineHeight(in box.Values);
        if (t.Cursor >= line)
        {
            return;
        }

        if ((t.Flags & FrameFlags.TopPending) != 0)
        {
            ResolveStrut();
        }

        t = ref _frames[ti];
        t.Cursor = line;
        t.Flags |= FrameFlags.HasContent | FrameFlags.AnyChild;
    }

    private static bool IsItemWithMarker(Box item)
    {
        Box marker = (item.Flags & BoxTraits.ListItem) != 0 && item.ChildLayout is ChildLayout.Block or ChildLayout.Inline ? item.FirstChild : default;
        return !marker.IsNull && marker.Kind == BoxKind.Marker && !marker.NextSibling.IsNull
            && (marker.Flags & (BoxTraits.OutsideMarker | BoxTraits.OutsideRichMarker)) != 0 && !item.Values.IsMulticol;
    }

    // Inline content that made no line (nothing, white space, empty inline boxes) and out-of-flow boxes do not count.
    private static bool HasNoBoxInFlow(Box host)
    {
        if (host.ChildLayout is ChildLayout.Inline or ChildLayout.Empty)
        {
            return true;
        }

        for (Box c = host.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if ((c.Flags & (BoxTraits.OutOfFlow | BoxTraits.OutsideMarker)) == 0)
            {
                return false;
            }
        }

        return true;
    }

    private double MarkerLineHeight(in ComputedValues v)
    {
        FontMetricsInfo m = _fonts.GetMetrics(in v);
        return InlineWorker.LineHeightOf(in v, Math.Round(m.Ascent), Math.Round(m.Descent), Math.Round(m.LineGap));
    }

    private void PlaceOutsideMarker(int pi, Box marker)
    {
        ref Frame f = ref _frames[pi];
        if (f.Box < 0)
        {
            return;
        }

        ref readonly ComputedValues v = ref marker.Values;
        double size = v.FontSize;
        // CSS Lists 3 section 3.1: the marker sits against the start of the item's first line, which a float beside the item shortens (CSS2 9.4.2).
        double lineStart = 0;
        double lineEnd = f.ContentWidth;
        if (_bsp > 0)
        {
            ((IExclusionSpace)this).Query(f.BfcTop, MarkerLineHeight(in v), f.BfcLeft, f.BfcLeft + f.ContentWidth, out double rs, out double re, out _);
            lineStart = Math.Max(0, rs - f.BfcLeft);
            lineEnd = Math.Max(0, re - f.BfcLeft);
        }

        // In a right-to-left item the first line starts at its right edge, so the marker hangs beyond that edge.
        double markerX = v.Direction == DirectionKind.Rtl ? lineEnd : lineStart - size;
        Fragment mf = _out.AddBox(new Fragment(_out, f.Frag), marker, new Rect(markerX, f.ContentTop, size, MarkerLineHeight(in v)));
        _ = mf;
    }

    /// <summary>
    /// Adds a finished in-flow child to its parent's running state: the cursor moves to the child's border-box bottom, its
    /// bottom margin joins the margin run, its overflow joins the parent's and its baseline may become the parent's first baseline.
    /// </summary>
    private void Attach(int pi, double x, double y, double w, double h, double mb, bool quirkyEnd, double baseline, double ovL, double ovT, double ovR, double ovB, bool clipX, bool clipY, double dx, double dy)
    {
        ref Frame p = ref _frames[pi];
        if ((p.Flags & FrameFlags.Flex) != 0)
        {
            FlexItemDone(pi, w, h, baseline, ovL, ovT, ovR, ovB, clipX, clipY, dx, dy);
            return;
        }

        p.Cursor = (y - p.ContentTop) + h;
        p.Flags |= FrameFlags.HasContent | FrameFlags.AnyChild;
        StrutAdd(mb, quirkyEnd);
        if (double.IsNaN(p.FirstBaseline) && !double.IsNaN(baseline))
        {
            p.FirstBaseline = y + baseline;
        }

        if (clipX)
        {
            ovL = 0;
            ovR = w;
        }

        if (clipY)
        {
            ovT = 0;
            ovB = h;
        }

        // A relatively positioned box overflows where it is drawn, not where it sat in the flow (Overflow 3 §2.2).
        p.OvL = Math.Min(p.OvL, x + dx + ovL);
        p.OvT = Math.Min(p.OvT, y + dy + ovT);
        p.OvR = Math.Max(p.OvR, x + dx + ovR);
        p.OvB = Math.Max(p.OvB, y + dy + ovB);
    }

    // CSS Lists 3 §3.1: an outside marker sits beside the first line box of its item, wherever the item's block children put it (a flow-root
    // item's child margins, say, do not collapse through the item). The marker was placed at the item's content top, before the children.
    private bool AlignMarkerToFirstLine(int itemFrag)
    {
        int marker = _out.FirstChildOf(itemFrag);
        if (marker < 0 || (FragmentKind)_out.KindOf(marker) != FragmentKind.Box || _out.BoxOf(marker) < 0)
        {
            return false;
        }

        Box mb = _boxes.Make(_out.BoxOf(marker));
        if (mb.Kind != BoxKind.Marker || (mb.Flags & BoxTraits.OutsideMarker) == 0)
        {
            return false;
        }

        // Where the first line, or the first box that is not block flow (a flex or grid container, a table, an atomic box), starts below the item's content
        // top; the marker follows it there.
        double off = 0;
        int cur = _out.NextSiblingOf(marker);
        int depth = 0;
        for (int steps = 0; cur >= 0 && steps < 64; steps++)
        {
            FragmentKind kind = (FragmentKind)_out.KindOf(cur);
            if (kind == FragmentKind.Line)
            {
                MoveMarkerTo(marker, off + _out.BorderBoxOf(cur).Y);
                return true;
            }

            if (kind == FragmentKind.Box && _out.BoxOf(cur) >= 0)
            {
                Box b = _boxes.Make(_out.BoxOf(cur));
                if ((b.Flags & (BoxTraits.OutOfFlow | BoxTraits.OutsideMarker)) == 0)
                {
                    if (b.Kind != BoxKind.Container || b.Context is not (FormattingContext.Block or FormattingContext.FlowRoot) || b.Values.IsScrollContainer)
                    {
                        MoveMarkerTo(marker, off + _out.BorderBoxOf(cur).Y);
                        return false;
                    }

                    int child = _out.FirstChildOf(cur);
                    if (child >= 0)
                    {
                        off += _out.BorderBoxOf(cur).Y;
                        depth++;
                        cur = child;
                        continue;
                    }
                }
            }

            while (_out.NextSiblingOf(cur) < 0)
            {
                if (depth == 0)
                {
                    return false;
                }

                cur = _out.ParentOf(cur);
                off -= _out.BorderBoxOf(cur).Y;
                depth--;
            }

            cur = _out.NextSiblingOf(cur);
        }

        return false;
    }

    // CSS Lists 3 §3.1 leaves the marker's alignment open. A browser puts it on the baseline of the first line, and where that line, made by
    // a block inside the item, is too short for the marker's own ascent, it moves the item's content down instead of the marker up.
    private void MakeRoomForMarker(ref Frame t)
    {
        int marker = _out.FirstChildOf(t.Frag);
        ref readonly ComputedValues v = ref _boxes.Make(_out.BoxOf(marker)).Values;
        FontMetricsInfo m = _fonts.GetMetrics(in v);
        double a = Math.Round(m.Ascent), d = Math.Round(m.Descent);
        double baseline = t.ContentTop + Math.Floor((MarkerLineHeight(in v) - a - d) / 2) + a;
        double push = baseline - t.FirstBaseline;
        if (!(push >= 0.5))
        {
            return;
        }

        for (int c = _out.NextSiblingOf(marker); c >= 0; c = _out.NextSiblingOf(c))
        {
            Rect r = _out.BorderBoxOf(c);
            _out.SetBorderBox(new Fragment(_out, c), new Rect(r.X, r.Y + push, r.Width, r.Height));
        }

        // The marker may have followed the line's top down; the content has moved to the marker instead.
        Rect mr = _out.BorderBoxOf(marker);
        _out.SetBorderBox(new Fragment(_out, marker), new Rect(mr.X, t.ContentTop, mr.Width, mr.Height));
        t.Cursor += push;
        t.FirstBaseline += push;
        t.OvB += push;
    }

    private void MoveMarkerTo(int marker, double top)
    {
        Rect mr = _out.BorderBoxOf(marker);
        if (top > mr.Y + 0.01)
        {
            _out.SetBorderBox(new Fragment(_out, marker), new Rect(mr.X, top, mr.Width, mr.Height));
        }
    }

    private void CloseTop()
    {
        int ti = _sp - 1;
        int pi = ti - 1;
        ref Frame t = ref _frames[ti];
        if (t.Box >= 0 && t.Frag >= 0 && _boxes.Make(t.Box) is { ChildLayout: ChildLayout.Block } itemBox && (itemBox.Flags & BoxTraits.ListItem) != 0 && !itemBox.Values.IsMulticol)
        {
            if (AlignMarkerToFirstLine(t.Frag))
            {
                MakeRoomForMarker(ref t);
            }
        }

        GiveLinelessBoxALine(ti);
        if (t.MemoRec)
        {
            MemoClose(in t);
        }

        FrameFlags fl = t.Flags;
        bool emptyClearing = (fl & (FrameFlags.Cleared | FrameFlags.ClearsFloats)) != 0 && (fl & FrameFlags.Bfc) == 0
            && ((double.IsNaN(t.SpecH) && t.Cursor == 0) || (t.SpecH == 0 && (fl & FrameFlags.AnyChild) == 0))
            && t.BottomEdge == 0 && t.MinH == 0 && double.IsNaN(t.RatioH);

        if ((fl & FrameFlags.TopPending) != 0)
        {
            // CSS2 §8.3.1: a box with no height, padding, border or in-flow content has its top and bottom margins adjoining
            // ("collapsing through"), so they join the margin run and the box sits where a zero-height box with a bottom border would.
            // Not when the box has a `clear` that names floats of its formatting context: see the empty-clearing-box rule after Attach below.
            bool eligible = (double.IsNaN(t.SpecH) || (t.SpecH == 0 && (fl & FrameFlags.AnyChild) == 0))
                && (fl & (FrameFlags.Cleared | FrameFlags.ClearsFloats)) == 0 && t.BottomEdge == 0 && t.MinH == 0 && double.IsNaN(t.RatioH)
                && !(_boxes.Make(t.Box).Values.Ext.BlockStepSize > 0 && _boxes.Make(t.Box).Values.Display.IsBlockLevel)
                && !(t.QuirkFill > 0);
            if (eligible)
            {
                ref Frame pp = ref _frames[pi];
                double y = (pp.Flags & FrameFlags.TopPending) != 0 ? pp.ContentTop + pp.Cursor : pp.ContentTop + pp.Cursor + (_pos + _neg);
                t.Y = y;
                var fragment = new Fragment(_out, t.Frag);
                _out.SetBorderBox(fragment, new Rect(t.X + t.RelDx, y + t.RelDy, t.W, 0));
                _out.SetBaseline(fragment, double.NaN);
                _out.SetScrollableOverflow(fragment, new Rect(0, 0, t.W, 0));
                if (!t.TrimmedStart && !t.TrimAll)
                {
                    StrutAdd(t.MarginBottom, QuirkyEnd(in _boxes.Make(t.Box).Values, true));
                }

                RecordTop(pi, fragment, t.MarginTop, t.MarginRight, t.MarginBottom, t.MarginLeft);
                if (HasDeferred && (pp.Flags & FrameFlags.TopPending) == 0)
                {
                    // Floats inside the box that collapsed through sit where the box sits.
                    FlushDeferred(pp.BfcTop + (y - pp.ContentTop));
                }

                _sp--;
                return;
            }

            ResolveStrut();
            t = ref _frames[ti];
        }

        // CSS2 §10.6.3: an auto height reaches the bottom margin edge of the last in-flow child, or its border edge when that
        // margin collapses with this box's own bottom margin (§8.3.1: no bottom padding or border, auto height, not a BFC root).
        double contentH;
        bool cut = t.Cut;
        // CSS Overflow 4 section 5.1: a box that holds the clamp point ends there, without the margins of what it cuts off. Its
        // scrollable overflow still reaches the end of all it holds.
        double fullEnd = t.Cursor + _pos + _neg;
        if (cut)
        {
            t.Cursor = t.CutCursor;
            StrutClear();
            SuppressAfter(t.Frag, t.CutLast);
        }

        double cursor = t.Cursor;
        ApplyTextBoxTrim(ref t, ref cursor);
        double endMargin = StrutAtEnd(in t);
        double floatEnd = double.NegativeInfinity;
        bool scroll = (fl & FrameFlags.ScrollContainer) != 0;
        // CSS Containment 2 §3.2: a layout-contained box takes its descendants' overflow in as a scroll container does, so its scrollable overflow
        // reaches the end padding too whether or not it scrolls.
        bool padEnd = scroll || (t.Box >= 0 && _boxes.Make(t.Box).Values.HasLayoutOrPaintContainment);
        if ((fl & FrameFlags.Multicol) != 0)
        {
            contentH = MulticolClose(ti);
            _mcOpen--;
            t = ref _frames[ti];
        }
        else if (!double.IsNaN(t.SpecH))
        {
            contentH = t.SpecH;
            if (!t.PercentChild && t.Box >= 0 && _boxes.Make(t.Box).Context == FormattingContext.TableCell && !_boxes.Make(t.Box).Values.HasSizeContainment)
            {
                // CSS2 section 17.5.3: the height of a cell is the least its content needs; a specified height can only make it taller.
                // CSS Tables 3 (cyclic percentages): a percentage height resolved against the cell's own height is not content
                // that can grow the cell, so such a cell keeps its specified height.
                contentH = Math.Max(contentH, cursor + StrutAtEnd(in t));
            }

            // A grid container's content height is its tracks' total and a flex container's is where its items end, not the height it was
            // given; neither moves the block cursor. A flex container that was only measured has no placed items, and its height is
            // already its content's.
            FormattingContext context = _boxes.Make(t.Box).Context;
            bool fromItems = !double.IsNaN(t.InflowEnd) && context is FormattingContext.Grid or FormattingContext.Flex;
            double autoH = fromItems ? t.InflowEnd - t.ContentTop : cursor + StrutAtEnd(in t);
            ContentKeywordClamp(in t, ref contentH, context == FormattingContext.Flex && !(autoH > 0) ? contentH : autoH);
            StrutClear();
        }
        else
        {
            bool collapsible = t.BottomEdge == 0 && !_clearedRun && (fl & FrameFlags.Bfc) == 0 && double.IsNaN(t.RatioH) && t.MinH <= cursor && cursor <= t.MaxH
                && !HasCalcSizeHeight(in _boxes.Make(t.Box).Values);
            if (collapsible)
            {
                contentH = cursor;
            }
            else
            {
                // CSS2 section 8.3.1: the last child's margin adjoins the bottom of a box only when min-height does not reach past the
                // content. A min-height that does gives the box its height, and the margin neither adds to it nor passes through.
                bool minTakesOver = t.BottomEdge == 0 && !_clearedRun && (fl & FrameFlags.Bfc) == 0 && double.IsNaN(t.RatioH) && t.MinH > cursor;
                double h = minTakesOver ? cursor : cursor + StrutAtEnd(in t);
                StrutClear();
                if ((fl & FrameFlags.Bfc) != 0 && !IsLineClampFrame(in t))
                {
                    // CSS2 §10.6.7: the auto height of a block formatting context root reaches the bottom margin edge of its lowest float.
                    // A line-clamp container is the exception: its floats are clipped and add no height (CSS Overflow 4 §5.3.1).
                    h = Math.Max(h, _bfcs[_bsp - 1].MaxBottom);
                }
                double contentOnly = h;
                if (!double.IsNaN(t.RatioH))
                {
                    // CSS Sizing 4 §5.1: the automatic minimum size of a box with a preferred aspect ratio is its content size.
                    // An explicit min-height (min-height: 0 included) replaces that automatic minimum.
                    // Size containment gives no content size to count (CSS Containment 2 §3.1).
                    h = scroll || _boxes.Make(t.Box).Values.MinHeight.Kind != LengthKind.Auto || _boxes.Make(t.Box).Values.HasSizeContainment ? t.RatioH : Math.Max(t.RatioH, h);
                }

                contentH = Math.Max(t.MinH, Math.Min(t.MaxH, h));
                ContentKeywordClamp(in t, ref contentH, h);
                CalcSizeHeights(in t, ref contentH, h, double.IsNaN(t.RatioH) ? 0 : contentOnly);
            }
        }

        if ((fl & FrameFlags.Multicol) == 0 && Math.Abs(contentH - cursor) > 0.015625 && !_boxes.Make(t.Box).Values.ContentCenteredByPadding && _boxes.Make(t.Box).Values.Display.Inside is not (InnerDisplay.Flex or InnerDisplay.Grid) && CentersItsContent(_boxes.Make(t.Box).Values.Control, contentH > cursor))
        {
            // HTML §15.5: the text of a button, text field or drop-down sits in the middle of the box when the box is taller than the
            // text (a stretched grid or flex item, a min-height), as the user agent sheet's align-content: center says.
            double dy = Math.Floor((contentH - cursor) / 2 * 64) / 64;
            // Children copied from the earlier layout were moved when it was made.
            for (int c = t.MemoHit ? -1 : _out.FirstChildOf(t.Frag); c >= 0; c = _out.NextSiblingOf(c))
            {
                Rect cb = _out.BorderBoxOf(c);
                _out.SetBorderBox(new Fragment(_out, c), new Rect(cb.X, cb.Y + dy, cb.Width, cb.Height));
            }

            ShiftStaticTops(in t, dy);

            if (!double.IsNaN(t.FirstBaseline))
            {
                t.FirstBaseline += dy;
            }

            t.OvB += dy;
        }

        // A block formatting context root contains the bottom margin of its last child, so that margin is part of the content being aligned.
        double alignExtent = cursor;
        if ((fl & FrameFlags.Bfc) != 0 && !IsLineClampFrame(in t))
        {
            // ... and so are the floats it contains.
            alignExtent = Math.Max(cursor + endMargin, _bfcs[_bsp - 1].MaxBottom);
        }

        if (!double.IsNaN(t.QuirkFill))
        {
            contentH = QuirkFilledHeight(in t, pi, contentH + t.ContentTop + t.BottomEdge) - t.ContentTop - t.BottomEdge;
        }

        ShiftForBlockAlignContent(ref t, contentH, alignExtent, fl);

        double bh = t.ContentTop + contentH + t.BottomEdge;
        if ((fl & FrameFlags.Float) == 0 && _boxes.Make(t.Box).Values.Ext.BlockStepSize > 0)
        {
            ApplyBlockStep(ref t, pi, ref bh);
        }

        if ((fl & FrameFlags.Bfc) != 0)
        {
            // Float border boxes are scrollable overflow of the box that contains them; they are tracked per formatting context.
            ref BfcState s = ref _bfcs[_bsp - 1];
            bool clipsFloats = IsLineClampFrame(in t) && !t.ClampKeeps;
            floatEnd = clipsFloats ? double.NegativeInfinity : t.ContentTop + s.MaxBottom;
            if (s.OvR >= s.OvL && (fl & FrameFlags.Multicol) == 0 && !clipsFloats)
            {
                t.OvL = Math.Min(t.OvL, s.OvL + t.ContentLeft);
                t.OvT = Math.Min(t.OvT, s.OvT + t.ContentTop);
                t.OvR = Math.Max(t.OvR, s.OvR + t.ContentLeft);
                t.OvB = Math.Max(t.OvB, s.OvB + t.ContentTop);
            }

            PopBfc();
        }
        else if (_bsp > 0 && _bfcs[_bsp - 1].OvR >= _bfcs[_bsp - 1].OvL && !t.MemoRec)
        {
            // Overflow 3 §2.2: the scrollable overflow of a box includes the border boxes of the boxes it is the containing block of. A float
            // belongs to the nearest block ancestor, which may not be the root of the formatting context that tracks it.
            for (int c = _out.FirstChildOf(t.Frag); c >= 0; c = _out.NextSiblingOf(c))
            {
                int cb = _out.BoxOf(c);
                if (cb < 0 || _boxes.Make(cb).Values.Floating == FloatKind.None)
                {
                    continue;
                }

                Rect fb = _out.BorderBoxOf(c);
                t.OvL = Math.Min(t.OvL, fb.X);
                t.OvT = Math.Min(t.OvT, fb.Y);
                t.OvR = Math.Max(t.OvR, fb.Right);
                t.OvB = Math.Max(t.OvB, fb.Bottom);
            }
        }

        var frag = new Fragment(_out, t.Frag);
        _out.SetBorderBox(frag, new Rect(t.X + t.RelDx, t.Y + t.RelDy, t.W, bh));
        // CSS Containment 2 §3.2: a box with layout containment has no baseline of its own, whoever asks (flex, grid and inline layout synthesize one).
        _out.SetBaseline(frag, t.Box >= 0 && (_boxes.Make(t.Box).Values.Contain & ContainParts.Layout) != 0 && _boxes.Make(t.Box).Values.HasLayoutOrPaintContainment ? double.NaN : t.FirstBaseline);
        if (t.Asked)
        {
            NoteAnswer(in t, bh);
        }

        double ovB, ovR = t.OvR;
        if (padEnd)
        {
            // Overflow 3 §2.2: a scroll container's scrollable overflow is its padding box plus its content, and when the content
            // reaches past the end edge the end padding is added after the in-flow content's bottom margin edge (floats count as
            // in-flow here). Overflow of descendants, offsets and transforms get no padding of their own, and a negative margin on
            // the last child pulls that edge in, so the padding can end above the child's border edge.
            Insets border = _out.BorderOf(t.Frag);
            Insets padding = _out.PaddingOf(t.Frag);
            // The scrollport is the padding box without the scrollbars' gutters (Overflow 3 §3), so the area never reaches into them.
            if (_sbOn && scroll)
            {
                ObserveScrollbars(in t, bh);
            }

            if (Math.Max(ovR, t.InflowEndX) > t.W - border.Right - padding.Right - t.GutR && (fl & FrameFlags.EndPaddingInOverflow) == 0)
            {
                // The margin boxes of in-flow children belong to the scrollable area, and the end padding follows their edge; overflow beyond
                // that edge (a descendant, or a negative margin pulling a box out past it) keeps its own extent without the padding.
                ovR = double.IsNegativeInfinity(t.InflowEndX) ? ovR + padding.Right : Math.Max(ovR, t.InflowEndX + padding.Right);
            }

            ovR = Math.Max(t.W - border.Right - t.GutR, ovR);
            if (!scroll)
            {
                ovR = Math.Max(ovR, t.W);
            }
            double inflowEnd = double.IsNaN(t.InflowEnd) ? t.ContentTop + (cut ? fullEnd : cursor + endMargin) : t.InflowEnd;
            ovB = Math.Max(t.OvB, Math.Max(inflowEnd, floatEnd) + padding.Bottom);

            ovB = Math.Max(bh - border.Bottom - t.GutB, ovB);
            Box sb = _boxes.Make(t.Box);
            if (sb.Context == FormattingContext.Flex && sb.Values.WritingMode == WritingModeKind.HorizontalTb)
            {
                // Overflow 3 §2.2 with Flexbox 1 §5.1: in a reversed flex container the start edge is the end of the main axis, so items that
                // overflow past the content box's start edge get that side's padding added too, as items overflowing the end edge do elsewhere.
                if (sb.Values.FlexDirection == FlexDirectionKind.ColumnReverse && t.InflowStartY < t.ContentTop)
                {
                    t.OvT = Math.Min(t.OvT, t.InflowStartY - padding.Top);
                }
            }

            if (sb.Values.WritingMode == WritingModeKind.HorizontalTb)
            {
                ScrollRange.Origin(in sb.Values, sb.Context == FormattingContext.Flex, out bool startsRight, out _);
                if (startsRight && t.OvL < t.ContentLeft && t.InflowStartX < double.PositiveInfinity)
                {
                    // Overflow 3 §2.2 and CSSOM View §6: where the content starts at the right edge (a right-to-left direction, or a reversed row)
                    // the end of the scrollable area is its left edge, and the padding there follows the in-flow content as the right padding
                    // does for a left-to-right box.
                    t.OvL = t.OvL >= t.InflowStartX ? t.OvL - padding.Left : Math.Min(t.OvL, t.InflowStartX - padding.Left);
                }
            }
        }
        else
        {
            ovB = Math.Max(t.OvB, bh);
        }

        if (t.Box >= 0 && _boxes.Make(t.Box).Values.SkipsContents)
        {
            // CSS Containment 2 §4: skipped contents are not there to be scrolled to; the box's scrollable overflow is its own box.
            t.OvL = 0;
            t.OvT = 0;
            ovR = t.W;
            ovB = bh;
        }

        _out.SetScrollableOverflow(frag, new Rect(t.OvL, t.OvT, ovR - t.OvL, ovB - t.OvT));
        HandUp(ti, bh, ovR, ovB, emptyClearing, cut);
    }

    // The rest of closing a box: what its parent takes of it. A box whose inside is known (StandIn) comes here without having been laid out.
    private void HandUp(int ti, double bh, double ovR, double ovB, bool emptyClearing, bool cut)
    {
        int pi = ti - 1;
        ref Frame t = ref _frames[ti];
        FrameFlags fl = t.Flags;
        var frag = new Fragment(_out, t.Frag);
        double x = t.X, y2 = t.Y, wd = t.W, mb = t.MarginBottom, baseline = t.FirstBaseline;
        if (t.Box >= 0 && _boxes.Make(t.Box).Values.HidesBaseline)
        {
            // CSS Containment 2 §3.2: a box with layout containment has no baseline, so a parent that wants it synthesizes one from the border box.
            baseline = double.NaN;
        }

        double ovL = t.OvL, ovT = t.OvT;
        bool clipX = (fl & FrameFlags.ClipX) != 0, clipY = (fl & FrameFlags.ClipY) != 0;
        if (t.Box >= 0 && (_boxes.Make(t.Box).Values.Contain & ContainParts.Layout) != 0 && _boxes.Make(t.Box).Values.HasLayoutOrPaintContainment)
        {
            // CSS Containment 2 §3.2: with layout containment all overflow is ink overflow, so what spills out of the box is not scrollable
            // overflow of its ancestors (nothing is clipped).
            clipX = clipY = true;
        }

        double rdx = t.RelDx, rdy = t.RelDy;
        if ((fl & FrameFlags.Float) != 0)
        {
            // A float takes no part in the flow: the margin run of the flow it sat in resumes, and it is positioned by CSS2 §9.5.1.
            _pos = t.SavedPos;
            _neg = t.SavedNeg;
            _firmPos = t.SavedFirmPos;
            _firmNeg = t.SavedFirmNeg;
            _clearedRun = t.SavedClearedRun;
            double fmt = t.MarginTop, fmr = t.MarginRight, fmb = t.MarginBottom, fml = t.MarginLeft;
            int fragIndex = t.Frag;
            Box floatBox = _boxes.Make(t.Box);
            _sp--;
            FinishFloat(pi, fragIndex, wd, bh, fmt, fmr, fmb, fml, in floatBox.Values, rdx, rdy);
            return;
        }

        double marginTop = t.MarginTop;
        RecordTop(pi, frag, t.MarginTop, t.MarginRight, t.MarginBottom, t.MarginLeft);
        ref readonly ComputedValues tv = ref _boxes.Make(t.Box).Values;
        if (tv.HasTransform)
        {
            if (clipX)
            {
                ovL = 0;
                ovR = wd;
            }

            if (clipY)
            {
                ovT = 0;
                ovB = bh;
            }

            TransformOverflow(in tv, wd, bh, ref ovL, ref ovT, ref ovR, ref ovB);
            clipX = clipY = false;
        }

        if (!clipX && tv.MarginLeft.Kind == LengthKind.Px && tv.MarginLeft.Value > 0 && pi >= 0 && _frames[pi].Box >= 0 && x + ovL < _frames[pi].ContentLeft)
        {
            // A right-to-left scroll container's scrollable area extends to the left margin edge of an in-flow box that overflows its start edge
            // (the margin on the overflow side counts, as for the bottom edge; observed in Chrome 156, see docs/layout-conventions.md).
            ref readonly ComputedValues pv = ref _boxes.Make(_frames[pi].Box).Values;
            if (pv.Direction == DirectionKind.Rtl && pv.IsScrollContainer)
            {
                ovL -= tv.MarginLeft.Value;
            }
        }

        if (pi >= 0)
        {
            _frames[pi].InflowEndX = Math.Max(_frames[pi].InflowEndX, x + rdx + wd + (tv.MarginRight.Kind == LengthKind.Px ? tv.MarginRight.Value : 0));
            _frames[pi].InflowStartX = Math.Min(_frames[pi].InflowStartX, x + rdx - (tv.MarginLeft.Kind == LengthKind.Px ? tv.MarginLeft.Value : 0));
        }

        // HTML §15.3.13: the rendered legend sits in the fieldset's border, so the fieldset's baseline is the first line of its content, not the legend's.
        Attach(pi, x, y2, wd, bh, mb, QuirkyEnd(in tv, false), tv.Control == ControlKind.Legend ? double.NaN : baseline, ovL, ovT, ovR, ovB, clipX, clipY, rdx, rdy);
        if (tv.LegendGap > 0)
        {
            // HTML §15.3.13: the fieldset's padding follows its rendered legend; margins after the legend do not merge into it.
            _frames[pi].Cursor += tv.LegendGap;
        }

        if (emptyClearing)
        {
            // An empty block with `clear` is placed at its hypothetical position or below the floats, as CSS2 §9.5.2 says, but the margins
            // after it are measured from its top margin edge: its margins collapse together and with the next box's, and the run starts
            // where the box's own top margin began (at y - margin-top), not at its border edge (next = y - mt + max(mt, mb, next
            // margin-top), whether or not the floats reach it). The run does not collapse with the parent's bottom margin (§8.3.1), so
            // the parent's auto height reaches its end.
            _frames[pi].Cursor -= Math.Max(0, marginTop);
            StrutAdd(marginTop, QuirkyStart(in tv));
            _clearedRun = true;
        }

        // The box around one that ends at the clamp point ends there too, whatever follows inside it.
        if (cut && !t.Clamp && pi >= 0 && !_frames[pi].Cut)
        {
            _frames[pi].Cut = true;
            _frames[pi].CutCursor = _frames[pi].Cursor;
            _frames[pi].CutLast = t.Frag;
        }

        _sp--;
    }

    /// <summary>
    /// The space block-step-size adds to a box whose border box is <paramref name="bh"/> tall between the margins <paramref name="mt"/> and
    /// <paramref name="mb"/> (negative when rounding down), and how much of it goes before the box (block-step-align: auto is center, start puts
    /// the extra on the end side and end on the start side).
    /// </summary>
    private static bool BlockStepExtra(in ComputedValues v, double bh, double mt, double mb, out double extra, out double before)
    {
        double step = v.Ext.BlockStepSize;
        double outer = mt + bh + mb;
        double down = Math.Floor(outer / step + 1e-6) * step;
        bool exact = Math.Abs(outer - down) < 1e-6 * Math.Max(1, step);
        double target;
        switch (v.Ext.BlockStepRound)
        {
            case 1:
                target = down;
                break;
            case 2:
                // The nearer multiple; a tie goes up.
                target = exact ? down : (outer - down < down + step - outer ? down : down + step);
                break;
            default:
                // An outer size of zero is rounded up to one step; any other size to the next multiple.
                target = exact ? (Math.Abs(outer) < 1e-6 ? step : down) : down + step;
                break;
        }

        extra = target - outer;
        before = v.Ext.BlockStepAlign switch { 2 => 0, 3 => extra, _ => extra / 2 };
        return extra != 0;
    }

    /// <summary>
    /// CSS Rhythm 1 section 2: rounds the outer height of a block-level box (its own margins and border box; margins that collapse count
    /// only as the box's own) to a multiple of <c>block-step-size</c> by inserting the difference as margin, padding or content height,
    /// split by <c>block-step-align</c>. A box that is not in a block flow (a flex or grid item, a positioned box) is left alone.
    /// </summary>
    private void ApplyBlockStep(ref Frame t, int pi, ref double bh)
    {
        ref readonly ComputedValues v = ref _boxes.Make(t.Box).Values;
        if (!v.Display.IsBlockLevel || v.Position is PositionKind.Absolute or PositionKind.Fixed || pi < 0 || (_frames[pi].Flags & FrameFlags.Flex) != 0
            || (_frames[pi].Box >= 0 && _boxes.Make(_frames[pi].Box).Context == FormattingContext.Grid))
        {
            return;
        }

        bool margin = v.Ext.BlockStepInsert == 0;
        if (!BlockStepExtra(in v, bh, margin ? t.MarginTop : 0, margin ? t.MarginBottom : 0, out double extra, out double before))
        {
            return;
        }

        if (margin)
        {
            t.Y += before;
            t.MarginBottom += extra - before;
            return;
        }

        // padding-box and content-box: the extra is inside the border, so the box itself grows (or shrinks, to no less than its border and padding).
        double minimum = t.ContentTop + t.BottomEdge;
        extra = Math.Max(extra, minimum - bh);
        before = Math.Min(before, extra);
        bh += extra;
        if (before != 0)
        {
            for (int c = t.MemoHit ? -1 : _out.FirstChildOf(t.Frag); c >= 0; c = _out.NextSiblingOf(c))
            {
                Rect cb = _out.BorderBoxOf(c);
                _out.SetBorderBox(new Fragment(_out, c), new Rect(cb.X, cb.Y + before, cb.Width, cb.Height));
            }

            t.OvB += before;
        }
    }

    /// <summary>
    /// CSS Sizing 3 §5.1: in the block axis <c>min-content</c>, <c>max-content</c> and <c>fit-content</c> all mean the box's content height,
    /// so a <c>min-height</c> or <c>max-height</c> with one of them clamps the height to what the content needs.
    /// </summary>
    private void ContentKeywordClamp(in Frame t, ref double contentH, double autoH)
    {
        LengthKind mn = _boxes.Make(t.Box).Values.MinHeight.Kind;
        LengthKind mx = _boxes.Make(t.Box).Values.MaxHeight.Kind;
        if (mn is LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent or LengthKind.FitContentPx or LengthKind.FitContentPercent)
        {
            contentH = Math.Max(contentH, autoH);
        }

        if (mx is LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent or LengthKind.FitContentPx or LengthKind.FitContentPercent)
        {
            contentH = Math.Min(contentH, autoH);
        }
    }

    private static bool HasCalcSizeHeight(in ComputedValues v) =>
        v.Height.Kind == LengthKind.CalcSize || v.MinHeight.Kind == LengthKind.CalcSize || v.MaxHeight.Kind == LengthKind.CalcSize;

    /// <summary>
    /// CSS Values 5 calc-size() on height, min-height and max-height of a box whose height is automatic: every basis that stands for a content
    /// size is the content height <paramref name="autoH"/> in the block axis (CSS Sizing 3 §5.1), a length is itself, and the calculation
    /// runs on it. The result then takes the place of the height, and min-height and max-height clamp it.
    /// </summary>
    private void CalcSizeHeights(in Frame t, ref double contentH, double autoH, double autoMin)
    {
        ref readonly ComputedValues v = ref _boxes.Make(t.Box).Values;
        if (!HasCalcSizeHeight(in v))
        {
            return;
        }

        double pv = t.ContentTop + t.BottomEdge;
        bool borderBox = v.BoxSizing == BoxSizingKind.BorderBox;
        double pb = PercentBasisH(in t);
        double basisPct = double.IsNaN(pb) ? 0 : pb;
        if (v.Height.Kind == LengthKind.CalcSize && CalcSizeBlock(v.Height, autoH, pv, borderBox, basisPct, out double hv))
        {
            contentH = hv;
        }

        if (v.MinHeight.Kind == LengthKind.CalcSize && CalcSizeBlock(v.MinHeight, autoMin, pv, borderBox, basisPct, out double mn))
        {
            contentH = Math.Max(contentH, mn);
        }

        if (v.MaxHeight.Kind == LengthKind.CalcSize && CalcSizeBlock(v.MaxHeight, autoH, pv, borderBox, basisPct, out double mx))
        {
            contentH = Math.Min(contentH, mx);
        }
    }

    // A block-axis calc-size as a content-box size; false when it cannot be evaluated.
    private static bool CalcSizeBlock(Length l, double contentAuto, double pv, bool borderBox, double percentBasis, out double content)
    {
        content = 0;
        CalcSizeValue cs = l.CalcSize!;
        double size = 0;
        if (!cs.Any)
        {
            Length b = cs.Basis;
            switch (b.Kind)
            {
                case LengthKind.Px:
                case LengthKind.Percent:
                case LengthKind.Calc:
                    size = b.Resolve(percentBasis);
                    break;
                case LengthKind.CalcSize:
                    if (!CalcSizeBlock(b, contentAuto, pv, borderBox, percentBasis, out double inner))
                    {
                        return false;
                    }

                    size = inner + (borderBox ? pv : 0);
                    break;
                default:
                    size = contentAuto + (borderBox ? pv : 0);
                    break;
            }
        }

        if (!cs.TryEval(size, percentBasis, out double r))
        {
            return false;
        }

        content = Math.Max(0, borderBox ? r - pv : r);
        return true;
    }

    /// <summary>CSS2 §10.5, §10.6.3, §10.7 and CSS Sizing 4 §5: the specified, minimum and maximum content heights and the height an aspect ratio asks for.</summary>
    private static void ResolveHeights(in ComputedValues v, double basis, double pv, double mt, double mb, double borderW, double contentW, out double specH, out double minH, out double maxH, out double ratioH, bool cell = false, bool quirks = false)
    {
        bool definite = !double.IsNaN(basis);
        // Quirks section 3.13: the heights of a table cell are those of its border box, whatever box-sizing says.
        bool borderBox = (cell && quirks) || v.BoxSizing == BoxSizingKind.BorderBox;
        double val = double.NaN;
        Length hl = v.Height;
        switch (hl.Kind)
        {
            case LengthKind.Px:
                val = hl.Value;
                break;
            case LengthKind.Percent or LengthKind.Calc:
                // CSS2 §10.5: a percentage height against a containing block whose height depends on content computes to auto.
                val = definite ? hl.Resolve(basis) : double.NaN;
                break;
            case LengthKind.Stretch:
                // CSS Sizing 4 section 4.2: the margin box fills the containing block, so the content box is what is left after margins, borders and
                // padding whatever box-sizing says (the result here is a content height).
                val = definite ? basis - mt - mb - pv : double.NaN;

                break;
        }

        if (!double.IsNaN(val))
        {
            if (borderBox && hl.Kind != LengthKind.Stretch)
            {
                val -= pv;
            }

            val = Math.Max(0, val);
        }

        minH = 0;
        Length mnl = v.MinHeight;
        if (mnl.Kind == LengthKind.Stretch)
        {
            minH = definite ? Math.Max(0, basis - mt - mb - pv) : 0;
        }
        else if (mnl.Kind is LengthKind.Px || (mnl.Kind is LengthKind.Percent or LengthKind.Calc && definite))
        {
            minH = Math.Max(0, mnl.Resolve(basis) - (borderBox ? pv : 0));
        }        else if (mnl.Kind == LengthKind.Calc)
        {
            // CSS Values 3 section 8.1.3 and CSS2 section 10.7: against an indefinite containing block height the percentages of a min-height
            // calculation count as 0, so calc(25px + 50%) is 25px.
            minH = Math.Max(0, mnl.Resolve(0) - (borderBox ? pv : 0));
        }

        maxH = double.PositiveInfinity;
        Length mxl = v.MaxHeight;
        if (mxl.Kind == LengthKind.Stretch)
        {
            maxH = definite ? Math.Max(0, basis - mt - mb - pv) : double.PositiveInfinity;
        }
        else if (mxl.Kind is LengthKind.Px || (mxl.Kind is LengthKind.Percent or LengthKind.Calc && definite))
        {
            maxH = Math.Max(0, mxl.Resolve(basis) - (borderBox ? pv : 0));
        }

        if (cell)
        {
            // CSS2 §10.7 leaves min-height and max-height on a table cell undefined; browsers ignore them, the row's height decides.
            minH = 0;
            maxH = double.PositiveInfinity;
        }

        specH = double.IsNaN(val) ? double.NaN : Math.Max(minH, Math.Min(maxH, val));
        ratioH = double.NaN;
        double ratio = v.AspectRatio;
        if (double.IsNaN(specH) && ratio > 0)
        {
            // CSS Sizing 4 §5: with a definite inline size, an auto block size follows from the preferred aspect ratio of the box-sizing box.
            double r = borderBox && !v.AspectRatioAuto ? borderW / ratio - pv : contentW / ratio;
            ratioH = Math.Max(minH, Math.Min(maxH, Math.Max(0, r)));
        }
    }

    /// <summary>
    /// CSS2 §10.3.3 (block-level, normal flow) and §10.3.4 (replaced): with a definite content width, solves the margins so the
    /// widths of the containing block add up. <paramref name="contentWidth"/> NaN means <c>width: auto</c>.
    /// </summary>
    private static void SolveInline(double containing, double ph, double contentWidth, bool mlAuto, bool mrAuto, double mlv, double mrv, bool rtl, bool exact, out double borderW, out double ml, out double mr)
    {
        if (double.IsNaN(contentWidth))
        {
            // auto width: auto margins are 0 and the box fills what the margins leave.
            ml = mlAuto ? 0 : mlv;
            mr = mrAuto ? 0 : mrv;
            borderW = Math.Max(ph, containing - ml - mr);
            if (!exact && containing - ml - mr < ph)
            {
                // CSS2 §10.3.3 with §10.4: a width that would be negative becomes 0 and the equality is over-constrained, so the margin at
                // the end of the line is recomputed: the left one for rtl, which leaves the box against the right edge.
                if (rtl)
                {
                    ml = containing - ph - mr;
                }
                else
                {
                    mr = containing - ph - ml;
                }
            }

            return;
        }

        borderW = contentWidth + ph;
        if (exact)
        {
            // CSS2 §10.3.5 and §10.3.9: a shrink-to-fit box keeps the margins it was given; there is nothing to distribute.
            ml = mlv;
            mr = mrv;
            return;
        }

        double rem = containing - borderW;
        if (mlAuto && mrAuto)
        {
            if (rem < 0)
            {
                // Over-constrained with both margins auto: the start margin is 0 and the end margin takes the (negative) rest.
                if (rtl)
                {
                    mr = 0;
                    ml = rem;
                }
                else
                {
                    ml = 0;
                    mr = rem;
                }
            }
            else
            {
                ml = mr = rem / 2;
            }
        }
        else if (mlAuto)
        {
            // CSS2 §10.3.3: when the box is wider than its container, an auto margin counts as zero rather than going negative.
            ml = Math.Max(0, rem - mrv);
            mr = mrv;
        }
        else if (mrAuto)
        {
            mr = Math.Max(0, rem - mlv);
            ml = mlv;
        }
        else if (rtl)
        {
            // §10.3.3: when over-constrained, the margin at the end of the line is ignored: left for rtl.
            mr = mrv;
            ml = rem - mrv;
        }
        else
        {
            ml = mlv;
            mr = rem - mlv;
        }
    }

    /// <summary>
    /// A width, min-width or max-width as a content-box width in px, or NaN when it behaves as <c>auto</c> (or <c>none</c>).
    /// Intrinsic keywords come from CSS Sizing 3 §5.
    /// </summary>
    private double ResolveWidthLength(Box c, Length l, double containing, double ph, BoxSizingKind sizing, double available, bool isMin, bool gutterInPadding = false)
    {
        _ = isMin;
        double v;
        // CSS Overflow 3 §3.2: a size taken from the content also holds the box's scrollbar, unless the caller's padding already does.
        double gutter = !gutterInPadding && l.Kind is LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent or LengthKind.FitContentPx or LengthKind.FitContentPercent
            ? GutterWidth(c.Index, in c.Values) : 0;
        switch (l.Kind)
        {
            case LengthKind.Px:
            case LengthKind.Percent:
            case LengthKind.Calc:
                v = l.ResolveIndefinite(containing);
                if (double.IsNaN(v))
                {
                    return double.NaN;
                }

                if (l.Kind == LengthKind.Percent && v != containing)
                {
                    // A percentage of a length is cut to the layout grid like any computed length. The whole of it is left as it is: a
                    // width that shrink-wrapped text is off the grid, and 100% of it must still hold the text.
                    v = LayoutUnits.Floor(v);
                }

                return Math.Max(0, sizing == BoxSizingKind.BorderBox ? v - ph : v);
            case LengthKind.MinContent:
                GetIntrinsic(c, out v, out double unusedMax);
                RatioContribution(c, in c.Values, ph, true, ref v, ref unusedMax);
                return v + gutter;
            case LengthKind.MaxContent:
                GetIntrinsic(c, out double unusedMin, out v);
                RatioContribution(c, in c.Values, ph, true, ref unusedMin, ref v);
                return v + gutter;
            case LengthKind.FitContent:
                GetIntrinsic(c, out double a, out double b);
                RatioContribution(c, in c.Values, ph, true, ref a, ref b);
                return Math.Min(b + gutter, Math.Max(a + gutter, available));
            case LengthKind.FitContentPx:
            case LengthKind.FitContentPercent:
                GetIntrinsic(c, out double a2, out double b2);
                a2 += gutter;
                b2 += gutter;
                double arg = l.Kind == LengthKind.FitContentPx ? l.Value : l.Value / 100 * containing;
                if (sizing == BoxSizingKind.BorderBox)
                {
                    arg -= ph;
                }

                return Math.Min(b2, Math.Max(a2, Math.Max(0, arg)));
            case LengthKind.Stretch:
                return available;
            case LengthKind.CalcSize:
                v = CalcSizeInline(c, l, containing, ph, sizing, available, 0, gutterInPadding);
                return double.IsNaN(v) ? double.NaN : Math.Max(0, sizing == BoxSizingKind.BorderBox ? v - ph : v);
            default:
                return double.NaN;
        }
    }

    /// <summary>
    /// CSS Values 5 calc-size() in the inline axis: the basis resolves to a size in the property's own box-sizing units (auto is what the
    /// box would take as auto, an intrinsic keyword its content size, a length itself), then the calculation runs with <c>size</c> equal to it.
    /// NaN when the basis is not definite.
    /// </summary>
    private double _calcSizeAuto = double.NaN;

    private double CalcSizeInline(Box c, Length l, double containing, double ph, BoxSizingKind sizing, double available, int depth, bool gutterInPadding)
    {
        CalcSizeValue cs = l.CalcSize!;
        double size = 0;
        if (!cs.Any)
        {
            Length b = cs.Basis;
            switch (b.Kind)
            {
                case LengthKind.Px:
                case LengthKind.Percent:
                case LengthKind.Calc:
                    size = b.Resolve(containing);
                    break;
                case LengthKind.CalcSize:
                    if (depth > 16)
                    {
                        return double.NaN;
                    }

                    size = CalcSizeInline(c, b, containing, ph, sizing, available, depth + 1, gutterInPadding);
                    break;
                case LengthKind.Auto:
                    // What the property would resolve to as auto, when the caller worked it out (a ratio-derived or shrink-to-fit width).
                    size = (double.IsNaN(_calcSizeAuto) ? available : _calcSizeAuto) + (sizing == BoxSizingKind.BorderBox ? ph : 0);
                    break;
                case LengthKind.Stretch:
                    size = available + (sizing == BoxSizingKind.BorderBox ? ph : 0);
                    break;
                default:
                    size = ResolveWidthLength(c, b, containing, ph, sizing, available, false, gutterInPadding) + (sizing == BoxSizingKind.BorderBox ? ph : 0);
                    break;
            }

            if (double.IsNaN(size))
            {
                return double.NaN;
            }
        }

        return cs.TryEval(size, containing, out double r) ? r : double.NaN;
    }

    /// <summary>
    /// CSS2 §10.3.2 and §10.6.2 with the constraint table of §10.4, and CSS Sizing 4 §5 for the preferred aspect ratio: the used
    /// content size of a replaced box. <paramref name="containing"/> may be NaN when only intrinsic sizes are wanted.
    /// </summary>
    private static void ReplacedContentSize(Box c, in ComputedValues v, double containing, double basisH, double ph, double pv, double available, out double width, out double height, double availableH = double.NaN)
    {
        ReplacedContentSizeCore(c, in v, containing, basisH, ph, pv, available, out width, out height, availableH);
        if (v.Ext.FrameSizing != 0 && v.FrameSizingTakes(false) && v.Frame == FlowFrame.HorizontalTb && c.Node.Replaced == ReplacedKind.Embedded && c.Node.Tree?.Frames is { } frames
            && double.IsNaN(ReplacedLengthH(v.Height, basisH, pv, v.BoxSizing == BoxSizingKind.BorderBox, availableH))
            && width > 0 && frames.TryGetContentHeight(c.Node, width, out double content))
        {
            // CSS Sizing 4 section 6 (frame-sizing for the height): an embedded document that opts in is as tall as its own content at the used width.
            double minH = ReplacedLengthH(v.MinHeight, basisH, pv, v.BoxSizing == BoxSizingKind.BorderBox, availableH);
            double maxH = ReplacedLengthH(v.MaxHeight, basisH, pv, v.BoxSizing == BoxSizingKind.BorderBox, availableH);
            height = Math.Max(double.IsNaN(minH) ? 0 : minH, Math.Min(double.IsNaN(maxH) ? double.PositiveInfinity : maxH, content));
        }
    }

    private static void ReplacedContentSizeCore(Box c, in ComputedValues v, double containing, double basisH, double ph, double pv, double available, out double width, out double height, double availableH)
    {
        StyledNode node = c.Node;
        double nw = node.ScaledNaturalWidth, nh = node.ScaledNaturalHeight;
        // In a vertical frame the box's width is the page's height, so the natural size turns with it.
        bool turned = v.Frame != FlowFrame.HorizontalTb;
        if (turned)
        {
            (nw, nh) = (nh, nw);
        }

        // CSS Containment 2 §4: content-visibility: hidden skips the contents of a replaced element such as the root svg, which then has
        // no natural size either. (A block's own size stays what its styles give: it is the contents that are skipped.)
        bool contained = v.HasSizeContainment || (v.ContentVisibility == ContentVisibilityKind.Hidden && c.Node.Replaced == ReplacedKind.Svg);
        if (contained)
        {
            // CSS Sizing 4 §6: size containment replaces the natural size by contain-intrinsic-size (0 for none) and drops the natural ratio.
            double ciw = ContainIntrinsic(c, in v, width: true), cih = ContainIntrinsic(c, in v, width: false);
            nw = double.IsNaN(ciw) ? 0 : ciw;
            nh = double.IsNaN(cih) ? 0 : cih;
        }
        // SVG 2 §5.1: width="0" or height="0" on an svg element is a size of zero; for other replaced content a zero size means no natural size.
        // HTML §4.12.5: a canvas whose width or height attribute is 0 is that size, too.
        bool svgZero = node.Replaced == ReplacedKind.Svg || node.Replaced == ReplacedKind.Canvas || contained
            || (v.BrokenImage == 4 && !(v.AspectRatio > 0 && (v.Width.Kind != LengthKind.Auto || v.Height.Kind != LengthKind.Auto)));
        // A document of 100% by 100% (an embedded SVG without a size) takes the available width and the default height.
        bool percentWidth = node.Replaced == ReplacedKind.Embedded && double.IsPositiveInfinity(nw) && double.IsPositiveInfinity(nh);
        if (nw < 0 || (nw == 0 && !svgZero) || double.IsInfinity(nw))
        {
            nw = double.NaN;
        }

        if (nh < 0 || (nh == 0 && !svgZero) || double.IsInfinity(nh))
        {
            nh = double.NaN;
        }

        if (node.Replaced == ReplacedKind.Svg && !contained && node.NaturalRatio > 0)
        {
            // SVG 2 section 8.2: a width or height of zero cannot give a ratio, so the viewBox's does, and the zero side has no size of its own.
            if (nh == 0 && nw > 0)
            {
                nh = double.NaN;
            }
            else if (nw == 0 && nh > 0)
            {
                nw = double.NaN;
            }
        }

        double ratio = 0;
        if (v.AspectRatio > 0 && (contained || !(v.AspectRatioAuto && ((!double.IsNaN(nw) && !double.IsNaN(nh) && !node.NaturalIsDefault) || node.NaturalRatio > 0))))
        {
            ratio = v.AspectRatio;
        }
        else if (nw > 0 && nh > 0 && !contained && !node.NaturalIsDefault)
        {
            // A zero side is a degenerate ratio, so the one from the viewBox stands instead (SVG 2 section 8.2).
            // HTML Standard section 15.4: the 300 by 150 of a frame or of an embedded resource with no size of its own is a default size, not an aspect ratio.
            ratio = nw / nh;
        }
        else if (node.NaturalRatio > 0 && !contained)
        {
            ratio = turned ? 1 / node.NaturalRatio : node.NaturalRatio;
        }

        if (node.Replaced == ReplacedKind.Canvas && !(double.IsFinite(ratio) && ratio > 0))
        {
            ratio = 0; // a zero side leaves no ratio to keep
        }

        bool borderBox = v.BoxSizing == BoxSizingKind.BorderBox;
        double sw = ReplacedLength(v.Width, containing, ph, borderBox, available);
        double sh = ReplacedLengthH(v.Height, basisH, pv, borderBox, availableH);
        double minW = ReplacedLength(v.MinWidth, containing, ph, borderBox, available);
        double maxW = ReplacedLength(v.MaxWidth, containing, ph, borderBox, available);
        double minH = ReplacedLengthH(v.MinHeight, basisH, pv, borderBox, availableH);
        double maxH = ReplacedLengthH(v.MaxHeight, basisH, pv, borderBox, availableH);
        if (IsContentKeyword(v.MinWidth) || IsContentKeyword(v.MaxWidth) || IsContentKeyword(v.MinHeight) || IsContentKeyword(v.MaxHeight))
        {
            // CSS Sizing 3 §5.1: min-content, max-content and fit-content are the box's own content size on that axis; for a replaced
            // element that is the size it would have with the other dimension as specified and with no minimum or maximum.
            double iw = !double.IsNaN(sh) && ratio > 0 ? sh * ratio : (double.IsNaN(nw) ? (ratio > 0 && !double.IsNaN(nh) ? nh * ratio : 300) : nw);
            // The block-axis content size never reads the block size it is limiting: with no ratio-derived size it is the natural height.
            double ih = !double.IsNaN(sw) && ratio > 0 ? sw / ratio : (double.IsNaN(nh) ? 150 : nh);
            if (IsContentKeyword(v.MinWidth))
            {
                minW = iw;
            }

            if (IsContentKeyword(v.MaxWidth))
            {
                maxW = iw;
            }

            if (IsContentKeyword(v.MinHeight))
            {
                minH = ih;
            }

            if (IsContentKeyword(v.MaxHeight))
            {
                maxH = ih;
            }
        }

        if (double.IsNaN(minW))
        {
            minW = 0;
        }

        if (double.IsNaN(minH))
        {
            minH = 0;
        }

        if (double.IsNaN(maxW))
        {
            maxW = double.PositiveInfinity;
        }

        if (double.IsNaN(maxH))
        {
            maxH = double.PositiveInfinity;
        }

        // CSS Sizing 4 §4.1: a plain <ratio> relates the box-sizing boxes, so with border-box sizing the borders and padding count on both sides.
        bool ratioBorderBox = borderBox && v.AspectRatio > 0 && !v.AspectRatioAuto && ratio == v.AspectRatio;
        // CSS2 §10.4: a minimum width above the maximum width wins.
        maxW = Math.Max(maxW, minW);
        maxH = Math.Max(maxH, minH);
        double w, h;
        if (!double.IsNaN(sw) && !double.IsNaN(sh))
        {
            width = Math.Max(minW, Math.Min(maxW, sw));
            height = Math.Max(minH, Math.Min(maxH, sh));
            return;
        }

        if (!double.IsNaN(sw))
        {
            w = Math.Max(minW, Math.Min(maxW, sw));
            h = ratio > 0 ? (ratioBorderBox ? Math.Max(0, (w + ph) / ratio - pv) : w / ratio) : (double.IsNaN(nh) ? (turned ? 300 : 150) : nh);
            width = w;
            height = Math.Max(minH, Math.Min(maxH, h));
            return;
        }

        if (!double.IsNaN(sh))
        {
            h = Math.Max(minH, Math.Min(maxH, sh));
            w = ratio > 0 ? (ratioBorderBox ? Math.Max(0, (h + pv) * ratio - ph) : h * ratio) : (double.IsNaN(nw) ? (turned ? 150 : 300) : nw);
            height = h;
            width = Math.Max(minW, Math.Min(maxW, w));
            return;
        }

        // Neither is specified: natural size, else ratio, else the 300 x 150 default (CSS2 §10.3.2).
        if (v.AspectRatio > 0 && !double.IsNaN(nw) && (contained ? nw > 0 : !v.AspectRatioAuto))
        {
            // CSS Sizing 4 §5.1: an explicit ratio replaces the natural one: the natural size is coerced to it, keeping the natural width. A
            // size contained box has no natural ratio, so there the one after auto applies too (a lazy image's width and height attributes).
            w = nw;
            h = ratioBorderBox ? Math.Max(0, (nw + ph) / ratio - pv) : nw / ratio;
        }
        else if (!double.IsNaN(nw) && !double.IsNaN(nh))
        {
            w = nw;
            h = nh;
        }
        else if (percentWidth && !double.IsNaN(available) && available > 0)
        {
            // CSS2 §10.3.2: a ratio and no size takes the width of a block-level non-replaced box, and the height follows from the ratio.
            w = available;
            h = ratio > 0 ? w / ratio : (turned ? 300 : 150);
        }
        else if (!double.IsNaN(nw))
        {
            w = nw;
            h = ratio > 0 ? nw / ratio : (turned ? 300 : 150);
        }
        else if (!double.IsNaN(nh))
        {
            h = nh;
            w = ratio > 0 ? nh * ratio : (turned ? 150 : 300);
        }
        else if (ratio > 0)
        {
            w = double.IsNaN(available) ? 0 : available;
            h = w / ratio;
        }
        else
        {
            w = turned ? 150 : 300;
            h = turned ? 300 : 150;
        }

        // CSS2 §10.4: the nine cases of the constraint table. The table works with the proportion w/h. A box with no width to take
        // a share of (a ratio and an indefinite available width gives w = h = 0) would make that 0/0, so the ratio stands in for it.
        if (!(ratio > 0))
        {
            // CSS2 §10.4: the table keeps the proportion of a box that has an intrinsic ratio; a default size or a size contained away is not
            // one, so each dimension is clamped on its own.
            width = Math.Max(minW, Math.Min(maxW, w));
            height = Math.Max(minH, Math.Min(maxH, h));
            return;
        }

        double wh = h > 0 && w > 0 ? w / h : (ratio > 0 ? ratio : 1);
        if (w > maxW && h > maxH)
        {
            if (maxW / w <= maxH / h)
            {
                width = maxW;
                height = Math.Max(minH, maxW / wh);
            }
            else
            {
                width = Math.Max(minW, maxH * wh);
                height = maxH;
            }
        }
        else if (w < minW && h < minH)
        {
            if (minW / w <= minH / h)
            {
                width = Math.Min(maxW, minH * wh);
                height = minH;
            }
            else
            {
                width = minW;
                height = Math.Min(maxH, minW / wh);
            }
        }
        else if (w < minW && h > maxH)
        {
            width = minW;
            height = maxH;
        }
        else if (w > maxW && h < minH)
        {
            width = maxW;
            height = minH;
        }
        else if (w > maxW)
        {
            width = maxW;
            height = Math.Max(maxW / wh, minH);
        }
        else if (w < minW)
        {
            width = minW;
            height = Math.Min(minW / wh, maxH);
        }
        else if (h > maxH)
        {
            width = Math.Max(maxH * wh, minW);
            height = maxH;
        }
        else if (h < minH)
        {
            width = Math.Min(minH * wh, maxW);
            height = minH;
        }
        else
        {
            width = w;
            height = h;
        }
    }

    private static double ReplacedLength(Length l, double containing, double ph, bool borderBox, double available)
    {
        switch (l.Kind)
        {
            case LengthKind.Px:
            case LengthKind.Percent:
            case LengthKind.Calc:
                double v = l.ResolveIndefinite(containing);
                return double.IsNaN(v) ? double.NaN : Math.Max(0, borderBox ? v - ph : v);
            case LengthKind.Stretch:
                return available;
            default:
                return double.NaN;
        }
    }

    private static bool IsContentKeyword(Length l) => l.Kind is LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent or LengthKind.FitContentPx or LengthKind.FitContentPercent;

    private static double ReplacedLengthH(Length l, double basis, double pv, bool borderBox, double availableH = double.NaN)
    {
        if (l.Kind == LengthKind.Stretch)
        {
            return availableH;
        }

        if (l.Kind == LengthKind.Px || (l.Kind is LengthKind.Percent or LengthKind.Calc && !double.IsNaN(basis)))
        {
            double v = l.Resolve(basis);
            return Math.Max(0, borderBox ? v - pv : v);
        }

        return double.NaN;
    }

    // A text field keeps its text centered when the box is too short for it as well (the text then overflows evenly at both ends).
    /// <summary>
    /// CSS Box Alignment 3 §7.1: the content of a block container is one alignment subject; <c>align-content</c> moves it within the
    /// content box when that is taller (or, unless <c>safe</c>, shorter) than the content.
    /// </summary>
    private static bool KeptInOneColumn(Box box)
    {
        for (int depth = 0; !box.IsNull && !box.Values.IsMulticol && depth < 64; box = box.Parent, depth++)
        {
            if (box.Values.BreakInside is BreakInsideKind.Avoid or BreakInsideKind.AvoidColumn)
            {
                return true;
            }
        }

        return false;
    }

    private void ShiftForBlockAlignContent(ref Frame t, double contentH, double cursor, FrameFlags fl)
    {
        // Alignment of fragmented content is left undefined by the specification: a multi-column container does not align its own, and a
        // block inside columns does only when break-inside: avoid keeps it in one of them.
        if ((fl & (FrameFlags.Multicol | FrameFlags.Flex)) != 0 || t.Box < 0 || (_mcOpen > 0 && !KeptInOneColumn(_boxes.Make(t.Box))))
        {
            return;
        }

        ref readonly ComputedValues v = ref _boxes.Make(t.Box).Values;
        if (v.AlignContent == AlignKind.Normal || v.Control != Forms.ControlKind.None || v.Display.Inside is InnerDisplay.Flex or InnerDisplay.Grid || _boxes.Make(t.Box).Context is not (FormattingContext.Block or FormattingContext.FlowRoot))
        {
            return;
        }

        double free = contentH - cursor;
        double dy;
        switch (v.AlignContent)
        {
            case AlignKind.Center or AlignKind.SpaceAround or AlignKind.SpaceEvenly:
                dy = free / 2;
                break;
            case AlignKind.End or AlignKind.FlexEnd:
                dy = free;
                break;
            // Box Alignment 3 §9.3: a last baseline with no group to share it with falls back to the safe end. A grid or flex item has one.
            case AlignKind.LastBaseline when _boxes.Make(t.Box).Parent is { IsNull: false, Context: not (FormattingContext.Grid or FormattingContext.Flex) }:
                dy = Math.Max(0, free);
                break;
            default:
                return;
        }

        // Content taller than its box stays at the start unless the alignment is marked unsafe (observed in Chrome for block containers).
        if (free < 0 && v.AlignContentOverflow != AlignOverflowKind.Unsafe)
        {
            return;
        }

        dy = Math.Floor(dy * 64) / 64;
        if (dy == 0)
        {
            return;
        }

        for (int c = t.MemoHit ? -1 : _out.FirstChildOf(t.Frag); c >= 0; c = _out.NextSiblingOf(c))
        {
            Rect cb = _out.BorderBoxOf(c);
            _out.SetBorderBox(new Fragment(_out, c), new Rect(cb.X, cb.Y + dy, cb.Width, cb.Height));
        }

        ShiftStaticTops(in t, dy);

        if (!double.IsNaN(t.FirstBaseline))
        {
            t.FirstBaseline += dy;
        }

        t.OvB += dy;
    }

    // The static position of a positioned child moves with the in-flow content, which may be nothing at all (Align 3 §7.1). Not for a box whose
    // children were copied: the positioned boxes queued again for it have the positions they were moved to.
    private void ShiftStaticTops(in Frame t, double dy)
    {
        int frag = t.Frag;
        for (int i = t.MemoHit ? -1 : _absCount - 1; i >= 0; i--)
        {
            if (_abs[i].Parent == frag)
            {
                _abs[i].StaticTop += dy;
            }
        }
    }

    private static bool CentersItsContent(ControlKind k, bool roomToSpare) =>
        k is ControlKind.TextField or ControlKind.Password || (roomToSpare && k is ControlKind.Button or ControlKind.ButtonInput or ControlKind.SelectMenu);
}
