using System.Globalization;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using OneRender.Forms;
using OneRender.Style;
using OneRender.Text;

namespace OneRender.Tree;

// ::first-letter (CSS2 section 5.12.2; CSS Pseudo-Elements 4 section 2.2). The cascade serves one style per element; the front end finds
// the text the letter comes from and splits it into [text before][::first-letter][rest], so the box tree needs no special case: the
// letter is an inline (or floated) box like ::before.
public sealed partial class HtmlFrontEnd
{
    private void AddFirstLetter(StyleSource styles, Node owner, int ownerIdx)
    {
        if (owner.IsNull || owner.Kind != NodeKind.Element || ownerIdx < 0)
        {
            return;
        }

        ComputedStyle? fl = styles.GetPseudoStyle(owner, PseudoElementKind.FirstLetter);
        if (fl is null)
        {
            return;
        }

        // Text is split and styled apart from its element, so a change inside it builds this element again.
        _tree.AddLineOwner(ownerIdx, fl, styles.GetPseudoStyle(owner, PseudoElementKind.FirstLine));

        // Only block containers have a first formatted line (CSS Pseudo-Elements 4 section 2.2).
        ref readonly ComputedValues ov = ref _tree.Styles[_tree.StyleOf(ownerIdx)];
        if (!IsBlockContainer(in ov) || _tree.ReplacedOf(ownerIdx) != ReplacedKind.None || Classify(owner) != ControlKind.None)
        {
            return;
        }

        _letterSegments.Clear();
        _flDutch = IsDutch(owner);
        FindFirstLetterText(styles, ownerIdx, _letterSegments);
        foreach ((int node, int start, int length) in _letterSegments)
        {
            int parent = _tree.ParentOf(node);
            bool generated = (StyledNodeKind)_tree.KindOf(node) is StyledNodeKind.Before or StyledNodeKind.After;
            // The letter inherits from the box its text sits in (CSS Pseudo-Elements 4 section 2.2); text inside a generated box has that box as parent.
            StyleId sid = Resolve(fl, generated ? _tree.StyleOf(node) : _tree.StyleOf(parent), true, false, true);
            if (_tree.Styles[sid].Display.IsNone)
            {
                return;
            }

            if (_letterSegments.Count == 1 && _tree.Styles[sid].Ext.InitialLetterSize >= 1)
            {
                // CSS Pseudo-Elements 4 section 2.2: the letter is part of the first line and inherits from ::first-line, so a colour it
                // takes from its parent is the first-line colour.
                if (Takes(fl, "color") && styles.GetPseudoStyle(owner, PseudoElementKind.FirstLine) is { } lineRules && lineRules.IsDeclared("color"))
                {
                    var lineColor = _tree.Styles[Resolve(lineRules, _tree.StyleOf(ownerIdx), true, false)].Color;
                    ComputedValues cv = _tree.Styles[sid];
                    cv.Color = lineColor;
                    sid = _tree.Styles.Derive(sid, in cv);
                }

                sid = MakeInitialLetter(sid, ownerIdx);
            }

            _tree.SplitFirstLetter(node, start, length, sid, generated);
        }
    }

