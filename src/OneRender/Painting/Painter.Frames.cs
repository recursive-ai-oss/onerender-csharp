using System.Numerics;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// Nested documents (HTML Standard §15.4.1 and §4.8.5 to §4.8.7): an iframe, object or embed whose resource is an HTML document paints that
// document's own page into the content box of the element, clipped to it.
public sealed partial class Painter
{
    private const int PartFrameClip = 36;
    private const int PartFrameOrigin = 37;

    private NestedFrames? _frames;
    private Painter? _childPainter;
    private bool? _embedderDark;
    private bool _smallResizeHandle;
    private bool _noResizeHandle;
    private Forms.FormTheme _formTheme;

    // The content of a block-level replaced box, painted in the foreground phase; the same visibility and size rules as its decoration.
    private void PaintDeferredContent(int f)
    {
        if (_bordersLater[f])
        {
            PaintCollapsedBorders(f);
            return;
        }

        Box box = _boxes.Make(_tree.BoxOf(f));
        ref readonly ComputedValues v = ref box.Values;
        Rect bb = _tree.BorderBoxOf(f);
        if (v.Visibility != VisibilityKind.Visible || !(bb.Width > 0) || !(bb.Height > 0))
        {
            return;
        }

        BoxGeometry g = GeometryOf(f, in v);
        PaintReplaced(f, box, in v, in g);
    }

    // Returns true when the element showed a document (so nothing else is drawn for it).
    private bool PaintNestedFrame(int f, Box box, in ComputedValues v, in BoxGeometry g)
    {
        RectF cr = g.Content;
        // The frame's viewport is the content box before pixel snapping, the size hit testing and input use.
        Rect bb = _tree.BorderBoxOf(f);
        Insets border = _tree.BorderOf(f), padding = _tree.PaddingOf(f);
        if (_frames is null || cr.IsEmpty || _scopes + 2 > MaxScopes
            || !_frames.TryGet(box.Node, bb.Width - border.Horizontal - padding.Horizontal, bb.Height - border.Vertical - padding.Vertical, out HtmlPage? child) || child is null)
        {
            return false;
        }

        // The frame's own page is painted through a second painter into this list; this painter's incremental paths know nothing of it.
        _noPatch = true;
        if (g.Shape != 0)
        {
            PushShapeClip(f, in g, EdgeKind.Content, Id2(f, PartFrameClip, 0));
        }
        else if (g.ContentRadii.IsZero)
        {
            _list.PushClipRect(Id2(f, PartFrameClip, 0), cr);
        }
        else
        {
            _list.PushClipRoundedRect(Id2(f, PartFrameClip, 0), cr, g.ContentRadii);
        }

        _list.PushTransform(Id2(f, PartFrameOrigin, 0), Matrix3x2.CreateTranslation(cr.X, cr.Y));
        _scopes += 2;

        _childPainter ??= new Painter();
        var options = new PaintOptions(cr.Width, cr.Height)
        {
            Form = child.Form,
            Editing = child.Form.ActiveView,
            HostEditing = child.Form.HostView,
            Spelling = child.Form.Spelling,
            Scroll = child.Scroll,
            Images = child.Options.Images,
            Fonts = child.Options.Fonts,
            DevicePixelRatio = _dpr,
            Tags = _tags,
            BaseUrl = child.Options.BaseUrl,
            Frames = child.NestedFrames,
            EmbedderDarkScheme = child.Options.DarkScheme,
            SmallResizeHandle = !child.Options.HasFinePointer || child.Options.FormTheme == Forms.FormTheme.Android,
            NoResizeHandle = !child.Options.HandlesResize,
            FormTheme = child.Options.FormTheme,
        };
        ulong serial = (ulong)++_list.FrameSerial;
        ulong salt = _list.IdSalt ^ (serial * 0x9E3779B97F4A7C15UL);
        _childPainter.PaintNested(child.Fragments, _list, in options, salt, default);

        _list.PopTransform();
        _list.PopClip();
        _scopes -= 2;
        return true;
    }
}
