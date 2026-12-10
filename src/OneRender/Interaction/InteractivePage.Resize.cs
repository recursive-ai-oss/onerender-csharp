using System.Globalization;
using System.Text;
using RecursiveAI.OneHtml;
using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Interaction;

// The resize handle (CSS UI 4 §5.1): a primary press on the handle in the bottom corner of a box with `resize` starts a drag that sets the
// element's inline `width` and/or `height` from the pointer's travel, the way a browser does. The box's own min and max sizes cap the result.
// While the drag runs it takes all pointer input: the page hears nothing of the press, the moves or the release.
public sealed partial class InteractivePage
{
    // The handle's hit area: a square in the border box's bottom corner, as wide as a scrollbar.
    private const double ResizeHandleSize = 15;

    // A finger is far coarser than a mouse, so a touch contact grabs the handle from a larger square in the same corner: a mobile browser
    // takes a contact up to 31 CSS px in from both edges of the corner and none of the ones just outside the box.
    private const double ResizeHandleTouchSize = 31;

    // No box shrinks below the handle itself.
    private const double ResizeFloor = 15;

    private struct ResizeDrag
    {
        public bool Active;
        public bool Touch; // started by a finger: only that pointer steers it, and its contact ends it
        public int PointerId;
        public Node Element;
        public RecursiveAI.OneHtml.Mutation.MutableNode Live; // the element on a live document: a frame between two inputs replaces the snapshot
        public double StartX, StartY;
        public double StartWidth, StartHeight; // border box, CSS px
        public double ExtraWidth, ExtraHeight; // padding and border: what a content-box size leaves out
        public bool Width, Height;
        public bool BorderBox;
        public bool Rtl; // the handle is in the bottom left corner and a drag to the left widens
        public Length MinWidth, MaxWidth, MinHeight, MaxHeight;
        public string? Style;
    }

    private ResizeDrag _resizeDrag;

    /// <summary>Whether the point is over a resize handle, for the cursor a host shows (<c>se-resize</c>).</summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <returns>True when a press at the point would start a resize.</returns>
    public bool IsOverResizeHandle(double x, double y)
    {
        FlushPending();
        return _hits.HitTest(x, y, out HitResult hit) && !hit.Fragment.IsNull && FindResizeHandle(x, y, hit.Fragment.Index, ResizeHandleSize, out _);
    }

    // The nearest box up the containing chain that has a handle under the point.
    private bool FindResizeHandle(double px, double py, int hitFragment, double size, out int fragment)
    {
        fragment = -1;
        if (!_page.Options.HasFinePointer)
        {
            return false; // a touch-only host draws no handle and offers no resize (Media Queries 4, any-pointer)
        }

        for (int f = hitFragment; f >= 0; f = _hits.ContainingOf(f))
        {
            Box box = _page.Boxes.Make(_page.Fragments.Make(f).Box.Index);
            if (box.IsNull || box.Node.IsNull)
            {
                continue;
            }

            ref readonly ComputedValues v = ref box.Values;
            if (v.Ext.Resize == 0 || v.Visibility != VisibilityKind.Visible)
            {
                continue;
            }

            bool textArea = v.Control == ControlKind.TextArea && !v.ResizeNone;
            bool scrolls = v.OverflowX is OverflowKind.Hidden or OverflowKind.Scroll or OverflowKind.Auto && v.OverflowY is OverflowKind.Hidden or OverflowKind.Scroll or OverflowKind.Auto;
            if (!textArea && !scrolls)
            {
                continue;
            }

            if (!_hits.MapPoint(f, px, py, out double qx, out double qy))
            {
                continue;
            }

            Rect abs = _hits.AbsoluteBox(f);
            // A right-to-left box has its handle in the bottom left corner, as Chrome puts it.
            bool rtl = v.Direction == DirectionKind.Rtl && v.WritingMode == WritingModeKind.HorizontalTb;
            bool inX = rtl ? qx >= abs.X && qx <= abs.X + size : qx >= abs.X + abs.Width - size && qx <= abs.X + abs.Width;
            if (inX && qy >= abs.Y + abs.Height - size && qy <= abs.Y + abs.Height)
            {
                fragment = f;
                return true;
            }
        }

        return false;
    }

    private bool ResizePress(in PointerInput p, int hitFragment)
    {
        bool finger = IsTouch(in p);
        if (hitFragment < 0 || !FindResizeHandle(p.X, p.Y, hitFragment, finger ? ResizeHandleTouchSize : ResizeHandleSize, out int f))
        {
            return false;
        }

        Fragment frag = _page.Fragments.Make(f);
        Box box = _page.Boxes.Make(frag.Box.Index);
        Node element = NodeOfFragment(f);
        if (element.IsNull)
        {
            return false;
        }

        ref readonly ComputedValues v = ref box.Values;
        bool vertical = v.WritingMode != WritingModeKind.HorizontalTb;
        ResizeKind kind = v.Resize;
        bool width = kind is ResizeKind.Both or ResizeKind.Horizontal || (kind == ResizeKind.Inline && !vertical) || (kind == ResizeKind.Block && vertical);
        bool height = kind is ResizeKind.Both or ResizeKind.Vertical || (kind == ResizeKind.Block && !vertical) || (kind == ResizeKind.Inline && vertical);
        Rect bb = _hits.AbsoluteBox(f);
        Insets border = frag.Border, padding = frag.Padding;
        string? style = _mutable is not null ? (_snap!.ToMutable(element).HasAttribute("style") ? _snap.ToMutable(element).GetAttribute("style") : null)
            : (Snapshot.GetNode(element.Index).HasAttribute("style") ? Snapshot.GetNode(element.Index).GetAttribute("style") : null);
        _resizeDrag = new ResizeDrag
        {
            Active = true,
            Touch = finger,
            PointerId = p.PointerId,
            Element = element,
            Live = _mutable is not null ? _snap!.ToMutable(element) : default,
            StartX = p.X,
            StartY = p.Y,
            StartWidth = bb.Width,
            StartHeight = bb.Height,
            ExtraWidth = border.Horizontal + padding.Horizontal,
            ExtraHeight = border.Vertical + padding.Vertical,
            Width = width,
            Height = height,
            Rtl = v.Direction == DirectionKind.Rtl && !vertical,
            BorderBox = v.BoxSizing == BoxSizingKind.BorderBox,
            MinWidth = v.MinWidth,
            MaxWidth = v.MaxWidth,
            MinHeight = v.MinHeight,
            MaxHeight = v.MaxHeight,
            Style = style,
        };
        return true;
    }

