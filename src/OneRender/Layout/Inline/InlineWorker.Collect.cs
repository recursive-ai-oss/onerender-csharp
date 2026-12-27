using System.Globalization;
using System.Threading;
using OneFont;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

/// <summary>
/// The state and algorithm for laying out one inline formatting context (one block container's inline content as one paragraph).
/// Split over several files: collection and white space (this file), shaping and break opportunities, the line scanner, and
/// line construction with fragments.
/// </summary>
internal sealed partial class InlineWorker
{
    // Per-character flags of the processed paragraph text.
    private const byte CfCollapsible = 1; // a U+0020 produced by collapsible white space; removed at line start and end (CSS Text 3 §4.1.2)
    private const byte CfPreserved = 2;   // a preserved U+0020; hangs at the end of a wrapping line unless break-spaces
    private const byte CfShy = 4;         // a soft hyphen (U+00AD, removed from the text) follows this character
    private const byte CfWordSep = 8;     // a word-separator character, which word-spacing and justification act on (CSS Text 3 §8.1)
    private const byte CfMarkerEnd = 32;  // the last character of an inside marker: no break may follow it (CSS Lists 3 section 3.1)
    private const byte CfBreakSpace = 16; // a preserved space under break-spaces: a break may follow every one
    private const byte CfWbr = 128;      // the zero width space of a wbr element: transparent to the removal of trailing spaces (CSS Text 3 §4.1.2)
    private const byte CfNoLs = 64;       // a letter of a cursive script: letter-spacing is not applied after it (CSS Text 3 section 8.2)

    // Bounds checked before the work they guard.
    private const int MaxChars = 1 << 22;     // processed characters of one paragraph; more are dropped
    private const int MaxChunk = 1024;        // longest text shaped as one run, so the shaped-run cache can hold every run

    internal enum EK : byte
    {
        Text,
        Open,
        Close,
        Atomic,
        Tab,
        Newline,
        Float,
    }

    [Flags]
    internal enum EF : ushort
    {
        None = 0,
        Wrap = 1,
        Emergency = 2,
        EmergencyMeasure = 4,
        Rtl = 8,
        Br = 16,
        NoEdge = 64,
        Abs = 128,

    }

    internal struct Elem
    {
        public EK Kind;
        public EF Flags;
        public byte Level;
        public int Box;      // text box, inline box, atomic box or line-break box
        public int Owner;    // the inline box whose fragment holds this (the container's own index when none)
        public int Start;    // first character in the paragraph text
        public int Len;
        public double W;     // Open/Close: margin + border + padding; Atomic: margin-box width; Tab: width of one tab stop unit
        public double W2;    // Atomic in measuring: max-content contribution (W holds min-content)
        public double Outer; // Open/Close: the margin part of W
        public double H;     // Atomic: margin-box height
        public double Base;  // Atomic: distance from the margin-box top to the baseline
        public double Ml;    // Atomic: left margin
        public double Mt;    // Atomic: top margin
        public double Ls;    // letter-spacing
        public double Ws;    // word-spacing in px
        public int Frag;     // Atomic: fragment index, -1 when none
        public double Tail;  // Text: kerning with the first character of the text that follows in another inline box, added to the last cluster's advance
        public bool OutMarker; // Open: an outside list marker, which takes no room in the line (its content ends where the line starts); Atomic: the same for an atomic marker
        public double Dx;    // Atomic outside marker: how far left of its place in the line the box is drawn
        public double Over;  // Atomic: how much of the box above its base row is annotation, which the line's height ignores (ruby, CSS Ruby 1 section 3.6)
        public double RubyUnder; // after the move: how far the column's under annotation reaches below the base content area plus its half-leading
        public double RubyTop; // after the move: the column's top to its base row's top
        public bool RubyMoved; // the column's annotation rows were already moved against the base content area
        public bool NoLine;  // Atomic ruby column whose base row holds no line: it sits on the strut of the box around it
        public double Under; // Atomic: the same below the base row
        public bool Leader;  // Text: a leader (GCPM 3 section 3), a repeated pattern that fills the room left on its line
    }

    private struct CFrame
    {
        public int Box;
        public int Next;
    }

    private BoxTree _boxes = null!;
    private IFontProvider _fonts = null!;
    private IAtomicInlineHost? _host;
    private CancellationToken _ct;
    private Box _container;
    private FragmentTree _out = null!;
    private Fragment _parent;
    private double _availW;
    private InlineLayoutRequest _req;
    private bool _layout;
    private int _tick;

