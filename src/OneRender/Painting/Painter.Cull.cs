using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// Leaving out what a scroll container cannot show.
//
// A scroll container clips its content, so text and box decorations far outside its padding box never reach a pixel. In a list or a
// textarea of tens of thousands of lines nearly all of the content is that far out, and painting it is what a repaint costs. A paint
// therefore skips text and plain box decorations in a scroll container's content that lie more than one margin (a page height, at
// least 256 px) beyond the visible band, and records for the scroll entry how far from the position it was painted at it may move.
// Patching a scroll inside that margin only moves the content, as before; a scroll past it paints the list again from the last
// layout. What is skipped is only ever outside the clip, so a fresh paint at any scroll position shows the same pixels.
public sealed partial class Painter
{
    // What PatchScrollCore returns when a scroll left the margin the list was painted with.
    private const int CullExceeded = -2;

    private const double MinCullMargin = 256;

    // Paints on this thread leave nothing out: what a test compares a culled paint against.
    [ThreadStatic]
    internal static bool DisableCulling;

    // Tests turn the reuse of the classification off to compare with a paint that makes it again.
    [ThreadStatic]
    internal static bool DisableReuse;

    private bool _cullOn;
    private bool _cullUsed;
    private int _cullEditFirst = -2;
    private FragmentTree? _cullTree;
    private RetainedDisplayList? _cullRetained;
    private int _cullVersion;
    private PaintOptions _cullOptions;

    // A scroll scope has just been entered: the band of content (in the scroller's own coordinates) that has to be painted.
    private void BeginCull(int top, int f)
    {
        int k = _patchCount - 1;
        Rect bb = _tree.BorderBoxOf(f);
        Insets border = _tree.BorderOf(f);
        double clipTop = _absY[f] + border.Top;
        double clipBottom = _absY[f] + bb.Height - border.Bottom;
        double h = clipBottom - clipTop;
        float ty = _patch[k].LastY;
        if (!(h > 0) || !double.IsFinite(h) || !double.IsFinite(clipTop) || float.IsNaN(ty))
        {
            return;
        }

        double m = Math.Max(h, MinCullMargin);
        ref Frame fr = ref _stack[top];
        fr.CullOn = true;
        fr.CullEntry = k;
        fr.CullLo = clipTop - ty - m;
        fr.CullHi = clipBottom - ty + m;
        fr.CullMargin = m;
        fr.CullTy = ty;
    }

    // The innermost scroll scope around what is being painted, when nothing between moves or groups it (a transform or an effect
    // between would put the content somewhere the band does not describe), or -1.
    private int CullFrame(int top)
    {
        for (int k = top; k >= 0; k--)
        {
            ref Frame fr = ref _stack[k];
            if (fr.CullOn)
            {
                return k;
            }

            if (fr.Scroll || fr.Group || fr.Outer || fr.FxOuter != 0 || fr.FxInner != 0 || fr.ClipProp || fr.ClampClip || fr.PreClips > 0 || fr.Host)
            {
                return -1;
            }
        }

        return -1;
    }

    private bool Outside(int entry, ref Frame fr)
    {
        double y0 = _absY[entry];
        double h = _tree.BorderBoxOf(entry).Height;
        return double.IsFinite(y0) && double.IsFinite(h) && (y0 + h < fr.CullLo || y0 > fr.CullHi);
    }

    // The same for a box with its content: the extent its descendants overflow it by counts.
    private bool OutsideWithContent(int entry, ref Frame fr)
    {
        Rect ov = _tree.OverflowOf(entry);
        double h = _tree.BorderBoxOf(entry).Height;
        double y0 = _absY[entry] + Math.Min(0, ov.Y);
        double y1 = _absY[entry] + Math.Max(h, ov.Y + ov.Height);
        return double.IsFinite(y0) && double.IsFinite(y1) && (y1 < fr.CullLo || y0 > fr.CullHi);
    }

    // Shadows and glow reach this far beyond a box; the band's margin has to be more than that for leaving the box out to be invisible.
    private static bool ShadowsStayNear(ShadowList shadows)
    {
        foreach (ShadowSpec s in shadows.Items)
        {
            if (!(Math.Abs(s.OffsetX) + Math.Abs(s.OffsetY) + Math.Max(0, s.Blur) * 2 + Math.Abs(s.Spread) <= MinCullMargin / 2))
            {
                return false;
            }
        }

        return true;
    }

    private void NoteCull(ref Frame fr)
    {
        ref PatchEntry e = ref _patch[fr.CullEntry];
        e.CullMargin = fr.CullMargin;
        e.CullTy = fr.CullTy;
        _cullUsed = true;
    }

