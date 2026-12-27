using System.Text;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

/// <summary>The built-in controls of a <c>video</c> or <c>audio</c>, for the accessibility tree and for hosts that drive them.</summary>
public enum MediaControlKind : byte
{
    /// <summary>The play and pause button.</summary>
    PlayPause,

    /// <summary>The volume slider that opens beside the mute button.</summary>
    Volume,

    /// <summary>The mute button.</summary>
    Mute,

    /// <summary>The full-screen button (video only).</summary>
    Fullscreen,

    /// <summary>The button that opens and closes the overflow menu.</summary>
    MoreOptions,

    /// <summary>The seek bar.</summary>
    Timeline,

    /// <summary>The overflow menu's entry that opens the list of playback speeds.</summary>
    PlaybackSpeed,

    /// <summary>The overflow menu's picture-in-picture entry (video only).</summary>
    PictureInPicture,

    /// <summary>One entry of the list of playback speeds; <see cref="MediaControlInfo.Value"/> is its rate.</summary>
    PlaybackRate,
}

/// <summary>One built-in control of a media element, as an accessibility tree wants it (HTML-AAM: a <c>button</c> or a <c>slider</c> with a name and a value text).</summary>
/// <param name="Kind">Which control.</param>
/// <param name="Role">The ARIA role: <c>button</c> or <c>slider</c>.</param>
/// <param name="Name">The accessible name (<c>play</c>, <c>pause</c>, <c>mute</c>, <c>unmute</c>, <c>video time scrubber</c>, <c>volume</c>, <c>enter full screen</c>, <c>show more media controls</c>).</param>
/// <param name="ValueText">The text of a slider's value (<c>0:03 of 0:10</c>, <c>50%</c>); empty for a button.</param>
/// <param name="Minimum">A slider's smallest value.</param>
/// <param name="Maximum">A slider's largest value.</param>
/// <param name="Value">A slider's current value.</param>
/// <param name="Bounds">The control's box in viewport CSS px.</param>
/// <param name="Focused">Whether the keyboard focus is on it.</param>
/// <param name="Disabled">Whether it does nothing (the element has no data yet, or full screen is not available).</param>
public readonly record struct MediaControlInfo(MediaControlKind Kind, string Role, string Name, string ValueText, double Minimum, double Maximum, double Value, Rect Bounds, bool Focused, bool Disabled)
{
    /// <summary>Whether a menu entry is the one in force (the current playback speed); false for everything else.</summary>
    public bool Checked { get; init; }
}

// video and audio inside an interactive page: the elements' state, loading through the host, the controls' pointer and keyboard handling.
public sealed partial class InteractivePage
{
    private IMediaHost? _mediaHost;
    private bool _mediaPaint;
    private bool _mediaRelayout;

    // The media elements whose size or controls changed since the last relayout.
    private readonly HashSet<HtmlMediaElement> _mediaChanged = [];
    private HtmlMediaElement? _mediaHover;
    private HtmlMediaElement? _mediaDrag;
    private int _mediaDragPart = -1;
    private double _mediaOriginX, _mediaOriginY;
    private bool _mediaSynced;

    /// <summary>
    /// What plays the page's <c>video</c> and <c>audio</c> (see <see cref="IMediaHost"/>). Null by default: elements then show their poster
    /// or an empty box with disabled controls, and loading ends in <see cref="MediaErrorCode.SrcNotSupported"/>. Setting a host loads the
    /// elements that failed for want of one.
    /// </summary>
    public IMediaHost? MediaHost
    {
        get => _mediaHost;
        set
        {
            if (ReferenceEquals(_mediaHost, value))
            {
                return;
            }

            _mediaHost = value;
            EnsureMediaSynced();
            foreach (HtmlMediaElement m in new List<HtmlMediaElement>(_page.Form.MediaElements))
            {
                if (m.NetworkState == MediaNetworkState.Empty || (m.NetworkState == MediaNetworkState.NoSource && m.Error == MediaErrorCode.SrcNotSupported))
                {
                    m.Load();
                }
            }
        }
    }

    /// <summary>
    /// Raised on the page's thread when something a media element paints changed (a frame, the position, a control's state) and the page has not
    /// been painted since. Raised once until <see cref="Repaint(Painter, RetainedDisplayList, in PaintOptions)"/> runs, so a host schedules one repaint.
    /// </summary>
    public event Action<InteractivePage>? MediaPaintNeeded;

    /// <summary>True when a media element changed and <see cref="Repaint(Painter, RetainedDisplayList, in PaintOptions)"/> has not run since.</summary>
    public bool NeedsMediaPaint => _mediaPaint;