    // Paragraph text after white-space processing, with per-character data.
    private char[] _t = new char[256];
    private int[] _src = new int[256];
    private byte[] _cf = new byte[256];
    private float[] _asp = new float[256]; // extra advance after each character from text-autospace (CSS Text 4 section 8.4)
    private byte[] _lv = new byte[256];
    private byte[] _opp = new byte[257];
    private byte[] _soft = new byte[257]; // 1 where keep-all suppressed a break that may still be used when a line has no other
    private byte[] _gs = new byte[257];
    private int _n;
    private bool _prevSpace;
    private bool _spaceWraps; // whether the last collapsible space could be broken after
    // When _cTo is not negative, AddText collects only [_cFrom, _cTo) of its box's text: a window of hard lines laid out alone.
    private int _cFrom;
    private int _cTo = -1;
    private int _segPos = -1; // index of the space a collapsed segment break put in the text, while it is the last character
    private int _paraLevel;
    private readonly Dictionary<int, int> _shyBox = []; // character before a soft hyphen -> the text box the soft hyphen is in
    private readonly Dictionary<int, int> _shySrc = []; // character before a soft hyphen -> the soft hyphen's offset in its own text box
    private bool[] _paraRtl = new bool[16]; // per character: whether its paragraph resolved right-to-left (unicode-bidi: plaintext)

    private Elem[] _raw = new Elem[32];
    private int _rawN;
    private Elem[] _el = new Elem[32];
    private ShapedText?[] _shaped = new ShapedText?[32];
    private int _elN;
    private CFrame[] _cs = new CFrame[16];
    private int _sp;
    private int[] _bdepth = [];

    // ------------------------------------------------------------------ collection

    private ref readonly ComputedValues V(int box) => ref _boxes.Make(box).Values;

    private void ResetState(Box container, IFontProvider fonts, IAtomicInlineHost? host, bool layout, CancellationToken ct)
    {
        ReturnBorrowed();
        _besideFloat = false;
        _fit = 1;
        _fitN = 0;
        _boxes = container.Tree!;
        _container = container;
        _fonts = fonts;
        _host = host;
        _ct = ct;
        _layout = layout;
        _n = 0;
        _wstN = 0;
        _shyBox.Clear();
        _shySrc.Clear();
        _hasMarkerEnd = false;
        _rawN = 0;
        _elN = 0;
        _prevSpace = false;
        _cFrom = 0;
        _cTo = -1;
        _tick = 0;
        _widthBound = false;
        if (_bdepth.Length < _boxes.Count)
        {
            _bdepth = new int[Math.Max(_boxes.Count, _bdepth.Length * 2)];
        }
    }

    private void GrowText(int need)
    {
        if (need <= _t.Length)
        {
            return;
        }

        int size = (int)Math.Min(Array.MaxLength, Math.Max((long)_t.Length * 2, need));
        Array.Resize(ref _t, size);
        Array.Resize(ref _src, size);
        Array.Resize(ref _cf, size);
        Array.Resize(ref _asp, size);
        Array.Resize(ref _tr, size);
        Array.Resize(ref _lv, size);
        _opp = new byte[size + 1];
        _soft = new byte[size + 1];
        _gs = new byte[size + 1];
    }

    // CSS Text 3 section 4.1.2: a collapsed segment break is removed when the character before or after it is a zero width space, or when
    // both neighbours are East Asian fullwidth, wide or halfwidth and neither is Hangul. Default-ignorable characters (variation
    // selectors, directional marks, joiners) are looked through.
    private bool SegmentBreakRemoved(ReadOnlySpan<char> s, int i)
    {
        int before = _n - 2; // the character before the break's space
        while (before >= 0)
        {
            if (IsDefaultIgnorable(_t[before]))
            {
                before--;
            }
            else if (char.IsLowSurrogate(_t[before]) && before > 0 && _t[before - 1] == '\uDB40')
            {
                before -= 2; // a variation selector of the supplement (U+E0100..U+E01EF)
            }
            else
            {
                break;
            }
        }

        int after = i;
        while (after < s.Length)
        {
            if (IsDefaultIgnorable(s[after]))
            {
                after++;
            }
            else if (s[after] == '\uDB40' && after + 1 < s.Length)
            {
                after += 2;
            }
            else
            {
                break;
            }
        }

        if ((before >= 0 && _t[before] == '\u200B') || (after < s.Length && s[after] == '\u200B'))
        {
            return true;
        }

        if (before < 0 || after >= s.Length)
        {
            return false;
        }

        int a = _t[before];
        if (char.IsLowSurrogate(_t[before]) && before > 0 && char.IsHighSurrogate(_t[before - 1]))
        {
            a = char.ConvertToUtf32(_t[before - 1], _t[before]);
        }

        int b = char.IsHighSurrogate(s[after]) && after + 1 < s.Length && char.IsLowSurrogate(s[after + 1]) ? char.ConvertToUtf32(s[after], s[after + 1]) : s[after];
        if (IsHangul(a) || IsHangul(b))
        {
            return false;
        }

        // Text 4 leaves the rule to the user agent. The reference browser also removes a break next to a fullwidth, wide or halfwidth
        // punctuation mark, symbol or space (U+3002, U+FF5E, U+3000, ...) whatever the character on its other side is; a break
        // between such text and Latin letters, digits or currency signs still stays a space (evidence: docs/layout-conventions.md).
        return IsEastAsianFwh(a) && IsEastAsianFwh(b) || IsWideNonLetter(a) || IsWideNonLetter(b);
    }