    private bool TryCullText(int entry, int top)
    {
        int k = CullFrame(top);
        if (k < 0 || !Outside(entry, ref _stack[k]))
        {
            return false;
        }

        Box box = _boxes.Make(_tree.BoxOf(entry));
        if (!ShadowsStayNear(box.Values.TextShadow))
        {
            return false;
        }

        if (_edit is not null && _tree.BoxOf(entry) == _editTextBox)
        {
            // The selection slots sit in the first fragment of the edited text and the caret in the last.
            TextEditView e = _edit;
            TextGeometry g = EditGeometry(e.LineHeight > 0 ? e.LineHeight : box.Values.FontSize * 1.15);
            if (_cullEditFirst == -2)
            {
                _cullEditFirst = g.FirstTextFragment();
            }

            if (entry == _cullEditFirst || g.NextFragment(entry) < 0)
            {
                return false;
            }
        }

        NoteCull(ref _stack[k]);
        return true;
    }

    private bool TryCullBox(int entry, int top)
    {
        int k = CullFrame(top);
        if (k < 0 || !Outside(entry, ref _stack[k]))
        {
            return false;
        }

        Box box = _boxes.Make(_tree.BoxOf(entry));
        ref readonly ComputedValues v = ref box.Values;
        if (box.Kind is not (BoxKind.Container or BoxKind.Inline) || !ShadowsStayNear(v.BoxShadow) || v.HasOutline || v.Control != ControlKind.None
            || v.TextDecorationLine != TextDecorationLines.None || v.Position == PositionKind.Sticky || v.CreatesEffectContext || v.IsMulticol
            || box.Context is FormattingContext.Table or FormattingContext.TableCell || _tree.BoxOf(entry) == _editControlBox)
        {
            return false;
        }

        NoteCull(ref _stack[k]);
        return true;
    }

    // A box that paints as a unit (an inline-block, a flex item, a button) with everything inside it, left out when all of it is outside the band.
    private bool TryCullAtomic(int entry, int top)
    {
        int k = CullFrame(top);
        if (k < 0 || (_flags[entry] & (FlagStackingContext | FlagAtomic)) != FlagAtomic || !OutsideWithContent(entry, ref _stack[k]))
        {
            return false;
        }

        Box box = _boxes.Make(_tree.BoxOf(entry));
        ref readonly ComputedValues v = ref box.Values;
        if (box.Kind is not (BoxKind.Container or BoxKind.Inline) || v.Position != PositionKind.Static || v.Opacity < 1.0 || v.CreatesEffectContext
            || !ShadowsStayNear(v.BoxShadow) || !ShadowsStayNear(v.TextShadow) || v.HasOutline || v.IsMulticol || IsTopLayer(entry) || _tree.HasTableBorders
            || box.Context is FormattingContext.Table or FormattingContext.TableCell || (_tree.BoxOf(entry) == _editControlBox && _edit is not null)
            || v.Control is not (ControlKind.None or ControlKind.Button or ControlKind.ButtonInput or ControlKind.Checkbox or ControlKind.Radio))
        {
            return false;
        }

        NoteCull(ref _stack[k]);
        return true;
    }

    // False when a scroll entry moved further from its painted position than the margin its scope left content out for.
    private bool ScrollWithinCull()
    {
        for (int k = 0; k < _patchCount; k++)
        {
            ref PatchEntry e = ref _patch[k];
            if (e.CullMargin > 0 && e.Kind == PatchScrollKind)
            {
                ComputeEntry(k, out _, out float ty);
                if (Math.Abs((double)ty - e.CullTy) > e.CullMargin)
                {
                    return false;
                }
            }
        }

        return true;
    }

    // Paints the list again from the layout of the last paint, which a scroll past the margin needs.
    private int RepaintForScroll(RetainedDisplayList retained)
    {
        if (_cullTree is not { } tree || !ReferenceEquals(_cullRetained, retained) || _trimmed)
        {
            return -1;
        }

        // A repaint in place after the whole paint left the list showing a later layout of the same tree, which the journal records.
        bool journaled = tree.Version != _cullVersion && _journalValid && ReferenceEquals(_journalRetained, retained) && ReferenceEquals(_journalTree, tree)
            && tree.Version == _journalVersion;
        if (tree.Version != _cullVersion && !journaled)
        {
            return -1;
        }

        PaintOptions options = journaled ? _journalOptions : _cullOptions;
        _reuseNext = !DisableReuse;
        Paint(tree, retained, in options);
        _reuseNext = false;
        ReportImages(retained.Current, options.Images, options.ViewportWidth, options.ViewportHeight);
        return retained.Current.Count;
    }
}
