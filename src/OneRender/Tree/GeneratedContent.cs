using System.Runtime.CompilerServices;
using System.Text;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

/// <summary>Features of the author sheets that need work across the whole document.</summary>
[Flags]
internal enum SheetUse
{
    None = 0,

    /// <summary>Counter properties or counter functions.</summary>
    Counters = 1,

    /// <summary><c>string-set</c>.</summary>
    Strings = 2,

    /// <summary><c>target-counter()</c> and its relatives.</summary>
    Targets = 4,

    /// <summary>Quotation marks, whose nesting depth runs through the document.</summary>
    Quotes = 8,

    /// <summary><c>@counter-style</c> rules, which markers need even when nothing counts.</summary>
    CounterStyle = 16,

    /// <summary>
    /// The text mentions counters or list items. A list item that plain numbering cannot number (outside a list, or generated) then turns
    /// the counters on.
    /// </summary>
    ListItemText = 32,
}

/// <summary>An assignment made by <c>string-set</c> on an element (GCPM 3 §2.1).</summary>
internal readonly record struct StringSetEvent(Node Element, string Name, string Value);

/// <summary>A running element: an element whose <c>position</c> is <c>running(name)</c> (GCPM 3 §3.1), taken out of the flow.</summary>
internal readonly record struct RunningEvent(Node Element, string Name);

/// <summary>
/// What generated content needs to know about other places in the document: the counters in scope at each element with an <c>id</c>,
/// and (once the document is paginated) the page each such element starts on. Built by one pass and read by the next, because a
/// <c>target-counter()</c> may point forward.
/// </summary>
internal sealed class ReferenceTable
{
    /// <summary>Most elements with an id whose counters are remembered.</summary>
    public const int MaxTargets = 200_000;

    /// <summary>The counters in scope at a target and the page it starts on.</summary>
    public sealed class Target
    {
        /// <summary>The element.</summary>
        public Node Element;

        /// <summary>The counters in scope at the element, in nesting order.</summary>
        public (string Name, long Value)[] Counters = [];

        /// <summary>The 1-based page number the element starts on; 0 until known.</summary>
        public int Page;
    }

    /// <summary>Targets by id.</summary>
    public Dictionary<string, Target> Targets { get; } = new(StringComparer.Ordinal);

    /// <summary>The number of pages of the previous pass, for <c>counter(pages)</c>; 0 until known.</summary>
    public int Pages { get; set; }

    /// <summary>The 1-based page number <c>counter(page)</c> reads, for a page-margin layer; 0 in ordinary content, where it reads 0.</summary>
    public int PageNumber { get; set; }

    /// <summary>The <c>string-set</c> assignments of the last build, in document order.</summary>
    public List<StringSetEvent> StringSets { get; } = [];

    /// <summary>The running elements of the last build, in document order.</summary>
    public List<RunningEvent> Running { get; } = [];

    /// <summary>Set when an evaluation needed a page number that is not known yet.</summary>
    public bool NeedsPages { get; set; }
}

/// <summary>
/// Evaluates the generated content of one build over a document: the counters of CSS Lists 3 §4, <c>content</c> values,
/// <c>string-set</c> and the targets of <c>target-counter()</c> (CSS Generated Content 3, GCPM 3). Only a document whose author sheets
/// mention a feature pays for it.
/// </summary>
internal sealed class GeneratedContent
{
    private const int MaxCounters = 4096;
    private const int MaxTextLength = 1 << 16;

    private struct Counter
    {
        public string Name;
        public long Value;
        public int Depth;
        public int CreatorDepth; // the depth of the element that made it (its scope may reach one level deeper)
        public bool Reversed; // a reversed(name) counter: its default increment is -1 (CSS Lists 3 section 4.4.2)
    }

    private ReferenceTable _refs = new();
    private DocumentStyles? _styles;
    private int _scanBudget;
    private bool _counters;
    private bool _strings;
    private bool _targets;
    private readonly Dictionary<string, ContentList> _parsed = new(StringComparer.Ordinal);
    private readonly StringBuilder _sb = new();
    private Counter[] _stack = new Counter[16];
    private int _n;
    private int _quoteDepth;
    private string _quotes = "auto"; // the quotes property of the box being evaluated
    private string _quoteLang = string.Empty; // the language `quotes: auto` takes its marks from

    /// <summary>Creates an evaluator; <see cref="Configure"/> readies it for a build.</summary>
    private CounterStyles.UserSet? _user;

    /// <summary>The counter styles the document's own <c>@counter-style</c> rules define; null when it has none.</summary>
    internal CounterStyles.UserSet? User => _user;

    public GeneratedContent()
    {
    }

    /// <summary>Set by the front end when the markup needs the list-item counter (see <see cref="MentionsInMarkup"/>).</summary>
    public bool ForceCounters { get; set; }

    /// <summary>Goes up each time a counter or the quotation depth is set, changed or read.</summary>
    public int Uses { get; private set; }

    // Which counters the boxes made since the last BeginCounting changed (a bit per name), and whether they showed any. ReadNames holds every
    // counter or quotation depth that has been shown since Configure: a change to one that nothing shows cannot be seen.
    public const ulong ReadsFlag = 1UL << 63, QuoteName = 1UL;
    private const int LastNameBit = 62;
    private readonly Dictionary<string, int> _nameBits = new(StringComparer.Ordinal);
    private ulong _touched;

    public ulong ReadNames { get; private set; }

    public ulong BeginCounting()
    {
        ulong outer = _touched;
        _touched = 0;
        return outer;
    }

    /// <summary>What was touched since the matching <see cref="BeginCounting"/>, which is also added to the surrounding span.</summary>
    public ulong EndCounting(ulong outer)
    {
        ulong mine = _touched;
        _touched |= outer;
        return mine;
    }