    /// <summary>The <c>video</c> or <c>audio</c> element's media API (HTML §4.8.11, without script): play, pause, seek, volume and the state.</summary>
    /// <param name="element">An element of the current document.</param>
    /// <returns>The element's state, or null when <paramref name="element"/> is not a <c>video</c> or <c>audio</c> element.</returns>
    public HtmlMediaElement? GetMedia(Node element)
    {
        FlushPending();
        if (element.IsNull || !IsMediaTag(element))
        {
            return null;
        }

        if (!_page.Form.TryGetMedia(element, out HtmlMediaElement? m))
        {
            m = TrackMedia(element);
            m.Sync(MediaSignature(m));
        }

        return m;
    }

    private static bool IsMediaTag(Node n) => n.IsElement && n.Namespace == ElementNamespace.Html && (n.LocalName.Equals("video", StringComparison.Ordinal) || n.LocalName.Equals("audio", StringComparison.Ordinal));

    private HtmlMediaElement TrackMedia(Node n)
    {
        var m = new HtmlMediaElement(this, n.Index, n.LocalName.Equals("video", StringComparison.Ordinal));
        _page.Form.SetMedia(n.Index, m);
        return m;
    }

    private bool _mediaBehind;
    private Stack<Node>? _mediaShadows;

    private void EnsureMediaSynced()
    {
        if (!_mediaSynced)
        {
            _mediaSynced = true;
            SyncMedia();
        }
    }

    // Finds the video and audio elements of the document and brings each one's resource up to date: a new element selects its source, one whose
    // src or source children changed loads again. Costs one pass over the nodes, so it runs once for a page and after that only where the
    // changes of a flush are not known.
    private void SyncMedia()
    {
        Document doc = _page.Document;
        FindMedia(doc.DocumentElement);
        SyncTrackedMedia();
    }

    // The same after a flush, at the cost of what arrived and of the media elements there are: a new one can only be inside an inserted subtree.
    private void SyncMedia(DocumentChanges changes, WorkingSnapshot to)
    {
        foreach (InsertedNode inserted in changes.Inserted)
        {
            FindMedia(to.ToNode(inserted.Node));
        }

        SyncTrackedMedia();
    }

    // Starts to follow the video and audio elements at and under a node, shadow trees included, without recursion. The content of a template
    // is not under it: it is inert (HTML §4.12.3).
    private void FindMedia(Node top)
    {
        if (top.IsNull)
        {
            return;
        }

        Node n = top;
        while (true)
        {
            if (IsMediaTag(n) && !_page.Form.TryGetMedia(n, out _))
            {
                TrackMedia(n);
            }

            if (n.IsElement && n.ShadowRoot is { IsNull: false } shadow)
            {
                (_mediaShadows ??= new()).Push(shadow);
            }

            Node next = n.FirstChild;
            while (next.IsNull && !n.Equals(top))
            {
                next = n.NextSibling;
                if (next.IsNull)
                {
                    n = n.Parent;
                }
            }

            if (next.IsNull)
            {
                if (_mediaShadows is not { Count: > 0 })
                {
                    return;
                }

                next = top = _mediaShadows.Pop();
            }

            n = next;
        }
    }

    // In the order of their nodes, which is the order their events are queued in.
    private void SyncTrackedMedia()
    {
        if (_page.Form.MediaCount > 0)
        {
            var tracked = new List<HtmlMediaElement>(_page.Form.MediaElements);
            tracked.Sort(static (a, b) => a.Index.CompareTo(b.Index));
            foreach (HtmlMediaElement m in tracked)
            {
                if (MediaNode(m).IsNull)
                {
                    continue;
                }

                m.Sync(MediaSignature(m));
                MediaStateTouched(m);
                CloseStaleMediaMenu(m);
            }
        }

        FlushMediaRelayout();
    }

    private void FlushMediaRelayout()
    {
        if (!_mediaRelayout)
        {
            return;
        }

        _mediaRelayout = false;
        var sources = new List<int>(_mediaChanged.Count);
        foreach (HtmlMediaElement m in _mediaChanged)
        {
            Node node = MediaNode(m);
            if (!node.IsNull)
            {
                sources.Add(node.Index);
            }
        }

        _mediaChanged.Clear();
        sources.Sort();
        _motionNow = Math.Max(_motionNow, _lastTime);
        StyleSource styles = _live is not null ? new(_live) : new(CurrentView());
        if (!DisableInPlaceRestyle && _page.CanRestyleInPlace && _page.TryRebuildMedia(styles, sources, default))
        {
            _hits.Rebuild();
            SettleContainers(default);
            _generation++;
            _carriedOutcome |= InputOutcome.Relaid;
        }
        else
        {
            _carriedOutcome |= Rebuild(default, "media element");
            SettleContainers(default);
        }
        _viewStale = true;
    }

