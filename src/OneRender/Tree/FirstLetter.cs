using System.Globalization;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using OneRender.Forms;
using OneRender.Style;

namespace OneRender.Tree;

// ::first-letter (CSS2 section 5.12.2; CSS Pseudo-Elements 4 section 2.2). The cascade serves one style per element; the front end finds
// the text the letter comes from and splits it into [text before][::first-letter][rest], so the box tree needs no special case: the
// letter is an inline (or floated) box like ::before.
public sealed partial class HtmlFrontEnd
{
    private void AddFirstLetter(DocumentStyles styles, Node owner, int ownerIdx)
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

        // Only block containers have a first formatted line (CSS Pseudo-Elements 4 section 2.2).
        ref readonly ComputedValues ov = ref _tree.Styles[_tree.StyleOf(ownerIdx)];
        if (!IsBlockContainer(in ov) || _tree.ReplacedOf(ownerIdx) != ReplacedKind.None || Classify(owner) != ControlKind.None)
        {
            return;
        }

        _letterSegments.Clear();
        FindFirstLetterText(ownerIdx, _letterSegments);
        foreach ((int node, int start, int length) in _letterSegments)
        {
            int parent = _tree.ParentOf(node);
            bool generated = (StyledNodeKind)_tree.KindOf(node) is StyledNodeKind.Before or StyledNodeKind.After;
            // The letter inherits from the box its text sits in (CSS Pseudo-Elements 4 section 2.2); text inside a generated box has that box as parent.
            StyleId sid = Resolve(fl, generated ? _tree.StyleOf(node) : _tree.StyleOf(parent), true, false);
            if (_tree.Styles[sid].Display.IsNone)
            {
                return;
            }

            _tree.SplitFirstLetter(node, start, length, sid, generated);
        }
    }

    private readonly List<(int Node, int Start, int Length)> _letterSegments = [];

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
    private void FindFirstLetterText(int ownerIdx, List<(int Node, int Start, int Length)> found)
    {
        FirstLetterExtent.Phase phase = FirstLetterExtent.Phase.Start;
        int n = _tree.FirstChildOf(ownerIdx);
        int depth = 0;
        while (n >= 0 && phase != FirstLetterExtent.Phase.Done)
        {
            var kind = (StyledNodeKind)_tree.KindOf(n);
            bool descend = false;
            switch (kind)
            {
                case StyledNodeKind.Text:
                    if (FirstLetterExtent.Step(_tree.TextOf(n), ref phase, out int start, out int length))
                    {
                        found.Add((n, start, length));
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

                    bool generatedText = kind != StyledNodeKind.Element && _tree.FirstChildOf(n) < 0;
                    bool flow = v.Display.IsContents || (_tree.ReplacedOf(n) == ReplacedKind.None && IsFlowChild(in v) && !(kind == StyledNodeKind.Element && IsLineBreak(n)));
                    if (!flow || (phase == FirstLetterExtent.Phase.NeedLetter && v.Display.IsBlockLevel))
                    {
                        phase = FirstLetterExtent.Phase.Done;
                        break;
                    }

                    if (generatedText)
                    {
                        if (FirstLetterExtent.Step(_tree.TextOf(n), ref phase, out int gs, out int gl))
                        {
                            found.Add((n, gs, gl));
                        }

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
            }

            n = n >= 0 ? _tree.NextSiblingOf(n) : -1;
        }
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
    public static bool Step(ReadOnlySpan<char> text, ref Phase phase, out int start, out int length)
    {
        int i = 0;
        start = 0;
        length = 0;
        if (phase == Phase.Start)
        {
            while (i < text.Length && IsSpace(text[i]))
            {
                i++;
            }

            if (i >= text.Length)
            {
                return false; // collapsible space alone has no first letter; look further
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
            while (i < text.Length && IsPunctuationAt(text, i, out int w))
            {
                i += w;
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

        i += StringInfo.GetNextTextElementLength(text.Slice(i));
        while (i < text.Length && IsPunctuationAt(text, i, out int w2))
        {
            i += w2;
        }

        phase = Phase.Done;
        length = i - start;
        return true;
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f' || (c > 127 && char.IsWhiteSpace(c) && c != '\u00A0' && c != '\u2007' && c != '\u202F');

    private static bool IsPunctuationAt(ReadOnlySpan<char> text, int i, out int width)
    {
        width = 1;
        int cp = text[i];
        if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
        {
            cp = char.ConvertToUtf32(text[i], text[i + 1]);
            width = 2;
        }

        UnicodeCategory c = CharUnicodeInfo.GetUnicodeCategory(cp);
        return c is UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
            or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.ConnectorPunctuation;
    }
}
