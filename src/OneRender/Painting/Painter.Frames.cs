using System.Numerics;
using OneRender.Interaction;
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

    // What the items of each entry of _painted were painted from, at the same index. The objects are kept and used again.
    private readonly List<FrameStamp> _stamps = [];

    // The entry of _painted whose frame RepaintFrames is at.
    private int _repaintingAt;

    /// <summary>How many times a patch left a frame's items as they were (a diagnostic for tests).</summary>
    internal int FramesKept { get; private set; }

    // Everything the items of a frame depend on. The page is held weakly, so that a removed frame is collected although nothing was painted since.
    private sealed class FrameStamp
    {
        public readonly WeakReference<InteractivePage?> Page = new(null);
        public readonly List<(string Address, bool Stored, ImageInfo Answer)> Images = [];
        public bool Holds;
        public int Element;
        public long Version;
        public RectF Content;
        public CornerRadii Radii;
    }

    // The host announced other content for this element: whatever its page's version says, its frame is painted again.
    internal void FrameAnnounced(int styledNode)
    {
        for (int k = 0; k < _stamps.Count; k++)
        {
            if (_stamps[k].Element == styledNode)
            {
                _stamps[k].Holds = false;
            }
        }
    }

    // A new paint of the whole page: the addresses kept for the frames of the last one are not held on to.
    private void ForgetStamps()
    {
        foreach (FrameStamp stamp in _stamps)
        {
            stamp.Holds = false;
            stamp.Images.Clear();
        }
    }

    // Records what a frame was just painted from. A frame with frames of its own is not recorded: it is painted every time.
    private void Stamp(int slot, int element, InteractivePage? live, in BoxGeometry g)
    {
        while (_stamps.Count <= slot)
        {
            _stamps.Add(new FrameStamp());
        }

        FrameStamp stamp = _stamps[slot];
        Painter child = _childPainter!;
        stamp.Element = element;
        stamp.Images.Clear();
        stamp.Holds = live is not null && g.Shape == 0 && child._painted.Count == 0 && !child._askedOverflow;
        stamp.Page.SetTarget(stamp.Holds ? live : null);
        if (!stamp.Holds)
        {
            return;
        }

        stamp.Version = live!.VisualVersion;
        stamp.Content = g.Content;
        stamp.Radii = g.ContentRadii;
        foreach (KeyValuePair<(string Address, bool Stored), ImageInfo> asked in child._asked)
        {
            stamp.Images.Add((asked.Key.Address, asked.Key.Stored, asked.Value));
        }
    }

    // Whether painting this frame now would write the items the list holds for it: the same page, unchanged as far as its visual version
    // tells (InteractivePage.VisualVersion), in the same place at the same size, and the same answers for its pictures.
    private bool FrameStands(int slot, Box box, in BoxGeometry g)
    {
        FrameStamp stamp = _stamps[slot];
        if (!stamp.Holds || _frames is null || g.Shape != 0 || g.Content != stamp.Content || g.ContentRadii != stamp.Radii
            || !stamp.Page.TryGetTarget(out InteractivePage? painted))
        {
            return false;
        }

        // Asked as a paint asks: a host may size its page or give another one.
        int f = _painted[slot].Fragment;
        Rect bb = _tree.BorderBoxOf(f);
        Insets border = _tree.BorderOf(f), padding = _tree.PaddingOf(f);
        if (!_frames.TryGet(box.Node, bb.Width - border.Horizontal - padding.Horizontal, bb.Height - border.Vertical - padding.Vertical, out HtmlPage? child, out InteractivePage? live)
            || !ReferenceEquals(live, painted) || !ReferenceEquals(child, live!.Page) || live.VisualVersion != stamp.Version)
        {
            return false;
        }

        IImageSource? images = child!.Options.Images;
        foreach ((string address, bool stored, ImageInfo answer) in stamp.Images)
        {
            ImageInfo now = default;
            if (images is null || !images.TryGetImage(address, stored, out now))
            {
                now = default;
            }

            // A handle swapped in the list for a picture of the page around may have been written into this frame's items too.
            if (!now.Equals(answer) || _frameSwaps.ContainsKey(answer.Handle.Value))
            {
                return false;
            }
        }

        return true;
    }

    // A frame's pictures are its own painter's business, and only a patch of the whole page or a full paint looks at them again.
    internal bool ShowsFrames => _painted.Count != 0;

    // The elements (by styled node) that painting this list came to and found no document for. Only these can get a document that no
    // change to the page brings in: one that was not come to (no box, hidden, no size) has to change before it shows, and painting
    // that change either paints the whole page or comes here.
    private readonly HashSet<int> _framesMissed = [];

    // Whether a document announced for this element may be missing from the list this painter painted last.
    internal bool MissedFrameOf(int styledNode) => _framesMissed.Contains(styledNode);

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
            for (_repaintingAt = 0; _repaintingAt < _painted.Count; _repaintingAt++)
            {
                if (!RepaintFrame(_painted[_repaintingAt], retained.Damage))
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
        if (FrameStands(_repaintingAt, box, in g))
        {
            FramesKept++;
            return true;
        }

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
        if (cr.IsEmpty || _scopes + 2 > MaxScopes)
        {
            return false;
        }

        if (_frames is null || !_frames.TryGet(box.Node, bb.Width - border.Horizontal - padding.Horizontal, bb.Height - border.Vertical - padding.Vertical, out HtmlPage? child, out InteractivePage? live) || child is null)
        {
            _framesMissed.Add(box.Node.Index);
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

        // The inner contour of concave corners can reach outside the border contour, where the box has nothing to show.
        bool outer = g.Shape == 1 && g.Ks.AnyConcave && _scopes + 3 < MaxScopes;
        if (outer)
        {
            PushShapeClip(f, in g, EdgeKind.Border, Id2(f, PartFrameClip, 1), ShapeBleedInset(f, in v, in g));
            _scopes++;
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
        int slot = _running ? mine : _repaintingAt;
        ulong serial = (ulong)++_list.FrameSerial;
        ulong salt = _list.IdSalt ^ (serial * 0x9E3779B97F4A7C15UL);
        _childPainter.PaintNested(child.Fragments, _list, in options, salt, _token);
        Stamp(slot, box.Node.Index, ReferenceEquals(live?.Page, child) ? live : null, in g);
        _childPainter.LetGoOfDocument();

        if (mine >= 0)
        {
            _painted[mine] = _painted[mine] with { EndSerial = _list.FrameSerial };
        }

        _list.PopTransform();
        _list.PopClip();
        _scopes -= 2;
        if (outer)
        {
            _list.PopClip();
            _scopes--;
        }

        return true;
    }
}
