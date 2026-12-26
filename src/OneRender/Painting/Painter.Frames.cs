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

    // The token of the paint in progress, for the parts of it that are not handed one.
    private CancellationToken _token;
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

    // A painter for frames is kept and used again. Between uses it holds nothing of the document it painted, so that a frame whose
    // element is removed is collected even if nothing is painted afterwards.
    private void LetGoOfDocument()
    {
        _lastTree = null;
        _prepassFor = null;
        _editControl = default;
        _editTextNode = default;
        _hostEmptyNode = default;
        _hostEdit = null;
        _spelling = null;
        _edit = null;
        _form = null;
        _frames = null;
        _scroll = null;
        _images = null;
        _fonts = null;
    }

    // The frames of the last full paint: the fragment that shows each, and the salt count its ids were made from.
    private readonly record struct PaintedFrame(int Fragment, int Serial, int EndSerial);

    private readonly List<PaintedFrame> _painted = [];
    private bool _running, _repaintingFrames, _frameMet;

    // A frame's pictures are its own painter's business, and only a patch of the whole page or a full paint looks at them again.
    internal bool ShowsFrames => _painted.Count != 0;

    // Whether the last full paint showed a document for the element a fragment belongs to.
    internal bool ShowsFrameOfNode(int styledNode)
    {
        // A layout since the paint hands the fragment numbers to other fragments, so they tell nothing any more.
        if (_journalTree is null || _journalTree.Version != _journalVersion)
        {
            return false;
        }

        foreach (PaintedFrame frame in _painted)
        {
            if (frame.Fragment < _journalTree.Count && _journalTree.Boxes.Make(_journalTree.BoxOf(frame.Fragment)).Node.Index == styledNode)
            {
                return true;
            }
        }

        return false;
    }

    // Paints each frame again over its own items, after the page around it was patched. The patch knows nothing of what is inside a
    // frame, so this is how a change there shows; items that come out as they were damage nothing. False when a full paint is needed.
    private bool RepaintFrames(FragmentTree fragments, RetainedDisplayList retained)
    {
        if (_frameMet)
        {
            return false;
        }

        if (_painted.Count == 0)
        {
            return true;
        }

        DisplayList list = retained.Current;
        // A replaced range leaves its old payload behind until a full paint.
        if (list.PayloadSize > (2 * _journalPayload) + 4096)
        {
            _journalValid = false;
            _journalRecoverable = false;
            return false;
        }

        _tree = fragments;
        _boxes = fragments.Boxes;
        _list = list;
        _list.RemapClashes = true;
        _images = _journalOptions.Images;
        _fonts = _journalOptions.Fonts;
        _frames = _journalOptions.Frames;
        _scopes = 0;
        _repaintingFrames = true;
        try
        {
            foreach (PaintedFrame frame in _painted)
            {
                if (!RepaintFrame(frame, retained.Damage))
                {
                    _journalValid = false;
                    _journalRecoverable = false;
                    return false;
                }
            }

            _journalItems = list.Count;
            return true;
        }
        finally
        {
            _repaintingFrames = false;
            _tree = null!;
            _boxes = null!;
            list.RemapClashes = false;
            _list = null!;
        }
    }

    private bool RepaintFrame(PaintedFrame frame, DamageRegion damage)
    {
        int f = frame.Fragment;
        if (!_list.TryFind(NominalId(f, PartFrameClip, 0), out int start) || _list.EndOfScope(start) is not (> 0 and var end))
        {
            return false;
        }

        Box box = _boxes.Make(_tree.BoxOf(f));
        ref readonly ComputedValues v = ref box.Values;
        BoxGeometry g = GeometryOf(f, in v);
        DisplayList.PayloadMark mark = _list.MarkPayload();
        int serial = _list.FrameSerial, tail = _list.Count;
        _list.FrameSerial = frame.Serial;
        _list.RetireRange(start, end);
        _list.BeginStage(start);
        bool shown = PaintNestedFrame(f, box, in v, in g);
        if (!_list.EndStage())
        {
            // The full paint that follows cannot compare against items that lost their ids.
            for (int i = start; i < end; i++)
            {
                damage.Add(_list.DeviceBoundsOf(i));
            }

            _list.TruncateTo(tail);
            return false;
        }

        // The frames inside take their salts in order: another number of them would move the salts of the frames that follow. The new
        // items take their place even then, so that the full paint compares against a sound list.
        bool sound = shown && _list.FrameSerial == frame.EndSerial;
        _list.FrameSerial = serial;
        if (_list.TryKeepRange(start, end, tail, mark))
        {
            return sound;
        }

        _list.ReplaceRange(start, end, tail, damage);
        _list.ImagesRewritten = true;
        AfterRangeReplaced(end, _list.SpliceDelta);
        return sound;
    }

    // Items after a replaced range moved by d; a record that enclosed the range grew by d.
    private void AfterRangeReplaced(int oldEnd, int d)
    {
        if (d == 0)
        {
            return;
        }

        int Moved(int j) => j >= oldEnd ? j + d : j;
        for (int f = 0; f < _n; f++)
        {
            int j = _spanStart[f];
            if (j >= 0)
            {
                if (j < oldEnd && j + _spanCount[f] >= oldEnd)
                {
                    _spanCount[f] += d;
                }

                _spanStart[f] = Moved(j);
            }

            if (_unitEnd[f] > 0)
            {
                _unitEnd[f] = Moved(_unitEnd[f]);
            }

            _olStart[f] = Moved(_olStart[f]);
            _barStart[f] = Moved(_barStart[f]);
        }

        _canvasStart = Moved(_canvasStart);
        _vbStart = Moved(_vbStart);
        _edCaretItem = Moved(_edCaretItem);
        _caretItem = Moved(_caretItem);
        _slotFirst = Moved(_slotFirst);
        _recolorFirst = Moved(_recolorFirst);
        _edRecolorFirst = Moved(_edRecolorFirst);
        _edSlotFirst = Moved(_edSlotFirst);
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

        // A frame's items are painted by a full paint or by RepaintFrames. A patch that comes by here would take them for the element's
        // own, so it gives up and the page is painted in full.
        if (!_running && !_repaintingFrames)
        {
            _frameMet = true;
            return true;
        }

        if (_running)
        {
            _painted.Add(new PaintedFrame(f, _list.FrameSerial, 0));
        }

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
        int mine = _running ? _painted.Count - 1 : -1;
        ulong serial = (ulong)++_list.FrameSerial;
        ulong salt = _list.IdSalt ^ (serial * 0x9E3779B97F4A7C15UL);
        _childPainter.PaintNested(child.Fragments, _list, in options, salt, _token);
        _childPainter.LetGoOfDocument();

        if (mine >= 0)
        {
            _painted[mine] = _painted[mine] with { EndSerial = _list.FrameSerial };
        }

        _list.PopTransform();
        _list.PopClip();
        _scopes -= 2;
        return true;
    }
}