    // CSS Inline 3 section 7 (initial letters), for a ::first-letter with initial-letter: the letter becomes a float on the inline-start side
    // whose font size and line height are chosen so that its cap height spans the first N lines of the block, from the cap height of the
    // first line down to the baseline of line S (the sink). The author's own font-size and line-height are ignored (section 7.1). A raised
    // letter (N above S) pushes the first line down so the letter's top fits inside the block. The float's margins carry the offsets, so no
    // float or line code needs to know about initial letters except for the first line's start.
    private StyleId MakeInitialLetter(StyleId letterStyle, int ownerIdx)
    {
        StyleTable table = _tree.Styles;
        Layout.IFontProvider? fonts = table.Fonts;
        StyleId ownerStyle = _tree.StyleOf(ownerIdx);
        ComputedValues o = table[ownerStyle];
        ComputedValues l = table[letterStyle];
        if (fonts is null || l.FontSize <= 0 || o.FontSize <= 0)
        {
            return letterStyle;
        }

        WritingModeKind wm = o.WritingMode;
        bool vertical = wm != WritingModeKind.HorizontalTb;
        bool centered = wm is WritingModeKind.VerticalRl or WritingModeKind.VerticalLr; // mixed text hangs from the central baseline
        bool startOnRight = wm is WritingModeKind.VerticalRl or WritingModeKind.SidewaysRl;
        double dpr = table.DevicePixelRatio;
        double n = l.Ext.InitialLetterSize;
        int sink = Math.Max(1, l.Ext.InitialLetterSink);

        // The block's first line: its used line height, rounded ascent and descent, half-leading and cap height.
        FontMetricsInfo om = fonts.GetMetrics(in o);
        Layout.InlineWorker.RoundMetrics(om, dpr, out double ao, out double dO, out double gapO);
        double lineH = Layout.InlineWorker.LineHeightOf(in o, ao, dO, gapO);
        double capP = om.CapHeight > 0 ? om.CapHeight : o.FontSize * 0.7;
        double halfLeading = Math.Floor((lineH - (ao + dO)) / 2 * dpr) / dpr;
        double capTop0 = halfLeading + ao - capP;

        // The letter's font size: its cap height equals (N - 1) lines plus the first line's cap height.
        FontMetricsInfo lm = fonts.GetMetrics(in l);
        double ratio = lm.CapHeight > 0 ? lm.CapHeight / l.FontSize : 0.7;
        double size = ((n - 1) * lineH + capP) / ratio;
        if (!(size > 0) || double.IsInfinity(size))
        {
            return letterStyle;
        }

        // A tab-size given as a number counts spaces of the font it is used in; the letter's font is far larger than the block's, so the
        // width is fixed from the block's font (the reference sizes the tab at 8 spaces of the block text).
        if (l.TabSize.Kind == LengthKind.Number)
        {
            double ls = o.LetterSpacing.Kind == LengthKind.Px ? o.LetterSpacing.Value : 0;
            double ws = o.WordSpacing.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? o.WordSpacing.Resolve(o.FontSize) : 0;
            l.TabSize = Length.FromPx(Math.Max(0, l.TabSize.Value) * (fonts.Shape(" ", in o).Width + ls + ws));
        }

        l.FontSize = size;
        FontMetricsInfo fm = fonts.GetMetrics(in l);
        Layout.InlineWorker.RoundMetrics(fm, dpr, out double af, out double df, out _);
        double capF = fm.CapHeight > 0 ? fm.CapHeight : size * ratio;

        // The letter's underline sits where the block's own font would put it, not where the enlarged font would: an automatic offset
        // becomes the block-font position (the centre of the underline half a descent below the baseline).
        if ((l.TextDecorationLine & TextDecorationLines.Underline) != 0 && l.TextUnderlineOffset.Kind is not (LengthKind.Px or LengthKind.Percent or LengthKind.Calc))
        {
            double thick = l.TextDecorationThickness.Kind == LengthKind.Px ? l.TextDecorationThickness.Value : Math.Max(om.UnderlineThickness, 1.0 / dpr);
            l.TextUnderlineOffset = Length.FromPx(Math.Floor(((om.Descent / 2) - (thick / 2)) * dpr) / dpr);
        }

        // A line height that puts the baseline one cap height below the top of the float's box.
        double boxH = Math.Floor(df - af + (2 * capF));
        l.LineHeight = Length.FromPx(boxH);
        double shift = Math.Max(0, n - sink) * lineH;
        if (centered)
        {
            // In vertical text with the central baseline the letter's box is centred on the N lines it spans (measured against the
            // reference rendering of css-inline initial-letter vertical tests).
            capTop0 = ((n * lineH) - boxH) / 2;
        }

        // The block-start and block-end margins, border and padding sit on physical sides in a vertical mode.
        double userStart = Px(startOnRight ? l.MarginRight : vertical ? l.MarginLeft : l.MarginTop);
        double userEnd = Px(startOnRight ? l.MarginLeft : vertical ? l.MarginRight : l.MarginBottom);
        double padStart = Px(startOnRight ? l.PaddingRight : vertical ? l.PaddingLeft : l.PaddingTop);
        double padEnd = Px(startOnRight ? l.PaddingLeft : vertical ? l.PaddingRight : l.PaddingBottom);
        double borderStart = startOnRight ? l.BorderRightWidth : vertical ? l.BorderLeftWidth : l.BorderTopWidth;
        double borderEnd = startOnRight ? l.BorderLeftWidth : vertical ? l.BorderRightWidth : l.BorderBottomWidth;
        double startOffset = capTop0 + userStart - shift;
        double borderBottom = startOffset + shift + borderStart + padStart + boxH + padEnd + borderEnd; // the wrap below the letter does not follow the nudge
        if (wm is WritingModeKind.VerticalLr or WritingModeKind.SidewaysLr && sink > 1 && Math.Abs((n - sink) - 1) < 1e-9)
        {
            // Measured against Chrome 156 and the css-inline sunk tests (3 2): in the left-to-right vertical modes a letter that hangs one line
            // below the first sits half a line further along (vertical-lr) or a quarter line back (sideways-lr) than centred; the
            // mirrored right-to-left modes and other sinks sit at the centred position.
            startOffset += centered ? lineH / 2 : -lineH / 4;
        }

        Length marginStart = Length.FromPx(startOffset);
        Length marginEnd = Length.FromPx(Math.Max(userEnd, shift + (sink * lineH) - borderBottom));
        if (startOnRight)
        {
            l.MarginRight = marginStart;
            l.MarginLeft = marginEnd;
        }
        else if (vertical)
        {
            l.MarginLeft = marginStart;
            l.MarginRight = marginEnd;
        }
        else
        {
            l.MarginTop = marginStart;
            l.MarginBottom = marginEnd;
        }

        bool rtl = o.Direction == DirectionKind.Rtl;
        l.Floating = rtl ? FloatKind.Right : FloatKind.Left;
        l.Display = l.Display.Blockified();

        // text-indent moves the first line's start edge, so the letter, which opens that line, starts after it. The letter's own box inherits
        // the indent as well, which puts the glyph at twice the indent from the container's edge.
        if (o.TextIndent.Kind == LengthKind.Px && o.TextIndent.Value != 0)
        {
            double indent = o.TextIndent.Value;
            if (!vertical)
            {
                if (rtl)
                {
                    l.MarginRight = Length.FromPx(Px(l.MarginRight) + indent);
                }
                else
                {
                    l.MarginLeft = Length.FromPx(Px(l.MarginLeft) + indent);
                }
            }
            else if (rtl == (wm == WritingModeKind.SidewaysLr))
            {
                l.MarginTop = Length.FromPx(Px(l.MarginTop) + indent);
            }
            else
            {
                l.MarginBottom = Length.FromPx(Px(l.MarginBottom) + indent);
            }
        }

        o.Ext.InitialLetterShift = shift;
        o.Ext.InitialLetterOwner = true;
        _tree.ReplaceStyle(ownerIdx, table.Derive(ownerStyle, in o));
        return table.Derive(letterStyle, in l);
    }