    private static bool IsWideNonLetter(int cp)
    {
        if (!IsEastAsianFwh(cp))
        {
            return false;
        }

        UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(cp);
        return cat is not (UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber);
    }

    private static bool IsDefaultIgnorable(char c) =>
        c is '\u200C' or '\u200D' or '\u200E' or '\u200F' or '\u2060' or '\u00AD' or '\u034F'
        || c is >= '\uFE00' and <= '\uFE0F' || c is >= '\u202A' and <= '\u202E' || c is >= '\u2066' and <= '\u2069';

    private static bool IsHangul(int cp) =>
        cp is >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F or >= 0xA960 and <= 0xA97F or >= 0xAC00 and <= 0xD7FF or >= 0xFFA0 and <= 0xFFDC;

    // East Asian Width F, W or H (UAX #11): the common ranges.
    private static bool IsEastAsianFwh(int cp) => cp switch
    {
        >= 0x1100 and <= 0x115F => true,
        0x2329 or 0x232A => true,
        >= 0x2E80 and <= 0x303E => true,
        >= 0x3041 and <= 0x33FF => true,
        >= 0x3400 and <= 0x4DBF => true,
        >= 0x4E00 and <= 0xA4CF => true,
        >= 0xA960 and <= 0xA97F => true,
        >= 0xAC00 and <= 0xD7A3 => true,
        >= 0xF900 and <= 0xFAFF => true,
        >= 0xFE10 and <= 0xFE19 => true,
        >= 0xFE30 and <= 0xFE6F => true,
        >= 0xFF01 and <= 0xFF60 => true,
        >= 0xFF61 and <= 0xFFDC => true,
        >= 0xFFE0 and <= 0xFFEE => true,
        >= 0x16FE0 and <= 0x18CFF => true,
        >= 0x1B000 and <= 0x1B2FF => true,
        >= 0x1F200 and <= 0x1F2FF => true,
        >= 0x20000 and <= 0x3FFFD => true,
        _ => false,
    };

    // CSS Text 3 section 8.2: spacing must not break the joins of cursive scripts, so letters of Arabic, Syriac, N'Ko and Mongolian take none.
    private static bool IsCursiveLetter(char c) =>
        c is >= '\u0620' and <= '\u064A' or >= '\u066E' and <= '\u06D3' or >= '\u06FA' and <= '\u06FC' or >= '\u0710' and <= '\u072F'
        or >= '\u0750' and <= '\u077F' or >= '\u07CA' and <= '\u07EA' or >= '\u08A0' and <= '\u08C9' or >= '\u1820' and <= '\u1878'
        or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC';

    private bool _hasMarkerEnd;

    // CSS Text 3 section 8.2: letter-spacing goes between typographic letter units; a bidi formatting character (UAX #9 section 2: the explicit
    // embedding, override, isolate and mark characters) draws nothing and is not one, so it takes none.
    private int Put(char c, int src, byte flags)
    {
        if (_n + 1 > _t.Length)
        {
            GrowText(_n + 1);
        }

        int p = _n++;
        _t[p] = c;
        _src[p] = src;
        _cf[p] = IsCursiveLetter(c) || IsBidiControl(c) || c is '\u200E' or '\u200F' or '\u061C' or '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF' ? (byte)(flags | CfNoLs) : flags;
        return p;
    }

    private ref Elem AddRaw(EK kind, int box, int owner, int start, int len)
    {
        if (_rawN == _raw.Length)
        {
            Array.Resize(ref _raw, _raw.Length * 2);
        }

        ref Elem e = ref _raw[_rawN++];
        e = default;
        e.Kind = kind;
        e.Box = box;
        e.Owner = owner;
        e.Start = start;
        e.Len = len;
        e.Frag = -1;
        return ref e;
    }

    /// <summary>
    /// CSS Text 3 section 4.1.2: a collapsible space at the very end of the paragraph is removed before the text is shaped, so it cannot
    /// kern against the letter before it and change that letter's advance (which the line's trailing-space removal would not undo).
    /// Only a space that ends a text run with other characters in it is dropped, and only past nothing but inline box edges.
    /// </summary>
    private void DropFinalCollapsibleSpace()
    {
        for (int i = _rawN - 1; i >= 0; i--)
        {
            ref Elem e = ref _raw[i];
            if (e.Kind == EK.Close)
            {
                continue;
            }

            if (e.Kind == EK.Text && e.Len > 1 && e.Start + e.Len == _n && _t[_n - 1] == ' ' && (_cf[_n - 1] & CfCollapsible) != 0)
            {
                e.Len--;
                _n--;
            }

            return;
        }
    }

    private static double Edge(Length l, double basis) => l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? l.Resolve(basis) : 0;

