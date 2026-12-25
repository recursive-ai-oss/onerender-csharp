using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // ---------------------------------------------------------------------------------------------------------------------
    // Scrollbars (CSS Overflow 3 §3, CSS Scrollbars 1).
    //
    // A classic scrollbar is a gutter between the border and the content: it takes room from the content box, not from the border box,
    // so a box with a specified size keeps its size. Whether a box has bars depends on its overflow property and, for `auto`, on whether
    // its content extends beyond its scrollport, which is only known once the content is laid out under the bars it has. The bars of
    // each scroll container live in the box tree; a box that closes wanting different bars writes them there, and the layout is run
    // again from scratch until a pass changes none (bounded). Content that fits without a bar but not with one keeps the bar it has
    // (as browsers do), so the result can depend on the bars a box started with; that is the only case.
    // ---------------------------------------------------------------------------------------------------------------------

    private const int MaxScrollbarPasses = 4;

    private bool _sbOn;
    private int _sbPass;
    private int[] _sbStamp = [];
    private byte[] _sbStart = [];
    private int[] _sbTouched = new int[16];
    private int _sbTouchedCount;
    private byte _sbViewportAtStart;

    // Per box, for one layout: the size of the scrollport in which its content was seen not to fit while no bar stood at its side.
    private int[] _sbFullRun = [];
    private (double W, double H)[] _sbFullPort = [];
    private int _sbRun;

    private void ScrollbarsBegin(BoxTree boxes, in LayoutInput input)
    {
        _sbOn = input.Scrollbars == ScrollbarMode.Classic && !boxes.Root.IsNull;
        if (!_sbOn)
        {
            boxes.ViewportBars = 0;
            return;
        }

        if (++_sbRun == int.MaxValue)
        {
            Array.Clear(_sbFullRun);
            _sbRun = 1;
        }
    }

    private void ScrollbarsBeginPass(BoxTree boxes, int pass)
    {
        _sbTouchedCount = 0;
        _sbViewportAtStart = boxes.ViewportBars;
        if (!_sbOn)
        {
            return;
        }

        if (_sbStamp.Length < boxes.Count)
        {
            int n = boxes.Count + (boxes.Count / 2) + 1;
            _sbStamp = new int[n];
            _sbStart = new byte[n];
            Array.Resize(ref _sbFullRun, n);
            Array.Resize(ref _sbFullPort, n);
            _sbPass = 0;
        }

        if (++_sbPass == int.MaxValue)
        {
            Array.Clear(_sbStamp);
            _sbPass = 1;
        }
    }

    // Most pages of any size are longer than the viewport, so their first layout is thrown away once the viewport's scrollbar narrows
    // it. A large page that is laid out for the first time therefore starts with that bar. The guess stands only when the content turns
    // out so much longer than the viewport that the bar's width could not decide it; otherwise the layout starts again without it.
    private const int GuessFromBoxes = 1000;

    // Off only for the test that compares the two.
    internal static bool GuessViewportBars { get => !t_guessViewportBarsOff; set => t_guessViewportBarsOff = !value; }

    [System.ThreadStatic]
    private static bool t_guessViewportBarsOff;

    private bool GuessViewportBar(BoxTree boxes, in LayoutInput input)
    {
        if (!GuessViewportBars || !_sbOn || boxes.ViewportBars != 0 || boxes.Count < GuessFromBoxes
            || input.Reuse && _memoValid && ReferenceEquals(_memoBoxes, boxes)
            || !(input.AvailableWidth > 0 && input.AvailableHeight > 0 && double.IsFinite(input.AvailableHeight)))
        {
            return false;
        }

        ViewportOverflow.Resolve(boxes, out _, out OverflowKind overflowY, out _);
        if (overflowY != OverflowKind.Auto || ScrollbarBits.ViewportSize(boxes).Width <= 0 || ScrollsInside(boxes.Root, input.AvailableHeight))
        {
            return false;
        }

        boxes.ViewportBars = ScrollbarBits.Vertical;
        return true;
    }

    // How far below the root, and through how many boxes, the guess looks for a page that scrolls inside itself.
    private const int ShellDepth = 4, ShellBoxes = 64;

    // A page laid out as an application scrolls a box of its own instead of the viewport: one near the root that has overflow to scroll
    // and takes its height, or a box around it does, from a specified height of at least half the viewport. Such a page rarely has a
    // viewport scrollbar, however many boxes it holds.
    internal static bool ScrollsInside(Box root, double viewportHeight)
    {
        int budget = ShellBoxes;
        return Look(root, 0, false, !root.Values.Height.IsAuto, viewportHeight, ref budget);

        // tall: a box from here up has such a height; chain: every box from here up has a height, so a percentage means something.
        static bool Look(Box box, int depth, bool tall, bool chain, double viewportHeight, ref int budget)
        {
            for (Box child = box.FirstChild; !child.IsNull && budget > 0; child = child.NextSibling)
            {
                budget--;
                if (child.Kind != BoxKind.Container)
                {
                    continue;
                }

                ref readonly ComputedValues v = ref child.Values;
                Length h = v.Height;
                // The first level is the body, whose height and overflow are those of the page.
                bool own = depth > 0 && (h.IsPx && h.Value >= viewportHeight / 2 || h.Kind == LengthKind.Percent && chain && h.Value >= 50);
                if (depth > 0 && (tall || own) && v.OverflowY is OverflowKind.Auto or OverflowKind.Scroll)
                {
                    return true;
                }

                if (depth + 1 < ShellDepth && Look(child, depth + 1, tall || own, chain && !h.IsAuto, viewportHeight, ref budget))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private bool GuessHeld(BoxTree boxes, in LayoutInput input, FragmentTree output)
    {
        if (output.Count > 0 && output.OverflowOf(0).Bottom + output.BorderBoxOf(0).Y > input.AvailableHeight * 1.25)
        {
            return true;
        }

        boxes.ViewportBars = 0;
        for (int i = 0; i < _sbTouchedCount; i++)
        {
            boxes.SetBars(_sbTouched[i], _sbStart[_sbTouched[i]]);
        }

        return false;
    }

    // Writes the bars a scroll container wants once its content is laid out; remembers what the box had when the pass began.
    private void SetBars(int box, byte want)
    {
        byte have = _boxes.BarsOf(box);
        if (have == want)
        {
            return;
        }

        if (_sbStamp[box] != _sbPass)
        {
            _sbStamp[box] = _sbPass;
            _sbStart[box] = have;
            if (_sbTouchedCount == _sbTouched.Length)
            {
                Array.Resize(ref _sbTouched, _sbTouchedCount * 2);
            }

            _sbTouched[_sbTouchedCount++] = box;
        }

        _boxes.SetBars(box, want);
    }

    // After a pass: the viewport's bars follow the root's overflow; true when any box's bars (or the viewport's) differ from what the pass started with.
    private bool ScrollbarsEndPass(BoxTree boxes, in LayoutInput input, FragmentTree output)
    {
        if (!_sbOn)
        {
            return false;
        }

        if (output.Count > 0 && input.AvailableWidth > 0 && input.AvailableHeight > 0 && double.IsFinite(input.AvailableHeight))
        {
            ViewportOverflow.Resolve(boxes, out OverflowKind vox, out OverflowKind voy, out _);
            ref readonly ComputedValues rv = ref boxes.Root.Values;
            (double barWidth, double barHeight) = ScrollbarBits.ViewportSize(boxes);
            byte used = boxes.ViewportBars;
            // The root's overflow is in the root's own space; its margins put that space away from the canvas origin.
            Rect rootBox = output.BorderBoxOf(0);
            Rect ov = output.OverflowOf(0);
            ov = new Rect(ov.X + rootBox.X, ov.Y + rootBox.Y, ov.Width, ov.Height);
            ScrollbarBits.ViewportGutters(boxes, used, out double vgl, out double vgr, out double vgb);
            double clientW = input.AvailableWidth - vgl - vgr;
            double clientH = input.AvailableHeight - vgb;
            // A page that starts at the right edge (a right-to-left direction) can only be scrolled toward the left.
            bool exceedsX = ViewportOverflow.StartsAtRight(boxes)
                ? ScrollRange.Overflows(vgl + clientW - ov.X, clientW)
                : ScrollRange.Overflows(ov.Right, clientW);
            boxes.ViewportBars = ScrollbarBits.Desired(vox, voy, barWidth, barHeight, ScrollRange.Overflows(ov.Bottom, clientH), exceedsX);
        }
        else
        {
            boxes.ViewportBars = 0;
        }

        bool changed = boxes.ViewportBars != _sbViewportAtStart;
        for (int i = 0; i < _sbTouchedCount && !changed; i++)
        {
            int b = _sbTouched[i];
            changed = boxes.BarsOf(b) != _sbStart[b];
        }

        return changed;
    }

    // The initial containing block without the viewport's scrollbars.
    private LayoutInput ViewportAdjusted(BoxTree boxes, in LayoutInput input)
    {
        boxes.ViewportGutterLeft = boxes.ViewportGutterRight = 0;
        if (!_sbOn)
        {
            return input;
        }

        ScrollbarBits.ViewportGutters(boxes, boxes.ViewportBars, out double gl, out double gr, out double gb);
        boxes.ViewportGutterLeft = gl;
        boxes.ViewportGutterRight = gr;
        if (gl == 0 && gr == 0 && gb == 0)
        {
            return input;
        }

        double w = input.AvailableWidth - gl - gr;
        double h = input.AvailableHeight - gb;
        return new LayoutInput(Math.Max(0, w), double.IsNaN(h) ? h : Math.Max(0, h), input.Fonts) { Reuse = input.Reuse, Scrollbars = input.Scrollbars };
    }

    // At close: the scroll container's content against its scrollport, under the gutters it was laid out with.
    private void ObserveScrollbars(in Frame t, double borderBoxHeight)
    {
        // A trial layout (a flex item measured before its size is fixed) is undone, and what it saw is not the box's real layout: its
        // content may be sized differently (an unclamped height, another width). Letting it write the bars would clear the bar a real
        // layout of the box needs, and the real layout would then run without the gutter while the box tree still records the bar.
        if (_trialNesting > 0)
        {
            return;
        }

        ref readonly ComputedValues v = ref _boxes.Make(t.Box).Values;
        if (!ScrollbarBits.Applies(in v))
        {
            return;
        }

        Insets border = _out.BorderOf(t.Frag);
        // Content that stays inside the padding box needs no bar, even when it reaches into the padding (a negative end margin lets a
        // child's border edge sit there). A bar the box has now takes room, and content that fits only without that room would keep
        // it alive for as long as it is there; a fresh layout, which starts without bars, would not have it. So when the content fits
        // the scrollport the box has without its automatic bars (the padding box less the gutters `scrollbar-gutter: stable` keeps
        // anyway), no automatic bar stays, and an incremental layout gives what a fresh one gives. Content that does not fit it keeps
        // the bars it needs under the room they leave, as a fresh layout arrives at them one after the other.
        ScrollbarBits.Gutters(in v, 0, out double stableL, out double stableR, out _);
        ScrollRange.HorizontalOrigin(in v, _boxes.Make(t.Box).Context == FormattingContext.Flex, out bool rtl, out bool up);
        double portW = t.W - border.Left - border.Right;
        double portH = borderBoxHeight - border.Top - border.Bottom;
        double reachX = rtl ? t.W - border.Right - t.OvL : t.OvR - border.Left;
        double reachY = up ? borderBoxHeight - border.Bottom - t.OvT : t.OvB - border.Top;
        bool fitsWithoutBars = FitsWithoutBars(t.Box, !ScrollRange.Overflows(reachY, portH) && !ScrollRange.Overflows(reachX - (rtl ? stableR : stableL), portW - stableL - stableR),
            t.GutL <= stableL && t.GutR <= stableR, (portW, portH));
        bool exceedsY = !fitsWithoutBars && ScrollRange.Overflows(reachY, portH - (up ? 0 : t.GutB));
        bool exceedsX = !fitsWithoutBars && ScrollRange.Overflows(reachX - (rtl ? t.GutR : t.GutL), portW - t.GutL - t.GutR);
        SetBars(t.Box, ScrollbarBits.Desired(v.OverflowX, v.OverflowY, ScrollbarBits.Width(in v), ScrollbarBits.Height(in v), exceedsY, exceedsX));
    }

    // Whether the content is taken to fit the scrollport the box has without automatic bars. Content laid out beside a bar can seem to,
    // when it is as wide as its box and a little more (an offset or a transform): it follows the narrower width. So once it has been seen
    // not to fit with no bar at the side, in a scrollport of this size, it does not fit for the rest of the layout, or the bars would come
    // and go from pass to pass.
    private bool FitsWithoutBars(int box, bool fits, bool noSideBar, (double W, double H) port)
    {
        if (!noSideBar)
        {
            return fits && !(_sbFullRun[box] == _sbRun && _sbFullPort[box] == port);
        }

        if (!fits)
        {
            _sbFullRun[box] = _sbRun;
            _sbFullPort[box] = port;
        }

        return fits;
    }

    // Overflow 3 §2.2: an absolutely positioned descendant is placed after its containing block has closed, so the bars the box wants are
    // judged again once that overflow is added; the layout passes repeat when they change.
    private void ObserveScrollbarsAfterAbsolutes(int frag)
    {
        if (!_sbOn || _trialNesting > 0)
        {
            return;
        }

        int boxIndex = _out.BoxOf(frag);
        if (boxIndex < 0)
        {
            return;
        }

        ref readonly ComputedValues v = ref _boxes.Make(boxIndex).Values;
        if (!ScrollbarBits.Applies(in v) || boxIndex == _vpSource || v.OverflowX == OverflowKind.Visible && v.OverflowY == OverflowKind.Visible)
        {
            return;
        }

        Insets border = _out.BorderOf(frag);
        Rect bb = _out.BorderBoxOf(frag);
        Rect ov = _out.OverflowOf(frag);
        ScrollbarBits.GuttersOf(_boxes, boxIndex, in v, out double gl, out double gr, out double gb);
        ScrollRange.HorizontalOrigin(in v, _boxes.Make(boxIndex).Context == FormattingContext.Flex, out bool rtl, out bool up);
        ScrollbarBits.Gutters(in v, 0, out double stableL, out double stableR, out _);
        double portW = bb.Width - border.Left - border.Right;
        double portH = bb.Height - border.Top - border.Bottom;
        double reachX = rtl ? bb.Width - border.Right - ov.X : ov.Right - border.Left;
        double reachY = up ? bb.Height - border.Bottom - ov.Y : ov.Bottom - border.Top;
        bool fitsWithoutBars = FitsWithoutBars(boxIndex, !ScrollRange.Overflows(reachY, portH) && !ScrollRange.Overflows(reachX - (rtl ? stableR : stableL), portW - stableL - stableR),
            gl <= stableL && gr <= stableR, (portW, portH));
        bool exceedsY = !fitsWithoutBars && ScrollRange.Overflows(reachY, portH - (up ? 0 : gb));
        bool exceedsX = !fitsWithoutBars && ScrollRange.Overflows(reachX - (rtl ? gr : gl), portW - gl - gr);
        SetBars(boxIndex, ScrollbarBits.Desired(v.OverflowX, v.OverflowY, ScrollbarBits.Width(in v), ScrollbarBits.Height(in v), exceedsY, exceedsX));
    }
}
