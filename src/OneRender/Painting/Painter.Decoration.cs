using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// Box decoration: shadows, background layers, borders, border-image, outlines (CSS Backgrounds 3, CSS UI 4).
public sealed partial class Painter
{
    private const int MaxLayers = 16;
    private const int MaxTiles = 4096;
    private const int MaxEdgeTiles = 512;

    private IImageSource? _images;
    private IFontProvider? _fonts;
    private double _dpr = 1;
    private GradientStop[] _stopBuf = new GradientStop[32];
    private double[] _stopPos = new double[32];
    private ColorValue[] _stopColor = new ColorValue[32];

    /// <summary>What the last paint could not draw as asked: images the host did not supply, features not drawn. Cleared at each paint.</summary>
    public DiagnosticBag Diagnostics { get; } = new();

    // The four boxes of one element in absolute CSS px, snapped to device pixels, with the corner radii of each edge.
    private struct BoxGeometry
    {
        public RectF Border;
        public RectF Padding;
        public RectF Content;
        public CornerRadii BorderRadii;
        public CornerRadii PaddingRadii;
        public CornerRadii ContentRadii;

        // 0 plain, 1 corner-shape, 2 border-shape; Ks holds the corner parameters of shape 1.
        public byte Shape;
        public CornerKs Ks;
    }

    // ------------------------------------------------------------------ pixel snapping

    // Backgrounds, borders and clips snap to device pixels the way browsers do: an edge at x lands on round(x) device pixels, and
    // a box's far edge is snapped on its own, so adjacent boxes share an edge exactly and leave no blended seam.
    private double Snap(double v) => Math.Floor((v * _dpr) + 0.5) / _dpr;

    // Layout values are held in 1/64 of a device pixel, truncated, before edges are snapped (the precision Chrome 156 lays out with:
    // a box at 40.2 px that is 20.3 px wide ends at 60.484, which rounds to 60, not 61). The sums are made in device pixels, where
    // they are exact for widths that are whole device pixels. A box with a size that snaps to no pixel at all still covers one
    // device pixel, as Chrome paints it.
    private static double Trunc64(double device) => Math.Truncate((device * 64) + (device >= 0 ? 1e-6 : -1e-6)) / 64;

    private static double RoundHalfUp(double device) => Math.Floor(device + 0.5 + 1e-9);

    // Below this (device pixels) a size is layout rounding noise, such as the width text of font-size 0 picks up from the smallest size
    // the font request allows, and covers no pixel.
    private const double MinVisible = 1.0 / 16;

    // The far edge of a box. Chrome adds the truncated size to the truncated position, which is what its layout holds; ours is not held
    // in 1/64, so a neighbour that starts at this box's exact far edge has its near edge snapped from that exact value. Only where the exact
    // edge sits on a half pixel does the truncated sum decide (the 40.2 + 20.3 case above); anywhere else the far edge is snapped from the
    // exact edge, as the next box's near edge is, so abutting boxes leave no seam.
    private static double FarEdge(double near, double nearTrunc, double size, double sizeTrunc)
    {
        double exact = near + size;
        double fromHalf = exact - (Math.Floor(exact) + 0.5);
        return Math.Abs(fromHalf) < 1e-6 ? RoundHalfUp(nearTrunc + sizeTrunc) : RoundHalfUp(Trunc64(exact));
    }

    private RectF SnapRect(double x, double y, double w, double h)
    {
        double dx = Trunc64(x * _dpr), dy = Trunc64(y * _dpr), dw = Trunc64(w * _dpr), dh = Trunc64(h * _dpr);
        double l = RoundHalfUp(dx), t = RoundHalfUp(dy), r = FarEdge(x * _dpr, dx, w * _dpr, dw), b = FarEdge(y * _dpr, dy, h * _dpr, dh);
        if (dw >= MinVisible && r <= l)
        {
            r = l + 1;
        }

        if (dh >= MinVisible && b <= t)
        {
            b = t + 1;
        }

        return new RectF(C(l / _dpr), C(t / _dpr), C((r - l) / _dpr), C((b - t) / _dpr));
    }

    // The page sides of an inline box's piece that box-decoration-break: slice leaves open (bit 1 left, 2 right, 4 top, 8 bottom). The
    // inline axis runs along the page's horizontal sides in a horizontal mode and along its vertical sides in the vertical ones, and
    // right-to-left (or sideways-lr) turns its start to the far side (CSS Writing Modes 4 §6.2, CSS Break 4 §5.4).
    private static int OpenSides(in ComputedValues v, FragmentTraits traits)
    {
        bool before = (traits & FragmentTraits.ContinuesBefore) != 0, after = (traits & FragmentTraits.ContinuesAfter) != 0;
        if (!before && !after)
        {
            return 0;
        }

        bool startFirst = (v.Direction != DirectionKind.Rtl) != (v.OwnFrame == FlowFrame.SidewaysLr);
        bool horizontal = v.OwnFrame == FlowFrame.HorizontalTb;
        // Sides the start and the end of the inline axis lie on, in page order: left/right across, top/bottom down.
        int first = horizontal ? 1 : 4, last = horizontal ? 2 : 8;
        int s = startFirst ? first : last, e = startFirst ? last : first;
        return (before ? s : 0) | (after ? e : 0);
    }

    private BoxGeometry GeometryOf(int f, in ComputedValues v)
    {
        Rect bb = _tree.BorderBoxOf(f);
        Insets border = _tree.BorderOf(f);
        Insets pad = _tree.PaddingOf(f);
        FragmentTraits traits = (FragmentTraits)_tree.TraitsOf(f);
        int open = OpenSides(in v, traits);
        double bl = (open & 1) != 0 ? 0 : border.Left, br = (open & 2) != 0 ? 0 : border.Right;
        double bt = (open & 4) != 0 ? 0 : border.Top, bb2 = (open & 8) != 0 ? 0 : border.Bottom;
        double pl = (open & 1) != 0 ? 0 : pad.Left, pr = (open & 2) != 0 ? 0 : pad.Right;
        double pt = (open & 4) != 0 ? 0 : pad.Top, pb = (open & 8) != 0 ? 0 : pad.Bottom;
        double ax = _absX[f], ay = _absY[f];
        var g = new BoxGeometry
        {
            Border = SnapRect(ax, ay, bb.Width, bb.Height),
            Padding = SnapRect(ax + bl, ay + bt, Math.Max(0, bb.Width - bl - br), Math.Max(0, bb.Height - bt - bb2)),
            Content = SnapRect(
                ax + bl + pl,
                ay + bt + pt,
                Math.Max(0, bb.Width - bl - br - pl - pr),
                Math.Max(0, bb.Height - bt - bb2 - pt - pb)),
        };
        g.BorderRadii = ResolveRadii(in v, bb.Width, bb.Height, open | ((traits & FragmentTraits.BlockContinuesBefore) != 0 ? 4 : 0) | ((traits & FragmentTraits.BlockContinuesAfter) != 0 ? 8 : 0));
        g.PaddingRadii = Inner(g.BorderRadii, bl, br, bt, bb2);
        g.ContentRadii = Inner(g.PaddingRadii, pl, pr, pt, pb);
        if (v.Ext.BorderShapeOuter is not null || v.Ext.HasCornerShape)
        {
            ApplyShape(in v, ref g);
        }

        return g;
    }

    // CSS Tables 3 §2 (the table wrapper box): a table's background is drawn in the table grid box, which excludes its captions, so a caption
    // above or below the grid sits on whatever is behind the table.
    private BoxGeometry WithoutCaptions(int f, in BoxGeometry g)
    {
        Rect bb = _tree.BorderBoxOf(f);
        // Captions sit above and below the grid in horizontal writing modes and to its left and right in vertical ones (they stack in the
        // block direction), so the cut is along the block axis of the table.
        bool vertical = _boxes.Make(_tree.BoxOf(f)).Values.WritingMode != WritingModeKind.HorizontalTb;
        double cutStart = 0, cutEnd = 0;
        for (int c = _tree.FirstChildOf(f); c >= 0; c = _tree.NextSiblingOf(c))
        {
            if ((FragmentKind)_tree.KindOf(c) != FragmentKind.Box || _boxes.Make(_tree.BoxOf(c)).Context != FormattingContext.TableCaption)
            {
                continue;
            }

            Rect cb = _tree.BorderBoxOf(c);
            double pos = vertical ? cb.X : cb.Y, len = vertical ? cb.Width : cb.Height, total = vertical ? bb.Width : bb.Height;
            if (pos + (len / 2) < total / 2)
            {
                cutStart = Math.Max(cutStart, pos + len);
            }
            else
            {
                cutEnd = Math.Max(cutEnd, total - pos);
            }
        }

        if (cutStart <= 0 && cutEnd <= 0)
        {
            return g;
        }

        BoxGeometry r = g;
        // The border and padding of the table sit against the cut edges of the grid, so their insets are those of the whole box moved
        // to the grid's edges.
        if (vertical)
        {
            double left = _absX[f] + cutStart, width = Math.Max(0, bb.Width - cutStart - cutEnd);
            r.Border = SnapRect(left, _absY[f], width, bb.Height);
            r.Padding = InsetX(in r.Border, in g.Border, in g.Padding);
            r.Content = InsetX(in r.Border, in g.Border, in g.Content);
            return r;
        }

        double top = _absY[f] + cutStart, height = Math.Max(0, bb.Height - cutStart - cutEnd);
        r.Border = SnapRect(_absX[f], top, bb.Width, height);
        r.Padding = InsetY(in r.Border, in g.Border, in g.Padding);
        r.Content = InsetY(in r.Border, in g.Border, in g.Content);
        return r;
    }

    private static RectF InsetY(in RectF nb, in RectF ob, in RectF inner)
    {
        float t = nb.Y + (inner.Y - ob.Y), b = nb.Bottom - (ob.Bottom - inner.Bottom);
        return new RectF(inner.X, t, inner.Width, Math.Max(0, b - t));
    }

    private static RectF InsetX(in RectF nb, in RectF ob, in RectF inner)
    {
        float l = nb.X + (inner.X - ob.X), rt = nb.Right - (ob.Right - inner.Right);
        return new RectF(l, inner.Y, Math.Max(0, rt - l), inner.Height);
    }

    // Backgrounds 3 §5.2: the radii of an inner edge are the outer radii reduced by the widths between the edges.
    private static CornerRadii Inner(in CornerRadii o, double l, double r, double t, double b) =>
        o.IsZero
            ? o
            : new CornerRadii(
                Shrink(o.TopLeftX, l), Shrink(o.TopLeftY, t),
                Shrink(o.TopRightX, r), Shrink(o.TopRightY, t),
                Shrink(o.BottomRightX, r), Shrink(o.BottomRightY, b),
                Shrink(o.BottomLeftX, l), Shrink(o.BottomLeftY, b));

    // An inner edge's radius may be longer than the inner box's side (Backgrounds 3 §5.2 shortens only the outer curves to fit, §5.5). The
    // curve then runs on past the box and is cut by it; a rounded rectangle with those radii would be scaled down instead.
    private static bool RadiiOverflow(in RectF r, in CornerRadii c) =>
        c.TopLeftX + c.TopRightX > r.Width + 0.01f || c.BottomLeftX + c.BottomRightX > r.Width + 0.01f
        || c.TopLeftY + c.BottomLeftY > r.Height + 0.01f || c.TopRightY + c.BottomRightY > r.Height + 0.01f;

    // One clip per rounded corner, each on a rectangle long enough to hold its curve. The caller fills or clips to r itself.
    private int PushCornerClips(int f, int salt, in RectF r, in CornerRadii c)
    {
        _list.PushClipRect(Id2(f, 4, salt), r);
        int pushed = 1;
        for (int corner = 0; corner < 4; corner++)
        {
            (float x, float y) = corner switch
            {
                0 => (c.TopLeftX, c.TopLeftY),
                1 => (c.TopRightX, c.TopRightY),
                2 => (c.BottomRightX, c.BottomRightY),
                _ => (c.BottomLeftX, c.BottomLeftY),
            };
            if (!(x > 0f && y > 0f))
            {
                continue;
            }

            float w = Math.Max(r.Width, x), h = Math.Max(r.Height, y);
            var rect = new RectF(corner is 1 or 2 ? r.Right - w : r.X, corner >= 2 ? r.Bottom - h : r.Y, w, h);
            CornerRadii one = corner switch
            {
                0 => new CornerRadii(x, y, 0, 0, 0, 0, 0, 0),
                1 => new CornerRadii(0, 0, x, y, 0, 0, 0, 0),
                2 => new CornerRadii(0, 0, 0, 0, x, y, 0, 0),
                _ => new CornerRadii(0, 0, 0, 0, 0, 0, x, y),
            };
            _list.PushClipRoundedRect(Id2(f, 4, salt + pushed), rect, one);
            pushed++;
        }

        _scopes += pushed;
        return pushed;
    }