    private static bool IsSpaceChar(char c) => c is ' ' or '\u00A0';

    /// <summary>
    /// Walks the container's inline-level descendants in tree order with an explicit stack and builds the paragraph: the processed text
    /// (CSS Text 3 §4.1 white-space processing), and one raw element per run of text, inline-box edge, atomic inline, tab and forced break.
    /// </summary>
    private void Collect()
    {
        Box container = _container;
        ref readonly ComputedValues cv = ref container.Values;
        bool containerUpright = UprightLtr(in cv) && cv.UnicodeBidi is not (UnicodeBidiKind.BidiOverride or UnicodeBidiKind.IsolateOverride);
        if (cv.UnicodeBidi is UnicodeBidiKind.BidiOverride or UnicodeBidiKind.IsolateOverride)
        {
            // CSS Writing Modes 3 §2.4: on the container the override applies to all of its content.
            Put(cv.Direction == DirectionKind.Rtl ? '\u202E' : '\u202D', -1, 0);
        }
        else if (containerUpright)
        {
            Put('\u202D', -1, 0);
        }

        _sp = 0;
        PushFrame(container.Index, container.FirstChild.IsNull ? -1 : container.FirstChild.Index);
        _bdepth[container.Index] = 0;
        while (_sp > 0)
        {
            if ((++_tick & 255) == 0)
            {
                _ct.ThrowIfCancellationRequested();
            }

            int fb = _cs[_sp - 1].Box;
            int next = _cs[_sp - 1].Next;
            if (next < 0)
            {
                _sp--;
                if (_sp > 0)
                {
                    EmitClose(_boxes.Make(fb));
                }

                continue;
            }

            Box ch = _boxes.Make(next);
            _cs[_sp - 1].Next = ch.NextSibling.IsNull ? -1 : ch.NextSibling.Index;
            if (_n >= MaxChars)
            {
                continue;
            }

            BoxTraits flags = ch.Flags;
            switch (ch.Kind)
            {
                case BoxKind.Text:
                    AddText(ch, fb);
                    break;
                case BoxKind.Inline:
                    EmitOpen(ch, fb);
                    if ((flags & BoxTraits.Wbr) != 0)
                    {
                        AddWordBreak(ch);
                    }

                    _bdepth[ch.Index] = _sp;
                    PushFrame(ch.Index, ch.FirstChild.IsNull ? -1 : ch.FirstChild.Index);
                    break;
                case BoxKind.LineBreak:
                {
                    int p = Put('\n', -1, 0);
                    AddRaw(EK.Newline, ch.Index, fb, p, 1).Flags = EF.Br;
                    _prevSpace = false;
                    break;
                }

                case BoxKind.Container or BoxKind.Replaced:
                    if ((flags & BoxTraits.OutsideMarker) != 0)
                    {
                        break;
                    }

                    _widthBound = true;
                    if ((flags & BoxTraits.OutOfFlow) != 0)
                    {
                        if (ch.Values.Floating == FloatKind.None)
                        {
                            if (_layout && ch.Values.Position is PositionKind.Absolute or PositionKind.Fixed)
                            {
                                // The box takes no part in the line, but its static position is where it met the line (CSS2 §10.3.7).
                                AddRaw(EK.Float, ch.Index, fb, _n, 0).Flags = EF.Abs;
                            }

                            break;
                        }

                        if (_layout)
                        {
                            // A float is placed by the exclusion space when its line is known (CSS2 §9.5.1 rules 6 and 7).
                            AddRaw(EK.Float, ch.Index, fb, _n, 0);
                            break;
                        }

                        // Intrinsic sizes count a float like an atomic inline on the line (CSS Sizing 3 §5.2).
                        int fp = Put('￼', -1, 0);
                        AddRaw(EK.Atomic, ch.Index, fb, fp, 1);
                        // The float does not come between the white space around it (CSS Text 3 section 4.1.1).
                        break;
                    }

                    if (ch.Level == BoxLevel.Inline || (flags & BoxTraits.UnsplitBlockInInline) != 0)
                    {
                        // CSS Text 3 §5.1: an atomic inline takes part in line breaking as U+FFFC.
                        int p = Put('\uFFFC', -1, 0);
                        AddRaw(EK.Atomic, ch.Index, fb, p, 1).OutMarker = (flags & BoxTraits.OutsideRichMarker) != 0;
                        _prevSpace = false;
                    }

                    break;
                case BoxKind.Marker:
                    if ((flags & BoxTraits.OutsideMarker) == 0)
                    {
                        // A symbol marker of list-style-position: inside is an inline box in the first line holding the bullet and the gap
                        // after it, so its font and line-height count like any inline box's (CSS Lists 3 section 3.1).
                        EmitOpen(ch, fb);
                        _bdepth[ch.Index] = _sp;
                        int mp = Put('\uFFFC', -1, CfMarkerEnd);
                        _hasMarkerEnd = true;
                        _widthBound = true;
                        AddRaw(EK.Atomic, ch.Index, ch.Index, mp, 1);
                        EmitClose(ch);
                        _prevSpace = false;
                    }

                    break;
                default:
                    break;
            }
        }

        RevertEdgeSeparators();
        DropFinalCollapsibleSpace();
        if (containerUpright || cv.UnicodeBidi is UnicodeBidiKind.BidiOverride or UnicodeBidiKind.IsolateOverride)
        {
            Put('\u202C', -1, 0);
        }
    }