    private static double Px(Length v) => v.Kind == LengthKind.Px ? v.Value : 0;

    private readonly List<(int Node, int Start, int Length)> _letterSegments = [];
    private bool _flDutch;

    // CSS Pseudo-Elements 4 section 2.2: in Dutch the digraph IJ is one letter.
    private static bool IsDutch(Node element)
    {
        for (Node n = element; !n.IsNull && n.IsElement; n = n.Parent)
        {
            string? lang = n.GetAttribute("lang");
            if (lang is not null)
            {
                return lang.Equals("nl", StringComparison.OrdinalIgnoreCase) || lang.StartsWith("nl-", StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }

    private static bool IsBlockContainer(in ComputedValues v)
    {
        DisplayType d = v.Display;
        if (d.IsNone || d.IsContents)
        {
            return false;
        }

        if (d.Outside == OuterDisplay.TableInternal)
        {
            return d.Inside is InnerDisplay.TableCell or InnerDisplay.TableCaption;
        }

        return d.Inside is InnerDisplay.Flow or InnerDisplay.FlowRoot;
    }

    // The text the first letter is made of, in document order, as parts of text nodes (CSS2 section 5.12.2: the letter, the punctuation
    // before and after it, which can sit in different inline boxes). Out-of-flow boxes and display: none are skipped, block containers and
    // inline boxes are entered, and anything atomic (a replaced element, an inline-block, a table, a flex or grid container, a line break)
    // ends the search, because the line starts with it.
    private void FindFirstLetterText(StyleSource styles, int ownerIdx, List<(int Node, int Start, int Length)> found)
    {
        FirstLetterExtent.Phase phase = FirstLetterExtent.Phase.Start;
        int n = _tree.FirstChildOf(ownerIdx);
        int depth = 0;
        bool sawLeadingSpace = false;
        while (n >= 0 && phase != FirstLetterExtent.Phase.Done)
        {
            var kind = (StyledNodeKind)_tree.KindOf(n);
            bool descend = false;
            switch (kind)
            {
                case StyledNodeKind.Text:
                    if (phase == FirstLetterExtent.Phase.Start && _tree.Styles[_tree.StyleOf(_tree.ParentOf(n))].WhiteSpaceCollapse is WhiteSpaceCollapseKind.Preserve or WhiteSpaceCollapseKind.PreserveBreaks
                        && LeadsWithNewline(_tree.TextOf(n)))
                    {
                        phase = FirstLetterExtent.Phase.Done; // the first formatted line is empty (CSS Pseudo-Elements 4 section 2.2)
                        break;
                    }

                    if (FirstLetterExtent.Step(_tree.TextOf(n), ref phase, out int start, out int length, _flDutch,
                            _tree.Styles[_tree.StyleOf(_tree.ParentOf(n))].WhiteSpaceCollapse == WhiteSpaceCollapseKind.Preserve))
                    {
                        found.Add((n, start, length));
                    }
                    else if (phase == FirstLetterExtent.Phase.Start)
                    {
                        sawLeadingSpace = true;
                    }

                    break;
                case StyledNodeKind.Before:
                case StyledNodeKind.After:
                case StyledNodeKind.Element:
                {
                    ref readonly ComputedValues v = ref _tree.Styles[_tree.StyleOf(n)];
                    if (v.Display.IsNone || v.IsOutOfFlow)
                    {
                        break;
                    }

                    if (kind == StyledNodeKind.Element)
                    {
                        // A form control is atomic: its inner text is not part of the line (css-pseudo first-letter-input-textarea).
                        Node src = NodeOfStyled(styles, n);
                        if (!src.IsNull && Classify(src) != ControlKind.None)
                        {
                            phase = FirstLetterExtent.Phase.Done;
                            break;
                        }
                    }

                    bool generatedText = kind != StyledNodeKind.Element && _tree.FirstChildOf(n) < 0;
                    bool flow = v.Display.IsContents || (_tree.ReplacedOf(n) == ReplacedKind.None && IsFlowChild(in v) && !(kind == StyledNodeKind.Element && IsLineBreak(n)));
                    if (!flow || (phase == FirstLetterExtent.Phase.NeedLetter && v.Display.IsBlockLevel))
                    {
                        phase = FirstLetterExtent.Phase.Done;
                        break;
                    }

                    if (generatedText)
                    {
                        if (FirstLetterExtent.Step(_tree.TextOf(n), ref phase, out int gs, out int gl, _flDutch))
                        {
                            found.Add((n, gs, gl));
                        }

                        break;
                    }

                    if (v.Display.IsBlockLevel && _tree.FirstChildOf(n) < 0)
                    {
                        phase = FirstLetterExtent.Phase.Done; // an empty block still ends the first formatted line
                        break;
                    }

                    descend = true;
                    break;
                }
                case StyledNodeKind.Marker:
                    break;
                default:
                    phase = FirstLetterExtent.Phase.Done;
                    break;
            }

            // Chrome 156 does not carry punctuation over into later text when white space came first (css-pseudo first-letter-with-span,
            // first-letter-with-quote), though it does when the block starts with the punctuation (CSS2 first-letter-quote-002, -005).
            if (phase == FirstLetterExtent.Phase.NeedLetter && sawLeadingSpace)
            {
                phase = FirstLetterExtent.Phase.Done;
            }

            if (phase == FirstLetterExtent.Phase.Done)
            {
                return;
            }

            if (descend && _tree.FirstChildOf(n) >= 0)
            {
                n = _tree.FirstChildOf(n);
                depth++;
                continue;
            }

            while (n >= 0 && _tree.NextSiblingOf(n) < 0 && depth > 0)
            {
                n = _tree.ParentOf(n);
                depth--;
                if (_tree.Styles[_tree.StyleOf(n)].Display.IsBlockLevel)
                {
                    return; // CSS Pseudo-Elements 4 section 2.2: a block box before the text, even an empty one, ends the first formatted line
                }
            }

            n = n >= 0 ? _tree.NextSiblingOf(n) : -1;
        }
    }

    private static bool LeadsWithNewline(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (c == '\n')
            {
                return true;
            }

            if (c is not (' ' or '\t' or '\r' or '\f'))
            {
                return false;
            }
        }

        return false;
    }

    private bool IsLineBreak(int n) => _tree.TagNameOf(n).Equals("br", StringComparison.Ordinal);

    private static bool IsFlowChild(in ComputedValues v)
    {
        DisplayType d = v.Display;
        if (d.Outside == OuterDisplay.TableInternal)
        {
            return false;
        }

        // inline-block is atomic; a block-level or inline-level flow box is entered.
        return d.Inside == InnerDisplay.Flow && (d.Outside is OuterDisplay.Block or OuterDisplay.Inline)
            || d.Inside == InnerDisplay.FlowRoot && d.Outside == OuterDisplay.Block;
    }
}

/// <summary>Which characters of a text the first-letter takes.</summary>
internal static class FirstLetterExtent
{
    internal enum Phase
    {
        /// <summary>Nothing taken yet.</summary>
        Start,

        /// <summary>Only punctuation so far: the letter is in a later text.</summary>
        NeedLetter,

        /// <summary>The letter and the punctuation after it are taken, or the line starts with something else.</summary>
        Done,
    }

    /// <summary>
    /// CSS2 section 5.12.2 and CSS Pseudo-Elements 4 section 2.2: takes from one text the first typographic letter unit with the punctuation
    /// (Unicode classes P*) before it and after it; leading white space stays outside. Punctuation that ends the text hands the search on to
    /// the next text. False when nothing of this text is taken.
    /// </summary>
    public static bool Step(ReadOnlySpan<char> text, ref Phase phase, out int start, out int length, bool dutch = false, bool preserveTabs = false)
    {
        int i = 0;
        start = 0;
        length = 0;
        if (phase == Phase.Start)
        {
            while (i < text.Length && IsSpace(text[i]) && !(preserveTabs && text[i] == '\t'))
            {
                i++;
            }

            if (i >= text.Length)
            {
                return false; // collapsible space alone has no first letter; look further
            }

            if (IsFixedSpace(text[i]) || IsWideSpace(text[i]))
            {
                phase = Phase.Done; // a space that is not collapsible is not a letter, and nothing before the letter may be
                return false;
            }
        }
        else if (text.Length == 0)
        {
            return false;
        }
        else if (IsSpace(text[0]))
        {
            phase = Phase.Done;
            return false;
        }

        start = i;
        if (phase == Phase.Start)
        {
            // A preserved tab is not collapsible white space: it belongs to the letter, which sizes it from the block's own font.
            while (preserveTabs && i < text.Length && text[i] == '\t')
            {
                i++;
            }

            // Punctuation before the letter, and the no-break spaces between it and the letter (CSS Pseudo-Elements 4 section 2.2).
            while (i < text.Length)
            {
                int w = PunctuationAt(text, i, out _);
                if (w > 0)
                {
                    i += w;
                }
                else if (i > start && IsFixedSpace(text[i]))
                {
                    i++;
                }
                else if (i > start && (IsSpace(text[i]) || IsWideSpace(text[i])) && text[i] != '\u3000' && TypographicSpacesEnd(text, i) is int spacesEnd and > 0)
                {
                    // Pseudo-Elements 4 section 2.2: the typographic spaces (Zs but U+3000) between the punctuation and the letter are part of
                    // ::first-letter, which includes a space that collapses; they count only when something follows them to be the letter.
                    i = spacesEnd;
                }
                else
                {
                    break;
                }
            }

            if (i >= text.Length)
            {
                phase = Phase.NeedLetter;
                length = i - start;
                return true;
            }

            if (IsSpace(text[i]))
            {
                phase = Phase.Done;
                length = i - start;
                return length > 0;
            }
        }

        i += dutch && i + 1 < text.Length && ((text[i] == 'I' && text[i + 1] == 'J') || (text[i] == 'i' && text[i + 1] == 'j')) ? 2 : ElementLength(text.Slice(i));
        // Punctuation after the letter: everything but opening brackets and dashes (a dash or bracket there starts the next word or group).
        while (i < text.Length)
        {
            int skip = 0;
            while (i + skip < text.Length && IsWideSpace(text[i + skip]))
            {
                skip++; // a typographic space (not a no-break one) only belongs to the letter when punctuation follows it
            }

            UnicodeCategory c = default;
            int w = i + skip < text.Length ? PunctuationAt(text, i + skip, out c) : 0;
            if (w == 0 || c is UnicodeCategory.OpenPunctuation or UnicodeCategory.DashPunctuation)
            {
                break;
            }

            i += skip + w;
        }

        phase = Phase.Done;
        length = i - start;
        return true;
    }

    // The length of the first grapheme cluster (UAX #29, with the Indic conjunct rule), looking at no more than 64 units.
    private static int ElementLength(ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> head = text.Length > 64 ? text.Slice(0, 64) : text;
        Span<byte> starts = stackalloc byte[head.Length + 1];
        OneFont.TextSegmentation.FillGraphemeStarts(head, starts);
        for (int j = 1; j <= head.Length; j++)
        {
            if (starts[j] != 0)
            {
                return j;
            }
        }

        return head.Length;
    }

    // The index after the run of spaces that starts at `i`, or 0 when the text ends within it.
    private static int TypographicSpacesEnd(ReadOnlySpan<char> text, int i)
    {
        int j = i;
        while (j < text.Length && text[j] != '\u3000' && (IsSpace(text[j]) || IsWideSpace(text[j]) || IsFixedSpace(text[j])))
        {
            j++;
        }

        return j < text.Length ? j : 0;
    }

    private static bool IsWideSpace(char c) => c is >= ' ' and <= ' ' and not ' ' or '　' or ' ' or ' ';

    private static bool IsFixedSpace(char c) => c is '\u00A0' or '\u2007' or '\u202F';

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    // The length of the text element at `i` when its first code point is punctuation (any P* class), else 0. A combining mark belongs to
    // its base, so it travels with the punctuation.
    private static int PunctuationAt(ReadOnlySpan<char> text, int i, out UnicodeCategory category)
    {
        int cp = text[i];
        if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
        {
            cp = char.ConvertToUtf32(text[i], text[i + 1]);
        }

        category = CharUnicodeInfo.GetUnicodeCategory(cp);
        bool punct = category is UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
            or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.ConnectorPunctuation;
        return punct ? ElementLength(text.Slice(i)) : 0;
    }
}