    // One step of the drag; the release ends it. Returns what changed.
    private InputOutcome ResizeStep(in PointerInput p, CancellationToken ct)
    {
        if (_resizeDrag.Touch && p.PointerId != _resizeDrag.PointerId)
        {
            return InputOutcome.None; // another finger neither steers nor ends the drag
        }

        // A touch contact has no button state of its own beyond the contact: it ends with the lift or the cancel.
        if (p.Action is PointerAction.Up or PointerAction.Cancel || (!_resizeDrag.Touch && (p.Buttons & MouseButtons.Primary) == 0))
        {
            _resizeDrag = default;
            return InputOutcome.None;
        }

        ResizeDrag d = _resizeDrag;
        double? cw = null, ch = null;
        if (d.Width)
        {
            cw = Clamp(d.StartWidth + (d.Rtl ? d.StartX - p.X : p.X - d.StartX), d.ExtraWidth, d.BorderBox, d.MinWidth, d.MaxWidth);
        }

        if (d.Height)
        {
            ch = Clamp(d.StartHeight + (p.Y - d.StartY), d.ExtraHeight, d.BorderBox, d.MinHeight, d.MaxHeight);
        }

        string next = MergeDeclarations(d.Style, cw, ch);
        if (string.Equals(next, d.Style, StringComparison.Ordinal))
        {
            return InputOutcome.None;
        }

        // A frame drawn since the press replaced the snapshot the press saw; the live node is found again in the current one.
        Node target = _mutable is not null ? _bridge.ToNode(d.Live) : Renode(d.Element);
        if (target.IsNull)
        {
            _resizeDrag = default;
            return InputOutcome.None;
        }

        InputOutcome o = SetAttribute(target, "style", next, ct);
        _resizeDrag.Style = next;
        return o;
    }

    // The value `width` or `height` takes for a border box of the given size: it is never below the handle, and min and max in px cap it.
    private static double Clamp(double borderSize, double extra, bool borderBox, Length min, Length max)
    {
        double size = Math.Max(borderSize, ResizeFloor);
        double value = borderBox ? size : size - extra;
        if (max.Kind == LengthKind.Px)
        {
            value = Math.Min(value, max.Value);
        }

        if (min.Kind == LengthKind.Px)
        {
            value = Math.Max(value, min.Value);
        }

        return Math.Max(0, Math.Round(value));
    }

    // The style attribute with `width` and `height` set to the given px values (null leaves that one as it was). Declarations are split at
    // semicolons outside parentheses and quotes, so an embedded url(...) or string survives.
    internal static string MergeDeclarations(string? existing, double? width, double? height)
    {
        var sb = new StringBuilder();
        bool setW = width is null, setH = height is null;
        if (!string.IsNullOrWhiteSpace(existing))
        {
            ReadOnlySpan<char> s = existing;
            int depth = 0, start = 0;
            char quote = '\0';
            for (int i = 0; i <= s.Length; i++)
            {
                char c = i < s.Length ? s[i] : ';';
                if (quote != '\0')
                {
                    quote = c == quote ? '\0' : quote;
                    continue;
                }

                if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    depth = Math.Max(0, depth - 1);
                }
                else if (c == ';' && depth == 0)
                {
                    ReadOnlySpan<char> decl = s[start..i].Trim();
                    start = i + 1;
                    if (decl.IsEmpty)
                    {
                        continue;
                    }

                    int colon = decl.IndexOf(':');
                    ReadOnlySpan<char> name = colon < 0 ? decl : decl[..colon].Trim();
                    if (width is not null && name.Equals("width", StringComparison.OrdinalIgnoreCase))
                    {
                        Append(sb, "width", width.Value);
                        setW = true;
                    }
                    else if (height is not null && name.Equals("height", StringComparison.OrdinalIgnoreCase))
                    {
                        Append(sb, "height", height.Value);
                        setH = true;
                    }
                    else
                    {
                        sb.Append(decl).Append("; ");
                    }
                }
            }
        }

        if (!setW)
        {
            Append(sb, "width", width!.Value);
        }

        if (!setH)
        {
            Append(sb, "height", height!.Value);
        }

        return sb.ToString().TrimEnd();
    }

    private static void Append(StringBuilder sb, string name, double px) =>
        sb.Append(name).Append(": ").Append(px.ToString("0.###", CultureInfo.InvariantCulture)).Append("px; ");
}