    // CSS Writing Modes 4 §5.1: text-orientation: upright in a vertical mode makes every character strong left-to-right for reordering.
    private static bool UprightLtr(in ComputedValues v) =>
        v.TextOrientation == TextOrientationKind.Upright && v.WritingMode is WritingModeKind.VerticalRl or WritingModeKind.VerticalLr;

    private void PushFrame(int box, int next)
    {
        if (_sp == _cs.Length)
        {
            Array.Resize(ref _cs, _cs.Length * 2);
        }

        _cs[_sp].Box = box;
        _cs[_sp].Next = next;
        _sp++;
    }

    // CSS Writing Modes 3 §2.2: unicode-bidi on an inline box becomes Unicode directional formatting characters around its content.
    private void PutBidiOpen(in ComputedValues v)
    {
        bool rtl = v.Direction == DirectionKind.Rtl;
        if (UprightLtr(in v) && v.UnicodeBidi is not (UnicodeBidiKind.BidiOverride or UnicodeBidiKind.IsolateOverride))
        {
            Put('\u202D', -1, 0);
        }

        switch (v.UnicodeBidi)
        {
            case UnicodeBidiKind.Embed:
                Put(rtl ? '\u202B' : '\u202A', -1, 0);
                break;
            case UnicodeBidiKind.Isolate:
                Put(rtl ? '\u2067' : '\u2066', -1, 0);
                break;
            case UnicodeBidiKind.BidiOverride:
                Put(rtl ? '\u202E' : '\u202D', -1, 0);
                break;
            case UnicodeBidiKind.IsolateOverride:
                Put(rtl ? '\u2067' : '\u2066', -1, 0);
                Put(rtl ? '\u202E' : '\u202D', -1, 0);
                break;
            case UnicodeBidiKind.Plaintext:
                Put('\u2068', -1, 0);
                break;
            default:
                break;
        }
    }

    private void PutBidiClose(in ComputedValues v)
    {
        if (UprightLtr(in v) && v.UnicodeBidi is not (UnicodeBidiKind.BidiOverride or UnicodeBidiKind.IsolateOverride))
        {
            Put('\u202C', -1, 0);
        }

        switch (v.UnicodeBidi)
        {
            case UnicodeBidiKind.Embed or UnicodeBidiKind.BidiOverride:
                Put('\u202C', -1, 0);
                break;
            case UnicodeBidiKind.Isolate or UnicodeBidiKind.Plaintext:
                Put('\u2069', -1, 0);
                break;
            case UnicodeBidiKind.IsolateOverride:
                Put('\u202C', -1, 0);
                Put('\u2069', -1, 0);
                break;
            default:
                break;
        }
    }

    private void EmitOpen(Box b, int owner)
    {
        ref readonly ComputedValues v = ref b.Values;
        bool rtl = v.Direction == DirectionKind.Rtl;
        double bw = _layout ? _availW : 0;
        double margin = Edge(rtl ? v.MarginRight : v.MarginLeft, bw);
        double inner = (rtl ? v.BorderRightWidth : v.BorderLeftWidth) + Math.Max(0, Edge(rtl ? v.PaddingRight : v.PaddingLeft, bw));
        ref Elem e = ref AddRaw(EK.Open, b.Index, b.Index, _n, 0);
        e.Outer = margin;
        e.W = margin + inner;
        e.OutMarker = (b.Flags & BoxTraits.OutsideRichMarker) != 0;
        _widthBound |= e.OutMarker || DependsOnRoom(in v);
        if ((b.Flags & BoxTraits.Continuation) != 0)
        {
            // A later piece of an inline box split around a block continues the box: no start edge (CSS2 §9.2.1.1, slice).
            e.Outer = 0;
            e.W = 0;
            e.Flags |= EF.NoEdge;
        }
        PutBidiOpen(in v);
    }

    private static bool DependsOnRoom(in ComputedValues v) =>
        !(v.MarginLeft.IsPx && v.MarginRight.IsPx && v.PaddingLeft.IsPx && v.PaddingRight.IsPx);