    // Bit 0 is the quotation depth; names past the last bit share it, which only makes a rebuild more likely.
    private ulong NameBit(string name)
    {
        if (!_nameBits.TryGetValue(name, out int bit))
        {
            bit = Math.Min(_nameBits.Count + 1, LastNameBit);
            _nameBits.Add(name, bit);
        }

        return 1UL << bit;
    }

    private void NoteRead(ulong names) => ReadNames |= names;

    /// <summary>Whether counters are being tracked for this build.</summary>
    public bool CountersOn => _counters;

    /// <summary>Whether the document has leaders to place (the layout then needs the leader mark).</summary>
    public bool UsesLeaders { get; private set; }

    /// <summary>Whether some content depends on page numbers.</summary>
    public bool UsesPageReferences { get; private set; }

    /// <summary>Whether the author sheets mention <c>running(</c>, so elements must be checked for <c>position: running()</c>.</summary>
    public static bool MentionsRunning(DocumentStyles styles)
    {
        IReadOnlyList<StyleSheetInfo> sheets = styles.Sheets;
        for (int i = 0; i < sheets.Count; i++)
        {
            if (sheets[i].Origin == StyleOrigin.Author && sheets[i].Sheet.Mentions("running("))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly CascadeProperty CounterReset = new("counter-reset");
    private static readonly CascadeProperty CounterIncrement = new("counter-increment");
    private static readonly CascadeProperty CounterSet = new("counter-set");
    private static readonly CascadeProperty StringSet = new("string-set");
    private static readonly CascadeProperty ContentProperty = new("content");
    private static readonly CascadeProperty PositionProperty = new("position");
    private static readonly CascadeProperty ContainProperty = new("contain");
    private static readonly CascadeProperty ContainerTypeProperty = new("container-type");
    private static readonly CascadeProperty DisplayProperty = new("display");

    /// <summary>The name of <c>position: running(name)</c> on a style, or null when the position is anything else.</summary>
    public static string? RunningName(ComputedStyle cs)
    {
        StyleValue? v = PositionProperty.ValueIn(cs);
        if (v is null || v.IsInitial)
        {
            return null;
        }

        string t = v.Text.Trim();
        if (!t.StartsWith("running(", StringComparison.OrdinalIgnoreCase) || !t.EndsWith(')'))
        {
            return null;
        }

        string name = t[8..^1].Trim();
        return name.Length is > 0 and <= 256 && name.IndexOfAny([' ', ',', '(', ')']) < 0 ? name : null;
    }

    /// <summary>
    /// Whether the markup itself drives the list-item counter in a way plain numbering cannot: a reversed list, an item with a <c>value</c>
    /// attribute, or a style attribute that sets counters (style attributes are not in the sheet text).
    /// </summary>
    public static bool MentionsInMarkup(Document doc)
    {
        Node root = doc.DocumentElement;
        if (root.IsNull)
        {
            return false;
        }

        Node n = root;
        int budget = MaxScanNodes;
        while (!n.IsNull && budget-- > 0)
        {
            if (n.Kind == NodeKind.Element && MarkupCounts(n))
            {
                return true;
            }

            // Pre-order walk with parent links, so no stack is needed.
            Node next = n.FirstChild;
            while (next.IsNull)
            {
                if (n.Index == root.Index)
                {
                    return false;
                }

                next = n.NextSibling;
                if (next.IsNull)
                {
                    n = n.Parent;
                }
            }

            n = next;
        }

        return false;
    }

    private static readonly ConditionalWeakTable<Stylesheet, StrongBox<SheetUse>> UseCache = [];

    /// <summary>
    /// What the author sheets use of the features that run through the whole document. It is read from the declarations, so a class name
    /// or a comment that only spells one of them does not count; every rule is looked at, whether or not it matches anything.
    /// </summary>
    /// <param name="styles">The cascade.</param>
    /// <param name="textOnly">Judge by the sheet text alone, which includes rules the walk does not enter (the margin boxes of <c>@page</c>).</param>
    public static SheetUse UseOf(DocumentStyles styles, bool textOnly)
    {
        SheetUse use = SheetUse.None;
        IReadOnlyList<StyleSheetInfo> sheets = styles.Sheets;
        for (int i = 0; i < sheets.Count; i++)
        {
            if (sheets[i].Origin != StyleOrigin.Author)
            {
                continue;
            }

            Stylesheet sheet = sheets[i].Sheet;
            SheetUse text = TextUse(sheet);
            if (textOnly || text == SheetUse.None)
            {
                use |= text;
                continue;
            }

            use |= UseCache.GetValue(sheet, static s => new StrongBox<SheetUse>(DeclaredUse(s))).Value | (text & SheetUse.ListItemText);
        }

        return use;
    }

    private static SheetUse TextUse(Stylesheet sheet)
    {
        SheetUse use = SheetUse.None;
        if (sheet.Mentions("counter"))
        {
            use |= SheetUse.Counters | SheetUse.ListItemText | SheetUse.CounterStyle;
        }

        if (sheet.Mentions("list-item"))
        {
            use |= SheetUse.Counters | SheetUse.ListItemText;
        }

        if (sheet.Mentions("string-set"))
        {
            use |= SheetUse.Strings;
        }

        if (sheet.Mentions("target-"))
        {
            use |= SheetUse.Targets | SheetUse.ListItemText;
        }

        if (sheet.Mentions("-quote"))
        {
            use |= SheetUse.Quotes;
        }

        return use;
    }

    // CSS Generated Content for Paged Media 3 section 1.1: `string-set: none` sets nothing, and the property does not inherit, so the CSS-wide
    // keywords set nothing either. Sheets that reset every property name it so.
    private static bool SetsStrings(ReadOnlySpan<char> value)
    {
        value = value.Trim();
        foreach (string keyword in s_noStrings)
        {
            if (value.Equals(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static readonly string[] s_noStrings = ["none", "initial", "unset", "inherit", "revert", "revert-layer"];

    // Walks the rules with an explicit stack: nesting depth is the author's. Values are searched as written, so a function or keyword that
    // reaches content through a custom property counts too.
    private static SheetUse DeclaredUse(Stylesheet sheet)
    {
        SheetUse use = SheetUse.None;
        var stack = new Stack<CssNode>();
        foreach (CssNode rule in sheet.Rules)
        {
            stack.Push(rule);
        }

        while (stack.Count > 0)
        {
            CssNode node = stack.Pop();
            if (node.Kind == CssNodeKind.Declaration)
            {
                if (node.NameEqualsIgnoreCase("counter-reset") || node.NameEqualsIgnoreCase("counter-increment") || node.NameEqualsIgnoreCase("counter-set"))
                {
                    use |= SheetUse.Counters;
                }
                else if (node.NameEqualsIgnoreCase("string-set") && SetsStrings(node.ValueText))
                {
                    use |= SheetUse.Strings;
                }

                ReadOnlySpan<char> value = node.ValueText;
                if (value.Contains("counter(", StringComparison.OrdinalIgnoreCase) || value.Contains("counters(", StringComparison.OrdinalIgnoreCase))
                {
                    use |= SheetUse.Counters;
                }

                if (value.Contains("target-counter", StringComparison.OrdinalIgnoreCase) || value.Contains("target-text(", StringComparison.OrdinalIgnoreCase))
                {
                    use |= SheetUse.Targets;
                }

                if (value.Contains("open-quote", StringComparison.OrdinalIgnoreCase) || value.Contains("close-quote", StringComparison.OrdinalIgnoreCase))
                {
                    use |= SheetUse.Quotes;
                }

                continue;
            }

            if (node.Kind == CssNodeKind.AtRule && node.NameEqualsIgnoreCase("counter-style"))
            {
                use |= SheetUse.CounterStyle;
                continue;
            }

            foreach (CssNode child in node.Children)
            {
                stack.Push(child);
            }
        }

        return use;
    }

    /// <summary>Whether an element's own markup drives counters in a way plain list numbering cannot.</summary>
    public static bool MarkupCounts(Node element)
    {
        if (!element.HasAttributes)
        {
            return false;
        }

        string tag = element.LocalName;
        bool isOl = tag == "ol", isLi = tag == "li";
        foreach (Attr a in element.Attributes)
        {
            string an = a.LocalName;
            if ((isOl && an == "reversed") || (isLi && an == "value") || (an == "style" && a.Value.Contains("counter", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    // An element built again in a kept page is read from the cascade it is built from.
    public void UseStyles(DocumentStyles styles) => _styles = styles;

    /// <summary>Readies the evaluator for one build, switching on the features the document uses, and forgets the previous build.</summary>
    /// <param name="styles">The cascade.</param>
    /// <param name="refs">The table shared between passes.</param>
    /// <param name="use">What the author sheets use (see <see cref="UseOf"/>).</param>
    public void Configure(DocumentStyles styles, ReferenceTable refs, SheetUse use)
    {
        _user = CounterStyles.UserSet.From(styles);

        // Style attributes are not in the sheets; the front end sets ForceCounters for those.
        _refs = refs;
        _styles = styles;
        _scanBudget = MaxScanNodes;
        _counters = (use & (SheetUse.Counters | SheetUse.Targets)) != 0 || ForceCounters;
        _strings = (use & SheetUse.Strings) != 0;
        _targets = (use & SheetUse.Targets) != 0;
        _n = 0;
        _quoteDepth = 0;
        _nameBits.Clear();
        _touched = ReadNames = 0;
        _containN = 0;
        UsesLeaders = false;
        UsesPageReferences = false;
        _refs.StringSets.Clear();
    }

    /// <summary>
    /// Applies the counter and string-set properties of an element (or a generated box, with <paramref name="pseudo"/>) that has
    /// just been created at nesting depth <paramref name="depth"/> (the root is 0).
    /// </summary>
    public void Enter(ComputedStyle cs, Node owner, int depth, bool pseudo)
    {
        if (!pseudo && _containN < _contain.Length && ContainsStyle(cs))
        {
            // Quotes opened or closed inside a style-contained subtree do not change the depth outside it (CSS Containment 2 section 4.5).
            // Until its own counters are made the element still answers to the containment around it (its own counter changes are not scoped
            // by its own containment, CSS Containment 2 section 4.5); the base moves up once they are.
            _contain[_containN] = (depth, _quoteDepth, _containN > 0 ? _contain[_containN - 1].StackBase : 0);
            _containN++;
        }

        if (_counters)
        {
            string? reset = Declared(cs, CounterReset);
            string? inc = Declared(cs, CounterIncrement);
            string? set = Declared(cs, CounterSet);

            // CSS Lists 3 section 4: counter properties act on elements that generate a box; display: contents generates none.
            bool noBox = !pseudo && IsDisplayContents(cs);
            if (noBox)
            {
                reset = inc = set = null;
            }

            if (!pseudo && !noBox)
            {
                ImplicitListItemCounter(cs, owner, depth, reset, inc, set);
            }

            if (!pseudo && reset is not null && reset.Equals("list-item", StringComparison.OrdinalIgnoreCase) && owner.LocalName == "ol" && CounterReset.ValueIn(cs)?.Source?.Origin == StyleOrigin.UserAgent)
            {
                // The user agent's own reset of a list: the start and reversed attributes of an ol refine it (HTML Standard section 4.4.5).
                string? st0 = owner.GetAttribute("start");
                bool hasStart0 = st0 is not null && int.TryParse(st0.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int sv0);
                int start0 = hasStart0 ? Math.Clamp(int.Parse(st0!.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture), -1_000_000, 1_000_000) : 0;
                if (owner.HasAttribute("reversed"))
                {
                    reset = hasStart0 ? "reversed(list-item) " + (start0 + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : "reversed(list-item)";
                }
                else if (hasStart0)
                {
                    reset = "list-item " + (start0 - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            if (reset is not null)
            {
                ForEachCounter(reset, 0, depth, 0, owner);
            }

            if (!noBox)
            {
                ImplicitListItemIncrement(cs, owner, depth, inc, set, pseudo);
            }

            if (inc is not null)
            {
                ForEachCounter(inc, 1, depth, 1, owner);
            }

            if (set is not null)
            {
                ForEachCounter(set, 0, depth, 2, owner);
            }

            if (!pseudo)
            {
                ImplicitValueSet(cs, owner, depth, set);
            }
        }

        if (!pseudo && _containN > 0 && _contain[_containN - 1].Depth == depth && _contain[_containN - 1].StackBase <= _n)
        {
            // CSS Containment 2 section 4.5: the counters the contained element itself makes belong to its outside, so its descendants
            // cannot change them and make counters of their own instead.
            _contain[_containN - 1].StackBase = _n;
        }

        if (_targets && !pseudo)
        {
            RecordTarget(owner);
        }

        if (_strings && !pseudo)
        {
            string? ss = Declared(cs, StringSet);
            if (ss is not null)
            {
                ApplyStringSet(ss, owner);
            }
        }
    }

    // CSS Lists 3 section 4.4: ol, ul and menu reset the list-item counter and every list item increments it, unless the author's own
    // counter-reset, counter-increment or counter-set names it. The start attribute of an ol and the value attribute of an li set it (HTML
    // Standard rendering section 15.3.8).
    private void ImplicitListItemCounter(ComputedStyle cs, Node owner, int depth, string? reset, string? inc, string? set)
    {
        string tag = owner.LocalName;
        if ((tag is "ol" or "ul" or "menu") && reset is null)
        {
            string? start = tag == "ol" ? owner.GetAttribute("start") : null;
            bool hasStart = start is not null && int.TryParse(start.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int s0);
            int sv = hasStart ? Math.Clamp(int.Parse(start!.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture), -1_000_000, 1_000_000) : 0;
            if (tag == "ol" && owner.HasAttribute("reversed"))
            {
                // HTML Standard section 4.4.5: a reversed list counts down from its start attribute, else from its number of items.
                ForEachCounter(hasStart ? "reversed(list-item) " + (sv + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : "reversed(list-item)", 0, depth, 0, owner);
            }
            else
            {
                int first = hasStart ? sv - 1 : 0;
                ForEachCounter("list-item " + first.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, depth, 0, owner);
            }
        }

    }

    // The list item's own increment of list-item. It comes after the element's counter-reset (CSS Lists 3 section 4.4.1: reset, increment, set),
    // so an item that also resets the counter counts itself.
    private void ImplicitListItemIncrement(ComputedStyle cs, Node owner, int depth, string? inc, string? set, bool pseudo)
    {
        if (IsListItem(cs) && (pseudo || !HasValueAttribute(owner.LocalName, owner, out _)) && !NamesListItem(inc) && !NamesListItem(set))
        {
            ForEachCounter("list-item", 1, depth, 1, owner);
        }
    }

    private static bool HasValueAttribute(string tag, Node owner, out int v)
    {
        v = 0;
        string? value = tag == "li" ? owner.GetAttribute("value") : null;
        return value is not null && int.TryParse(value.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out v);
    }

    // The value attribute of an li sets the list-item counter after the element's own counter-increment (CSS Lists 3 section 4.4.1 orders
    // reset, increment, set; HTML Standard rendering section 15.3.8).
    private void ImplicitValueSet(ComputedStyle cs, Node owner, int depth, string? set)
    {
        if (IsListItem(cs) && HasValueAttribute(owner.LocalName, owner, out int v) && !NamesListItem(set))
        {
            ForEachCounter("list-item " + Math.Clamp(v, -1_000_000, 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture), 0, depth, 2, owner);
        }
    }

    private static bool NamesListItem(string? list) => list is not null && list.Contains("list-item", StringComparison.OrdinalIgnoreCase);

    /// <summary>An element at nesting depth <paramref name="depth"/> has ended: the counters its children created go out of scope.</summary>
    public void Exit(int depth)
    {
        while (_containN > 0 && _contain[_containN - 1].Depth >= depth)
        {
            _quoteDepth = _contain[--_containN].SavedQuoteDepth;
        }

        while (_n > 0 && _stack[_n - 1].Depth > depth)
        {
            _n--;
        }
    }

    private static string? Declared(ComputedStyle cs, CascadeProperty property)
    {
        StyleValue? v = property.ValueIn(cs);
        if (v is null || v.IsInitial)
        {
            return null;
        }

        string t = v.Text;
        return t.Length == 0 || t.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : t;
    }

    // counter-reset / counter-increment / counter-set: [ <name> <integer>? ]+ . mode 0 reset, 1 increment, 2 set.
    private void ForEachCounter(string list, int defaultValue, int depth, int mode, Node owner)
    {
        Uses++;
        int i = 0;
        string[] words = list.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        while (i < words.Length)
        {
            string name = words[i++];
            bool reversed = false;
            if (name.Contains('(', StringComparison.Ordinal))
            {
                // reversed(name): the counter counts down from the number of its increments.
                reversed = mode == 0 && name.StartsWith("reversed(", StringComparison.OrdinalIgnoreCase);
                int close = name.IndexOf(')', StringComparison.Ordinal);
                name = close > 0 ? name[(name.IndexOf('(', StringComparison.Ordinal) + 1)..close] : name[(name.IndexOf('(', StringComparison.Ordinal) + 1)..];
            }

            long value = defaultValue;
            bool given = false;
            if (i < words.Length && long.TryParse(words[i], System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out long parsed))
            {
                value = Math.Clamp(parsed, -MaxCounter, MaxCounter);
                given = true;
                i++;
            }

            if (reversed && !given && name.Length > 0)
            {
                value = ReversedInitial(owner, name);
            }

            if (name.Length == 0 || name.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            _touched |= NameBit(name);
            switch (mode)
            {
                case 0:
                    Push(name, value, depth, replaceSibling: true, reversed);
                    break;
                case 1:
                {
                    int k = FindModifiable(name);
                    if (k < 0)
                    {
                        Push(name, 0, depth, false);
                        k = _n - 1;
                    }

                    if (k >= 0)
                    {
                        // A reversed list-item counter counts down by default; any other reversed counter takes the increment as written (the reference
                        // browser does not negate it).
                        if (!given && _stack[k].Reversed && name.Equals("list-item", StringComparison.Ordinal))
                        {
                            value = -value;
                        }

                        // CSS Lists 3 section 4.2: a counter is a 32-bit integer in the reference browser; an increment that would leave that
                        // range is not applied (css-lists counter-reset-increment-overflow-underflow).
                        long sum = _stack[k].Value + value;
                        if (sum >= int.MinValue && sum <= int.MaxValue)
                        {
                            _stack[k].Value = sum;
                        }
                        else if (Math.Abs(_stack[k].Value) > int.MaxValue)
                        {
                            _stack[k].Value = Math.Clamp(sum, -MaxCounter, MaxCounter);
                        }
                    }

                    break;
                }

                default:
                {
                    int k = FindModifiable(name);
                    if (k < 0)
                    {
                        Push(name, value, depth, false);
                    }
                    else
                    {
                        _stack[k].Value = value;
                    }

                    break;
                }
            }
        }
    }

    // Elements with style containment that are open, with the quote depth to restore when each ends.
    private readonly (int Depth, int SavedQuoteDepth, int StackBase)[] _contain = new (int, int, int)[256];
    private int _containN;

    private const int MaxScanNodes = 2_000_000;

    // Counter values stay inside this so that adding to one never overflows (CSS Lists 3 section 4.4: values beyond the implementation's range clamp).
    private const long MaxCounter = 1L << 60;

    // CSS Lists 3 section 4.4.2: a reversed counter without a value starts at the sum of the negated increments of the elements in its
    // scope, plus the last non-zero one, so that the first of them shows the count. Elements in a nested counter of the same name, and
    // after a sibling that makes a new one, are not in this scope. The walk is bounded.
    private int ReversedInitial(Node owner, string name)
    {
        if (_styles is null)
        {
            return 0;
        }

        bool listOwner = owner.LocalName is "ol" or "ul" or "menu";
        long num = 0, lastNonZero = 0;
        var stack = new Stack<(Node N, bool After)>();

        // The increments of an element's ::before and ::after count in tree order, around its children, when they generate a box.
        void CountPseudo(Node e, PseudoElementKind kind)
        {
            ComputedStyle? ps = _styles!.HasGeneratedContent(e, kind) ? _styles.GetPseudoStyle(e, kind) : null;
            string? content = ps is null ? null : Declared(ps, ContentProperty);
            string? pinc = ps is null ? null : Declared(ps, CounterIncrement);
            if (content is null || content.Equals("normal", StringComparison.OrdinalIgnoreCase) || pinc is null || !MentionsCounter(pinc, name, 1, out long pv))
            {
                return;
            }

            if (-pv != 0)
            {
                lastNonZero = -pv;
            }

            num -= pv;
        }

        for (Node sib = owner; !sib.IsNull && _scanBudget > 0; sib = sib.NextSibling)
        {
            if (sib.Kind != NodeKind.Element)
            {
                continue;
            }

            if (listOwner && sib.Index != owner.Index && sib.LocalName is not ("ol" or "ul" or "menu"))
            {
                continue; // the items after a nested list belong to the list around it; only a following list can share this list's counter scope
            }

            stack.Push((sib, false));
            while (stack.Count > 0 && _scanBudget-- > 0)
            {
                (Node e, bool afterMark) = stack.Pop();
                if (afterMark)
                {
                    CountPseudo(e, PseudoElementKind.After);
                    continue;
                }

                ComputedStyle cs = _styles.GetStyle(e);
                if (IsDisplayNone(cs))
                {
                    continue;
                }

                if (e.Index != owner.Index)
                {
                    string? r = Declared(cs, CounterReset);
                    // A following sibling list whose author reset names another counter does not start a list-item counter of its own, so its
                    // items are in the scope of this one (CSS Lists 3 section 4.4.1, sibling scopes).
                    if (r is not null && MentionsCounter(r, name, 0, out _))
                    {
                        if (e.Parent.Index == owner.Parent.Index)
                        {
                            return Finish(num, lastNonZero);
                        }

                        continue;
                    }
                }

                if (e.Index != owner.Index && ContainsStyle(cs))
                {
                    continue; // style containment: the subtree's counter changes are its own
                }

                string? st = Declared(cs, CounterSet);
                if (name == "list-item" && !NamesListItem(st) && IsListItem(cs) && HasValueAttribute(e.LocalName, e, out int attrValue))
                {
                    st = "list-item " + attrValue.ToString(System.Globalization.CultureInfo.InvariantCulture); // the value attribute sets the counter
                }

                long inc = 0;
                bool incremented = false;
                string? incText = Declared(cs, CounterIncrement);
                if (incText is not null && MentionsCounter(incText, name, 1, out long incValue))
                {
                    inc = incValue;
                    incremented = true;
                }
                else if (name == "list-item" && IsListItem(cs))
                {
                    inc = -1; // a list item of a reversed list counts down by one
                    incremented = true;
                }

                if (incremented)
                {
                    long negated = -inc;
                    if (negated != 0)
                    {
                        lastNonZero = negated;
                    }

                    num += negated;
                }

                if (st is not null && MentionsCounter(st, name, 0, out long setValue))
                {
                    return Finish(num + setValue, lastNonZero, inc == 0); // a setter that does not count itself stands in for one more item
                }

                CountPseudo(e, PseudoElementKind.Before);

                // Children are pushed in reverse so they come out in tree order, the ::after mark below them.
                stack.Push((e, true));
                int before = stack.Count;
                for (Node c = e.LastChild; !c.IsNull; c = c.PreviousSibling)
                {
                    if (c.Kind == NodeKind.Element)
                    {
                        stack.Push((c, false));
                    }
                }

                if (stack.Count - before > 100_000)
                {
                    break;
                }
            }

            stack.Clear();
        }

        return Finish(num, lastNonZero);
    }

    private static int Finish(long num, long lastNonZero, bool addLast = true) =>
        (int)Math.Clamp(addLast ? num + lastNonZero : num, int.MinValue, int.MaxValue);

    // contain: style, content and strict all include style containment.
    private static bool ContainsStyle(ComputedStyle cs)
    {
        StyleValue? v = ContainProperty.ValueIn(cs);
        bool contain = v is not null && !v.IsInitial;

        // CSS Conditional 5 section 4: a size query container has style containment too.
        StyleValue? type = ContainerTypeProperty.ValueIn(cs);
        bool container = type is not null && !type.IsInitial && type.Text.Contains("size", StringComparison.OrdinalIgnoreCase);
        if (!contain && !container)
        {
            return false;
        }

        // Containment does not apply to an element that generates no box of its own (CSS Containment 2 section 3).
        StyleValue? display = DisplayProperty.ValueIn(cs);
        if (display is not null && !display.IsInitial && display.Text.Contains("contents", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (container)
        {
            return true;
        }

        string t = v!.Text;
        return t.Contains("style", StringComparison.OrdinalIgnoreCase) || t.Contains("content", StringComparison.OrdinalIgnoreCase) || t.Contains("strict", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDisplayContents(ComputedStyle cs)
    {
        StyleValue? v = DisplayProperty.ValueIn(cs);
        return v is not null && !v.IsInitial && v.Text.Contains("contents", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDisplayNone(ComputedStyle cs)
    {
        StyleValue? v = DisplayProperty.ValueIn(cs);
        return v is not null && !v.IsInitial && v.Text.Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsListItem(ComputedStyle cs)
    {
        StyleValue? v = DisplayProperty.ValueIn(cs);
        return v is not null && !v.IsInitial && v.Text.Contains("list-item", StringComparison.OrdinalIgnoreCase);
    }

    // Whether a counter-reset / -increment / -set list names the counter; value is its integer, or the default.
    private static bool MentionsCounter(string list, string name, int defaultValue, out long value)
    {
        value = defaultValue;
        string[] words = list.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i];
            int open = w.IndexOf('(', StringComparison.Ordinal);
            if (open >= 0)
            {
                int close = w.IndexOf(')', StringComparison.Ordinal);
                w = close > open ? w[(open + 1)..close] : w[(open + 1)..];
            }

            if (!string.Equals(w, name, StringComparison.Ordinal))
            {
                continue;
            }

            if (i + 1 < words.Length && long.TryParse(words[i + 1], System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out long parsed))
            {
                value = Math.Clamp(parsed, -MaxCounter, MaxCounter);
            }

            return true;
        }

        return false;
    }

    // CSS Containment 2 section 4.5: inside a style-contained element the counters of the outside can be read but not changed; changing one
    // makes a new counter that lives in the element.
    private int FindModifiable(string name)
    {
        int k = Find(name);
        return k >= 0 && _containN > 0 && k < _contain[_containN - 1].StackBase ? -1 : k;
    }

    private int Find(string name)
    {
        for (int k = _n - 1; k >= 0; k--)
        {
            if (string.Equals(_stack[k].Name, name, StringComparison.Ordinal))
            {
                return k;
            }
        }

        return -1;
    }

    // CSS Lists 3 §4.4.1: instantiating a counter replaces one of the same name made by this element or an earlier sibling, which is
    // the innermost counter of that name when it was made at this depth.
    private void Push(string name, long value, int depth, bool replaceSibling, bool reversed = false)
    {
        if (replaceSibling)
        {
            int k = Find(name);
            if (k >= 0 && _stack[k].Depth == depth && _stack[k].CreatorDepth == depth)
            {
                _stack[k].Value = value;
                _stack[k].Reversed = reversed;
                return;
            }

            if (k >= 0)
            {
                // CSS Lists 3 section 4.4.1: a counter of this name is already inherited from an ancestor, so the new one is added beside it and
                // the following siblings still inherit the ancestor's. Its scope is this element and its descendants.
                PushScoped(name, value, depth, depth + 1, reversed);
                return;
            }
        }

        if (_n >= MaxCounters)
        {
            return;
        }

        if (_n == _stack.Length)
        {
            Array.Resize(ref _stack, _n * 2);
        }

        _stack[_n++] = new Counter { Name = name, Value = value, Depth = depth, CreatorDepth = depth, Reversed = reversed };
    }

    private void PushScoped(string name, long value, int creatorDepth, int scopeDepth, bool reversed)
    {
        if (_n >= MaxCounters)
        {
            return;
        }

        if (_n == _stack.Length)
        {
            Array.Resize(ref _stack, _n * 2);
        }

        _stack[_n++] = new Counter { Name = name, Value = value, Depth = scopeDepth, CreatorDepth = creatorDepth, Reversed = reversed };
    }

    private void RecordTarget(Node element)
    {
        string? id = element.GetAttribute("id");
        if (string.IsNullOrEmpty(id))
        {
            return;
        }

        if (!_refs.Targets.TryGetValue(id, out ReferenceTable.Target? t))
        {
            if (_refs.Targets.Count >= ReferenceTable.MaxTargets)
            {
                return;
            }

            t = new ReferenceTable.Target();
            _refs.Targets[id] = t;
        }
        else if (!t.Element.IsNull && t.Element.Index != element.Index)
        {
            return; // the first element with an id owns it
        }

        t.Element = element;
        var snap = new (string, long)[_n];
        for (int k = 0; k < _n; k++)
        {
            snap[k] = (_stack[k].Name, _stack[k].Value);
        }

        t.Counters = snap;
    }

    private void ApplyStringSet(string value, Node owner)
    {
        Uses++;
        // string-set: [ <custom-ident> <content-list> ]#
        foreach (string part in SplitTopLevel(value))
        {
            string p = part.Trim();
            int sp = 0;
            while (sp < p.Length && !char.IsWhiteSpace(p[sp]))
            {
                sp++;
            }

            if (sp == 0 || sp >= p.Length)
            {
                continue;
            }

            string name = p[..sp];
            string text = Evaluate(p[sp..].Trim(), owner, forStringSet: true);
            if (_refs.StringSets.Count < 1_000_000)
            {
                _refs.StringSets.Add(new StringSetEvent(owner, name, text));
            }
        }
    }

    private static List<string> SplitTopLevel(string s)
    {
        var parts = new List<string>(2);
        int depth = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '"' or '\'')
            {
                char q = c;
                for (i++; i < s.Length && s[i] != q; i++)
                {
                    if (s[i] == '\\')
                    {
                        i++;
                    }
                }
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (c == ',' && depth == 0)
            {
                parts.Add(s[start..i]);
                start = i + 1;
            }
        }

        parts.Add(s[start..]);
        return parts;
    }

    /// <summary>Evaluates the text of a <c>content</c> value for a generated box of <paramref name="owner"/>.</summary>
    /// <param name="raw">The value as written.</param>
    /// <param name="owner">The element that owns the generated box (its attributes are read by <c>attr()</c>).</param>
    /// <param name="forStringSet">True when evaluating a <c>string-set</c> value, where <c>content()</c> reads the element's own text.</param>
    /// <param name="quotes">The box's computed <c>quotes</c>: <c>auto</c>, <c>none</c> or the strings joined by U+0001.</param>
    /// <param name="keepImages">True when the caller builds image boxes from the image marks of the list; otherwise the marks and addresses are dropped.</param>
    public string Evaluate(string raw, Node owner, bool forStringSet = false, string quotes = "auto", bool keepImages = false)
    {
        _quotes = quotes;
        _quoteLang = quotes == "auto" ? LanguageOfContext(owner) : string.Empty;
        if (_user is not null && !owner.IsNull && (_user.NeedsMode || raw.Contains("disclosure", StringComparison.OrdinalIgnoreCase)))
        {
            _user.Mode = ModeOf(owner);
        }

        if (!_parsed.TryGetValue(raw, out ContentList? cv))
        {
            cv = ContentList.Parse(raw);
            if (_parsed.Count < 4096)
            {
                _parsed[raw] = cv;
            }
        }

        UsesLeaders |= cv.UsesLeaders;
        UsesPageReferences |= cv.UsesPageReferences || cv.UsesPageCounters;
        _sb.Clear();
        foreach (GeneratedItem it in cv.Items)
        {
            if (_sb.Length >= MaxTextLength)
            {
                break;
            }

            AppendItem(it, owner);
        }

        if (!keepImages)
        {
            for (int a = 0; a < _sb.Length; a++)
            {
                if (_sb[a] == Style.StyleComputer.ImageStart)
                {
                    int e = a + 1;
                    while (e < _sb.Length && _sb[e] != Style.StyleComputer.ImageEnd)
                    {
                        e++;
                    }

                    _sb.Remove(a, Math.Min(_sb.Length, e + 1) - a);
                    a--;
                }
            }
        }

        return _sb.ToString();
    }

    // The marks of a quote come from the language of the element the quote sits in, so a quote with its own lang inside another quote
    // still uses the surrounding language's pair for its level (css-content quotes-030).
    private int ModeOf(Node owner)
    {
        ComputedStyle cs = _styles!.GetStyle(owner);
        int mode = cs.GetValue("direction")?.Text.Equals("rtl", StringComparison.OrdinalIgnoreCase) == true ? 1 : 0;
        string wm = cs.GetValue("writing-mode")?.Text ?? string.Empty;
        if (wm.StartsWith("vertical", StringComparison.OrdinalIgnoreCase) || wm.StartsWith("sideways", StringComparison.OrdinalIgnoreCase))
        {
            mode |= 2;
            if (wm.EndsWith("-rl", StringComparison.OrdinalIgnoreCase))
            {
                mode |= 4;
            }
        }

        return mode;
    }

    private static string LanguageOfContext(Node owner)
    {
        for (Node n = owner.IsNull ? owner : owner.Parent; !n.IsNull && n.IsElement; n = n.Parent)
        {
            string? lang = n.GetAttribute("lang");
            if (lang is not null)
            {
                return lang;
            }
        }

        return string.Empty;
    }

    // CSS Generated Content 3 section 3.1: the pair for the nesting level, the last pair for deeper levels; none gives no mark.
    private void AppendQuote(int depth, bool close)
    {
        if (_quotes == "none")
        {
            return;
        }

        if (_quotes == "auto")
        {
            _sb.Append(QuoteMarks.Get(_quoteLang, depth, close));
            return;
        }

        ReadOnlySpan<char> all = _quotes;
        int pairs = 1;
        foreach (char c in all)
        {
            if (c == '\u0001')
            {
                pairs++;
            }
        }

        int pair = Math.Min(depth, pairs / 2 - 1);
        int want = pair * 2 + (close ? 1 : 0);
        int index = 0, start = 0;
        for (int i = 0; i <= all.Length; i++)
        {
            if (i == all.Length || all[i] == '\u0001')
            {
                if (index == want)
                {
                    _sb.Append(all.Slice(start, i - start));
                    return;
                }

                index++;
                start = i + 1;
            }
        }
    }

    private void AppendItem(in GeneratedItem it, Node owner)
    {
        if (it.Kind is not (GeneratedItemKind.Text or GeneratedItemKind.Attr or GeneratedItemKind.Leader))
        {
            Uses++;
            if (it.Kind is not (GeneratedItemKind.NoOpenQuote or GeneratedItemKind.NoCloseQuote))
            {
                _touched |= ReadsFlag;
            }
        }

        switch (it.Kind)
        {
            case GeneratedItemKind.Text:
                _sb.Append(it.A);
                break;
            case GeneratedItemKind.Counter:
            {
                if (ContentList.IsPageCounter(it.A))
                {
                    // The page a box lands on is only known after pagination; counter(pages) is the previous pass's count.
                    CounterStyles.Append(_sb, it.A.Equals("pages", StringComparison.OrdinalIgnoreCase) ? _refs.Pages : _refs.PageNumber, it.B, _user);
                    break;
                }

                NoteRead(NameBit(it.A));
                int k = Find(it.A);
                CounterStyles.Append(_sb, k < 0 ? 0 : _stack[k].Value, it.B, _user);
                break;
            }

            case GeneratedItemKind.Counters:
            {
                NoteRead(NameBit(it.A));
                bool any = false;
                for (int k = 0; k < _n; k++)
                {
                    if (string.Equals(_stack[k].Name, it.A, StringComparison.Ordinal))
                    {
                        if (any)
                        {
                            _sb.Append(it.B);
                        }

                        CounterStyles.Append(_sb, _stack[k].Value, it.C, _user);
                        any = true;
                    }
                }

                if (!any)
                {
                    CounterStyles.Append(_sb, 0, it.C, _user);
                }

                break;
            }

            case GeneratedItemKind.Attr:
                if (!owner.IsNull && owner.GetAttribute(it.A) is { } av)
                {
                    _sb.Append(av);
                }
                else
                {
                    _sb.Append(it.B);
                }

                break;
            case GeneratedItemKind.OpenQuote:
                NoteRead(QuoteName);
                _touched |= QuoteName;
                AppendQuote(_quoteDepth, close: false);
                _quoteDepth++;
                break;
            case GeneratedItemKind.CloseQuote:
                NoteRead(QuoteName);
                _touched |= QuoteName;
                // CSS2 section 12.3.1: a close-quote at depth 0 leaves the depth at 0 and draws nothing.
                if (_quoteDepth > 0)
                {
                    _quoteDepth--;
                    AppendQuote(_quoteDepth, close: true);
                }

                break;
            case GeneratedItemKind.NoOpenQuote:
                _touched |= QuoteName;
                _quoteDepth++;
                break;
            case GeneratedItemKind.NoCloseQuote:
                _touched |= QuoteName;
                _quoteDepth = Math.Max(0, _quoteDepth - 1);
                break;
            case GeneratedItemKind.TargetCounter:
            case GeneratedItemKind.TargetCounters:
            case GeneratedItemKind.TargetText:
                AppendTarget(in it, owner);
                break;
            case GeneratedItemKind.Leader:
                _sb.Append(ContentList.LeaderStart).Append(it.A).Append(ContentList.LeaderEnd);
                break;
            case GeneratedItemKind.ElementContent:
                if (it.B == "text" || it.B == "content")
                {
                    AppendCollapsed(owner);
                }

                break;
            default:
                break; // string() lives in page margin boxes; images and element() are not drawn
        }
    }

    private void AppendTarget(in GeneratedItem it, Node owner)
    {
        string link = it.A;
        if (it.AIsAttr)
        {
            link = owner.IsNull ? string.Empty : owner.GetAttribute(it.A) ?? string.Empty;
        }

        // Only links into this document are resolved: "#id".
        if (link.Length < 2 || link[0] != '#')
        {
            return;
        }

        string id = Uri.UnescapeDataString(link[1..]);
        if (!_refs.Targets.TryGetValue(id, out ReferenceTable.Target? t))
        {
            if (it.Kind != GeneratedItemKind.TargetText)
            {
                _refs.NeedsPages = true;
            }

            return;
        }

        switch (it.Kind)
        {
            case GeneratedItemKind.TargetText:
                if (it.B == "content" || it.B == "text")
                {
                    AppendCollapsed(t.Element);
                }

                break;
            case GeneratedItemKind.TargetCounter:
            {
                if (it.B.Equals("page", StringComparison.OrdinalIgnoreCase))
                {
                    if (t.Page == 0)
                    {
                        _refs.NeedsPages = true;
                    }

                    CounterStyles.Append(_sb, t.Page, it.C, _user);
                }
                else if (it.B.Equals("pages", StringComparison.OrdinalIgnoreCase))
                {
                    CounterStyles.Append(_sb, _refs.Pages, it.C, _user);
                }
                else
                {
                    long value = 0;
                    for (int k = t.Counters.Length - 1; k >= 0; k--)
                    {
                        if (string.Equals(t.Counters[k].Name, it.B, StringComparison.Ordinal))
                        {
                            value = t.Counters[k].Value;
                            break;
                        }
                    }

                    CounterStyles.Append(_sb, value, it.C, _user);
                }

                break;
            }

            default:
            {
                bool any = false;
                foreach ((string name, long value) in t.Counters)
                {
                    if (string.Equals(name, it.B, StringComparison.Ordinal))
                    {
                        if (any)
                        {
                            _sb.Append(it.C);
                        }

                        CounterStyles.Append(_sb, value, it.D, _user);
                        any = true;
                    }
                }

                break;
            }
        }
    }

    // The element's text with runs of white space collapsed to one space and the ends trimmed.
    private void AppendCollapsed(Node element)
    {
        if (element.IsNull)
        {
            return;
        }

        string text = element.TextContent ?? string.Empty;
        bool space = false;
        int start = _sb.Length;
        foreach (char c in text)
        {
            if (c is ' ' or '\t' or '\n' or '\r' or '\f')
            {
                space = _sb.Length > start;
                continue;
            }

            if (space)
            {
                _sb.Append(' ');
                space = false;
            }

            _sb.Append(c);
            if (_sb.Length - start >= MaxTextLength)
            {
                break;
            }
        }
    }
}
