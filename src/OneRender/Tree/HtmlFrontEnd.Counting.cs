using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

// What a page with counters needs to know to take a change in place. Counter values and the depth of quotation marks run through the whole
// document (CSS Lists 3 section 4, CSS Generated Content 3 section 3), and only a build walks all of it. A change that leaves every box
// that counts where it is, counting what it did, leaves every value as it was.
public sealed partial class HtmlFrontEnd
{
    // Styled nodes whose building set, changed or read a counter or a quotation depth, with what it touched (GeneratedContent's name bits).
    // A reused slot is cleared when its new node is made.
    private readonly Dictionary<int, ulong> _counted = [];

    /// <summary>
    /// Whether a change that leaves the counting alone can be applied to the built page. Strings and target references read text from
    /// anywhere in the document, and paged builds are never updated, so those stay with a full build.
    /// </summary>
    internal bool CountsInPlace => References is null && (_use & (SheetUse.Strings | SheetUse.Targets)) == 0;

    /// <summary>Whether quotation marks are generated, whose characters follow the language of the content around them.</summary>
    internal bool UsesQuotes => (_use & SheetUse.Quotes) != 0;

    /// <summary>Whether other sheets use the features that run through the whole document differently from those the tree was built from.</summary>
    internal bool SheetUseChanged(DocumentStyles styles) => GeneratedContent.UseOf(styles, textOnly: false) != _use || GeneratedContent.MentionsRunning(styles) != _running;

    /// <summary>
    /// Set by <see cref="BuildSubtree"/> when what it built shows a counter or a quotation mark, or changes one that is shown, which only a
    /// full build numbers correctly. A count that nothing shows (the items of a list without numbers) does not matter.
    /// </summary>
    internal bool CountedInSubtree { get; private set; }

    private int CounterUses => _gc?.Uses ?? 0;

    private ulong BeginCounting() => _gc?.BeginCounting() ?? 0;

    private ulong NoteCounted(int idx, int usesBefore, ulong outer)
    {
        ulong touched = _gc?.EndCounting(outer) ?? 0;
        if (CounterUses != usesBefore)
        {
            _counted[idx] = _counted.GetValueOrDefault(idx) | touched;
        }

        return touched;
    }

    private ulong ShownNames => _gc?.ReadNames ?? 0;

    /// <summary>Whether taking a styled node and everything under it away changes a count that is shown.</summary>
    internal bool RemovalShows(int idx) => SubtreeTouches(idx, ShownNames);

    /// <summary>Whether moving a styled node can change what is shown: it shows a count itself, or changes one that is shown.</summary>
    internal bool MoveShows(int idx) => SubtreeTouches(idx, ShownNames | GeneratedContent.ReadsFlag);

    private bool SubtreeTouches(int idx, ulong names)
    {
        if (_counted.Count == 0)
        {
            return false;
        }

        for (int n = idx; n >= 0;)
        {
            if (_counted.TryGetValue(n, out ulong touched) && (touched & names) != 0)
            {
                return true;
            }

            if (_tree.FirstChildOf(n) >= 0)
            {
                n = _tree.FirstChildOf(n);
                continue;
            }

            while (n != idx && _tree.NextSiblingOf(n) < 0)
            {
                n = _tree.ParentOf(n);
            }

            n = n == idx ? -1 : _tree.NextSiblingOf(n);
        }

        return false;
    }

    /// <summary>
    /// Whether a built element and its generated boxes count the same under a new view of the cascade as under the styles they were last
    /// given. To be asked before the styled tree is restyled.
    /// </summary>
    internal bool CountsAsBefore(int idx, StyleSource styles)
    {
        int source = _tree.SourceIndexOf(idx);
        if (source < 0 || _tree.KindOf(idx) != (byte)StyledNodeKind.Element)
        {
            return true;
        }

        Node element = styles.Document.GetNode(source);
        ComputedStyle? was = _tree.ComputedSourceOf(idx);
        if (was is null || Counting.Of(was, false) != Counting.Of(styles.GetStyle(element), false))
        {
            return false;
        }

        for (int c = _tree.FirstChildOf(idx); c >= 0; c = _tree.NextSiblingOf(c))
        {
            PseudoElementKind kind;
            switch ((StyledNodeKind)_tree.KindOf(c))
            {
                case StyledNodeKind.Before:
                    kind = PseudoElementKind.Before;
                    break;
                case StyledNodeKind.After:
                    kind = PseudoElementKind.After;
                    break;
                case StyledNodeKind.Marker:
                    kind = PseudoElementKind.Marker;
                    break;
                default:
                    continue;
            }

            ComputedStyle? then = _tree.ComputedSourceOf(c), now = styles.GetPseudoStyle(element, kind);
            if (!ReferenceEquals(then, now) && (then is null || now is null || Counting.Of(then, true) != Counting.Of(now, true)))
            {
                return false;
            }
        }

        return true;
    }

    // The declarations of one box that reach counters or quotation marks. The display matters only for a box that counts, or a generated
    // one, so that showing and hiding other elements stays in place.
    private readonly record struct Counting(string? Reset, string? Increment, string? Set, bool ListItem, string Type, string Contain, string? Display, string? Content, string? Quotes)
    {
        public static Counting Of(ComputedStyle cs, bool generated)
        {
            string? reset = Value(cs, "counter-reset"), increment = Value(cs, "counter-increment"), set = Value(cs, "counter-set");
            string display = cs.GetPropertyValue("display");
            bool listItem = display.Contains("list-item", StringComparison.Ordinal);
            bool counts = generated || listItem || reset is not null || increment is not null || set is not null;
            return new Counting(reset, increment, set, listItem, cs.GetPropertyValue("list-style-type"), cs.GetPropertyValue("contain"),
                counts ? display : null, generated ? cs.GetPropertyValue("content") : null, generated ? cs.GetPropertyValue("quotes") : null);
        }

        private static string? Value(ComputedStyle cs, string property)
        {
            StyleValue? v = cs.GetValue(property);
            return v is null || v.IsInitial ? null : v.Text;
        }
    }
}