    private void EmitClose(Box b)
    {
        ref readonly ComputedValues v = ref b.Values;
        if ((b.Flags & (BoxTraits.RichMarker | BoxTraits.OutsideRichMarker)) == BoxTraits.RichMarker && _n > 0)
        {
            _cf[_n - 1] |= CfMarkerEnd;
            _hasMarkerEnd = true;
        }

        PutBidiClose(in v);
        bool rtl = v.Direction == DirectionKind.Rtl;
        double bw = _layout ? _availW : 0;
        double margin = Edge(rtl ? v.MarginLeft : v.MarginRight, bw);
        double inner = (rtl ? v.BorderLeftWidth : v.BorderRightWidth) + Math.Max(0, Edge(rtl ? v.PaddingLeft : v.PaddingRight, bw));
        if ((b.Flags & BoxTraits.OutsideRichMarker) != 0)
        {
            _prevSpace = true; // an outside marker sits apart from the line: white space after it is still at the line start (CSS Text 3 section 4.1.2)
        }

        ref Elem e = ref AddRaw(EK.Close, b.Index, b.Index, _n, 0);
        e.Outer = margin;
        e.W = margin + inner;
        if (!b.NextPiece.IsNull)
        {
            e.Outer = 0;
            e.W = 0;
            e.Flags |= EF.NoEdge;
        }
    }

    /// <summary>CSS Text 3 §4.1: collapse, preserve and transform the white space of one text box into the paragraph text.</summary>
    private const int LeaderChars = 200;

    // Unicode Zs other than U+0020 and the no-break space (CSS Text 4 section 4.3).
    private static bool IsOtherSpaceSeparator(char c) => c is '\u1680' or (>= '\u2000' and <= '\u200A') or '\u202F' or '\u205F' or '\u3000';

    private void AddText(Box tb, int owner)
    {
        ref readonly ComputedValues v = ref tb.Values;
        ReadOnlySpan<char> s = tb.Text;
        WhiteSpaceCollapseKind mode = v.WhiteSpaceCollapse;
        bool collapse = mode is WhiteSpaceCollapseKind.Collapse or WhiteSpaceCollapseKind.PreserveBreaks;
        bool keepBreaks = mode is WhiteSpaceCollapseKind.Preserve or WhiteSpaceCollapseKind.PreserveBreaks or WhiteSpaceCollapseKind.BreakSpaces;
        byte keepFlag = (byte)(CfPreserved | CfWordSep | (mode == WhiteSpaceCollapseKind.BreakSpaces ? CfBreakSpace : 0));
        int runStart = _n;
        CaseMapping.Tailoring? tailoring = null;
        _greekDialytika = false;
        _dutchJ = false;
        int stop = _cTo >= 0 ? Math.Min(_cTo, s.Length) : s.Length;
        for (int i = _cFrom; i < stop && _n < MaxChars; i++)
        {
            char c = s[i];
            if (c == ContentList.LeaderStart)
            {
                // GCPM 3 section 3: the pattern up to the end mark becomes a text run that line layout trims to the room it gets.
                int close = s.Slice(i + 1).IndexOf(ContentList.LeaderEnd);
                int pl = close < 0 ? s.Length - i - 1 : close;
                if (pl > 0)
                {
                    FlushRun(tb, owner, ref runStart);
                    int reps = (LeaderChars + pl - 1) / pl;
                    for (int r = 0; r < reps && _n < MaxChars; r++)
                    {
                        for (int q = 0; q < pl && _n < MaxChars; q++)
                        {
                            Put(s[i + 1 + q], i + 1 + q, 0);
                        }
                    }

                    AddRaw(EK.Text, tb.Index, owner, runStart, _n - runStart).Leader = true;
                    runStart = _n;
                }

                _prevSpace = false;
                i = close < 0 ? s.Length : i + 1 + close;
                continue;
            }

            if (mode == WhiteSpaceCollapseKind.Discard && c is ' ' or '\t' or '\n' or '\r')
            {
                // CSS Text 4 section 3.1: discard removes every document white space character and segment break of the text.
                continue;
            }

            if (c is ' ' or '\t' or '\n' or '\r')
            {
                // CSS Text 3 section 2.1: full-width maps a space (after white-space processing) to the ideographic space.
                char spaceChar = (v.Ext.TransformFlags & 1) != 0 ? '\u3000' : ' ';
                bool segmentBreak = c == '\n';
                if (segmentBreak && keepBreaks)
                {
                    FlushRun(tb, owner, ref runStart);
                    int p = Put('\n', i, 0);
                    AddRaw(EK.Newline, tb.Index, owner, p, 1);
                    runStart = _n;
                    _prevSpace = false;
                    continue;
                }

                if (collapse || segmentBreak)
                {
                    // A segment break that is not preserved acts as a space (§4.1.1); a space after a collapsible space vanishes, even
                    // across element boundaries.
                    if (!_prevSpace)
                    {
                        int sp = Put(spaceChar, i, (byte)(collapse ? CfCollapsible | CfWordSep : keepFlag));
                        _segPos = segmentBreak && collapse ? sp : -1;
                        _prevSpace = collapse;
                        _spaceWraps = v.TextWrapMode == TextWrapModeKind.Wrap;
                    }
                    else if (!_spaceWraps && v.TextWrapMode == TextWrapModeKind.Wrap && _n > 0 && (_cf[_n - 1] & CfCollapsible) != 0)
                    {
                        // CSS Text 3 section 4.1.2: a space that collapses away still leaves its break opportunity, also after one that
                        // may not be broken at.
                        _cf[_n - 1] |= CfWbr;
                    }
                    else if (segmentBreak && collapse && _n > 0 && _t[_n - 1] == ' ')
                    {
                        _segPos = _n - 1; // white space around a segment break is removed first, so the break takes its place
                    }

                    continue;
                }

                // Preserved spaces and tabs.
                if (c == '\t')
                {
                    FlushRun(tb, owner, ref runStart);
                    int p = Put('\t', i, 0);
                    AddRaw(EK.Tab, tb.Index, owner, p, 1);
                    runStart = _n;
                }
                else
                {
                    Put(spaceChar, i, keepFlag);
                }

                _prevSpace = false;
                continue;
            }

            if (c == '\u200B' && (v.Ext.WordSpaceTransform & 3) != 0 && !(_n > 0 && _t[_n - 1] == '\n') && !(keepBreaks && i + 1 < s.Length && s[i + 1] == '\n'))
            {
                // Text 4 word-space-transform: an expandable separator becomes a space; not next to a forced line break.
                int before = _n;
                PutSeparator(in v, i, collapse, keepFlag);
                RecordSeparator(before);
                continue;
            }

            if (_segPos >= 0 && _segPos == _n - 1 && _prevSpace && SegmentBreakRemoved(s, i))
            {
                _n--;
            }

            _segPos = -1;
            _prevSpace = false;
            if (c == '\u00AD')
            {
                // A soft hyphen is an invisible break opportunity (CSS Text 3 §6.1); it is dropped from the text and remembered on the
                // character before it.
                if (_n > 0)
                {
                    _cf[_n - 1] |= CfShy;
                    _shyBox[_n - 1] = tb.Index;
                    _shySrc[_n - 1] = i;
                }

                continue;
            }

            byte flags = IsWordSeparator(s, i) ? CfWordSep : (byte)0;
            if (IsOtherSpaceSeparator(c))
            {
                // CSS Text 4 sections 4.1.2 and 4.1.3: the other space separators hang at the end of a line like preserved spaces, and under
                // break-spaces a break may follow each of them and they take room at the line's end.
                flags |= CfPreserved;
                if (mode == WhiteSpaceCollapseKind.BreakSpaces && c is not ('\u2007' or '\u202F'))
                {
                    flags |= CfBreakSpace; // not the no-break ones: UAX 14 gives no break after a GL character
                }
            }

            if ((c is >= '\uFB00' and <= '\uFB06' or '\u00DF') && v.TextTransform == TextTransformKind.None && v.Ext.TransformFlags == 0 && SmallCapsDecomposes(in v))
            {
                // CSS Fonts 4 section 6.5: the compatibility ligatures have no small-caps forms, so small caps are made from the letters
                // they stand for; each keeps the source index of the ligature.
                foreach (char part in LatinLigatureLetters(c))
                {
                    Put(part, i, flags);
                }
            }
            else if (v.TextTransform == TextTransformKind.None && v.Ext.TransformFlags == 0)
            {
                Put(c, i, flags);
            }
            else
            {
                tailoring ??= TailoringOf(tb);
                PutMapped(s, ref i, flags, in v, tailoring.Value);
            }
        }

        FlushRun(tb, owner, ref runStart);
    }

