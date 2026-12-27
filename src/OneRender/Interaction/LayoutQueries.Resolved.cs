using System.Numerics;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Interaction;

// The resolved values of CSSOM §9 (what getComputedStyle returns) for the properties whose value depends on layout.
public sealed partial class LayoutQueries
{
    /// <summary>
    /// The resolved value of a longhand property of a styled element or generated-content node, as <c>getComputedStyle()</c> serializes it
    /// (CSSOM §9): for a node with a box the used value of <c>width</c>, <c>height</c>, the margins and paddings, the inset properties of a positioned box
    /// (<c>top</c>, <c>right</c>, <c>bottom</c>, <c>left</c>), <c>line-height</c> and colors, the matrix of <c>transform</c>; for anything else the computed value.
    /// The logical names (<c>inline-size</c>, <c>margin-block-start</c>, <c>inset-inline-end</c> and the like) map to the physical property of
    /// the element's own writing mode and direction. Numbers have at most six significant digits.
    /// </summary>
    /// <param name="node">The styled node; for <c>::before</c> and <c>::after</c> the generated-content child of the element.</param>
    /// <param name="property">A longhand property name, ASCII case-insensitive.</param>
    /// <returns>The value as text, or null when the engine does not compute the property (the caller then asks the cascade), or the node is not valid.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    public string? GetResolvedValue(StyledNode node, string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        Sync();
        if (!node.IsValid)
        {
            return null;
        }

        string name = property.StartsWith("--", StringComparison.Ordinal) ? property : property.ToLowerInvariant();
        name = Physical(name, node.Values.WritingMode, node.Values.Direction == DirectionKind.Rtl);
        Fragment f = FirstFragment(node);
        // CSS Viewport 1 §4.1: resolved lengths are reported unscaled.
        double previous = CssText.Unzoom;
        CssText.Unzoom = node.Values.Zoom;
        // A visited link paints with its :visited colors, but what a script can read is the unvisited style (Selectors 4 section 8.3).
        StyleId painted = _styled.StyleOf(node.Index);
        bool swapped = _styled.TryGetUnvisitedStyle(node.Index, out StyleId unvisited);
        if (swapped)
        {
            _styled.ReplaceStyle(node.Index, unvisited);
        }

