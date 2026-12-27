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
    // each scroll container live in the box tree and stay as they are for a whole pass: a box that wants others says so when it closes and
    // again once its positioned boxes are placed, what it said last counts when the pass ends (NextBars), and the layout is run again
    // from scratch until a pass changes none (bounded). Content that fits without a bar but not with one keeps the bar it has
    // (as browsers do), so the result can depend on the bars a box started with; that is the only case.
    // ---------------------------------------------------------------------------------------------------------------------

    // Once the size of its scrollport stands, a scroll container settles in at most four passes: the bars of the layout before go, one bar is
    // found, then the other, and the last pass finds nothing missing. A container inside another starts over when the bars around it narrow it,
    // so nested ones can need more. Pages whose bars never agree end with the last pass.
    private const int MaxScrollbarPasses = 8;

    private bool _sbOn;
    private int _sbPass;
    private int[] _sbStamp = [];
    private byte[] _sbWant = [];
    private int[] _sbTouched = new int[16];
    private int _sbTouchedCount;
    private byte _sbViewportAtStart;

    // Per box and layout: the size its scrollport had when it was laid out without automatic bars, and the bars that were found missing since then.
    private int[] _sbClimbRun = [];
    private (double W, double H)[] _sbClimbPort = [];
    private byte[] _sbFound = [];
    private int _sbRun;

    // Per box, from one layout to the next: the scrollport its automatic bars were last accepted in.
    private (double W, double H)[] _sbHeld = [];

    // Per box and pass, beside what it wants: the size of its scrollport without automatic bars, and the bars it has whatever its content is.
    private (double W, double H)[] _sbPort = [];
    private byte[] _sbBase = [];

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
            Array.Clear(_sbClimbRun);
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
            _sbWant = new byte[n];
            _sbPort = new (double W, double H)[n];
            _sbBase = new byte[n];
            Array.Resize(ref _sbClimbRun, n);
            Array.Resize(ref _sbClimbPort, n);
            Array.Resize(ref _sbFound, n);
            Array.Resize(ref _sbHeld, n);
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

    private static bool GuessHeld(BoxTree boxes, in LayoutInput input, FragmentTree output)
    {
        if (output.Count > 0 && output.OverflowOf(0).Bottom + output.BorderBoxOf(0).Y > input.AvailableHeight * 1.25)
        {
            return true;
        }

        boxes.ViewportBars = 0;
        return false;
    }

    // Notes the bars a scroll container wants once its content is laid out. They are not written before the pass ends (ScrollbarsEndPass): what is
    // still to be placed in the box, its positioned boxes above all, has to find the bars its content was laid out with. Bars taken away here because
    // the content in flow fits, and wanted again once a positioned box is seen to reach out, would have that box placed as if there were none.
    private void SetBars(int box, byte want, byte always, (double W, double H) port)
    {
        if (_sbStamp[box] != _sbPass)
        {
            byte had = _boxes.BarsOf(box);
            if (had == want)
            {
                // A bar left by an earlier layout stands while the content calls for it, but it also takes the room that makes the content call
                // for it: text that fits in two lines takes three beside the bar. In a scrollport that has grown since, the bars are found again
                // from none, as on a fresh page.
                (double heldW, double heldH) = _sbHeld[box];
                bool grown = had != always && _sbClimbRun[box] != _sbRun && (port.W > heldW + 0.001 || port.H > heldH + 0.001);
                _sbHeld[box] = port;
                if (!grown)
                {
                    return;
                }

                want = always;
            }

            _sbStamp[box] = _sbPass;
            if (_sbTouchedCount == _sbTouched.Length)
            {
                Array.Resize(ref _sbTouched, _sbTouchedCount * 2);
            }

            _sbTouched[_sbTouchedCount++] = box;
        }

        _sbWant[box] = want;
        _sbBase[box] = always;
        _sbPort[box] = port;
    }

    // The bars a box gets for the next pass, from those it had in this one and those its content calls for in the room they leave. A bar changes that room, and
    // what is as wide as the box, or stands at its edge, follows: content can overflow without bars, ask for a second one beside the first, and fit once both are
    // there. So a layout goes one way only. From a pass without automatic bars on, each bar found missing is added and none is taken away while the scrollport
    // keeps its size. The bars a layout starts with, left by the one before, stand when the content calls for just those; else they all go and are found again
    // the same way, so that an edited page ends with the bars of a fresh one.
    private byte NextBars(int box, byte had, byte want)
    {
        if (had == want)
        {
            return had;
        }

        if (_boxes.HoldScrollbars)
        {
            return (byte)(had | want);
        }

        bool since = _sbClimbRun[box] == _sbRun;
        if (!since && had != _sbBase[box])
        {
            return _sbBase[box];
        }

        if (!since || !SameRoom(box, had))
        {
            // The first pass without automatic bars, or another size of the scrollport (bars around the box came or went): what was found before is of another room.
            (_sbClimbRun[box], _sbClimbPort[box], _sbFound[box]) = (_sbRun, _sbPort[box], 0);
        }

        _sbFound[box] |= want;
        return _sbFound[box];
    }

    // Whether the scrollport of the box is the one it had without automatic bars. A box sized by its content is larger by the bars it has got since.
    private bool SameRoom(int box, byte had)
    {
        ref readonly ComputedValues v = ref _boxes.Make(box).Values;
        int own = had & ~_sbBase[box];
        (double w, double h) = _sbPort[box];
        (double cw, double ch) = _sbClimbPort[box];
        return (w == cw || ((own & ScrollbarBits.Vertical) != 0 && Math.Abs(w - ScrollbarBits.Width(in v) - cw) < 0.001))
            && (h == ch || ((own & ScrollbarBits.Horizontal) != 0 && Math.Abs(h - ScrollbarBits.Height(in v) - ch) < 0.001));
    }

    // After a pass: the viewport's bars follow the root's overflow, and each box gets the bars it wants; true when any of them differ from what the pass was
    // laid out with. The boxes whose bars changed are left in _sbTouched.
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
            // A locked initial containing block is not narrowed by the bars, so bars would hold each other up: none when all fits without them.
            bool fits = input.LockedIcb is not null && vox != OverflowKind.Scroll && voy != OverflowKind.Scroll
                && !ScrollRange.Overflows(ov.Right, input.AvailableWidth) && !ScrollRange.Overflows(ov.Bottom, input.AvailableHeight);
            boxes.ViewportBars = fits ? (byte)0 : ScrollbarBits.Desired(vox, voy, barWidth, barHeight, ScrollRange.Overflows(ov.Bottom, clientH), exceedsX);
        }
        else
        {
            boxes.ViewportBars = 0;
        }

        bool changed = boxes.ViewportBars != _sbViewportAtStart;
        int kept = 0;
        for (int i = 0; i < _sbTouchedCount; i++)
        {
            int b = _sbTouched[i];
            byte had = boxes.BarsOf(b), next = NextBars(b, had, _sbWant[b]);
            if (next != had)
            {
                boxes.SetBars(b, next);
                _sbTouched[kept++] = b;
            }
        }

        _sbTouchedCount = kept;
        return changed || kept > 0;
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
        return new LayoutInput(Math.Max(0, w), double.IsNaN(h) ? h : Math.Max(0, h), input.Fonts) { Reuse = input.Reuse, Scrollbars = input.Scrollbars, LockedIcb = input.LockedIcb };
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
        bool fitsWithoutBars = !ScrollRange.Overflows(reachY, portH) && !ScrollRange.Overflows(reachX - (rtl ? stableR : stableL), portW - stableL - stableR);
        bool exceedsY = !fitsWithoutBars && ScrollRange.Overflows(reachY, portH - (up ? 0 : t.GutB));
        bool exceedsX = !fitsWithoutBars && ScrollRange.Overflows(reachX - (rtl ? t.GutR : t.GutL), portW - t.GutL - t.GutR);
        (double barW, double barH) = (ScrollbarBits.Width(in v), ScrollbarBits.Height(in v));
        SetBars(t.Box, ScrollbarBits.Desired(v.OverflowX, v.OverflowY, barW, barH, exceedsY, exceedsX), ScrollbarBits.Desired(v.OverflowX, v.OverflowY, barW, barH, false, false), (portW, portH));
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
        bool fitsWithoutBars = !ScrollRange.Overflows(reachY, portH) && !ScrollRange.Overflows(reachX - (rtl ? stableR : stableL), portW - stableL - stableR);
        bool exceedsY = !fitsWithoutBars && ScrollRange.Overflows(reachY, portH - (up ? 0 : gb));
        bool exceedsX = !fitsWithoutBars && ScrollRange.Overflows(reachX - (rtl ? gr : gl), portW - gl - gr);
        (double barW, double barH) = (ScrollbarBits.Width(in v), ScrollbarBits.Height(in v));
        SetBars(boxIndex, ScrollbarBits.Desired(v.OverflowX, v.OverflowY, barW, barH, exceedsY, exceedsX), ScrollbarBits.Desired(v.OverflowX, v.OverflowY, barW, barH, false, false), (portW, portH));
    }
}