    private static bool SmallCapsDecomposes(in ComputedValues v) =>
        v.Ext.Features?.Get(FontFeatureSet.Caps) is { } caps
        && (caps.Contains("small-caps", StringComparison.OrdinalIgnoreCase) || caps.Contains("petite-caps", StringComparison.OrdinalIgnoreCase));

    private static string LatinLigatureLetters(char c) => c switch
    {
        '\uFB00' => "ff",
        '\uFB01' => "fi",
        '\uFB02' => "fl",
        '\uFB03' => "ffi",
        '\uFB04' => "ffl",
        '\u00DF' => "ss", // the German sharp s: its capital form is SS (SpecialCasing), so small caps set two letters, each taking letter-spacing
        _ => "st", // U+FB05 long s t and U+FB06 st
    };

    /// <summary>Whether the paragraph text so far ends inside a word: a letter or digit, or an apostrophe that follows one.</summary>
    private bool InWord()
    {
        if (_n == 0)
        {
            return false;
        }

        char last = _t[_n - 1];
        if (char.IsLetterOrDigit(last) || char.GetUnicodeCategory(last) == System.Globalization.UnicodeCategory.LetterNumber)
        {
            return true;
        }

        if (char.IsLowSurrogate(last) && _n > 1 && char.IsHighSurrogate(_t[_n - 2]))
        {
            // A supplementary letter (a mathematical letter, say) continues the word like a BMP one.
            System.Globalization.UnicodeCategory cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(char.ConvertToUtf32(_t[_n - 2], last));
            return cat is System.Globalization.UnicodeCategory.UppercaseLetter or System.Globalization.UnicodeCategory.LowercaseLetter or System.Globalization.UnicodeCategory.TitlecaseLetter
                or System.Globalization.UnicodeCategory.ModifierLetter or System.Globalization.UnicodeCategory.OtherLetter or System.Globalization.UnicodeCategory.DecimalDigitNumber;
        }

        // UAX #29 MidLetter: a middle dot (Catalan "cancel·lar") joins the letters on both sides like an apostrophe does.
        return last is '\'' or '\u2019' or '\u00B7' or '\u0387' or '\u2027' && _n > 1 && char.IsLetterOrDigit(_t[_n - 2]);
    }