    private void PopCornerClips(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _list.PopClip();
            _scopes--;
        }
    }

    // A box of the element's own stretched over its scrollable area.
    private static RectF Scrollable(in RectF r, in ScrollRange range) =>
        new(r.X + C(range.MinX), r.Y, r.Width + C(range.MaxX - range.MinX), r.Height + C(range.MaxY));

    private void PushLocalClip(ItemId id, in RectF r, in CornerRadii radii)
    {
        if (radii.IsZero)
        {
            _list.PushClipRect(id, r);
        }
        else
        {
            _list.PushClipRoundedRect(id, r, radii);
        }

        _scopes++;
    }

    // ------------------------------------------------------------------ the box

    private void PaintBoxDecorationCore(int f)
    {
        Observer?.Content(_tree.Make(f), _list.Count);
        Box box = _boxes.Make(_tree.BoxOf(f));
        ref readonly ComputedValues v = ref box.Values;
        if (v.Visibility != VisibilityKind.Visible)
        {
            // SVG 2 §13.4: visibility inherits into the svg and a descendant may be visible again, and a filter on a hidden element
            // still produces its output. Only such an svg is passed on to the renderer (its own box paints nothing); any other puts
            // nothing into the list, so that a host sees nothing lying over what is behind it.
            Rect hb = _tree.BorderBoxOf(f);
            if (box.Kind == BoxKind.Replaced && box.Node.Replaced == ReplacedKind.Svg && hb.Width > 0 && hb.Height > 0
                && (!v.Filter.IsNone || MayShowWhenHidden(box.Node.PaintSource ?? box.Node.ReplacedSource)))
            {
                BoxGeometry hg = GeometryOf(f, in v);
                PaintSvg(f, box, in v, in hg);
            }

            return;
        }

        Rect bb = _tree.BorderBoxOf(f);
        bool emptyBox = !(bb.Width > 0) || !(bb.Height > 0);
        if (emptyBox && v.BorderImage.Source.Kind == ImageSourceKind.None && v.BoxShadow.Count == 0)
        {
            return;
        }

        // CSS2 §17.6.1.1: with separate borders, empty-cells: hide paints neither the background nor the borders of a cell without content.
        if (v.EmptyCells == EmptyCellsKind.Hide && v.BorderCollapse == BorderCollapseKind.Separate && box.Context == FormattingContext.TableCell && _tree.FirstChildOf(f) < 0)
        {
            return;
        }

        BoxGeometry g = GeometryOf(f, in v);
        if (v.Display.Inside == InnerDisplay.Table)
        {
            // The table's shadow, background and border surround its grid box, not the captions of the wrapper (CSS Tables 3 §2).
            g = WithoutCaptions(f, in g);
        }

        bool legendGap = false;
        RectF gap = default;
        if (v.Control == ControlKind.Fieldset && FindLegend(f, out Rect legend) && legend.Height > v.BorderTopWidth)
        {
            double shift = Math.Floor((legend.Height - v.BorderTopWidth) / 2);
            g.Border = new RectF(g.Border.X, g.Border.Y + C(shift), g.Border.Width, Math.Max(0, g.Border.Height - C(shift)));
            gap = new RectF(C(Snap(legend.X)), g.Border.Y - 1, C(Snap(legend.Right) - Snap(legend.X)), C(v.BorderTopWidth) + 2);
            legendGap = true;
        }

        FragmentTraits traits = (FragmentTraits)_tree.TraitsOf(f);
        int open = OpenSides(in v, traits);
        bool sliced = open != 0;
        PaintColor cur = new(v.Color.R, v.Color.G, v.Color.B, v.Color.A);

        // A box with no area still casts a shadow that its spread gives an area (Backgrounds 3 section 7.1.1).
        PaintOuterShadows(f, in v, in g, cur);

        // CSS UI 4 §6.1: a form control keeps its native look while appearance is auto and its border and background are the defaults.
        NativeLook look = v.Control != ControlKind.None && v.NativeWidget && !sliced ? LookOf(in v, g.BorderRadii.IsZero) : NativeLook.None;
        if (emptyBox)
        {
            // A box with no area paints no background, but its border image area can still lie outside it (Backgrounds 3 section 6.2).
        }
        else if (look == NativeLook.Replace)
        {
            PaintNativeFrame(f, in v, in g);
        }
        else
        {
            if (f != _skipBackground && (_skipBox < 0 || _tree.BoxOf(f) != _skipBox) && (f != 0 || _rootPaintsBackground) && look != NativeLook.Bare)
            {
                PaintBackground(f, in v, in g, cur, false, default);
            }

            PaintInsetShadows(f, in v, in g, cur);
        }

        Insets border = look is NativeLook.Replace or NativeLook.Bare ? default : PaintTableBorders(f, g.Border) ? default : _tree.BorderOf(f);
        double top = (open & 4) != 0 ? 0 : SideWidth(border.Top, v.BorderTopStyle);
        double right = (open & 2) != 0 ? 0 : SideWidth(border.Right, v.BorderRightStyle);
        double bottom = (open & 8) != 0 ? 0 : SideWidth(border.Bottom, v.BorderBottomStyle);
        double left = (open & 1) != 0 ? 0 : SideWidth(border.Left, v.BorderLeftStyle);
        bool anyBorder = top > 0 || right > 0 || bottom > 0 || left > 0;
        // Backgrounds 3 §6: a border image replaces the border's style drawing.
        if (v.BorderImage.Source.Kind != ImageSourceKind.None && PaintBorderImage(f, in v, in g, top, right, bottom, left, cur))
        {
        }
        else if (g.Shape != 0 && !legendGap && (anyBorder || g.Shape == 2) && PaintShapedBorder(f, in v, in g, top, right, bottom, left, cur))
        {
        }
        else if (anyBorder)
        {
            if (legendGap)
            {
                // The clip is the border box with the legend's span cut out of its top edge (even-odd fill of two nested rectangles).
                float ox = g.Border.X - 2, oy = g.Border.Y - 2, ox2 = g.Border.X + g.Border.Width + 2, oy2 = g.Border.Y + g.Border.Height + 2;
                ReadOnlySpan<byte> verbs = [(byte)PathVerb.Move, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Close, (byte)PathVerb.Move, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Close];
                ReadOnlySpan<float> coords = [ox, oy, ox2, oy, ox2, oy2, ox, oy2, gap.X, gap.Y, gap.X + gap.Width, gap.Y, gap.X + gap.Width, gap.Y + gap.Height, gap.X, gap.Y + gap.Height];
                _list.PushClipPath(Id2(f, 31, 0), verbs, coords, FillRule.EvenOdd);
            }

            // Border widths snap down to whole device pixels, at least one when non-zero, so a 1.4px border draws as 1px.
            _list.DrawBorder(
                Id(f, 1),
                g.Border,
                g.BorderRadii,
                new BorderSide(SnapWidth(top), MapStyle(v.BorderTopStyle), ToColor(v.BorderTopColor, cur)),
                new BorderSide(SnapWidth(right), MapStyle(v.BorderRightStyle), ToColor(v.BorderRightColor, cur)),
                new BorderSide(SnapWidth(bottom), MapStyle(v.BorderBottomStyle), ToColor(v.BorderBottomColor, cur)),
                new BorderSide(SnapWidth(left), MapStyle(v.BorderLeftStyle), ToColor(v.BorderLeftColor, cur)));
            if (legendGap)
            {
                _list.PopClip();
            }
        }

        // CSS UI 4 §6.1: an author's border and background replace the frame of a drop-down or textarea, not its arrow or resize handle.
        // The handle belongs to `resize`, not to the native look, so a textarea drawn as a plain box keeps it.
        if (look == NativeLook.None && !sliced && !g.Border.IsEmpty)
        {
            if (v.Control == ControlKind.SelectMenu && v.NativeWidget)
            {
                PaintSelectArrow(f, in v, g.Border, cur);
            }
            else if (Ios && v.Control == ControlKind.TextField && v.NativeWidget && v.ControlFraction == 1)
            {
                PaintIosMagnifier(f, in v, g.Border);
            }
            else if (v.Control == ControlKind.TextArea && !v.ResizeNone && v.OverflowX is OverflowKind.Visible or OverflowKind.Auto or OverflowKind.Scroll or OverflowKind.Clip)
            {
                bool rtl = v.Direction == DirectionKind.Rtl && v.WritingMode == WritingModeKind.HorizontalTb;
                PaintResizer(f, rtl ? g.Border.X + SnapWidth(v.BorderLeftWidth) : g.Border.X + g.Border.Width - SnapWidth(v.BorderRightWidth), g.Border.Y + g.Border.Height - SnapWidth(v.BorderBottomWidth), Pal(v.DarkScheme), v.DarkScheme, rtl);
            }
        }

        // A box that opens a scope (clip, scroll, effects) draws its gap decorations from Enter, inside them; others draw them here.
        if (_tree.HasGapRules && (_flags[f] & FlagAtomic) == 0)
        {
            PaintGapRules(f, in v);
        }

        if (v.Control == ControlKind.PickerNav && v.ControlFraction is -1.5 or -1.0 or 1.0 or 1.5 && !g.Border.IsEmpty)
        {
            PaintPickerArrow(f, in v, g.Border, up: v.ControlFraction < 0, disabled: v.ControlFraction is -1.5 or 1.5);
        }

        if (look is NativeLook.Overlay or NativeLook.Bare)
        {
            PaintNativeParts(f, in v, in g);
        }
        else if (v.Control is ControlKind.Progress or ControlKind.Meter && !v.NativeWidget && v.Appearance != AppearanceKind.Base && !sliced && !g.Content.IsEmpty)
        {
            PaintFallbackBar(f, in v, g.Content);
        }

        if (box.Kind == BoxKind.Replaced)
        {
            if (!_contentLater[f])
            {
                PaintReplaced(f, box, in v, in g);
                if (_highlights is not null)
                {
                    PaintHighlightedReplaced(f, box, in g);
                }

                if (_selRange)
                {
                    PaintSelectedReplaced(f, box, in g);
                }
            }
        }
        else if (box.Kind == BoxKind.Marker)
        {
            PaintMarker(f, box, in v, in g);
        }
        else if (v.BrokenImage == 3 && !g.Content.IsEmpty)
        {
            // The room the front end left at the start of the first line, before the alt text.
            SyncTags(f, true);
            PaintBrokenIcon(f, g.Content.X, g.Content.Y);
        }
    }

    // CSS Gaps 1 §3: the decoration segments layout resolved for this container, in the order they stack (§3.5). Each is a border-style
    // line centered in its gap, so dotted and dashed segments match a border of the same width.
    private void PaintGapRules(int f, in ComputedValues v)
    {
        int count = _tree.GapRulesOf(f, out int first);
        if (count == 0)
        {
            return;
        }

        PaintColor cur = ToColor(v.Color, v.Color);
        for (int i = 0; i < count; i++)
        {
            GapRuleRecord r = _tree.GapRuleAt(first + i);
            GapRuleSet set = r.Axis == 0 ? v.ColumnRules : v.RowRules;
            double wd = set.WidthOf(r.Gap, r.Count);
            if (!(wd > 0))
            {
                continue;
            }

            float w = SnapWidth(wd);
            // Inset paints as ridge and outset as groove, as in the table border conflict rules (CSS2 §17.6.2) and multicol rules (Multicol 1 §4).
            BorderStyleKind sk = set.Styles.Get(r.Gap, r.Count);
            BorderStyle style = MapStyle(sk == BorderStyleKind.Inset ? BorderStyleKind.Ridge : sk == BorderStyleKind.Outset ? BorderStyleKind.Groove : sk);
            PaintColor color = ToColor(set.Colors.Get(r.Gap, r.Count), cur);
            var none = new BorderSide(0f, BorderStyle.None, color);
            var line = new BorderSide(w, style, color);
            ItemId id = Id2(f, 17, i);
            if ((r.Axis == 0) != r.Turned)
            {
                RectF rect = SnapRect(_absX[f] + r.Cross - (w / 2), _absY[f] + r.Start, w, r.End - r.Start);
                _list.DrawBorder(id, rect, default, none, none, none, line);
            }
            else
            {
                RectF rect = SnapRect(_absX[f] + r.Start, _absY[f] + r.Cross - (w / 2), r.End - r.Start, w);
                _list.DrawBorder(id, rect, default, none, none, line, none);
            }
        }
    }

    private float SnapWidth(double w) => !(w > 0) ? 0f : C(Math.Max(1.0 / _dpr, Math.Floor((w * _dpr) + 1e-6) / _dpr));

    // ------------------------------------------------------------------ ids

    // Ids for items beyond the one-per-box ones: a second id space (top owner bit) keyed by box, kind, fragment ordinal and an index.
    private ItemId NominalId(int fragment, int kind, int index)
    {
        int ordinal = _ordinal[fragment];
        uint owner = 0x80000000u | (uint)((ordinal >> 10) & 0x3FF) << 21 | ((uint)(_tree.BoxOf(fragment) + 1) & 0x1FFFFF);
        return ItemId.Of(owner, (ushort)((kind << 10) | (ordinal & 0x3FF)), (ushort)index);
    }

    private ItemId Id2(int fragment, int kind, int index)
    {
        ItemId id = NominalId(fragment, kind, index);
        // Hostile trees (more than 2M boxes) could alias two ids; the list rejects duplicates, so find a free one.
        while (_list.IsTaken(id))
        {
            id = new ItemId(id.Value + (1UL << 32));
        }

        return id;
    }

    // ------------------------------------------------------------------ shadows

    private void PaintOuterShadows(int f, in ComputedValues v, in BoxGeometry g, PaintColor cur)
    {
        if (IsColumnBox(f))
        {
            return; // CSS2 §17.3
        }

        ShadowList shadows = v.BoxShadow;
        if (shadows.Count == 0)
        {
            return;
        }

        int open = ShadowOpenSides(f, in v);
        if (open != 0)
        {
            PushShadowSliceClip(Id2(f, 30, 0), open, in g.Border);
        }

        bool covered = !g.BorderRadii.IsZero && g.Border.Width > 0 && g.Border.Height > 0 && v.BackgroundColor.A >= 1f && !v.BackgroundColor.IsCurrentColor && !v.BackgroundColor.IsFunctionOfCurrentColor
            && v.Background.Clips[(v.Background.LayerCount - 1) % v.Background.Clips.Length] == BackgroundBoxKind.BorderBox
            && v.Background.Attachments[(v.Background.LayerCount - 1) % v.Background.Attachments.Length] != BackgroundAttachmentKind.Local
            && v.Control == ControlKind.None && !v.Mask.HasImages && f != _skipBackground && (_skipBox < 0 || _tree.BoxOf(f) != _skipBox) && (f != 0 || _rootPaintsBackground);

        // Backgrounds 3 §7.1: the first shadow is on top, so they are drawn last to first.
        for (int i = shadows.Count - 1; i >= 0; i--)
        {
            ShadowSpec s = shadows.Items[i];
            if (s.Inset)
            {
                continue;
            }

            PaintColor c = ToColor(s.Color, cur);
            if (c.IsTransparent)
            {
                continue;
            }

            if (g.Shape != 0)
            {
                PaintShapedShadow(f, in g, s, c, i);
                continue;
            }

            // A sharp shadow under an opaque rounded background needs no hole: cut at the box's edge as well as covered by it, the two
            // antialiased edges would let the page show through along the curve.
            // The piece is drawn as part of a box that runs on past its open sides, so nothing of the shadow is missing at a break.
            RectF box = ExtendOpen(in g.Border, open, s);
            if (covered && !(s.Blur > 0))
            {
                float spread = C(s.Spread);
                RectF r = new(box.X + C(s.OffsetX) - spread, box.Y + C(s.OffsetY) - spread, box.Width + (2 * spread), box.Height + (2 * spread));
                if (!r.IsEmpty)
                {
                    CornerRadii radii = spread >= 0 ? g.BorderRadii.Outset(spread, box.Width, box.Height)
                        : new CornerRadii(
                            Grow(g.BorderRadii.TopLeftX, spread, 0), Grow(g.BorderRadii.TopLeftY, spread, 0), Grow(g.BorderRadii.TopRightX, spread, 0), Grow(g.BorderRadii.TopRightY, spread, 0),
                            Grow(g.BorderRadii.BottomRightX, spread, 0), Grow(g.BorderRadii.BottomRightY, spread, 0), Grow(g.BorderRadii.BottomLeftX, spread, 0), Grow(g.BorderRadii.BottomLeftY, spread, 0));
                    _list.FillRoundedRect(Id2(f, 2, i), r, radii.Constrained(r.Width, r.Height), c);
                }

                continue;
            }

            _list.DrawBoxShadow(Id2(f, 2, i), box, g.BorderRadii, c, C(s.OffsetX), C(s.OffsetY), C(Math.Max(0, s.Blur)), C(s.Spread), false);
        }

        if (open != 0)
        {
            _list.PopClip();
            _scopes--;
        }
    }

    private void PaintInsetShadows(int f, in ComputedValues v, in BoxGeometry g, PaintColor cur)
    {
        if (IsColumnBox(f))
        {
            return; // CSS2 §17.3
        }

        ShadowList shadows = v.BoxShadow;
        int open = shadows.Count == 0 ? 0 : ShadowOpenSides(f, in v);
        if (open != 0)
        {
            PushShadowSliceClip(Id2(f, 30, 1), open, in g.Padding);
        }

        for (int i = shadows.Count - 1; i >= 0; i--)
        {
            ShadowSpec s = shadows.Items[i];
            if (!s.Inset)
            {
                continue;
            }

            PaintColor c = ToColor(s.Color, cur);
            if (c.IsTransparent || g.Padding.IsEmpty)
            {
                continue;
            }

            if (g.Shape != 0)
            {
                PaintShapedShadow(f, in g, s, c, i);
                continue;
            }

            _list.DrawBoxShadow(Id2(f, 3, i), ExtendOpen(in g.Padding, open, s), g.PaddingRadii, c, C(s.OffsetX), C(s.OffsetY), C(Math.Max(0, s.Blur)), C(s.Spread), true);
        }

        if (open != 0)
        {
            _list.PopClip();
            _scopes--;
        }
    }

    // CSS Break 4 §5.4: under box-decoration-break: slice the shadow is that of the whole box, cut where the box was broken: the page
    // sides of this piece that face a break (bit 1 left, 2 right, 4 top, 8 bottom).
    private int ShadowOpenSides(int f, in ComputedValues v)
    {
        if (v.BoxDecorationBreak == BoxDecorationBreakKind.Clone)
        {
            return 0;
        }

        FragmentTraits traits = (FragmentTraits)_tree.TraitsOf(f);
        int open = OpenSides(in v, traits);
        bool before = (traits & FragmentTraits.BlockContinuesBefore) != 0, after = (traits & FragmentTraits.BlockContinuesAfter) != 0;
        if (v.OwnFrame == FlowFrame.HorizontalTb)
        {
            return open | (before ? 4 : 0) | (after ? 8 : 0);
        }

        // Blocks stack from the right in vertical-rl, so a fragment's block start is its right edge.
        bool rl = v.OwnFrame == FlowFrame.VerticalRl;
        return open | (before ? (rl ? 2 : 1) : 0) | (after ? (rl ? 1 : 2) : 0);
    }

    private void PushShadowSliceClip(ItemId id, int open, in RectF r)
    {
        const float Far = 1e6f;
        float left = (open & 1) != 0 ? r.X : -Far, right = (open & 2) != 0 ? r.Right : Far;
        float top = (open & 4) != 0 ? r.Y : -Far, bottom = (open & 8) != 0 ? r.Bottom : Far;
        _list.PushClipRect(id, new RectF(left, top, right - left, bottom - top));
        _scopes++;
    }

    // Far enough past each open side that neither the shadow's edge there nor its blur reaches back into the piece.
    private static RectF ExtendOpen(in RectF r, int open, ShadowSpec s)
    {
        if (open == 0)
        {
            return r;
        }

        float by = C(Math.Abs(s.OffsetX) + Math.Abs(s.OffsetY) + (2 * Math.Max(0, s.Blur)) + Math.Abs(s.Spread) + 1);
        float left = r.X - ((open & 1) != 0 ? by : 0), top = r.Y - ((open & 4) != 0 ? by : 0);
        float right = r.Right + ((open & 2) != 0 ? by : 0), bottom = r.Bottom + ((open & 8) != 0 ? by : 0);
        return new RectF(left, top, right - left, bottom - top);
    }

    // ------------------------------------------------------------------ backgrounds

    // geometry: the fragment the boxes come from. For the canvas, the layers of `v` are positioned against the root element's boxes
    // and painted over `canvasRect` (Backgrounds 3 §2.11.2).
    private void PaintBackground(int f, in ComputedValues v, in BoxGeometry g, PaintColor cur, bool canvas, in RectF canvasRect)
    {
        BackgroundSpec bg = v.Background;
        int layers = Math.Min(bg.LayerCount, MaxLayers);
        // Compositing 1 §5: background-blend-mode blends each layer with the layers below it and the color, never with what is behind the
        // element, so the whole background is one isolated group when any layer blends.
        bool blends = bg.HasImages && AnyBlend(v.BackgroundBlendModes) && _scopes < MaxScopes - 2;
        if (blends)
        {
            _list.PushGroup(Id2(f, 28, 0), 1f);
            _scopes++;
        }

        if (!canvas && v.BackgroundColor.A > 0f)
        {
            // The color is clipped like the bottom (last) layer (Backgrounds 3 §3.10).
            BackgroundBoxKind colorClip = bg.Clips[(bg.LayerCount - 1) % bg.Clips.Length];
            // CSS Backgrounds 3 section 3.5: a local background is fixed to the scrollable area, which ends at the padding edge.
            if (colorClip == BackgroundBoxKind.BorderBox && (_flags[f] & FlagClips) != 0
                && bg.Attachments[(bg.LayerCount - 1) % bg.Attachments.Length] == BackgroundAttachmentKind.Local)
            {
                colorClip = BackgroundBoxKind.PaddingBox;
            }

            ClipBoxOf(colorClip, f, in v, in g, out RectF cr, out CornerRadii crad);
            if (v.BackgroundColor.A >= 1f)
            {
                // Only an opaque fill needs it: a translucent one under an opaque border shows nothing of the difference.
                AvoidBleed(colorClip, f, in v, in g, ref cr, in crad);
            }
            // The content box of a local background is that of the scrollable area: it runs on with the content, up to the padding edge.
            bool localColor = colorClip == BackgroundBoxKind.ContentBox && (_flags[f] & FlagScrollable) != 0 && _scopes + 8 < MaxScopes
                && bg.Attachments[(bg.LayerCount - 1) % bg.Attachments.Length] == BackgroundAttachmentKind.Local;
            if (localColor)
            {
                ScrollRange range = ScrollRange.Of(_tree, f, in v);
                localColor = range.CanScroll;
                if (localColor)
                {
                    PushLocalClip(Id2(f, PartLocalClip, 0x4000), g.Padding, g.PaddingRadii);
                    PushScrollTransform(f, Id2(f, PartLocalClip, 0xC000), in v);
                    cr = Scrollable(in cr, in range);
                    crad = CornerRadii.Zero;
                }
            }

            PaintColor c = ToColor(v.BackgroundColor, cur);
            bool textMask = colorClip == BackgroundBoxKind.Text && _scopes + 4 < MaxScopes && PushTextMask(f, MaxLayers, in v, in g, false);
            bool ring = colorClip is BackgroundBoxKind.BorderArea or BackgroundBoxKind.BorderAreaText && _scopes + 4 < MaxScopes;
            bool ringMask = ring && g.Shape == 0 && v.BorderImage.Source.Kind == ImageSourceKind.None && HasStripedBorder(in v);
            if (ringMask)
            {
                _list.PushMask(Id2(f, PartTextMask, 0x5000));
                _list.PushMaskLayer(Id2(f, PartTextMask, 0x7000), MaskLayerMode.Alpha, MaskCompositeOp.Add);
                _scopes++;
                PaintBorderIntoMask(f, in v, in g);
                _list.PopMaskLayer();
            }
            else if (ring)
            {
                PushBorderRingClip(f, Id2(f, 4, 0x7fff), in g);
            }

            if (!cr.IsEmpty)
            {
                if (PaintTableLayerColor(f, in v, in crad, c, cr))
                {
                    // painted cell by cell
                }
                else if (g.Shape != 0 && colorClip != BackgroundBoxKind.MarginBox)
                {
                    double under = colorClip == BackgroundBoxKind.BorderBox ? ShapeBleedInset(f, in v, in g) : 0;
                    if (EdgeRoundRect(f, in g, FillEdgeOf(colorClip), under, out RectF frr, out CornerRadii fradii))
                    {
                        _list.FillRoundedRect(Id(f, 0), frr, fradii, c);
                    }
                    else
                    {
                        _shC.Clear();
                        EdgePath(f, in g, FillEdgeOf(colorClip), under, 0, 0, _shC);
                        _list.FillPath(Id(f, 0), _shC, c);
                    }
                }
                else if (crad.IsZero)
                {
                    _list.FillRect(Id(f, 0), cr, c);
                }
                else if (RadiiOverflow(in cr, in crad) && _scopes + 8 < MaxScopes)
                {
                    int corners = PushCornerClips(f, 0x4000, in cr, in crad);
                    _list.FillRect(Id(f, 0), cr, c);
                    PopCornerClips(corners);
                }
                else
                {
                    _list.FillRoundedRect(Id(f, 0), cr, crad, c);
                }
            }

            if (ringMask)
            {
                _list.PopMask();
                _scopes--;
            }
            else if (ring)
            {
                _list.PopClip();
                _scopes--;
            }

            if (textMask)
            {
                PopTextMask();
            }

            if (localColor)
            {
                _list.PopTransform();
                _list.PopClip();
                _scopes -= 2;
            }
        }

        if (!bg.HasImages)
        {
            return;
        }

        // A row, row group or column of a separated-borders table shows its images under its cells only, like its color; each image is
        // still positioned against the whole box, so a gradient runs on through the spacing (CSS2 §17.5.1, CSS Tables 3 §17).
        int cells = canvas ? -1 : CollectTableLayerCells(f, in v, in g.BorderRadii, in g.Border);
        for (int i = layers - 1; i >= 0; i--)
        {
            ImageSpec image = bg.Images[i];
            if (image.Kind != ImageSourceKind.None)
            {
                BlendMode mode = blends ? v.BackgroundBlendModes[i % v.BackgroundBlendModes.Length] : BlendMode.Normal;
                if (mode != BlendMode.Normal && _scopes < MaxScopes)
                {
                    _list.PushGroup(Id2(f, 29, i), 1f, mode);
                    _scopes++;
                    PaintLayerInCells(f, i, in v, in g, image, cur, canvas, in canvasRect, cells);
                    _list.PopGroup();
                    _scopes--;
                }
                else
                {
                    PaintLayerInCells(f, i, in v, in g, image, cur, canvas, in canvasRect, cells);
                }
            }
        }

        if (blends)
        {
            _list.PopGroup();
            _scopes--;
        }
    }

    // CSS2 §17.5.1: with separate borders the background of a column, column group, row or row group shows under its cells only; the spacing
    // between the cells shows the table's own background. Fills `_cellRects` with the cells of such a layer (a column's cut to its span)
    // and returns their count, or -1 when the box is not such a layer.
    private int CollectTableLayerCells(int f, in ComputedValues v, in CornerRadii radii, in RectF area)
    {
        FormattingContext ctx = _boxes.Make(_tree.BoxOf(f)).Context;
        bool column = ctx is FormattingContext.TableColumn or FormattingContext.TableColumnGroup;
        if (!(column || ctx is FormattingContext.TableRow or FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup)
            || v.BorderCollapse != BorderCollapseKind.Separate || !radii.IsZero)
        {
            return -1;
        }

        int k = 0;
        _shapedCells = false;
        if (column)
        {
            // The cells that lie in the column's span, cut to it, in document order.
            int table = _tree.ParentOf(f);
            while (table >= 0 && _boxes.Make(_tree.BoxOf(table)).Context is FormattingContext.TableColumnGroup)
            {
                table = _tree.ParentOf(table);
            }

            if (table >= 0)
            {
                for (int g = _tree.FirstChildOf(table); g >= 0; g = _tree.NextSiblingOf(g))
                {
                    FormattingContext gc = _boxes.Make(_tree.BoxOf(g)).Context;
                    if (gc == FormattingContext.TableRow)
                    {
                        CollectCells(g, ref k, in area);
                    }
                    else if (gc is FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup)
                    {
                        for (int row = _tree.FirstChildOf(g); row >= 0; row = _tree.NextSiblingOf(row))
                        {
                            CollectCells(row, ref k, in area);
                        }
                    }
                }
            }
        }
        else if (ctx == FormattingContext.TableRow)
        {
            CollectCells(f, ref k, RectF.Empty);
        }
        else
        {
            for (int row = _tree.FirstChildOf(f); row >= 0; row = _tree.NextSiblingOf(row))
            {
                CollectCells(row, ref k, RectF.Empty);
            }
        }

        // Cells that touch leave the layer one rectangle, unless a cell's own shape cuts it.
        return _shapedCells || v.BorderSpacingH > 0 || v.BorderSpacingV > 0 ? k : -1;
    }

    private RectF[] _cellRects = new RectF[16];
    private int[] _cellFragments = new int[16];
    private bool _shapedCells;

    // CSS Borders 4: a row's or column's background in a cell with a border-shape or corner-shape is cut by the cell's own shape.
    private bool PushCellShape(int f, int k)
    {
        int cell = _cellFragments[k];
        ref readonly ComputedValues v = ref _boxes.Make(_tree.BoxOf(cell)).Values;
        if ((v.Ext.BorderShapeOuter is null && !v.Ext.HasCornerShape) || _scopes + 6 >= MaxScopes)
        {
            return false;
        }

        BoxGeometry g = GeometryOf(cell, in v);
        if (g.Shape == 0)
        {
            return false;
        }

        PushShapeClip(cell, in g, EdgeKind.Fill, Id2(f, PartShapeClip, 0x1000 + k));
        _scopes++;
        return true;
    }

    // A non-empty clip cuts each cell to it (a column's span); an empty one leaves the cell whole.
    private void CollectCells(int row, ref int k, in RectF clip)
    {
        for (int cell = _tree.FirstChildOf(row); cell >= 0; cell = _tree.NextSiblingOf(cell))
        {
            if (_boxes.Make(_tree.BoxOf(cell)).Context != FormattingContext.TableCell)
            {
                continue;
            }

            Rect b = _tree.BorderBoxOf(cell);
            RectF r = SnapRect(_absX[cell], _absY[cell], b.Width, b.Height);
            if (!clip.IsEmpty)
            {
                // CSS Tables 3 §6.2: a column's background goes to the cells that start in the column, over the whole cell, so a cell that
                // spans on past the column is coloured across all of it; a cell that starts in an earlier column is coloured there instead.
                if (_absX[cell] < clip.X - 0.5 || _absX[cell] >= clip.Right - 0.5)
                {
                    continue;
                }
            }

            if (!r.IsEmpty)
            {
                if (k == _cellRects.Length)
                {
                    Array.Resize(ref _cellRects, k * 2);
                    Array.Resize(ref _cellFragments, k * 2);
                }

                ref readonly ComputedValues cv = ref _boxes.Make(_tree.BoxOf(cell)).Values;
                _shapedCells |= cv.Ext.BorderShapeOuter is not null || cv.Ext.HasCornerShape;
                _cellFragments[k] = cell;
                _cellRects[k++] = r;
            }
        }
    }

    // Fills the layer color cell by cell; false when the box is not a table layer.
    private bool PaintTableLayerColor(int f, in ComputedValues v, in CornerRadii radii, PaintColor c, in RectF area)
    {
        int n = CollectTableLayerCells(f, in v, in radii, in area);
        for (int k = 0; k < n; k++)
        {
            bool shaped = PushCellShape(f, k);
            _list.FillRect(k == 0 ? Id(f, 0) : Id2(f, 44, k), _cellRects[k], c);
            if (shaped)
            {
                _list.PopClip();
                _scopes--;
            }
        }

        return n >= 0;
    }

    private static bool AnyBlend(BlendMode[] modes)
    {
        foreach (BlendMode m in modes)
        {
            if (m != BlendMode.Normal)
            {
                return true;
            }
        }

        return false;
    }

    // Masking 1 §6.5: no-clip lets a layer paint past every box. Only the canvas can show it, and a small tile repeated over a larger area
    // would pass the tile limit before it reached the box, so the area is the canvas around the box, at most 1024 px past it.
    private RectF MaskNoClipArea(in BoxGeometry g)
    {
        const float Reach = 1024f;
        RectF b = g.Border;
        var area = new RectF(b.X - Reach, b.Y - Reach, b.Width + (2 * Reach), b.Height + (2 * Reach));
        RectF seen = RectF.Intersect(area, RectF.Union(_canvasRect, b));
        return seen.IsEmpty ? area : seen;
    }

    private void ClipBoxOf(BackgroundBoxKind k, int f, in ComputedValues v, in BoxGeometry g, out RectF rect, out CornerRadii radii)
    {
        if (k == BackgroundBoxKind.MarginBox)
        {
            rect = ReferenceBox(GeometryBox.MarginBox, f, in v, in g, out radii);
            return;
        }

        ClipBoxOf(k, in g, out rect, out radii);
    }

    // Opaque borders hide what lies under them, so a background clipped to the border box stops at their inner edge: otherwise the
    // antialiased pixels where two borders meet at a corner would blend with the background instead of with what is behind the box.
    private void AvoidBleed(BackgroundBoxKind k, int f, in ComputedValues v, in BoxGeometry g, ref RectF rect, in CornerRadii radii)
    {
        if (k == BackgroundBoxKind.BorderBox && radii.IsZero && g.Shape == 0 && OpaqueSolidBorders(f, in v, in g))
        {
            rect = g.Padding;
        }
    }

    // The same for a box with shaped corners: its background stops a pixel inside an opaque border (half of a thinner one), so that
    // the two anti-aliased outer edges do not add up to a fringe of the background's color around the border.
    private double ShapeBleedInset(int f, in ComputedValues v, in BoxGeometry g) => g.Shape == 1 && OpaqueSolidBorders(f, in v, in g)
        ? Math.Min(1, Math.Min(Math.Min(v.BorderTopWidth, v.BorderRightWidth), Math.Min(v.BorderBottomWidth, v.BorderLeftWidth)) / 2)
        : 0;

    private bool OpaqueSolidBorders(int f, in ComputedValues v, in BoxGeometry g)
    {
        if (v.BorderTopWidth <= 0 || v.BorderRightWidth <= 0 || v.BorderBottomWidth <= 0 || v.BorderLeftWidth <= 0
            || v.BorderImage.Source.Kind != ImageSourceKind.None || v.Mask.HasImages || _tree.TryGetTableBorders(f, out _))
        {
            return false;
        }

        return OpaqueSolid(v.BorderTopStyle, v.BorderTopColor) && OpaqueSolid(v.BorderRightStyle, v.BorderRightColor)
            && OpaqueSolid(v.BorderBottomStyle, v.BorderBottomColor) && OpaqueSolid(v.BorderLeftStyle, v.BorderLeftColor);

        static bool OpaqueSolid(BorderStyleKind s, ColorValue c) =>
            s is BorderStyleKind.Solid or BorderStyleKind.Inset or BorderStyleKind.Outset && (c.IsCurrentColor || c.A >= 1f);
    }

    private static void ClipBoxOf(BackgroundBoxKind k, in BoxGeometry g, out RectF rect, out CornerRadii radii)
    {
        switch (k)
        {
            case BackgroundBoxKind.PaddingBox:
                rect = g.Padding;
                radii = g.PaddingRadii;
                break;
            case BackgroundBoxKind.ContentBox:
                rect = g.Content;
                radii = g.ContentRadii;
                break;
            default:
                rect = g.Border;
                radii = g.BorderRadii;
                break;
        }
    }

    // CSS Break 3 section 5.4 (box-decoration-break: slice): the fragments of a box are laid end to end along the block axis as if there
    // had been no break, and background layers are positioned in that whole area, so each fragment shows its own part of it.
    private const FragmentTraits SlicedTraits =
        FragmentTraits.BlockContinuesBefore | FragmentTraits.BlockContinuesAfter | FragmentTraits.ContinuesBefore | FragmentTraits.ContinuesAfter;

    // CSS Break 3 section 5.4 with Masking 1 section 5: under box-decoration-break: slice a clip is that of the box as if it were whole,
    // so a fragment takes its part of it: a length in a shape is measured from the box's edges, not from each fragment's.
    private RectF WholeBoxOf(int f, in ComputedValues v, BackgroundBoxKind kind, RectF piece) =>
        ((FragmentTraits)_tree.TraitsOf(f) & (FragmentTraits.BlockContinuesBefore | FragmentTraits.BlockContinuesAfter)) != 0
        && v.BoxDecorationBreak != BoxDecorationBreakKind.Clone
            ? SlicedOrigin(f, in v, kind, piece)
            : piece;

    private RectF SlicedOrigin(int f, in ComputedValues v, BackgroundBoxKind kind, RectF origin)
    {
        int box = _tree.BoxOf(f);
        int first = box < 0 ? -1 : _tree.FirstFragmentOfBox(box);
        if (first < 0)
        {
            return origin;
        }

        // What one piece shows depends on the sizes of the others, which a patch of the list would not see change.
        if (first != f || _tree.NextOfBoxOf(first) >= 0)
        {
            _noPatch = true;
        }

        // Pieces cut by a column or page break follow each other along the block axis; the pieces of an inline box broken across lines
        // along the inline axis. `vertical` says that they follow each other from left to right or right to left.
        bool lines = ((FragmentTraits)_tree.TraitsOf(f) & (FragmentTraits.BlockContinuesBefore | FragmentTraits.BlockContinuesAfter)) == 0;
        bool upright = v.OwnFrame != FlowFrame.HorizontalTb;
        bool vertical = upright != lines;
        bool reverse = lines
            ? (v.Direction == DirectionKind.Rtl) != (v.OwnFrame == FlowFrame.SidewaysLr)
            : v.OwnFrame == FlowFrame.VerticalRl;
        double before = 0, total = 0;
        bool seen = false;
        int guard = 0;
        for (int j = first; j >= 0 && guard++ < 4096; j = _tree.NextOfBoxOf(j))
        {
            if (_tree.BoxOf(j) != box)
            {
                break;
            }

            RectF r;
            if (j == f)
            {
                r = origin;
                seen = true;
            }
            else
            {
                BoxGeometry gj = GeometryOf(j, in v);
                if (v.Display.Inside == InnerDisplay.Table)
                {
                    gj = WithoutCaptions(j, in gj);
                }

                ClipBoxOf(kind, in gj, out r, out _);
            }

            double ext = vertical ? r.Width : r.Height;
            if (!seen)
            {
                before += ext;
            }

            total += ext;
        }

        if (!seen || total <= 0)
        {
            return origin;
        }

        if (!vertical)
        {
            return lines && reverse
                ? new RectF(origin.X, origin.Bottom + C(before) - C(total), origin.Width, C(total))
                : new RectF(origin.X, origin.Y - C(before), origin.Width, C(total));
        }

        return reverse
            ? new RectF(origin.Right + C(before) - C(total), origin.Y, C(total), origin.Height)
            : new RectF(origin.X - C(before), origin.Y, C(total), origin.Height);
    }

    private RectF _cellClip = RectF.Empty;

    // Paints one layer once, or once per cell of a table layer (cells: the count from CollectTableLayerCells, -1 for an ordinary box).
    private void PaintLayerInCells(int f, int i, in ComputedValues v, in BoxGeometry g, ImageSpec image, PaintColor cur, bool canvas, in RectF canvasRect, int cells)
    {
        if (cells < 0)
        {
            PaintLayer(f, i, in v, in g, image, cur, canvas, in canvasRect);
            return;
        }

        for (int k = 0; k < cells; k++)
        {
            _cellClip = _cellRects[k];
            bool shaped = PushCellShape(f, k);
            PaintLayer(f, i, in v, in g, image, cur, canvas, in canvasRect);
            if (shaped)
            {
                _list.PopClip();
                _scopes--;
            }
        }

        _cellClip = RectF.Empty;
    }

    // Backgrounds 4 §3.7: an even-odd clip of the border edge and the padding edge leaves the ring the borders occupy.
    private void PushBorderRingClip(int f, ItemId id, in BoxGeometry g)
    {
        if (g.Shape != 0)
        {
            PushShapedRingClip(f, id, in g);
            return;
        }

        _scratchPath.Clear();
        OffsetMotion.AddRoundRect(_scratchPath, g.Border.X, g.Border.Y, g.Border.Right, g.Border.Bottom, in g.BorderRadii);
        if (!g.Padding.IsEmpty)
        {
            OffsetMotion.AddRoundRect(_scratchPath, g.Padding.X, g.Padding.Y, g.Padding.Right, g.Padding.Bottom, in g.PaddingRadii);
        }

        _list.PushClipPath(id, _scratchPath, FillRule.EvenOdd);
        _scopes++;
    }

    private void PaintLayer(int f, int i, in ComputedValues v, in BoxGeometry g, ImageSpec image, PaintColor cur, bool canvas, in RectF canvasRect)
    {
        BackgroundSpec bg = v.Background;
        BackgroundBoxKind clipKind = bg.Clips[i % bg.Clips.Length];
        BackgroundBoxKind originKind = bg.Origins[i % bg.Origins.Length];
        BackgroundAttachmentKind attach = bg.Attachments[i % bg.Attachments.Length];
        (BackgroundRepeatKind rx, BackgroundRepeatKind ry) = bg.Repeats[i % bg.Repeats.Length];
        PositionSpec pos = new(bg.PositionsX[i % bg.PositionsX.Length], bg.PositionsY[i % bg.PositionsY.Length]);
        BackgroundSizeSpec size = bg.Sizes[i % bg.Sizes.Length];
        // Backgrounds 4 §3.7 `border-area`: the layer shows where the border is, the border box without the padding box. The painting area
        // is the border box, and an even-odd clip of both edges cuts the padding box out. On the canvas the root has no border to clip to.
        bool ringClip = clipKind is BackgroundBoxKind.BorderArea or BackgroundBoxKind.BorderAreaText && !canvas;
        bool borderText = clipKind == BackgroundBoxKind.BorderAreaText && !canvas;
        if (ringClip)
        {
            clipKind = BackgroundBoxKind.BorderBox;
        }

        // Backgrounds 4 §3.8 `text`: the layer shows only where the element's text (and its descendants' text) is drawn; the area is the border box.
        bool textClip = (clipKind == BackgroundBoxKind.Text && !canvas) || borderText;
        if (textClip)
        {
            clipKind = BackgroundBoxKind.BorderBox;
        }

        RectF clipRect;
        CornerRadii clipRadii;
        if (canvas)
        {
            clipRect = canvasRect;
            clipRadii = CornerRadii.Zero;
        }
        else if (clipKind == BackgroundBoxKind.NoClip)
        {
            // Masking 1 §6.5: no-clip lets the layer paint beyond every box; the masked content bounds what is seen of it.
            clipRect = MaskNoClipArea(in g);
            clipRadii = CornerRadii.Zero;
        }
        else
        {
            // CSS Backgrounds 3 section 3.5: a local background is fixed to the scrollable area, which ends at the padding edge.
            if (clipKind == BackgroundBoxKind.BorderBox && attach == BackgroundAttachmentKind.Local && (_flags[f] & FlagClips) != 0)
            {
                clipKind = BackgroundBoxKind.PaddingBox;
            }

            ClipBoxOf(clipKind, f, in v, in g, out clipRect, out clipRadii);
            AvoidBleed(clipKind, f, in v, in g, ref clipRect, in clipRadii);
        }

        if (!_cellClip.IsEmpty)
        {
            clipRect = RectF.Intersect(clipRect, _cellClip);
        }

        if (clipRect.IsEmpty)
        {
            return;
        }

        ClipBoxOf(originKind == BackgroundBoxKind.Text ? BackgroundBoxKind.PaddingBox : originKind, f, in v, in g, out RectF origin, out _);
        // CSS Transforms 1 §3: under a transform of its own or an ancestor's, a fixed background behaves as scroll.
        bool fixedToViewport = attach == BackgroundAttachmentKind.Fixed && _vw > 0 && _vh > 0 && (canvas || !IsTransformed(f));
        if (fixedToViewport)
        {
            origin = new RectF(0, 0, C(_vw), C(_vh));
        }
        else if (!canvas && attach != BackgroundAttachmentKind.Fixed && ((FragmentTraits)_tree.TraitsOf(f) & SlicedTraits) != 0
            && v.BoxDecorationBreak != BoxDecorationBreakKind.Clone)
        {
            origin = SlicedOrigin(f, in v, originKind == BackgroundBoxKind.Text ? BackgroundBoxKind.PaddingBox : originKind, origin);
        }

        // CSS Backgrounds 3 section 3.9: a positioning area with no width or height is still a size to scale against (cover scales by the other
        // axis), and the layer is clipped to the painting area as usual.
        if (!(origin.Width >= 0) || !(origin.Height >= 0))
        {
            return;
        }

        // Backgrounds 3 §3.10 `local`: the layer is positioned against the scrollable area and moves with the content, and the box's own
        // clip bounds what shows of it. The outer clip stays put; the layer is drawn inside the scroll transform.
        bool local = false;
        RectF outerClip = clipRect;
        CornerRadii outerRadii = clipRadii;
        if (attach == BackgroundAttachmentKind.Local && !canvas && (_flags[f] & FlagClips) != 0)
        {
            ScrollRange sr = ScrollRange.Of(_tree, f, in v);
            if (sr.CanScroll)
            {
                local = true;
                // What shows ends at the padding edge; the painting area itself scrolls with the content.
                outerClip = g.Padding;
                outerRadii = g.PaddingRadii;
                origin = Scrollable(in origin, in sr);
                clipRect = RectF.Union(Scrollable(in clipRect, in sr), origin);
                clipRadii = CornerRadii.Zero;
            }
        }

        // The image and its natural size; for a filter() image the filtered one (Filter Effects 1 §6).
        FilterSpec? imageFilter = image.Kind == ImageSourceKind.Filter ? image.FilterOps : null;
        if (imageFilter is not null)
        {
            image = image.FilterInner!;
        }

        ImageInfo info = default;
        bool natural = false;
        if (image.Kind == ImageSourceKind.Url)
        {
            if (!TryImage(image.Url!, out info, v.ImageOrientationNone, v.Zoom))
            {
                return;
            }

            natural = info.Width > 0 || info.Height > 0;
            if (natural && _images is not null && _images.TryGetImageRatio(image.Url!, out double onlyRatio) && onlyRatio > 0)
            {
                // CSS Images 3 §5.3: an image with a ratio and no size is sized as if it had the largest size of that ratio that fits the
                // positioning area, so the stand-in size the host reported for the ratio is replaced by that.
                double fit = Math.Min(origin.Width / onlyRatio, origin.Height);
                info = info with { Width = fit * onlyRatio * image.Resolution, Height = fit * image.Resolution };
            }
        }

        double naturalW = info.Width / image.Resolution, naturalH = info.Height / image.Resolution;
        if (image.Kind == ImageSourceKind.CrossFade)
        {
            // CSS Images 4 section 2.6.1: the natural size of a cross-fade is the weighted average of its images' sizes.
            natural = CrossFadeNaturalSize(image, _images, v.ImageOrientationNone, out naturalW, out naturalH);
        }

        ComputeTileSize(in size, natural, naturalW, naturalH, origin.Width, origin.Height, rx, ry, out double tw, out double th);
        if (!(tw > 0) || !(th > 0))
        {
            return;
        }

        // A paint() image has no natural size, so the tile is its concrete object size, and the bitmap is made for it.
        if (image.Kind == ImageSourceKind.Paint && !TryPaintImage(f, image, tw, th, in v, out info))
        {
            return;
        }

        // Positions: space spreads whole tiles over the area (Backgrounds 3 §3.4); other axes position by background-position.
        double gapX = 0, gapY = 0;
        double x0 = origin.X + pos.X.Resolve(origin.Width - tw);
        double y0 = origin.Y + pos.Y.Resolve(origin.Height - th);
        bool repX = rx != BackgroundRepeatKind.NoRepeat, repY = ry != BackgroundRepeatKind.NoRepeat;
        if (rx == BackgroundRepeatKind.Space)
        {
            int n = (int)Math.Floor((origin.Width / tw) + 1e-9);
            if (n >= 2)
            {
                gapX = (origin.Width - (n * tw)) / (n - 1);
                x0 = origin.X;
            }
            else
            {
                repX = false;
            }
        }

        if (ry == BackgroundRepeatKind.Space)
        {
            int n = (int)Math.Floor((origin.Height / th) + 1e-9);
            if (n >= 2)
            {
                gapY = (origin.Height - (n * th)) / (n - 1);
                y0 = origin.Y;
            }
            else
            {
                repY = false;
            }
        }

        // Which tiles reach the painting area. For a fixed layer the area is the viewport: the layer lives in a space that is
        // counter-scrolled, so only what the viewport shows is needed and scrolling just moves the whole layer.
        RectF area = fixedToViewport ? new RectF(0, 0, C(_vw), C(_vh)) : clipRect;
        AxisTiles(x0, tw, gapX, repX, area.X, area.Right, out double firstX, out int nx);
        AxisTiles(y0, th, gapY, repY, area.Y, area.Bottom, out double firstY, out int ny);
        if (nx <= 0 || ny <= 0)
        {
            return;
        }

        bool pushedClip = false;
        bool shapedClip = g.Shape != 0 && !canvas && clipKind is BackgroundBoxKind.BorderBox or BackgroundBoxKind.PaddingBox or BackgroundBoxKind.ContentBox;
        bool roundedClip = (!clipRadii.IsZero || shapedClip) && !canvas;
        if (_scopes + 5 >= MaxScopes)
        {
            return;
        }

        // Dashes, dots and the gap of a double border are part of what the border area is, so those borders clip through a mask of the
        // border as drawn; a solid or ridged border is the plain ring.
        bool borderMask = ringClip && !textClip && g.Shape == 0 && v.BorderImage.Source.Kind == ImageSourceKind.None && HasStripedBorder(in v);
        bool pushedTextMask = textClip && _scopes + 4 < MaxScopes && PushTextMask(f, i, in v, in g, borderText);
        bool pushedBorderMask = false;
        if (borderMask && _scopes + 4 < MaxScopes)
        {
            _list.PushMask(Id2(f, PartTextMask, 0x4000 | i));
            _list.PushMaskLayer(Id2(f, PartTextMask, 0x6000 | i), MaskLayerMode.Alpha, MaskCompositeOp.Add);
            _scopes++;
            PaintBorderIntoMask(f, in v, in g);
            _list.PopMaskLayer();
            pushedBorderMask = true;
        }
        bool pushedLocalClip = false, pushedLocalScroll = false;
        int cornerClips = 0;
        if (local)
        {
            PushLocalClip(Id2(f, PartLocalClip, i), outerClip, outerRadii);
            pushedLocalClip = true;
            if ((_flags[f] & FlagScrollable) != 0)
            {
                PushScrollTransform(f, Id2(f, PartLocalClip, 0x8000 | i), in v);
                pushedLocalScroll = true;
            }
        }

        if (ringClip && !textClip && !pushedBorderMask)
        {
            PushBorderRingClip(f, Id2(f, 4, i), in g);
            pushedClip = true;
        }
        else if (roundedClip && !shapedClip && RadiiOverflow(in clipRect, in clipRadii) && _scopes + 8 < MaxScopes)
        {
            cornerClips = PushCornerClips(f, 0x5000 + (i << 2), in clipRect, in clipRadii);
        }
        else if (roundedClip)
        {
            if (shapedClip)
            {
                PushShapeClip(f, in g, FillEdgeOf(clipKind), Id2(f, 4, i), clipKind == BackgroundBoxKind.BorderBox ? ShapeBleedInset(f, in v, in g) : 0);
            }
            else
            {
                _list.PushClipRoundedRect(Id2(f, 4, i), clipRect, clipRadii);
            }

            _scopes++;
            pushedClip = true;
        }
        else if (fixedToViewport || imageFilter is not null || (nx == 1 && ny == 1 && image.Kind is ImageSourceKind.Url or ImageSourceKind.Paint or ImageSourceKind.CrossFade))
        {
            _list.PushClipRect(Id2(f, 4, i), clipRect);
            _scopes++;
            pushedClip = true;
        }

        // Inside a fixed box the scroll is already undone.
        bool pushedFixed = fixedToViewport && !(IsFixedBox(f) && !HasTransformedAncestor(f)) && !ScrollUndoneAround(f)
            && PushFixedTransform(Id2(f, 5, i));

        // The filter acts on the scaled, tiled image and what it spreads is cut by the painting area (the clip above).
        bool pushedFilter = false;
        if (imageFilter is not null && _scopes < MaxScopes - 1)
        {
            int fn = FillOps(in v, imageFilter, out _);
            if (fn > 0)
            {
                _list.PushFilter(Id2(f, PartFilter, 1 + i), _ops.AsSpan(0, fn));
                _scopes++;
                pushedFilter = true;
            }
        }

        ImageSampling sampling = SamplingOf(in v);
        if (image.Kind is ImageSourceKind.Url or ImageSourceKind.Paint)
        {
            var tile = new RectF(C(firstX), C(firstY), C(tw), C(th));
            if (nx == 1 && ny == 1)
            {
                _list.DrawImage(Id2(f, 1, i << 12), info.Handle, default, tile, sampling);
            }
            else
            {
                // One item for the whole repetition (display list 1.1); the area is limited to the rows or columns that repeat.
                RectF cover = RectF.Intersect(area, new RectF(C(repX ? area.X : firstX), C(repY ? area.Y : firstY), C(repX ? area.Width : tw), C(repY ? area.Height : th)));
                _list.DrawImageTiled(Id2(f, 1, i << 12), info.Handle, default, tile, cover, C(gapX), C(gapY), sampling);
            }
        }
        else if (image.Kind == ImageSourceKind.CrossFade)
        {
            int count = 0;
            for (int ty = 0; ty < ny; ty++)
            {
                for (int tx = 0; tx < nx; tx++)
                {
                    if (count >= MaxTiles)
                    {
                        Diagnostics.Add(DiagnosticKind.LimitExceeded, "too many background tiles; the rest are not painted");
                        goto done;
                    }

                    var cell = new RectF(C(firstX + (tx * (tw + gapX))), C(firstY + (ty * (th + gapY))), C(tw), C(th));
                    if (!RectF.Intersect(cell, area).IsEmpty)
                    {
                        PaintCrossFade(f, (i << 12) | count, image, in cell, cur, v.ImageOrientationNone, sampling);
                    }

                    count++;
                }
            }
        }
        else
        {
            GradientSpec gs = image.Gradient!;
            int count = 0;

            // More tiles than are drawn one by one, each under a device pixel, show as one flat colour, and most of them would
            // snap to nothing; so would the tiles of a later box once the paint has used up its tiles.
            bool fine = (long)nx * ny > MaxTiles && (tw * _dpr < 1 || th * _dpr < 1);
            if (fine || _tileFills >= DisplayListLimits.MaxTileFills || !_list.HasGradientRoom(gs.Stops.Length))
            {
                Diagnostics.Add(DiagnosticKind.LimitExceeded, "too many background tiles; a layer is filled with its average colour");
                RectF cover = RectF.Intersect(area, new RectF(C(repX ? area.X : firstX), C(repY ? area.Y : firstY), C(repX ? area.Width : tw), C(repY ? area.Height : th)));
                double covered = tw / (tw + gapX) * (th / (th + gapY));
                PaintColor average = AverageColor(gs, tw, cur);
                if (!cover.IsEmpty)
                {
                    _list.FillRect(Id2(f, 1, i << 12), cover, Painting.Paint.FromColor(average with { A = (float)(average.A * covered) }));
                }

                goto done;
            }

            for (int ty = 0; ty < ny; ty++)
            {
                for (int tx = 0; tx < nx; tx++)
                {
                    if (count >= MaxTiles)
                    {
                        Diagnostics.Add(DiagnosticKind.LimitExceeded, "too many background tiles; the rest are not painted");
                        goto done;
                    }

                    double px = firstX + (tx * (tw + gapX)), py = firstY + (ty * (th + gapY));
                    RectF cell = RectF.Intersect(SnapRect(px, py, tw, th), area); // tiles share snapped edges, so no seam shows between them
                    if (cell.IsEmpty)
                    {
                        continue;
                    }

                    Paint paint = MakeGradient(gs, px, py, tw, th, cur);
                    _list.FillRect(Id2(f, 1, (i << 12) | count), cell, paint);
                    count++;
                    _tileFills++;
                }
            }
        }

    done:
        if (pushedFilter)
        {
            _list.PopFilter();
            _scopes--;
        }

        if (pushedFixed)
        {
            _list.PopTransform();
            _scopes--;
        }

        if (pushedClip)
        {
            _list.PopClip();
            _scopes--;
        }

        PopCornerClips(cornerClips);

        if (pushedLocalScroll)
        {
            _list.PopTransform();
            _scopes--;
        }

        if (pushedLocalClip)
        {
            _list.PopClip();
            _scopes--;
        }

        if (pushedBorderMask)
        {
            _list.PopMask();
            _scopes--;
        }

        if (pushedTextMask)
        {
            PopTextMask();
        }
    }

    private void PopTextMask()
    {
        _list.PopMask();
        _scopes--;
    }

    private bool _maskText;
    private int[] _textWalk = new int[64];

    // The mask of a `background-clip: text` layer: the glyph runs of every text fragment inside the box, drawn opaque in one mask layer.
    // The walk uses its own stack, so a deep tree cannot overflow the call stack.

    private static bool HasStripedBorder(in ComputedValues v) =>
        v.BorderTopStyle is BorderStyleKind.DoubleLine or BorderStyleKind.Dashed or BorderStyleKind.Dotted
        || v.BorderRightStyle is BorderStyleKind.DoubleLine or BorderStyleKind.Dashed or BorderStyleKind.Dotted
        || v.BorderBottomStyle is BorderStyleKind.DoubleLine or BorderStyleKind.Dashed or BorderStyleKind.Dotted
        || v.BorderLeftStyle is BorderStyleKind.DoubleLine or BorderStyleKind.Dashed or BorderStyleKind.Dotted;

    // The border as drawn, in opaque black: the alpha of a mask layer is the shape of the border area.
    private void PaintBorderIntoMask(int f, in ComputedValues v, in BoxGeometry g)
    {
        Insets border = _tree.BorderOf(f);
        PaintColor black = PaintColor.Black;
        _list.DrawBorder(
            Id2(f, 1, 0x7fff),
            g.Border,
            g.BorderRadii,
            new BorderSide(SnapWidth(SideWidth(border.Top, v.BorderTopStyle)), MapStyle(v.BorderTopStyle), black),
            new BorderSide(SnapWidth(SideWidth(border.Right, v.BorderRightStyle)), MapStyle(v.BorderRightStyle), black),
            new BorderSide(SnapWidth(SideWidth(border.Bottom, v.BorderBottomStyle)), MapStyle(v.BorderBottomStyle), black),
            new BorderSide(SnapWidth(SideWidth(border.Left, v.BorderLeftStyle)), MapStyle(v.BorderLeftStyle), black));
    }

    private bool PushTextMask(int f, int layer, in ComputedValues v, in BoxGeometry ringOf, bool ring)
    {
        _list.PushMask(Id2(f, PartTextMask, layer));
        _list.PushMaskLayer(Id2(f, PartTextMask, 0x8000 | layer), MaskLayerMode.Alpha, MaskCompositeOp.Add);
        _scopes++;
        if (ring)
        {
            PaintBorderIntoMask(f, in v, in ringOf);
        }

        _maskText = true;
        _maskLayer = layer;
        // The ellipsis of a line is drawn once; drawing it into the mask must not use that up.
        (int ellipsisLine, bool ellipsisDrawn) = (_elLine, _elDrawn);
        _elDrawn = false;
        int sp = 0;
        int node = _tree.FirstChildOf(f);
        while (true)
        {
            if (node < 0)
            {
                if (sp == 0)
                {
                    break;
                }

                node = _tree.NextSiblingOf(_textWalk[--sp]);
                continue;
            }

            if ((_flags[node] & FlagIsText) != 0)
            {
                PaintTextCore(node);
            }

            int child = _tree.FirstChildOf(node);
            if (child >= 0)
            {
                if (sp == _textWalk.Length)
                {
                    Array.Resize(ref _textWalk, sp * 2);
                }

                _textWalk[sp++] = node;
                node = child;
            }
            else
            {
                node = _tree.NextSiblingOf(node);
            }
        }

        _maskText = false;
        _elDrawn = ellipsisDrawn;
        if (_elLine != ellipsisLine)
        {
            _elLine = -1;
        }

        _list.PopMaskLayer();
        return true;
    }

    private int _maskLayer;
    private const int PartTextMask = 37;

    private sealed class ClipPathSink : OneFont.IOutlineSink
    {
        public List<byte> Verbs { get; } = [];

        public List<float> Coords { get; } = [];

        public void MoveTo(float x, float y) => Add(PathVerb.Move, x, y);

        public void LineTo(float x, float y) => Add(PathVerb.Line, x, y);

        public void QuadTo(float cx, float cy, float x, float y)
        {
            Verbs.Add((byte)PathVerb.Quad);
            Coords.AddRange([cx, cy, x, y]);
        }

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
        {
            Verbs.Add((byte)PathVerb.Cubic);
            Coords.AddRange([c1x, c1y, c2x, c2y, x, y]);
        }

        public void Close() => Verbs.Add((byte)PathVerb.Close);

        private void Add(PathVerb verb, float x, float y)
        {
            Verbs.Add((byte)verb);
            Coords.Add(x);
            Coords.Add(y);
        }
    }

    private const int PartLocalClip = 36;

    private static ImageSampling SamplingOf(in ComputedValues v) =>
        v.ImageRendering is ImageRenderingKind.Pixelated or ImageRenderingKind.CrispEdges ? ImageSampling.Pixelated : ImageSampling.Smooth;

    // The picture of an image whose box was made as broken. The front end has reported it missing, and its box is painted again when it
    // arrives, so this neither reports nor records it: a page with images still to come can then be patched.
    private bool TryBrokenImage(string address, out ImageInfo info, bool storedOrientation, double zoom)
    {
        info = default;
        if (_images is null || !_images.TryGetImage(address, storedOrientation, out info))
        {
            return false;
        }

        info = Zoomed(in info, zoom);
        return true;
    }

    private static ImageInfo Zoomed(in ImageInfo info, double zoom) =>
        zoom == 1 ? info : info with { Width = info.Width * zoom, Height = info.Height * zoom };

    // CSS Viewport 1 §4: the natural size of an image is multiplied by the used zoom of the element that draws it.
    private bool TryImage(string address, out ImageInfo info, bool storedOrientation = false, double zoom = 1)
    {
        info = default;
        bool supplied = _images is not null && _images.TryGetImage(address, storedOrientation, out info);
        NoteAsked(address, storedOrientation, supplied ? info : default);
        if (supplied)
        {
            info = Zoomed(in info, zoom);
            return true;
        }

        Diagnostics.Add(DiagnosticKind.MissingResource, "an image was not supplied by the host");
        return false;
    }

    // A fixed background moves with the viewport: inside the viewport scroll transform it is counter-translated by the scroll offset,
    // an item the scroll patch updates in place (Backgrounds 3 §3.8).
    private bool PushFixedTransform(ItemId id)
    {
        if (_scroll is null || !_vpRange.CanScroll || _scopes >= MaxScopes)
        {
            return false;
        }

        int k = AddEntry(PatchFixedKind, -1, id.Value);
        _patch[k].Range = _vpRange;
        ComputeEntry(k, out float tx, out float ty);
        _patch[k].LastX = tx;
        _patch[k].LastY = ty;
        _list.PushTransform(id, System.Numerics.Matrix3x2.CreateTranslation(tx, ty));
        _scopes++;
        return true;
    }

    // Images 3 §5.3 default sizing with a specified size (Backgrounds 3 §3.9), then `round` (§3.4).
    internal static void ComputeTileSize(in BackgroundSizeSpec s, bool natural, double nw, double nh, double aw, double ah, BackgroundRepeatKind rx, BackgroundRepeatKind ry, out double w, out double h)
    {
        // CSS Images 3 §5.3 (default sizing algorithm): an image can have a width, a height, both (and so a ratio) or neither. A missing
        // dimension that no ratio supplies is the positioning area's (the default object size).
        bool hasW = natural && nw > 0, hasH = natural && nh > 0, hasRatio = hasW && hasH;
        double ratio = hasRatio ? nw / nh : 0;
        bool autoW = s.Kind == BackgroundSizeKind.Explicit && s.Width.IsAuto;
        bool autoH = s.Kind == BackgroundSizeKind.Explicit && s.Height.IsAuto;
        switch (s.Kind)
        {
            case BackgroundSizeKind.Cover:
            case BackgroundSizeKind.Contain:
                if (!hasRatio)
                {
                    w = aw;
                    h = ah;
                }
                else
                {
                    double sx = aw / nw, sy = ah / nh;
                    double k = s.Kind == BackgroundSizeKind.Cover ? Math.Max(sx, sy) : Math.Min(sx, sy);
                    w = nw * k;
                    h = nh * k;
                }

                break;
            default:
                w = autoW ? double.NaN : s.Width.ResolveOr(aw, 0);
                h = autoH ? double.NaN : s.Height.ResolveOr(ah, 0);
                if (autoW && autoH)
                {
                    w = hasW ? nw : aw;
                    h = hasH ? nh : ah;
                }
                else if (autoW)
                {
                    w = hasRatio ? h * ratio : hasW ? nw : aw;
                }
                else if (autoH)
                {
                    h = hasRatio ? w / ratio : hasH ? nh : ah;
                }

                break;
        }

        bool roundX = rx == BackgroundRepeatKind.Round, roundY = ry == BackgroundRepeatKind.Round;
        if (roundX && w > 0)
        {
            double nwr = aw / Math.Max(1, Math.Round(aw / w));
            if (!roundY && autoH && s.Kind == BackgroundSizeKind.Explicit)
            {
                h = h * nwr / w;
            }

            w = nwr;
        }

        if (roundY && h > 0)
        {
            double nhr = ah / Math.Max(1, Math.Round(ah / h));
            if (!roundX && autoW && s.Kind == BackgroundSizeKind.Explicit)
            {
                w = w * nhr / h;
            }

            h = nhr;
        }

        if (double.IsNaN(w) || double.IsNaN(h))
        {
            w = h = 0;
        }
    }

    // The first tile index range along one axis that overlaps [lo, hi): tiles start at `start` and repeat every size + gap.
    private static void AxisTiles(double start, double size, double gap, bool repeat, double lo, double hi, out double first, out int count)
    {
        first = start;
        count = 1;
        if (!repeat)
        {
            return;
        }

        double period = size + gap;
        if (!(period > 0))
        {
            return;
        }

        double k0 = Math.Floor((lo - start) / period);
        first = start + (k0 * period);
        double n = Math.Ceiling((hi - first) / period);
        count = n < 1 ? 0 : (n > MaxTiles ? MaxTiles : (int)n);
    }

    // ------------------------------------------------------------------ gradients

    // The mean of the stop colours over the gradient line, premultiplied (CSS Images 3 §3.4.2 interpolates premultiplied). A repeating
    // gradient is the mean of one period; otherwise the end colours reach to both ends.
    private PaintColor AverageColor(GradientSpec g, double lineLen, PaintColor cur)
    {
        int n = BuildStops(g, g.Kind == GradientKind.Conic ? 1 : lineLen, g.Kind == GradientKind.Conic, cur);
        if (n == 0)
        {
            return PaintColor.Transparent;
        }

        double r = 0, gr = 0, b = 0, a = 0, total = 0;
        void Add(PaintColor c, double weight)
        {
            r += c.R * c.A * weight;
            gr += c.G * c.A * weight;
            b += c.B * c.A * weight;
            a += c.A * weight;
            total += weight;
        }

        if (!g.Repeating)
        {
            Add(_stopBuf[0].Color, Math.Clamp(_stopBuf[0].Offset, 0, 1));
            Add(_stopBuf[n - 1].Color, Math.Clamp(1 - _stopBuf[n - 1].Offset, 0, 1));
        }

        for (int i = 1; i < n; i++)
        {
            double lo = _stopBuf[i - 1].Offset, hi = _stopBuf[i].Offset;
            if (!g.Repeating)
            {
                lo = Math.Clamp(lo, 0, 1);
                hi = Math.Clamp(hi, 0, 1);
            }

            double half = Math.Max(0, hi - lo) / 2;
            Add(_stopBuf[i - 1].Color, half);
            Add(_stopBuf[i].Color, half);
        }

        if (!(total > 0))
        {
            Add(_stopBuf[n - 1].Color, 1);
        }

        return a > 0 ? new PaintColor((float)(r / a), (float)(gr / a), (float)(b / a), (float)(a / total)) : PaintColor.Transparent;
    }

    private Paint MakeGradient(GradientSpec g, double bx, double by, double bw, double bh, PaintColor cur)
    {
        switch (g.Kind)
        {
            case GradientKind.Linear:
            {
                double dx, dy;
                if (g.CornerKeyword)
                {
                    // Images 3 §3.1.1: the 50% line passes through the two corners that are not the target.
                    double vx = bw * g.CornerX, vy = -bh * g.CornerY;
                    double nx = vy, ny = -vx;
                    if ((nx * g.CornerX * bw) + (ny * g.CornerY * bh) < 0)
                    {
                        nx = -nx;
                        ny = -ny;
                    }

                    double len = Math.Sqrt((nx * nx) + (ny * ny));
                    dx = len > 0 ? nx / len : 0;
                    dy = len > 0 ? ny / len : 1;
                }
                else
                {
                    dx = Math.Sin(g.Angle);
                    dy = -Math.Cos(g.Angle);
                }

                double lineLen = Math.Abs(bw * dx) + Math.Abs(bh * dy);
                double cx = bx + (bw / 2), cy = by + (bh / 2);
                int n = BuildStops(g, lineLen, false, cur);
                return _list.LinearGradient(
                    C(cx - (dx * lineLen / 2)), C(cy - (dy * lineLen / 2)), C(cx + (dx * lineLen / 2)), C(cy + (dy * lineLen / 2)),
                    _stopBuf.AsSpan(0, n), g.Repeating);
            }

            case GradientKind.Radial:
            {
                double cx = bx + g.CenterX.Resolve(bw), cy = by + g.CenterY.Resolve(bh);
                RadialRadii(g, cx - bx, cy - by, bw, bh, out double rx, out double ry);
                int n = BuildStops(g, rx, false, cur);
                return _list.RadialGradient(C(cx), C(cy), C(Math.Max(0, rx)), C(Math.Max(0, ry)), _stopBuf.AsSpan(0, n), g.Repeating);
            }

            default:
            {
                double cx = bx + g.CenterX.Resolve(bw), cy = by + g.CenterY.Resolve(bh);
                int n = BuildStops(g, 1, true, cur);
                return _list.ConicGradient(C(cx), C(cy), C(g.Angle), _stopBuf.AsSpan(0, n), g.Repeating);
            }
        }
    }

    // Images 3 §3.2.1: the ending shape's radii. (cx, cy) is the center relative to the box; the box is bw by bh.
    internal static void RadialRadii(GradientSpec g, double cx, double cy, double bw, double bh, out double rx, out double ry)
    {
        double left = Math.Abs(cx), right = Math.Abs(bw - cx), top = Math.Abs(cy), bottom = Math.Abs(bh - cy);
        double nearX = Math.Min(left, right), farX = Math.Max(left, right), nearY = Math.Min(top, bottom), farY = Math.Max(top, bottom);
        switch (g.Extent)
        {
            case RadialExtent.Explicit:
                rx = g.RadiusX.ResolveOr(bw, 0);
                ry = g.Circle ? rx : g.RadiusY.ResolveOr(bh, 0);
                return;
            case RadialExtent.ClosestSide:
                if (g.Circle)
                {
                    rx = ry = Math.Min(nearX, nearY);
                }
                else
                {
                    rx = nearX;
                    ry = nearY;
                }

                return;
            case RadialExtent.FarthestSide:
                if (g.Circle)
                {
                    rx = ry = Math.Max(farX, farY);
                }
                else
                {
                    rx = farX;
                    ry = farY;
                }

                return;
            case RadialExtent.ClosestCorner:
                if (g.Circle)
                {
                    rx = ry = Math.Sqrt((nearX * nearX) + (nearY * nearY));
                }
                else
                {
                    // The ellipse of the closest-side ratio, grown to pass through the closest corner.
                    double k = Math.Sqrt(2);
                    rx = nearX * k;
                    ry = nearY * k;
                }

                return;
            default:
                if (g.Circle)
                {
                    rx = ry = Math.Sqrt((farX * farX) + (farY * farY));
                }
                else
                {
                    double k = Math.Sqrt(2);
                    rx = farX * k;
                    ry = farY * k;
                }

                return;
        }
    }

    private void EnsureStops(int n)
    {
        if (_stopPos.Length >= n)
        {
            return;
        }

        int size = Math.Max(n, _stopPos.Length * 2);
        _stopPos = new double[size];
        _stopColor = new ColorValue[size];
    }

    // CSS Images 3 §3.4.3 color-stop fixup and §3.5.3 transition hints. Returns the number of stops written to _stopBuf, as fractions
    // of the gradient line (linear), of the ending shape's radius (radial) or of a turn (conic).
    private int BuildStops(GradientSpec g, double lineLen, bool conic, PaintColor cur)
    {
        GradientStopSpec[] src = g.Stops;
        int n = Math.Min(src.Length, DisplayListLimits.MaxStopsPerGradient / 2);
        EnsureStops(n + 1);
        int m = 0;
        // Pass 1: colors and positions as fractions; hints are kept as the position of the stop that follows them.
        double[] pos = _stopPos;
        for (int i = 0; i < n; i++)
        {
            GradientStopSpec s = src[i];
            double p = double.NaN;
            switch (s.Position.Kind)
            {
                case LengthKind.Px: p = lineLen > 0 ? s.Position.Value / lineLen : 0; break;
                case LengthKind.Percent: p = s.Position.Value / 100; break;
                case LengthKind.Number: p = s.Position.Value / (2 * Math.PI); break;
                case LengthKind.Calc: p = lineLen > 0 ? s.Position.Resolve(lineLen) / lineLen : 0; break;
            }

            if (s.IsHint)
            {
                continue;
            }

            pos[m] = p;
            _stopColor[m] = s.Color;
            m++;
        }

        // Hints: remember each one's position by its gap index.
        EnsureHints(m);
        for (int i = 0; i < m; i++)
        {
            _hintOf[i] = double.NaN;
        }

        int gap = -1;
        for (int i = 0; i < n; i++)
        {
            if (src[i].IsHint)
            {
                if (gap >= 0)
                {
                    double p = double.NaN;
                    Length l = src[i].Position;
                    switch (l.Kind)
                    {
                        case LengthKind.Px: p = lineLen > 0 ? l.Value / lineLen : 0; break;
                        case LengthKind.Percent: p = l.Value / 100; break;
                        case LengthKind.Number: p = l.Value / (2 * Math.PI); break;
                        case LengthKind.Calc: p = lineLen > 0 ? l.Resolve(lineLen) / lineLen : 0; break;
                    }

                    _hintOf[gap] = p;
                }
            }
            else
            {
                gap++;
            }
        }

        if (m == 0)
        {
            return 0;
        }

        if (double.IsNaN(pos[0]))
        {
            pos[0] = 0;
        }

        if (double.IsNaN(pos[m - 1]))
        {
            pos[m - 1] = 1;
        }

        double run = pos[0];
        for (int i = 1; i < m; i++)
        {
            if (!double.IsNaN(pos[i]))
            {
                if (pos[i] < run)
                {
                    pos[i] = run;
                }

                run = pos[i];
            }
        }

        for (int i = 1; i < m - 1; i++)
        {
            if (!double.IsNaN(pos[i]))
            {
                continue;
            }

            int j = i;
            while (double.IsNaN(pos[j + 1]))
            {
                j++;
            }

            double a = pos[i - 1], b = pos[j + 1];
            int span = j - i + 2;
            for (int k = i; k <= j; k++)
            {
                pos[k] = a + ((b - a) * (k - i + 1) / span);
            }

            i = j;
        }

        // Pass 2: write stops, expanding hints into intermediate stops (the midpoint color sits at the hint). A gradient that interpolates in
        // another color space gets intermediate stops in every gap, each mixed in that space (CSS Images 4 §3.5).
        byte space = g.InterpolationSpace;
        if (space == 0)
        {
            // CSS Images 4 §3.5: with no `in` clause the colors interpolate in Oklab; only a gradient whose stops are all legacy sRGB
            // colors (hex, named, rgb() and hsl() with commas, no `none`) keeps interpolating in premultiplied sRGB, as browsers do.
            for (int i = 0; i < m; i++)
            {
                if (_stopColor[i].SpaceCode != 0 || _stopColor[i].Missing != 0)
                {
                    space = (byte)RecursiveAI.OneHtml.Css.ColorSpace.Oklab + 1;
                    break;
                }
            }
        }
        else if (space == (byte)RecursiveAI.OneHtml.Css.ColorSpace.Srgb + 1)
        {
            // Plain sRGB mixing has no missing components to carry forward; a stop with `none` needs the general path (CSS Color 4 §12.2).
            bool missingComponent = false;
            for (int i = 0; i < m; i++)
            {
                missingComponent |= (_stopColor[i].Missing & 7) != 0 && (_stopColor[i].Missing & ColorValue.FromHslMask) == 0;
            }

            space = missingComponent ? space : (byte)0;
        }

        ColorValue curValue = new(cur.R, cur.G, cur.B, cur.A);
        int steps = space == 0 || m < 2 ? 0 : Math.Clamp((DisplayListLimits.MaxStopsPerGradient / m) - 2, 0, 256);
        int outN = 0;
        for (int i = 0; i < m; i++)
        {
            PaintColor c = ToColor(_stopColor[i], cur);
            // CSS Color 4 section 12.2: a missing component takes the other stop's in each gap, so a stop with one has a colour of its own
            // on either side.
            bool carries = space != 0 && ((i + 1 < m && ((_stopColor[i].Missing | _stopColor[i + 1].Missing) & 7) != 0)
                || (i + 1 == m && i > 0 && ((_stopColor[i - 1].Missing | _stopColor[i].Missing) & 7) != 0));
            if (carries)
            {
                int from = i + 1 < m ? i : i - 1;
                c = GradientInterpolation.Mix(_stopColor[from].Resolve(curValue), _stopColor[from + 1].Resolve(curValue), space, g.HueMethod, i - from);
            }

            Put(ref outN, (float)pos[i], c);
            if (i + 1 < m)
            {
                double a = pos[i], b = pos[i + 1];
                PaintColor c2 = ToColor(_stopColor[i + 1], cur);
                bool hinted = !double.IsNaN(_hintOf[i]);
                if (b <= a || (!hinted && steps == 0))
                {
                    continue;
                }

                double h = hinted ? Math.Clamp(_hintOf[i], a, b) : (a + b) / 2;
                double t = (h - a) / (b - a);
                if (hinted && t <= 0.0001)
                {
                    Put(ref outN, (float)a, c2);
                }
                else if (hinted && t >= 0.9999)
                {
                    Put(ref outN, (float)b, c);
                }
                else
                {
                    double exponent = hinted ? Math.Log(0.5) / Math.Log(t) : 1;
                    // In another color space the gap gets a stop at the centre of every pixel it covers along the line (a conic gradient, with
                    // no length here, gets evenly spaced ones), so each pixel of an axis-aligned gradient reads the exact interpolated color
                    // however the gap is split; sampling anywhere else leaves kinks of the hue curves (hsl yellow, cyan) off by a few levels.
                    double pa = a * lineLen, pb = b * lineLen;
                    bool atCentres = space != 0 && !conic && lineLen > 0 && pb - pa < steps;
                    int first = atCentres ? (int)Math.Ceiling(pa - 0.5 + 1e-9) : 1;
                    int last = atCentres ? (int)Math.Floor(pb - 0.5 - 1e-9) : space == 0 ? 12 : Math.Min(steps, 96);
                    for (int k = first; k <= last; k++)
                    {
                        double u = atCentres ? ((k + 0.5) - pa) / (pb - pa) : (double)k / (last + 1);
                        float w = (float)Math.Pow(u, exponent);
                        PaintColor mixed = space == 0
                            ? Mix(c, c2, w)
                            : GradientInterpolation.Mix(_stopColor[i].Resolve(curValue), _stopColor[i + 1].Resolve(curValue), space, g.HueMethod, w);
                        Put(ref outN, (float)(a + ((b - a) * u)), mixed);
                    }

                    if (carries)
                    {
                        Put(ref outN, (float)b, GradientInterpolation.Mix(_stopColor[i].Resolve(curValue), _stopColor[i + 1].Resolve(curValue), space, g.HueMethod, 1f));
                    }
                }
            }
        }

        return outN;
    }

    private double[] _hintOf = new double[32];

    private void EnsureHints(int m)
    {
        if (_hintOf.Length < m)
        {
            _hintOf = new double[Math.Max(m, _hintOf.Length * 2)];
        }
    }

    private void Put(ref int n, float offset, PaintColor color)
    {
        if (n == _stopBuf.Length)
        {
            if (n >= DisplayListLimits.MaxStopsPerGradient)
            {
                return;
            }

            Array.Resize(ref _stopBuf, Math.Min(_stopBuf.Length * 2, DisplayListLimits.MaxStopsPerGradient));
        }

        // Stop positions can come out infinite or NaN (calc(infinity * 1px)); the list only takes finite ones.
        _stopBuf[n++] = new GradientStop(float.IsNaN(offset) ? 0f : Math.Clamp(offset, -1e8f, 1e8f), color);
    }

    // Premultiplied interpolation, as the gradient itself does (Images 3 §3.5.2).
    private static PaintColor Mix(PaintColor a, PaintColor b, float t)
    {
        float aa = a.A * (1 - t), ba = b.A * t;
        float al = aa + ba;
        if (al <= 0f)
        {
            return PaintColor.Transparent;
        }

        return new PaintColor(((a.R * aa) + (b.R * ba)) / al, ((a.G * aa) + (b.G * ba)) / al, ((a.B * aa) + (b.B * ba)) / al, al);
    }

    // ------------------------------------------------------------------ outlines

    private void PaintOutlines(int owner, bool own)
    {
        for (int e = _outlineHead[owner]; e >= 0; e = _nextOutline[e])
        {
            if ((e == owner) != own)
            {
                continue;
            }

            // Where the outline's items stand, so a change that leaves the box where it is can write them again in place.
            int at = _list.Count;
            PaintOutline(e);
            _olStart[e] = at;
            _olCount[e] = _list.Count - at;
        }
    }

    private bool IsColumnBox(int f) => _boxes.Make(_tree.BoxOf(f)).Context is FormattingContext.TableColumn or FormattingContext.TableColumnGroup;

    private void PaintOutline(int f)
    {
        Box box = _boxes.Make(_tree.BoxOf(f));
        ref readonly ComputedValues v = ref box.Values;
        if (box.Context is FormattingContext.TableColumn or FormattingContext.TableColumnGroup)
        {
            return; // CSS2 §17.3: columns take only border, background, width and visibility
        }

        if (v.Visibility != VisibilityKind.Visible || !v.HasOutline)
        {
            return;
        }

        // Chrome keeps the focus ring on a control of a media element and takes it off the element itself while a control has the focus.
        if (v.OutlineAuto && MediaOf(box) is { PartFocus: >= 0 })
        {
            return;
        }

        // An audio element's own ring is painted by its controls, under the pill (PaintMediaBox).
        if (v.OutlineAuto && !_audioRing && box.Node.TagName.Equals("audio", StringComparison.Ordinal) && (box.Node.Tree?.MediaFlagsOf(box.Node.Index) & 1) != 0)
        {
            return;
        }

        Rect bb = _tree.BorderBoxOf(f);
        PaintColor cur = new(v.Color.R, v.Color.G, v.Color.B, v.Color.A);
        PaintColor color = ToColor(v.OutlineColor, cur);
        double w = v.OutlineWidth;
        // CSS UI 4 section 4.3: inset puts the outline as far inside the border edge as its width.
        double grow = v.OutlineOffsetInset ? -w : v.OutlineOffset;
        CornerRadii radii = ResolveRadii(in v, bb.Width, bb.Height, 0);
        BoxGeometry shaped = default;
        if (v.Ext.BorderShapeOuter is not null || v.Ext.HasCornerShape)
        {
            shaped = GeometryOf(f, in v);
        }

        if (v.OutlineAuto)
        {
            // CSS UI 4 §4.4 leaves the rendering of `auto` to the user agent. Chrome 156 draws a 2 px ring (#101010 under the light scheme,
            // #eeeeee under the dark one, unless the author gave a color) whose outer edge lies `outline-offset` outside the border box when the
            // box has no border, and exactly at the border box edge when it has one (probes: a plain div and a checkbox, a bordered text field,
            // button and rounded div; docs/forms.md), and a 1 px ring just outside it (white light, #101010 dark).
            bool bordered = v.BorderTopWidth > 0 || v.BorderRightWidth > 0 || v.BorderBottomWidth > 0 || v.BorderLeftWidth > 0;
            FormPalette pal = Pal(v.DarkScheme);
            // CSS UI 4 section 4.2: an auto outline color is the accent color when the author set one (accent-color: auto leaves the user agent's ring).
            PaintColor ringColor = v.OutlineColor.IsCurrentColor ? (v.AccentColorAuto ? pal.FocusInner : AccentOf(in v, pal)) : color;
            // An inset auto outline lies wholly inside the border box (its outer 1 px ring included).
            double edge = v.OutlineOffsetInset ? -1 : grow + (bordered ? 0 : 1);
            if (shaped.Shape != 0)
            {
                PaintShapedRing(f, in shaped, 1, edge, 2, ringColor);
                PaintShapedRing(f, in shaped, 2, edge + 1, 1, pal.FocusOuter);
                return;
            }

            EnclosedExtent(f, out RectF? extent);
            DrawOutlineRing(f, 1, edge, 2, ringColor, BorderStyle.Solid, radii, 2, null, extent);
            DrawOutlineRing(f, 2, edge + 1, 1, pal.FocusOuter, BorderStyle.Solid, radii, 2, null, extent);
            return;
        }

        if (shaped.Shape != 0)
        {
            PaintShapedRing(f, in shaped, 0, grow + w, w, color, MapStyle(v.OutlineStyle));
            return;
        }

        DrawOutlineRing(f, 0, grow + w, w, color, BorderStyle.Solid, radii, 0, MapStyle(v.OutlineStyle));
    }

    // outer: how far the ring's outer edge lies from the border box.
    private int[] _outlineStack = new int[64];

    // CSS UI 4 section 4.1 lets an auto outline follow the content: a block whose in-flow boxes overflow its border box (an inline-block wider
    // than the block) gets a ring around the union. The union is in document coordinates; null when nothing sticks out. Boxes that clip their own
    // overflow (scroll containers) count as themselves, and out-of-flow boxes are left out. At most 4096 fragments are visited.
    private void EnclosedExtent(int f, out RectF? extent)
    {
        extent = null;
        // A box that clips its overflow (a scrolled textarea, an overflow:auto block) shows nothing outside its padding box, so the ring has
        // nothing to enclose beyond the border box; its scrolled content must not stretch it.
        ref readonly ComputedValues ov = ref _boxes.Make(_tree.BoxOf(f)).Values;
        if (ov.OverflowX != OverflowKind.Visible || ov.OverflowY != OverflowKind.Visible)
        {
            return;
        }

        Rect own = _tree.BorderBoxOf(f);
        double x0 = _absX[f], y0 = _absY[f], x1 = x0 + own.Width, y1 = y0 + own.Height;
        bool grew = false;
        int top = 0, visited = 0;
        for (int c = _tree.FirstChildOf(f); c >= 0; c = _tree.NextSiblingOf(c))
        {
            _outlineStack[top++] = c;
            if (top == _outlineStack.Length)
            {
                Array.Resize(ref _outlineStack, top * 2);
            }
        }

        while (top > 0 && visited++ < 4096)
        {
            int n = _outlineStack[--top];
            FragmentKind kind = (FragmentKind)_tree.KindOf(n);
            if (kind == FragmentKind.Box)
            {
                ref readonly ComputedValues nv = ref _boxes.Make(_tree.BoxOf(n)).Values;
                if (nv.Position is PositionKind.Absolute or PositionKind.Fixed)
                {
                    continue;
                }

                Rect r = _tree.BorderBoxOf(n);
                if (r.Width > 0 && r.Height > 0)
                {
                    double nx = _absX[n], ny = _absY[n];
                    if (nx < x0 - 0.01 || ny < y0 - 0.01 || nx + r.Width > x1 + 0.01 || ny + r.Height > y1 + 0.01)
                    {
                        grew = true;
                    }

                    x0 = Math.Min(x0, nx);
                    y0 = Math.Min(y0, ny);
                    x1 = Math.Max(x1, nx + r.Width);
                    y1 = Math.Max(y1, ny + r.Height);
                }

                if (nv.IsScrollContainer)
                {
                    continue;
                }
            }
            else if (kind == FragmentKind.Text)
            {
                Rect tr = _tree.BorderBoxOf(n);
                if (tr.Width > 0 && tr.Height > 0)
                {
                    double tx = _absX[n], ty = _absY[n];
                    if (tx < x0 - 0.01 || ty < y0 - 0.01 || tx + tr.Width > x1 + 0.01 || ty + tr.Height > y1 + 0.01)
                    {
                        grew = true;
                    }

                    x0 = Math.Min(x0, tx);
                    y0 = Math.Min(y0, ty);
                    x1 = Math.Max(x1, tx + tr.Width);
                    y1 = Math.Max(y1, ty + tr.Height);
                }

                continue;
            }

            for (int c = _tree.FirstChildOf(n); c >= 0; c = _tree.NextSiblingOf(c))
            {
                _outlineStack[top++] = c;
                if (top == _outlineStack.Length)
                {
                    Array.Resize(ref _outlineStack, top * 2);
                }
            }
        }

        if (grew)
        {
            extent = new RectF(C(x0), C(y0), C(x1 - x0), C(y1 - y0));
        }
    }

    private void DrawOutlineRing(int f, int index, double outer, double width, PaintColor color, BorderStyle fallback, in CornerRadii radii, double minRadius, BorderStyle? style = null, RectF? around = null)
    {
        if (color.IsTransparent || !(width > 0))
        {
            return;
        }

        // CSS UI 4 section 4.3: a negative offset never makes the shape's outside smaller than twice the outline width, in either direction.
        Rect obb = _tree.BorderBoxOf(f);
        double baseX = _absX[f], baseY = _absY[f];
        if (around is { } a)
        {
            baseX = a.X;
            baseY = a.Y;
            obb = new Rect(a.X, a.Y, a.Width, a.Height);
        }

        double outerX = Math.Max(outer, width - (obb.Width / 2)), outerY = Math.Max(outer, width - (obb.Height / 2));
        RectF r = SnapRect(baseX - outerX, baseY - outerY, obb.Width + (2 * outerX), obb.Height + (2 * outerY));
        if (r.IsEmpty)
        {
            return;
        }

        // The outline follows the border radius, grown by the distance (CSS UI 4 §4.3).
        CornerRadii rad = radii.IsZero && minRadius <= 0
            ? radii
            : new CornerRadii(
                Grow(radii.TopLeftX, outer, minRadius), Grow(radii.TopLeftY, outer, minRadius),
                Grow(radii.TopRightX, outer, minRadius), Grow(radii.TopRightY, outer, minRadius),
                Grow(radii.BottomRightX, outer, minRadius), Grow(radii.BottomRightY, outer, minRadius),
                Grow(radii.BottomLeftX, outer, minRadius), Grow(radii.BottomLeftY, outer, minRadius));
        float sw = C(width);
        BorderStyle bs = style ?? fallback;
        _list.DrawBorder(Id2(f, 6, index), r, rad, new BorderSide(sw, bs, color), new BorderSide(sw, bs, color), new BorderSide(sw, bs, color), new BorderSide(sw, bs, color));
    }

    private static float Grow(float radius, double by, double min) => (float)Math.Max(min, radius > 0 ? radius + by : 0);
}