        try
        {
            return ResolvedValue(node, name, f);
        }
        finally
        {
            CssText.Unzoom = previous;
            if (swapped)
            {
                _styled.ReplaceStyle(node.Index, painted);
            }
        }
    }

    private bool AutoIsZeroed(StyledNode node, string name, Fragment f)
    {
        bool vertical = name.EndsWith("top", StringComparison.Ordinal) || name.EndsWith("bottom", StringComparison.Ordinal);
        if (f.IsNull || !_scroll.AutoIsZero.TryGetValue(node.Index, out int axes) || (axes & (vertical ? 2 : 1)) == 0)
        {
            return false;
        }

        ref readonly ComputedValues v = ref node.Values;
        Length l = name switch
        {
            "top" => v.Top,
            "right" => v.Right,
            "bottom" => v.Bottom,
            "left" => v.Left,
            "margin-top" => v.MarginTop,
            "margin-right" => v.MarginRight,
            "margin-bottom" => v.MarginBottom,
            _ => v.MarginLeft,
        };
        return l.IsAuto;
    }

    // What a position option or an anchor function gives the box is its computed value (CSS Anchor Positioning 1 §6.5).
    private string? OptionValue(StyledNode node, string name, Fragment f)
    {
        if (f.IsNull || _scroll.Anchored.Find(node.Index, _styled.GenerationOf(node.Index)) is not { Set: not 0 } entry)
        {
            return null;
        }

        AnchorSlot? slot = name switch
        {
            "min-width" => AnchorSlot.MinWidth,
            "min-height" => AnchorSlot.MinHeight,
            "max-width" => AnchorSlot.MaxWidth,
            "max-height" => AnchorSlot.MaxHeight,
            "margin-top" => AnchorSlot.MarginTop,
            "margin-right" => AnchorSlot.MarginRight,
            "margin-bottom" => AnchorSlot.MarginBottom,
            "margin-left" => AnchorSlot.MarginLeft,
            _ => null,
        };
        if (slot is not { } s || (entry.Set & (1 << (int)s)) == 0)
        {
            return null;
        }

        Length l = entry.Resolved[(int)s];
        return l.Kind switch
        {
            LengthKind.Px => ComputedStyleSerializer.Px(l.Value),
            LengthKind.Percent => l.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%",
            _ => null,
        };
    }

    private string? ResolvedValue(StyledNode node, string name, Fragment f)
    {
        if (name is "top" or "right" or "bottom" or "left" or "margin-top" or "margin-right" or "margin-bottom" or "margin-left" && AutoIsZeroed(node, name, f))
        {
            return "0px";
        }

        if (name.StartsWith("min-", StringComparison.Ordinal) || name.StartsWith("max-", StringComparison.Ordinal) || name.StartsWith("margin-", StringComparison.Ordinal))
        {
            if (OptionValue(node, name, f) is { } fromOption)
            {
                return fromOption;
            }
        }

        if (name is "margin-top" or "margin-right" or "margin-bottom" or "margin-left" && UsedPositionedAutoMargin(node, name, f) is { } usedMargin)
        {
            return usedMargin;
        }

        switch (name)
        {
            case "top":
            case "right":
            case "bottom":
            case "left":
                if (UsedInset(node, name, f) is { } inset)
                {
                    return inset;
                }

                break;
            case "transform":
                if (!f.IsNull && f.Kind == FragmentKind.Box)
                {
                    return ComputedStyleSerializer.ResolvedTransform(node, f);
                }

                break;
        }

        return ComputedStyleSerializer.Get(node, name, f);
    }

    // CSS Logical Properties 1 §4: the physical property a logical one stands for, from the element's writing-mode and direction.
    private static string Physical(string name, WritingModeKind mode, bool rtl)
    {
        bool vertical = mode is WritingModeKind.VerticalRl or WritingModeKind.VerticalLr or WritingModeKind.SidewaysRl or WritingModeKind.SidewaysLr;
        switch (name)
        {
            case "block-size": return vertical ? "width" : "height";
            case "inline-size": return vertical ? "height" : "width";
            case "min-block-size": return vertical ? "min-width" : "min-height";
            case "min-inline-size": return vertical ? "min-height" : "min-width";
            case "max-block-size": return vertical ? "max-width" : "max-height";
            case "max-inline-size": return vertical ? "max-height" : "max-width";
        }

        string prefix;
        if (name.StartsWith("margin-", StringComparison.Ordinal))
        {
            prefix = "margin-";
        }
        else if (name.StartsWith("padding-", StringComparison.Ordinal))
        {
            prefix = "padding-";
        }
        else if (name.StartsWith("inset-", StringComparison.Ordinal))
        {
            prefix = "";
        }
        else
        {
            return name;
        }

        string rest = name.Substring(name.StartsWith("inset-", StringComparison.Ordinal) ? 6 : prefix.Length);
        bool blockSide = rest is "block-start" or "block-end";
        if (!blockSide && rest is not ("inline-start" or "inline-end"))
        {
            return name;
        }

        bool start = rest.EndsWith("start", StringComparison.Ordinal);
        string side;
        if (!vertical)
        {
            side = blockSide ? (start ? "top" : "bottom") : (start == rtl ? "right" : "left");
        }
        else
        {
            // Block axis: vertical-rl and sideways-rl stack from the right, the others from the left.
            bool blocksFromRight = mode is WritingModeKind.VerticalRl or WritingModeKind.SidewaysRl;
            // Inline axis: sideways-lr runs upward; the others run downward (and the reverse for rtl).
            bool inlineDownward = (mode != WritingModeKind.SidewaysLr) != rtl;
            side = blockSide ? (start == blocksFromRight ? "right" : "left") : (start == inlineDownward ? "top" : "bottom");
        }

        return prefix + side;
    }

    // CSSOM §9 "resolved value" special case for top/right/bottom/left: for a positioned box that is not over-constrained the resolved value is
    // the used value, otherwise the computed value (percentages and relative lengths absolutized into px, as WPT's getComputedStyle-insets-* expects).
    //  - relative (CSS Position 3 §3.4): the box's offset. With both insets of an axis given they are over-constrained, so each shows its own
    //    value; with one given the other is its negation; with neither, 0.
    //  - sticky: the computed value, with auto kept as auto and percentages taken of the scrollport (the nearest clipping ancestor's content box).
    //  - absolute and fixed: the distance from the containing block's padding edge to the box's margin edge, measured against the containing
    //    block the layout recorded (the grid area of a grid child, the transformed ancestor of a fixed box). An axis with both insets given is
    //    over-constrained (CSS2 §10.3.7), and shows the computed values.
    private string? UsedInset(StyledNode node, string name, Fragment f)
    {
        ref readonly ComputedValues v = ref node.Values;
        if (f.IsNull || f.Kind != FragmentKind.Box || v.Position == PositionKind.Static || v.Display.IsNone)
        {
            return null;
        }

        bool horizontal = name is "left" or "right";
        Length self = name switch { "top" => v.Top, "bottom" => v.Bottom, "left" => v.Left, _ => v.Right };
        Length other = name switch { "top" => v.Bottom, "bottom" => v.Top, "left" => v.Right, _ => v.Left };
        if (v.Position is PositionKind.Relative or PositionKind.Sticky)
        {
            double bw, bh;
            if (v.Position == PositionKind.Sticky)
            {
                ScrollportContent(f, out bw, out bh);
                if (self.IsAuto)
                {
                    return "auto";
                }
            }
            else
            {
                BlockContainerContent(f, out bw, out bh);
            }

            double basis = horizontal ? bw : bh;
            if (!self.IsAuto)
            {
                return ComputedStyleSerializer.Px(self.ResolveOr(basis, 0));
            }

            return ComputedStyleSerializer.Px(other.IsAuto ? 0 : -other.ResolveOr(basis, 0));
        }

        Rect abs = _hits.AbsoluteBox(f.Index);
        ContainingGeometry(f, out double padX, out double padY, out double cbW, out double cbH);

        if (!self.IsAuto && !other.IsAuto)
        {
            return ComputedStyleSerializer.Px(self.ResolveOr(horizontal ? cbW : cbH, 0));
        }

        double mTop = v.MarginTop.ResolveOr(cbW, 0), mRight = v.MarginRight.ResolveOr(cbW, 0), mBottom = v.MarginBottom.ResolveOr(cbW, 0), mLeft = v.MarginLeft.ResolveOr(cbW, 0);
        return name switch
        {
            "top" => ComputedStyleSerializer.Px(abs.Y - mTop - padY),
            "left" => ComputedStyleSerializer.Px(abs.X - mLeft - padX),
            "bottom" => ComputedStyleSerializer.Px(padY + cbH - (abs.Bottom + mBottom)),
            _ => ComputedStyleSerializer.Px(padX + cbW - (abs.Right + mRight)),
        };
    }

    // The padding box edge and size of the containing block an absolutely positioned box was laid out against.
    private void ContainingGeometry(Fragment f, out double padX, out double padY, out double cbW, out double cbH)
    {
        Rect abs = _hits.AbsoluteBox(f.Index);
        Rect own = f.BorderBox;
        Rect rel = _fragments.ContainingRectOf(f.Index);
        if (rel.Width >= 0)
        {
            padX = abs.X - own.X + rel.X;
            padY = abs.Y - own.Y + rel.Y;
            cbW = rel.Width;
            cbH = rel.Height;
        }
        else
        {
            // No containing block was recorded (fragmented output): the positioned ancestor's padding box, or the viewport.
            int c = _hits.ContainingOf(f.Index);
            Fragment cb = c >= 0 ? _fragments.Make(c) : default;
            if (cb.IsNull)
            {
                cbW = ViewportWidth;
                cbH = ViewportHeight;
                padX = padY = 0;
            }
            else
            {
                Rect cabs = _hits.AbsoluteBox(c);
                Insets cbd = cb.Border;
                padX = cabs.X + cbd.Left;
                padY = cabs.Y + cbd.Top;
                cbW = Math.Max(0, cabs.Width - cbd.Horizontal);
                cbH = Math.Max(0, cabs.Height - cbd.Vertical);
            }
        }
    }

    // CSS Position 3 section 4.3: with both insets of an axis given, an auto margin is what the layout left between the box and that inset.
    private string? UsedPositionedAutoMargin(StyledNode node, string name, Fragment f)
    {
        ref readonly ComputedValues v = ref node.Values;
        if (f.IsNull || f.Kind != FragmentKind.Box || v.Display.IsNone || v.Position is not (PositionKind.Absolute or PositionKind.Fixed))
        {
            return null;
        }

        (Length margin, Length start, Length end) = name switch
        {
            "margin-top" => (v.MarginTop, v.Top, v.Bottom),
            "margin-bottom" => (v.MarginBottom, v.Top, v.Bottom),
            "margin-left" => (v.MarginLeft, v.Left, v.Right),
            _ => (v.MarginRight, v.Left, v.Right),
        };
        if (!margin.IsAuto || start.IsAuto || end.IsAuto)
        {
            return null;
        }

        Rect abs = _hits.AbsoluteBox(f.Index);
        ContainingGeometry(f, out double padX, out double padY, out double cbW, out double cbH);
        return ComputedStyleSerializer.Px(name switch
        {
            "margin-top" => abs.Y - padY - v.Top.ResolveOr(cbH, 0),
            "margin-bottom" => padY + cbH - v.Bottom.ResolveOr(cbH, 0) - abs.Bottom,
            "margin-left" => abs.X - padX - v.Left.ResolveOr(cbW, 0),
            _ => padX + cbW - v.Right.ResolveOr(cbW, 0) - abs.Right,
        });
    }

    // The content box of the block container a relatively positioned box's percentages refer to (inline boxes and lines are skipped).
    private void BlockContainerContent(Fragment f, out double w, out double h)
    {
        w = ViewportWidth;
        h = ViewportHeight;
        for (int p = _fragments.ParentOf(f.Index); p >= 0; p = _fragments.ParentOf(p))
        {
            if ((FragmentKind)_fragments.KindOf(p) != FragmentKind.Box)
            {
                continue;
            }

            int box = _fragments.BoxOf(p);
            if (box >= 0 && _boxes.Make(box).Kind == BoxKind.Inline)
            {
                continue;
            }

            ContentSize(p, out w, out h);
            return;
        }
    }

    // CSS Position 3 §3.5: a sticky box's percentages refer to its scrollport, the content box of the nearest ancestor that clips; the viewport when none does.
    private void ScrollportContent(Fragment f, out double w, out double h)
    {
        for (int c = _hits.ContainingOf(f.Index); c >= 0; c = _hits.ContainingOf(c))
        {
            if (_hits.ClipsContent(c))
            {
                ContentSize(c, out w, out h);
                return;
            }
        }

        w = ViewportWidth;
        h = ViewportHeight;
    }

    private void ContentSize(int fragment, out double w, out double h)
    {
        Rect bb = _fragments.BorderBoxOf(fragment);
        Insets bd = _fragments.BorderOf(fragment), pd = _fragments.PaddingOf(fragment);
        w = Math.Max(0, bb.Width - bd.Horizontal - pd.Horizontal);
        h = Math.Max(0, bb.Height - bd.Vertical - pd.Vertical);
    }
}