    // Writes the separator that word-space-transform makes of a U+200B (or of a wbr element): U+0020 or U+3000.
    // The positions of the separators that word-space-transform made of a U+200B or a wbr, kept until the text is complete.
    private int[] _wst = new int[8];
    private int _wstN;

    private void RecordSeparator(int before)
    {
        if (_n == before)
        {
            return;
        }

        if (_wstN == _wst.Length)
        {
            Array.Resize(ref _wst, _wst.Length * 2);
        }

        _wst[_wstN++] = before;
    }

    private bool IsRecordedSeparator(int q)
    {
        for (int k = 0; k < _wstN; k++)
        {
            if (_wst[k] == q)
            {
                return true;
            }
        }

        return false;
    }

    // CSS Text 4 word-space-transform: a U+200B (or wbr) next to a forced line break, and at the start or end of the block, is not
    // replaced (the start and end of a block count as forced breaks, ignoring inline box boundaries).
    private void RevertEdgeSeparators()
    {
        for (int k = 0; k < _wstN; k++)
        {
            int p = _wst[k];
            bool lead = true, trail = true;
            for (int q = 0; q < p && lead; q++)
            {
                if ((_src[q] >= 0 || _t[q] == '\uFFFC') && !IsRecordedSeparator(q))
                {
                    lead = false;
                }
            }

            for (int q = p + 1; q < _n && trail; q++)
            {
                if ((_src[q] >= 0 || _t[q] == '\uFFFC') && !IsRecordedSeparator(q))
                {
                    trail = false;
                }
            }

            if (lead || trail || (p > 0 && _t[p - 1] == '\n') || (p + 1 < _n && _t[p + 1] == '\n'))
            {
                _t[p] = '\u200B';
                _cf[p] = CfWbr | CfNoLs;
            }
        }
    }

    private void PutSeparator(in ComputedValues v, int src, bool collapse, byte keepFlag)
    {
        if ((v.Ext.WordSpaceTransform & 3) == 2)
        {
            Put('\u3000', src, CfWordSep);
            _prevSpace = false;
        }
        else if (!collapse)
        {
            Put((v.Ext.TransformFlags & 1) != 0 ? '\u3000' : ' ', src, keepFlag);
            _prevSpace = false;
        }
        else if (!_prevSpace)
        {
            // text-transform: full-width runs after word-space-transform and maps the space to the ideographic space (CSS Text 3 section 2.1).
            Put((v.Ext.TransformFlags & 1) != 0 ? '\u3000' : ' ', src, CfCollapsible | CfWordSep);
            _prevSpace = true;
        }
    }

    // HTML rendering: wbr is a word break opportunity, a zero width space that no text holds. With word-space-transform it is a space.
    private void AddWordBreak(Box wbr)
    {
        ref readonly ComputedValues v = ref wbr.Values;
        int at = _n;
        int src = _n > 0 ? _src[_n - 1] : 0;
        if ((v.Ext.WordSpaceTransform & 3) == 0)
        {
            Put('\u200B', src, CfWbr);
            _prevSpace = false;
        }
        else
        {
            WhiteSpaceCollapseKind mode = v.WhiteSpaceCollapse;
            bool collapse = mode is WhiteSpaceCollapseKind.Collapse or WhiteSpaceCollapseKind.PreserveBreaks;
            int before = _n;
            PutSeparator(in v, src, collapse, (byte)(CfPreserved | CfWordSep | (mode == WhiteSpaceCollapseKind.BreakSpaces ? CfBreakSpace : 0)));
            RecordSeparator(before);
        }

        if (_n > at)
        {
            AddRaw(EK.Text, wbr.Index, wbr.Index, at, _n - at);
        }
    }

    private static CaseMapping.Tailoring TailoringOf(Box tb)
    {
        StyledNode n = tb.Node;
        return n.IsNull ? CaseMapping.Tailoring.None : CaseMapping.TailoringOf(n.Tree!.LanguageOf(n.Index));
    }

    private void FlushRun(Box tb, int owner, ref int runStart)
    {
        if (_n > runStart)
        {
            AddRaw(EK.Text, tb.Index, owner, runStart, _n - runStart);
        }

        runStart = _n;
    }
}