    private void MarkMediaPaint()
    {
        _visualEvents++;
        if (!_mediaPaint)
        {
            _mediaPaint = true;
            MediaPaintNeeded?.Invoke(this);
        }
    }

    // ------------------------------------------------------------------ what HtmlMediaElement asks of its page

    internal Node MediaNode(HtmlMediaElement m)
    {
        Document doc = _page.Document;
        return m.Index >= 0 && m.Index < doc.NodeCount ? doc.GetNode(m.Index) : default;
    }

    internal bool MediaAttribute(HtmlMediaElement m, string name)
    {
        Node n = MediaNode(m);
        return !n.IsNull && n.HasAttribute(name);
    }

    // A host that throws while opening a resource counts as declining it; the exception does not reach the page's caller.
    internal static bool MediaHostFault() => true;

    internal string MediaResolve(string src) => ResourceAddress.Resolve(_page.Styled.DocumentBaseUrl, src.Trim());

    internal bool MediaQueryMatches(string media)
    {
        MediaQueryWatch w = MatchMedia(media);
        bool matches = w.Matches;
        w.Close();
        return matches;
    }

    internal string MediaSignature(HtmlMediaElement m)
    {
        Node n = MediaNode(m);
        if (n.IsNull)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.Append(n.GetAttribute("src") ?? "\u0001").Append('\u0002');
        for (Node c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.IsElement && c.LocalName.Equals("source", StringComparison.Ordinal))
            {
                sb.Append(c.GetAttribute("src")).Append('\u0003').Append(c.GetAttribute("type")).Append('\u0003').Append(c.GetAttribute("media")).Append('\u0004');
            }
        }

