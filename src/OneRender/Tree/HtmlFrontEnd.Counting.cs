using OneRender.Style;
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
    // Whether TryRecount can answer for this page.
    internal bool CanRecount => CountsInPlace && _gcConfigured;

    internal bool CountersOn => _gcConfigured && _gc!.CountersOn;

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
    // Counter values and quote depths run through the whole document (CSS Lists 3 section 4, CSS Generated Content 3 section 3). This walks
    // the styled tree as a build walks the document, without making anything, and gives each box that shows one the text a build would give it.
    // False when the tree holds a box this walk cannot answer for; the page is then built again.
    internal bool TryRecount(DocumentStyles view, CancellationToken cancellationToken)
    {
        if (!CountsInPlace || !_gcConfigured || _tree.Count == 0)
        {
            return false;
        }

        _current = view;
        _gc!.Configure(view, _ownRefs, _use);
        _tree.AuthorCounterStyles = _gc.User;
        _counted.Clear();
        Document doc = view.Document;
        var stack = new Stack<(int Node, int Depth, bool Leaving)>();
        stack.Push((0, 0, false));
        var children = new List<int>();
        int visited = 0;
        while (stack.TryPop(out (int Node, int Depth, bool Leaving) at))
        {
            if ((++visited & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            (int idx, int depth, bool leaving) = at;
            if (leaving)
            {
                _gc.Exit(depth);
                continue;
            }

            if ((StyledNodeKind)_tree.KindOf(idx) is StyledNodeKind.Before or StyledNodeKind.After)
            {
                int owner = _tree.SourceIndexOf(_tree.ParentOf(idx));
                if (owner < 0 || !TryRecountPseudo(idx, doc.GetNode(owner), depth, view))
                {
                    return false;
                }

                continue;
            }

            ref readonly ComputedValues v = ref _tree.Styles[_tree.StyleOf(idx)];
            if (v.Display.IsNone)
            {
                continue;
            }

            int source = _tree.SourceIndexOf(idx);
            Node element = source < 0 ? default : doc.GetNode(source);
            bool listItem = v.Display.IsListItem, contents = v.Display.IsContents;
            if (!element.IsNull)
            {
                int uses = CounterUses;
                ulong outer = BeginCounting();
                ComputedStyle now = view.GetStyle(element);
                _gc.Enter(now, element, depth, false);
                _tree.SetComputedSource(idx, now); // what the next change is compared with
                NoteCounted(idx, uses, outer);
                if (listItem && _tree.ReplacedOf(idx) == ReplacedKind.None)
                {
                    uses = CounterUses;
                    outer = BeginCounting();
                    bool done = TryRecountMarker(view.GetPseudoStyle(element, PseudoElementKind.Marker), idx, element, depth + 1);
                    NoteCounted(idx, uses, outer);
                    if (!done)
                    {
                        return false;
                    }
                }
            }
            else if (listItem)
            {
                return false;
            }

            // A node with no element of its own (a wrapper the engine adds) is not a level of the document.
            int below = element.IsNull || contents ? depth : depth + 1;
            children.Clear();
            for (int c = _tree.FirstChildOf(idx); c >= 0; c = _tree.NextSiblingOf(c))
            {
                children.Add(c);
            }

            if (!element.IsNull)
            {
                stack.Push((idx, depth, true));
            }

            // ::before comes first and ::after last among the children, so the order of the stack is the order of the document.
            for (int k = children.Count - 1; k >= 0; k--)
            {
                int c = children[k];
                switch ((StyledNodeKind)_tree.KindOf(c))
                {
                    case StyledNodeKind.Element:
                        stack.Push((c, below, false));
                        break;
                    case StyledNodeKind.Before:
                    case StyledNodeKind.After:
                        if (element.IsNull)
                        {
                            return false;
                        }

                        stack.Push((c, below, false));
                        break;
                    case StyledNodeKind.FirstLetter:
                    case StyledNodeKind.ScrollButton:
                    case StyledNodeKind.ScrollButtonSibling:
                    case StyledNodeKind.ScrollMarker:
                    case StyledNodeKind.ScrollMarkerGroup:
                        return false;
                }
            }
        }

        return true;
    }

    private bool TryRecountMarker(ComputedStyle? marker, int itemIdx, Node element, int depth)
    {
        MarkerKind kind = MarkerContent(marker, itemIdx, element, depth, out _, out ComputedValues mv, out string text);
        // Markers numbered by their place in the list, without counters, are numbered by their list.
        if (kind != MarkerKind.Text || !(_gc!.CountersOn || mv.Content == ContentKind.Other))
        {
            return true;
        }

        for (int c = _tree.FirstChildOf(itemIdx); c >= 0; c = _tree.NextSiblingOf(c))
        {
            if (_tree.KindOf(c) == (byte)StyledNodeKind.Marker)
            {
                _tree.SetCountedText(_tree.Make(c), text);
                return true;
            }
        }

        return false;
    }

    // A ::before or ::after box of an element: its counter changes, then its text.
    private bool TryRecountPseudo(int idx, Node owner, int depth, DocumentStyles styles)
    {
        PseudoElementKind pseudo = _tree.KindOf(idx) == (byte)StyledNodeKind.Before ? PseudoElementKind.Before : PseudoElementKind.After;
        if (styles.GetPseudoStyle(owner, pseudo) is not { } cs)
        {
            return false;
        }

        ref readonly ComputedValues v = ref _tree.Styles[_tree.StyleOf(idx)];
        int uses = CounterUses;
        ulong outer = BeginCounting();
        _gc!.Enter(cs, owner, depth, true);
        _tree.SetComputedSource(idx, cs);
        int textTarget = idx;
        if (v.Display.IsListItem && _gc.CountersOn)
        {
            ComputedStyle? mk = styles.GetPseudoStyle(owner, pseudo == PseudoElementKind.Before ? PseudoElementKind.BeforeMarker : PseudoElementKind.AfterMarker);
            if (!TryRecountMarker(mk, idx, owner, depth + 1))
            {
                return false;
            }

            textTarget = -1;
            for (int c = _tree.FirstChildOf(idx); c >= 0; c = _tree.NextSiblingOf(c))
            {
                if (_tree.KindOf(c) == (byte)StyledNodeKind.Text)
                {
                    textTarget = c;
                }
            }
        }

        if (v.Content == ContentKind.Other && v.ContentImage.Kind == ImageSourceKind.None)
        {
            string generated = Generated().Evaluate(v.ContentText, owner, false, v.Quotes, keepImages: true);
            if (textTarget < 0 || generated.Contains(StyleComputer.ImageStart, StringComparison.Ordinal))
            {
                return false;
            }

            _tree.SetCountedText(_tree.Make(textTarget), generated);
        }

        NoteCounted(idx, uses, outer);
        _gc.Exit(depth);
        return true;
    }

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
        private static readonly CascadeProperty CounterReset = new("counter-reset");
        private static readonly CascadeProperty CounterIncrement = new("counter-increment");
        private static readonly CascadeProperty CounterSet = new("counter-set");
        private static readonly CascadeProperty DisplayProperty = new("display");
        private static readonly CascadeProperty ListStyleType = new("list-style-type");
        private static readonly CascadeProperty ContainProperty = new("contain");
        private static readonly CascadeProperty ContentProperty = new("content");
        private static readonly CascadeProperty QuotesProperty = new("quotes");

        public static Counting Of(ComputedStyle cs, bool generated)
        {
            string? reset = Value(cs, CounterReset), increment = Value(cs, CounterIncrement), set = Value(cs, CounterSet);
            string display = DisplayProperty.TextIn(cs);
            bool listItem = display.Contains("list-item", StringComparison.Ordinal);
            bool counts = generated || listItem || reset is not null || increment is not null || set is not null;
            return new Counting(reset, increment, set, listItem, ListStyleType.TextIn(cs), ContainProperty.TextIn(cs),
                counts ? display : null, generated ? ContentProperty.TextIn(cs) : null, generated ? QuotesProperty.TextIn(cs) : null);
        }

        private static string? Value(ComputedStyle cs, CascadeProperty property)
        {
            StyleValue? v = property.ValueIn(cs);
            return v is null || v.IsInitial ? null : v.Text;
        }
    }
}