        return sb.ToString();
    }

    internal static bool MediaHasSourceChildren(Node el)
    {
        for (Node c = el.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.IsElement && c.LocalName.Equals("source", StringComparison.Ordinal) && c.HasAttribute("src"))
            {
                return true;
            }
        }

        return false;
    }

    // The next <source> child with a src after the ones already tried (HTML §4.8.11.5, "the resource selection algorithm", children mode).
    internal bool MediaNextSource(Node el, ref int tried, out Node source, out string url, out string type, out string media)
    {
        int seen = 0;
        for (Node c = el.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (!c.IsElement || !c.LocalName.Equals("source", StringComparison.Ordinal) || c.GetAttribute("src") is not { } src)
            {
                continue;
            }

            if (seen++ < tried)
            {
                continue;
            }

            tried = seen;
            source = c;
            url = src.Trim().Length == 0 ? string.Empty : MediaResolve(src);
            type = (c.GetAttribute("type") ?? string.Empty).Trim();
            media = (c.GetAttribute("media") ?? string.Empty).Trim();
            if (url.Length == 0)
            {
                continue;
            }

            return true;
        }

        source = default;
        url = type = media = string.Empty;
        return false;
    }

    internal void MediaFire(HtmlMediaElement m, string type, Node target)
    {
        Node n = target.IsNull ? MediaNode(m) : target;
        if (n.IsNull || _mediaHost is { OwnsMediaElements: true })
        {
            return;
        }

        // HTML §4.8.11.5: media events do not bubble and cannot be canceled.
        var e = new DomEvent(type, false, false);
        e.Reset(type, false, false, _lastTime);
        _events.Dispatch(e, TargetOf(n));
    }

    internal void MediaRelayout(HtmlMediaElement m)
    {
        _mediaChanged.Add(m);
        _mediaRelayout = true;
        MarkMediaPaint();
    }

    internal void MediaPaintChanged() => MarkMediaPaint();

    // ------------------------------------------------------------------ painting

    // Called by Repaint: a media change forces a paint of the whole list (the list diff keeps the damage to the media boxes), and a frame the
    // host redrew behind the same handle is damaged explicitly because the list itself did not change.
    private bool MediaNeedsFullPaint => _mediaPaint;

    private void MediaAfterPaint(RetainedDisplayList list)
    {
        if (!_mediaPaint && _page.Form.MediaCount == 0)
        {
            return;
        }

        foreach (HtmlMediaElement m in _page.Form.MediaElements)
        {
            if (m.FrameDirty && m.FrameHandle is { } h)
            {
                list.InvalidateImage(h);
            }

            m.FrameDirty = false;
            m.PaintDirty = false;
        }

        _mediaPaint = false;
    }

    // ------------------------------------------------------------------ layout of the controls

    private bool TryMediaBox(HtmlMediaElement m, out MediaLayout layout, out double left, out double top)
    {
        layout = default;
        left = top = 0;
        Node n = MediaNode(m);
        if (n.IsNull || !m.Controls)
        {
            return false;
        }

        StyledNode sn = _page.Styled.FindBySource(n.Index);
        if (sn.IsNull)
        {
            return false;
        }

        Rect bb = _queries.GetBoundingClientRect(n);
        ComputedValues v = sn.Values;
        double pl = v.PaddingLeft.Resolve(bb.Width), pr = v.PaddingRight.Resolve(bb.Width), pt = v.PaddingTop.Resolve(bb.Width), pb = v.PaddingBottom.Resolve(bb.Width);
        double w = bb.Width - v.BorderLeftWidth - v.BorderRightWidth - pl - pr, h = bb.Height - v.BorderTopWidth - v.BorderBottomWidth - pt - pb;
        if (!(w > 0 && h > 0))
        {
            return false;
        }

        left = bb.X + v.BorderLeftWidth + pl;
        top = bb.Y + v.BorderTopWidth + pt;
        layout = LayoutOf(m, w, h, VolumeOpen(m));
        return true;
    }

    private static bool VolumeOpen(HtmlMediaElement m) =>
        m.PartHover is (int)MediaPart.Mute or (int)MediaPart.Volume || m.PartFocus is (int)MediaPart.Mute or (int)MediaPart.Volume || m.PartPress == (int)MediaPart.Volume;

    private static MediaLayout LayoutOf(HtmlMediaElement m, double w, double h, bool volumeOpen)
    {
        double d = m.Duration;
        bool known = double.IsFinite(d) && d >= 0;
        return MediaLayout.Compute(!m.IsVideo, w, h, known, HtmlMediaElement.FormatTime(m.CurrentTime), known ? HtmlMediaElement.FormatTime(d) : string.Empty, volumeOpen, m.Offer().OverflowButton);
    }

    // ------------------------------------------------------------------ pointer

    // Called with every pointer input before the element hooks run: tracks the pointer over the controls, presses, drags the sliders and
    // activates a button on release. The click event itself still goes through the ordinary path.
    // HTML §4.8.11.13: while the user agent's own controls are being used, the page gets no user interaction events. Set for an input
    // that is the controls' alone: a press on one and everything until its release, and input to a menu of theirs.
    private bool _mediaTookInput;
    private bool _mediaPress;

    private InputOutcome MediaPointer(in PointerInput input, bool found, in HitResult hit)
    {
        if (_mediaPress)
        {
            // A release the host never sent ends with the next press, or the next input with no button down.
            bool released = input.Action is PointerAction.Cancel || (input.Action is PointerAction.Up && input.Button == 0);
            bool lost = input.Action is PointerAction.Down || (input.Action is PointerAction.Move && input.Buttons == MouseButtons.None);
            _mediaPress = !released && !lost;
            _mediaTookInput = !lost;
        }

        if (_page.Form.MediaCount == 0 && _mediaDrag is null)
        {
            return InputOutcome.None;
        }

        if (_mediaDrag is { } dragging)
        {
            return ContinueMediaDrag(dragging, in input);
        }

        HtmlMediaElement? under = null;
        double lx = 0, ly = 0;
        if (found && input.Action != PointerAction.Leave && !hit.Node.IsNull && IsMediaTag(hit.Node) && _page.Form.TryGetMedia(hit.Node, out HtmlMediaElement? m) && m.Controls
            && !hit.Fragment.IsNull && hit.Fragment.Kind == FragmentKind.Box)
        {
            under = m;
            Insets b = hit.Fragment.Border, p = hit.Fragment.Padding;
            lx = hit.LocalX - b.Left - p.Left;
            ly = hit.LocalY - b.Top - p.Top;
            _mediaOriginX = input.X - lx;
            _mediaOriginY = input.Y - ly;
        }

        // A video's open menu can rise above the element: a point over the panel there belongs to the menu, not to what lies under it.
        double outsideW = -1, outsideH = -1;
        if (input.Action != PointerAction.Leave)
        {
            foreach (HtmlMediaElement open in _page.Form.MediaElements)
            {
                if (open.Menu == MediaMenuKind.None || ReferenceEquals(open, under) || !TryMediaBox(open, out MediaLayout ol, out double oleft, out double otop))
                {
                    continue;
                }

                if (MenuPanelOf(open, ol.W, ol.H).Contains(input.X - oleft, input.Y - otop))
                {
                    under = open;
                    lx = input.X - oleft;
                    ly = input.Y - otop;
                    _mediaOriginX = oleft;
                    _mediaOriginY = otop;
                    outsideW = ol.W;
                    outsideH = ol.H;
                    _mediaTookInput = true;
                    break;
                }
            }
        }

        // A press anywhere else closes a menu that is open on another element, and still reaches what is under it.
        if (input.Action == PointerAction.Down && input.Button == 0)
        {
            foreach (HtmlMediaElement other in _page.Form.MediaElements)
            {
                if (other.Menu != MediaMenuKind.None && !ReferenceEquals(other, under))
                {
                    CloseMediaMenu(other);
                }
            }
        }

        if (!ReferenceEquals(_mediaHover, under) && _mediaHover is { } left)
        {
            left.PointerInside = false;
            left.PartHover = -1;
            left.PartPress = -1;
            left.Touch();
        }

        _mediaHover = under;
        if (under is null)
        {
            return InputOutcome.None;
        }

        double cw, ch;
        if (outsideW >= 0)
        {
            cw = outsideW;
            ch = outsideH;
        }
        else
        {
            Rect bb = hit.Fragment.BorderBox;
            Insets bd = hit.Fragment.Border, pd = hit.Fragment.Padding;
            cw = bb.Width - bd.Horizontal - pd.Horizontal;
            ch = bb.Height - bd.Vertical - pd.Vertical;
        }

        if (!under.PointerInside || (input.Action == PointerAction.Move && under.BarHidden))
        {
            under.BarHidden = false;
            under.Touch();
        }

        under.PointerInside = true;
        under.LastMoveTime = input.Time;
        bool barVisible = !under.IsVideo || under.Paused || under.Ended || !under.BarHidden || under.Menu != MediaMenuKind.None;
        MediaLayout layout = LayoutOf(under, cw, ch, VolumeOpen(under));
        int part = barVisible ? (int)layout.HitTest(lx, ly) : -1;
        bool press = input.Action == PointerAction.Down && input.Button == 0;
        if (under.Menu != MediaMenuKind.None && MediaMenuPointer(under, in input, lx, ly, cw, ch, part == (int)MediaPart.Overflow))
        {
            _mediaTookInput = true;
            _mediaPress |= press;
            return InputOutcome.None;
        }

        if (under.PartHover != part)
        {
            under.PartHover = part;
            under.Touch();
            if (VolumeOpen(under) != layout.VolumeShown)
            {
                // The volume slider opened or closed and moved the buttons: where the pointer is over now is what it hovers.
                layout = LayoutOf(under, cw, ch, VolumeOpen(under));
                part = (int)layout.HitTest(lx, ly);
                under.PartHover = part;
            }
        }

        InputOutcome outcome = InputOutcome.None;
        if (input.Action == PointerAction.Down && input.Button == 0)
        {
            under.PressWasPart = part >= 0;
            // The whole of an audio element, and a video's bar with the gaps between its parts, is the controls' own.
            if (part >= 0 || (barVisible && layout.Covers(lx, ly)))
            {
                _mediaTookInput = _mediaPress = true;
            }

            if (part >= 0 && under.ControlsEnabled && !(part == (int)MediaPart.Fullscreen && under.FullscreenRefused) || part == (int)MediaPart.Overflow)
            {
                under.PartPress = part;
                under.Touch();
                if (part == (int)MediaPart.Timeline)
                {
                    BeginMediaDrag(under, part, layout, lx);
                }
                else if (part == (int)MediaPart.Volume)
                {
                    BeginMediaDrag(under, part, layout, lx);
                }
            }
        }
        else if (input.Action == PointerAction.Up && input.Button == 0 && under.PartPress >= 0)
        {
            int pressed = under.PartPress;
            under.PartPress = -1;
            under.Touch();
            if (pressed == part)
            {
                outcome |= ActivateMediaPart(under, (MediaPart)pressed);
            }
        }

        return outcome;
    }

    private void BeginMediaDrag(HtmlMediaElement m, int part, MediaLayout layout, double lx)
    {
        _mediaDrag = m;
        _mediaDragPart = part;
        m.ScrubbingDrag = true;
        ApplyMediaPointerValue(m, part, layout, lx);
    }

    private InputOutcome ContinueMediaDrag(HtmlMediaElement m, in PointerInput input)
    {
        if (!TryMediaDragLayout(m, out MediaLayout layout))
        {
            EndMediaDrag(m);
            return InputOutcome.None;
        }

        double lx = input.X - _mediaOriginX;
        switch (input.Action)
        {
            case PointerAction.Move:
                ApplyMediaPointerValue(m, _mediaDragPart, layout, lx);
                break;
            case PointerAction.Up:
                ApplyMediaPointerValue(m, _mediaDragPart, layout, lx);
                EndMediaDrag(m);
                break;
            case PointerAction.Cancel:
                EndMediaDrag(m);
                break;
        }

        return InputOutcome.None;
    }

    private bool TryMediaDragLayout(HtmlMediaElement m, out MediaLayout layout)
    {
        bool ok = TryMediaBox(m, out layout, out _, out _);
        return ok;
    }

    private void EndMediaDrag(HtmlMediaElement m)
    {
        m.ScrubbingDrag = false;
        m.PartPress = -1;
        _mediaDrag = null;
        _mediaDragPart = -1;
        m.Touch();
    }

    private static void ApplyMediaPointerValue(HtmlMediaElement m, int part, MediaLayout layout, double lx)
    {
        if (part == (int)MediaPart.Timeline && double.IsFinite(m.Duration))
        {
            m.SeekFromControls(layout.TimelineValue(lx, m.Duration));
        }
        else if (part == (int)MediaPart.Volume)
        {
            double v = layout.VolumeValue(lx);
            m.Muted = v == 0;
            m.Volume = v;
        }
    }

    // What a button of the controls does (the engine's own default actions, HTML §4.8.11.14 user interface).
    private static InputOutcome ActivateMediaPart(HtmlMediaElement m, MediaPart part, bool keyboard = false)
    {
        switch (part)
        {
            case MediaPart.Play:
                if (m.Paused || m.Ended)
                {
                    m.Play();
                }
                else
                {
                    m.Pause();
                }

                break;
            case MediaPart.Mute:
                m.Muted = !m.Muted;
                break;
            case MediaPart.Fullscreen:
                if (!m.FullscreenRefused)
                {
                    _ = m.SetFullscreen(!m.Fullscreen);
                }

                break;
            case MediaPart.Overflow:
                ToggleMediaMenu(m, keyboard);
                break;
        }

        return InputOutcome.None;
    }

    // A click on the picture of a video with controls toggles playback; a click that began on a control already did its work.
    private InputOutcome MediaActivation(Node target)
    {
        if (!IsMediaTag(target) || !_page.Form.TryGetMedia(target, out HtmlMediaElement? m) || !m.IsVideo || !m.Controls)
        {
            return InputOutcome.None;
        }

        bool consumed = m.PressWasPart;
        m.PressWasPart = false;
        if (consumed || !m.ControlsEnabled)
        {
            return InputOutcome.None;
        }

        return ActivateMediaPart(m, MediaPart.Play);
    }

    // ------------------------------------------------------------------ keyboard

    private HtmlMediaElement? FocusedMedia()
    {
        Node f = _focused;
        return !f.IsNull && IsMediaTag(f) && _page.Form.TryGetMedia(f, out HtmlMediaElement? m) && m.Controls ? m : null;
    }

    // Chrome's audio controls tab through the timeline after play (it sits between the time and the volume); a video's timeline is a row of
    // its own below the buttons and comes last (measured on Chrome 156).
    private static readonly MediaPart[] PartOrder = [MediaPart.Play, MediaPart.Timeline, MediaPart.Volume, MediaPart.Mute, MediaPart.Fullscreen, MediaPart.Overflow];
    private static readonly MediaPart[] VideoPartOrder = [MediaPart.Play, MediaPart.Volume, MediaPart.Mute, MediaPart.Fullscreen, MediaPart.Overflow, MediaPart.Timeline];

    private int[] MediaTabStops(HtmlMediaElement m)
    {
        if (!TryMediaBox(m, out MediaLayout l, out _, out _))
        {
            return [];
        }

        var stops = new List<int>(6);
        foreach (MediaPart p in m.IsVideo ? VideoPartOrder : PartOrder)
        {
            if (l.Has(p) && !(p == MediaPart.Fullscreen && m.FullscreenRefused))
            {
                stops.Add((int)p);
            }
        }

        return [.. stops];
    }

    // Tab steps through the controls of a focused media element before it leaves it (Shift+Tab the other way).
    private bool TryMediaTab(bool forward, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        HtmlMediaElement? m = FocusedMedia();
        if (m is null)
        {
            return false;
        }

        int[] stops = MediaTabStops(m);
        int at = Array.IndexOf(stops, m.PartFocus);
        int next;
        if (forward)
        {
            next = at + 1;
            if (next >= stops.Length)
            {
                m.PartFocus = -1;
                m.Touch();
                return false;
            }
        }
        else
        {
            if (m.PartFocus < 0)
            {
                return false;
            }

            next = at - 1;
        }

        m.PartFocus = next >= 0 ? stops[next] : -1;
        m.Touch();
        outcome = InputOutcome.StatesChanged;
        return true;
    }

    // Keyboard on a focused media element or on one of its controls (HTML §4.8.11.14 and the controls' usual keys).
    private bool TryMediaKey(in KeyInput input, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        HtmlMediaElement? m = FocusedMedia();
        if (m is null || !input.Down || (input.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0)
        {
            return false;
        }

        string key = input.Key ?? string.Empty;
        if (m.Menu != MediaMenuKind.None)
        {
            return MediaMenuKey(m, key, out outcome);
        }

        int part = m.PartFocus;
        if (part == (int)MediaPart.Overflow)
        {
            if (key is " " or "Enter")
            {
                outcome |= ActivateMediaPart(m, MediaPart.Overflow, keyboard: true);
                return true;
            }

            return false;
        }

        if (!m.ControlsEnabled && key != "Tab")
        {
            // Nothing is loaded: the keys do nothing, and Space must not scroll the page under a focused element that cannot take it.
            return key is " " or "k" or "Enter" or "ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown" or "Home" or "End";
        }

        double step = 5;
        switch (key)
        {
            case " " or "Enter" when part is >= 0 and not (int)MediaPart.Timeline and not (int)MediaPart.Volume:
                outcome |= ActivateMediaPart(m, (MediaPart)part);
                return true;
            case " " or "k" or "K" when part is -1 or (int)MediaPart.Timeline or (int)MediaPart.Volume:
                outcome |= ActivateMediaPart(m, MediaPart.Play);
                return true;
            case "m" or "M":
                m.Muted = !m.Muted;
                return true;
            case "f" or "F" when m.IsVideo:
                ActivateMediaPart(m, MediaPart.Fullscreen);
                return true;
            case "j" or "J":
                m.SeekFromControls(m.CurrentTime - 10);
                return true;
            case "l" or "L":
                m.SeekFromControls(m.CurrentTime + 10);
                return true;
            case "Home":
                m.SeekFromControls(0);
                return true;
            case "End":
                m.SeekFromControls(double.IsFinite(m.Duration) ? m.Duration : 0);
                return true;
            case "PageUp" or "PageDown" when part == (int)MediaPart.Timeline && double.IsFinite(m.Duration):
                m.SeekFromControls(m.CurrentTime + (key == "PageUp" ? 1 : -1) * m.Duration / 10);
                return true;
            case "ArrowLeft" or "ArrowRight":
            {
                double dir = key == "ArrowRight" ? 1 : -1;
                if (part == (int)MediaPart.Volume)
                {
                    SetVolumeStep(m, dir * 0.1);
                }
                else
                {
                    m.SeekFromControls(m.CurrentTime + (dir * step));
                }

                return true;
            }

            case "ArrowUp" or "ArrowDown":
                SetVolumeStep(m, key == "ArrowUp" ? 0.1 : -0.1);
                return true;
        }

        return false;
    }

    private static void SetVolumeStep(HtmlMediaElement m, double delta)
    {
        double v = Math.Round(Math.Clamp((m.Muted ? 0 : m.Volume) + delta, 0, 1), 2);
        if (v > 0 && m.Muted)
        {
            m.Muted = false;
        }

        m.Volume = v;
        if (v == 0)
        {
            m.Muted = true;
        }
    }

    // Keyboard focus moved: a media element's own focus state, and which control a Shift+Tab arrives at.
    private void MediaFocusMoved(Node old, Node target)
    {
        if (!old.IsNull && IsMediaTag(old) && _page.Form.TryGetMedia(old, out HtmlMediaElement? o))
        {
            o.Focused = false;
            o.PartFocus = -1;
            CloseMediaMenu(o);
            o.Touch();
        }

        if (!target.IsNull && IsMediaTag(target) && _page.Form.TryGetMedia(target, out HtmlMediaElement? n))
        {
            n.Focused = true;
            n.PartFocus = -1;
            if (_focusBackward && n.Controls)
            {
                int[] stops = MediaTabStops(n);
                n.PartFocus = stops.Length > 0 ? stops[^1] : -1;
            }

            n.Touch();
        }
    }

    // ------------------------------------------------------------------ the controls for accessibility and hosts

    /// <summary>
    /// The built-in controls of a <c>video</c> or <c>audio</c> with <c>controls</c>, in keyboard order, so an accessibility tree can list them as
    /// children (HTML-AAM: buttons and sliders). The controls are painted, not elements, so this is the only place they exist as objects.
    /// </summary>
    /// <param name="element">A media element.</param>
    /// <returns>
    /// The controls that show at the element's current size, and after them the entries of the overflow menu while it is open (role
    /// <c>menuitem</c>; the bounds are the part of the row inside the menu's panel, empty for a row scrolled out of it). Empty when the element
    /// has no controls.
    /// </returns>
    public IReadOnlyList<MediaControlInfo> GetMediaControls(Node element)
    {
        FlushPending();
        HtmlMediaElement? m = GetMedia(element);
        if (m is null || !TryMediaBox(m, out MediaLayout l, out double left, out double top))
        {
            return [];
        }

        bool disabled = !m.ControlsEnabled;
        double d = m.Duration;
        bool known = double.IsFinite(d) && d >= 0;
        string kind = m.IsVideo ? "video" : "audio";
        MediaLayout full = LayoutOf(m, l.W, l.H, true);
        var list = new List<MediaControlInfo>(6);
        Rect At(MediaRect r) => new(left + r.X, top + r.Y, r.W, r.H);
        bool Focus(MediaPart p) => m.PartFocus == (int)p;
        if (l.HasPlay)
        {
            list.Add(new MediaControlInfo(MediaControlKind.PlayPause, "button", m.Paused || m.Ended ? "play" : "pause", string.Empty, 0, 0, 0, At(l.Play), Focus(MediaPart.Play), disabled));
        }

        if (l.HasMute)
        {
            double vol = m.Muted ? 0 : m.Volume;
            list.Add(new MediaControlInfo(MediaControlKind.Volume, "slider", kind + " volume", string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}%", (int)Math.Round(vol * 100)), 0, 1, vol, At(full.VolumeHit), Focus(MediaPart.Volume), disabled));
            list.Add(new MediaControlInfo(MediaControlKind.Mute, "button", m.Muted ? "unmute" : "mute", string.Empty, 0, 0, 0, At(l.Mute), Focus(MediaPart.Mute), disabled));
        }

        if (l.HasFullscreen)
        {
            list.Add(new MediaControlInfo(MediaControlKind.Fullscreen, "button", m.Fullscreen ? "exit full screen" : "enter full screen", string.Empty, 0, 0, 0, At(l.Fullscreen), Focus(MediaPart.Fullscreen), disabled || m.FullscreenRefused));
        }

        if (l.HasOverflow)
        {
            list.Add(new MediaControlInfo(MediaControlKind.MoreOptions, "button", "show more media controls", string.Empty, 0, 0, 0, At(l.Overflow), Focus(MediaPart.Overflow), false));
        }

        if (l.HasTimeline)
        {
            string text = known ? HtmlMediaElement.FormatTime(m.CurrentTime) + " of " + HtmlMediaElement.FormatTime(d) : HtmlMediaElement.FormatTime(m.CurrentTime);
            list.Add(new MediaControlInfo(MediaControlKind.Timeline, "slider", kind + " time scrubber", text, 0, known ? d : 0, m.CurrentTime, At(l.TimelineHit), Focus(MediaPart.Timeline), disabled));
        }

        AddMediaMenuControls(m, l, left, top, list);
        return list;
    }

    /// <summary>Does what a person does with one of a media element's controls (the action an accessibility client asks for): press a button, or move a slider.</summary>
    /// <param name="element">A media element with controls.</param>
    /// <param name="kind">The control.</param>
    /// <param name="value">For a slider, the new value (seconds for the timeline, 0 to 1 for the volume); for <see cref="MediaControlKind.PlaybackRate"/>, one of the listed rates; ignored otherwise.</param>
    /// <returns>
    /// False when the element has no controls, the control is disabled or the value is not one it takes. The overflow button and the menu's
    /// entries work without data, and an entry the element offers works whether or not the menu is open.
    /// </returns>
    public bool PerformMediaControl(Node element, MediaControlKind kind, double value = double.NaN)
    {
        HtmlMediaElement? m = GetMedia(element);
        if (m is null || !m.Controls)
        {
            return false;
        }

        if (kind is MediaControlKind.MoreOptions or MediaControlKind.PlaybackSpeed or MediaControlKind.PictureInPicture or MediaControlKind.PlaybackRate)
        {
            return PerformMediaMenu(m, kind, value);
        }

        if (!m.ControlsEnabled)
        {
            return false;
        }

        switch (kind)
        {
            case MediaControlKind.PlayPause:
                ActivateMediaPart(m, MediaPart.Play);
                return true;
            case MediaControlKind.Mute:
                ActivateMediaPart(m, MediaPart.Mute);
                return true;
            case MediaControlKind.Fullscreen:
                return m.IsVideo && !m.FullscreenRefused && m.SetFullscreen(!m.Fullscreen);
            case MediaControlKind.Timeline when !double.IsNaN(value):
                m.SeekFromControls(value);
                return true;
            case MediaControlKind.Volume when value is >= 0 and <= 1:
                m.Volume = value;
                m.Muted = value == 0;
                return true;
            default:
                return false;
        }
    }

    // The controls of a playing video go away three seconds after the pointer stopped over it (the bar's idle timeout).
    private void AdvanceMedia(double nowMs)
    {
        if (_page.Form.MediaCount == 0)
        {
            return;
        }

        foreach (HtmlMediaElement m in _page.Form.MediaElements)
        {
            if (m.IsVideo && m.PointerInside && !m.BarHidden && m.IsPlaying && !m.ScrubbingDrag && m.PartFocus < 0 && m.Menu == MediaMenuKind.None && nowMs - m.LastMoveTime >= 3000)
            {
                m.BarHidden = true;
                m.Touch();
            }
        }
    }

    private void DisposeMedia()
    {
        foreach (HtmlMediaElement m in new List<HtmlMediaElement>(_page.Form.MediaElements))
        {
            m.Dispose();
        }
    }
}
