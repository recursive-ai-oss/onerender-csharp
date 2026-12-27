using System.Globalization;
using OneRender.Tree;
using System.Text;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Paged;

/// <summary>The size of a page and its margins, in CSS px (CSS Paged Media 3 §3 and §5).</summary>
/// <param name="Width">The page box width, at least 1.</param>
/// <param name="Height">The page box height, at least 1.</param>
/// <param name="MarginTop">The top margin; the page area starts here.</param>
/// <param name="MarginRight">The right margin.</param>
/// <param name="MarginBottom">The bottom margin.</param>
/// <param name="MarginLeft">The left margin.</param>
public readonly record struct PageGeometry(double Width, double Height, double MarginTop, double MarginRight, double MarginBottom, double MarginLeft)
{
    /// <summary>
    /// The part of <see cref="MarginTop"/> that is the page box's own border and padding (Paged Media 3 section 4.1). The margin values
    /// include it, so the page area starts at <see cref="MarginTop"/> either way; the page-margin boxes lie outside it. Default 0.
    /// </summary>
    public double InsetTop { get; init; }

    /// <summary>The part of <see cref="MarginRight"/> that is the page box's border and padding. Default 0.</summary>
    public double InsetRight { get; init; }

    /// <summary>The part of <see cref="MarginBottom"/> that is the page box's border and padding. Default 0.</summary>
    public double InsetBottom { get; init; }

    /// <summary>The part of <see cref="MarginLeft"/> that is the page box's border and padding. Default 0.</summary>
    public double InsetLeft { get; init; }

    /// <summary>
    /// How far the finished page is turned clockwise when it is shown or printed: 0 (<c>page-orientation: upright</c>, the default), 90
    /// (<c>rotate-right</c>) or 270 (<c>rotate-left</c>), as CSS Page Size 4 describes. Layout is done upright; <see cref="Width"/> and
    /// <see cref="Height"/> are the upright page's, and a backend that honours the turn swaps them.
    /// </summary>
    public int Rotation { get; init; }

    /// <summary>The width of the page area (the content area) in px.</summary>
    public double ContentWidth => Width - MarginLeft - MarginRight;

    /// <summary>The height of the page area in px.</summary>
    public double ContentHeight => Height - MarginTop - MarginBottom;

    // The geometry with the margins the page-margin boxes lie in: the page box's border and padding left out.
    internal PageGeometry WithoutInsets() => this with
    {
        MarginTop = MarginTop - InsetTop,
        MarginRight = MarginRight - InsetRight,
        MarginBottom = MarginBottom - InsetBottom,
        MarginLeft = MarginLeft - InsetLeft,
        InsetTop = 0,
        InsetRight = 0,
        InsetBottom = 0,
        InsetLeft = 0,
    };

    /// <summary>A4 portrait with 20 mm margins on every side.</summary>
    public static PageGeometry A4 { get; } = new(793.7007874015748, 1122.5196850393702, 75.59055118110236, 75.59055118110236, 75.59055118110236, 75.59055118110236);
}

/// <summary>One page-margin box's declarations after the cascade of the matching <c>@page</c> rules.</summary>
internal sealed class MarginBoxStyle
{
    /// <summary>The value of <c>content</c> as written, or null when it is absent, <c>none</c> or <c>normal</c> (the box is not generated).</summary>
    public string? Content;

    /// <summary>The value of <c>quotes</c> as written for the box, or for its page context when the box has none; null when neither declares it (<c>auto</c>).</summary>
    public string? Quotes;

    /// <summary>Border plus padding left and right, in px.</summary>
    public double BoxH;

    /// <summary>Border plus padding top and bottom, in px.</summary>
    public double BoxV;

    /// <summary>The authored <c>width</c>, <c>height</c>, <c>min-*</c> and <c>max-*</c> as written, or null when absent or <c>auto</c>/<c>none</c>.</summary>
    public string? Width, Height, MinWidth, MinHeight, MaxWidth, MaxHeight;

    /// <summary>The authored margins (top, right, bottom, left) as written; null when not declared (zero), <c>auto</c> for auto.</summary>
    public string?[] Margin = new string?[4];

    /// <summary>The box's <c>page-margin-safety</c>: 0 none or auto, 1 clamp, 2 add (Paged Media 3 section 7.6).</summary>
    public int Safety;

    /// <summary>The value of <c>vertical-align</c>, or null.</summary>
    public string? VerticalAlign;

    /// <summary>The box's <c>counter-reset</c>, <c>counter-increment</c> and <c>counter-set</c> as written, or null (they change the counters its <c>content</c> reads, Paged Media 3 section 8.1).</summary>
    public string? CounterReset, CounterIncrement, CounterSet;

    /// <summary>The other declarations to apply to the box as CSS text.</summary>
    public string Css = string.Empty;
}

/// <summary>The cascaded style of one kind of page.</summary>
internal sealed class PageStyle
{
    /// <summary>Size and margins.</summary>
    public PageGeometry Geometry;

    /// <summary>The declarations of the page context other than size, margins, border, outline and padding (fonts, colour, background) as CSS text.</summary>
    public string Css = string.Empty;

    /// <summary>The border, outline and padding of the page box as CSS text, padding resolved to px.</summary>
    public string BoxCss = string.Empty;

    /// <summary>The sixteen margin boxes in <see cref="PageRuleSet.BoxNames"/> order; null where nothing is declared.</summary>
    public MarginBoxStyle?[] Boxes = new MarginBoxStyle?[16];

    /// <summary>True when some margin box generates content.</summary>
    public bool HasBoxes;

    /// <summary>The page context's <c>counter-increment</c>, <c>counter-set</c> and <c>counter-reset</c> as written, or null (Paged Media 3 section 8.1).</summary>
    public string? CounterIncrement, CounterSet, CounterReset;
}

/// <summary>
/// The <c>@page</c> rules of a document (CSS Paged Media 3 §4 and §7). Rules are cascaded by the specificity of their page selector
/// (a page name counts most, then <c>:first</c> and <c>:blank</c>, then <c>:left</c> and <c>:right</c>) and by order, per property.
/// </summary>
internal sealed class PageRuleSet
{
    /// <summary>The page-margin box names of §4.2, clockwise from the top-left corner.</summary>
    public static readonly string[] BoxNames =
    [
        "top-left-corner", "top-left", "top-center", "top-right", "top-right-corner",
        "right-top", "right-middle", "right-bottom",
        "bottom-right-corner", "bottom-right", "bottom-center", "bottom-left", "bottom-left-corner",
        "left-bottom", "left-middle", "left-top",
    ];

    /// <summary>Most <c>@page</c> rules read from a document.</summary>
    public const int MaxRules = 1024;

    /// <summary>Most declarations kept in one rule or margin box.</summary>
    public const int MaxDeclarations = 256;

    private const int MaxRuleDepth = 16;
    private const int MaxBlockLength = 1 << 16;

    private sealed class Selector
    {
        public string? Name;
        public bool First;
        public bool Left;
        public bool Right;
        public bool Blank;
        public int Specificity;
    }

    private sealed class Rule
    {
        public Selector Selector = null!;
        public int Order;
        public int Layer = int.MaxValue;
        public List<(string Name, string Value)> Decls = [];
        public List<(string Box, List<(string Name, string Value)> Decls)> Boxes = [];
    }

    private readonly List<Rule> _rules = [];
    private readonly Dictionary<string, PageStyle> _cache = new(StringComparer.Ordinal);
    private readonly PageGeometry _defaults;
    private readonly double _em;

    private PageRuleSet(PageGeometry defaults, double em, double safeInset)
    {
        _defaults = defaults;
        _em = em;
        SafeInset = safeInset;
    }

    /// <summary>The safe printable inset in px that <c>page-margin-safety</c> adds to margins at the sheet's edges (Paged Media 3 section 7.6); 0 when unknown.</summary>
    internal double SafeInset { get; }

    // The inset as it applies to one sheet: at most a quarter of the shorter side, so that the margins it forces leave half of the sheet
    // to the page area. A host inset near the sheet's own size would otherwise squeeze the area to 1px and make a page of every px of
    // content (Fragmentation 3 section 4: each fragmentainer has to take some content).
    internal double SafeInsetFor(double sheetWidth, double sheetHeight) => Math.Min(SafeInset, Math.Min(sheetWidth, sheetHeight) / 4);

    // 0 none (and auto, which leaves margins alone), 1 clamp, 2 add.
    internal static int ParseSafety(string? value) => value?.Trim().ToLowerInvariantAscii() switch { "clamp" => 1, "add" => 2, _ => 0 };

    /// <summary>The number of page rules read (a rule with a selector list counts once per selector).</summary>
    public int RuleCount => _rules.Count;

    /// <summary>True when some rule names a page (so pages can differ by name).</summary>
    public bool HasNamedRules { get; private set; }

    /// <summary>Diagnostics for what was ignored or unsupported.</summary>
    public DiagnosticBag Diagnostics { get; } = new();

    /// <summary>The root element's <c>writing-mode</c> (<c>horizontal-tb</c> when unset), which maps the logical margin and padding properties of the page context to sides.</summary>
    internal string WritingMode = "horizontal-tb";

    /// <summary>Whether the root element's direction is right-to-left.</summary>
    internal bool Rtl;

    // CSS Writing Modes 4 section 6: a logical margin or padding of the page context is the physical side that the root's writing mode
    // and direction give it; percentages then refer to the page box's width for left and right and its height for top and bottom.
    private string PhysicalName(string name, string mode)
    {
        int dash = name.IndexOf('-', StringComparison.Ordinal);
        if (dash <= 0 || (!name.StartsWith("margin-", StringComparison.Ordinal) && !name.StartsWith("padding-", StringComparison.Ordinal)))
        {
            return name;
        }

        string prefix = name[..dash];
        string side = name[(dash + 1)..];
        bool vertical = mode.StartsWith("vertical", StringComparison.Ordinal) || mode.StartsWith("sideways", StringComparison.Ordinal);
        bool blockStartRight = mode.Equals("vertical-rl", StringComparison.Ordinal) || mode.Equals("sideways-rl", StringComparison.Ordinal);
        string? physical = side switch
        {
            "inline-start" => vertical ? "top" : Rtl ? "right" : "left",
            "inline-end" => vertical ? "bottom" : Rtl ? "left" : "right",
            "block-start" => vertical ? (blockStartRight ? "right" : "left") : "top",
            "block-end" => vertical ? (blockStartRight ? "left" : "right") : "bottom",
            _ => null,
        };
        return physical is null ? name : prefix + "-" + physical;
    }

    /// <summary>Reads the <c>@page</c> rules of the author and user sheets of <paramref name="styles"/>.</summary>
    /// <param name="styles">The cascade.</param>
    /// <param name="media">The media the document is rendered for; groups whose condition fails are skipped.</param>
    /// <param name="defaults">The geometry used where the rules say nothing.</param>
    /// <param name="emPx">The size of <c>em</c> for lengths in page rules (the root font size).</param>
    /// <param name="cancellationToken">Cancels the scan.</param>
    public static PageRuleSet Parse(DocumentStyles styles, MediaFeatures media, PageGeometry defaults, double emPx, CancellationToken cancellationToken) =>
        Parse(styles, media, defaults, emPx, 0, cancellationToken);

    /// <summary>Reads the <c>@page</c> rules as the other overload does, with the safe printable inset <c>page-margin-safety</c> works from.</summary>
    public static PageRuleSet Parse(DocumentStyles styles, MediaFeatures media, PageGeometry defaults, double emPx, double safeInset, CancellationToken cancellationToken)
    {
        var set = new PageRuleSet(defaults, emPx > 0 ? emPx : 16, double.IsFinite(safeInset) ? Math.Clamp(safeInset, 0, 14400) : 0);
        var stack = new Stack<IEnumerator<CssNode>>();
        var layerOf = new Stack<string?>();
        var layerRank = new Dictionary<string, int>(StringComparer.Ordinal);
        int anonymous = 0;
        int order = 0;
        foreach (StyleSheetInfo info in styles.Sheets)
        {
            if (info.Origin == StyleOrigin.UserAgent)
            {
                continue;
            }

            stack.Push(((IEnumerable<CssNode>)info.Sheet.Rules).GetEnumerator());
            layerOf.Push(null);
            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IEnumerator<CssNode> rules = stack.Peek();
                if (!rules.MoveNext())
                {
                    rules.Dispose();
                    stack.Pop();
                    layerOf.Pop();
                    continue;
                }

                CssNode node = rules.Current;
                if (node.Kind != CssNodeKind.AtRule)
                {
                    continue;
                }

                switch (node.AtRuleKind)
                {
                    case AtRuleKind.Page:
                        if (set._rules.Count < MaxRules)
                        {
                            int before = set._rules.Count;
                            set.AddRule(info.Sheet.Text, node, ref order);
                            string? current = layerOf.Peek();
                            if (current is not null)
                            {
                                for (int i = before; i < set._rules.Count; i++)
                                {
                                    set._rules[i].Layer = layerRank[current];
                                }
                            }
                        }
                        else
                        {
                            set.Diagnostics.Add(DiagnosticKind.LimitExceeded, "more than " + MaxRules + " @page rules; the rest are ignored");
                        }

                        break;
                    case AtRuleKind.Media:
                        if (node.HasBlock && stack.Count < MaxRuleDepth && MediaQueryList.Parse(node.Prelude.Trimmed()).Matches(media))
                        {
                            stack.Push(node.Rules.GetEnumerator());
                            layerOf.Push(layerOf.Peek());
                        }

                        break;
                    case AtRuleKind.Supports:
                        if (node.HasBlock && stack.Count < MaxRuleDepth && HtmlPage.SupportsHolds(node))
                        {
                            stack.Push(node.Rules.GetEnumerator());
                            layerOf.Push(layerOf.Peek());
                        }

                        break;
                    case AtRuleKind.Layer:
                        // Cascade 5 section 6.4: layers rank in the order their names first appear (a statement or a block), later ones win;
                        // unlayered rules win over every layer.
                        string[] names = node.HasBlock && node.PreludeText.ToString().Trim().Length == 0
                            ? ["\0anonymous" + anonymous++]
                            : node.PreludeText.ToString().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                        string? outer = layerOf.Peek();
                        string? last = null;
                        for (int n = 0; n < names.Length && layerRank.Count < 4096; n++)
                        {
                            string full = outer is null ? names[n] : outer + "." + names[n];
                            if (!layerRank.ContainsKey(full))
                            {
                                layerRank[full] = layerRank.Count;
                            }

                            last = full;
                        }

                        if (node.HasBlock && last is not null && stack.Count < MaxRuleDepth)
                        {
                            stack.Push(node.Rules.GetEnumerator());
                            layerOf.Push(last);
                        }

                        break;
                }
            }
        }

        return set;
    }

    private void AddRule(string sheetText, CssNode node, ref int order)
    {
        if (!node.HasBlock)
        {
            return;
        }

        CssRange body = node.ContentRange;
        if (body.Length > MaxBlockLength)
        {
            Diagnostics.Add(DiagnosticKind.LimitExceeded, "an @page rule longer than " + MaxBlockLength + " characters is ignored");
            return;
        }

        string text = sheetText.Substring(body.Start, body.Length);
        var decls = new List<(string, string)>();
        var boxes = new List<(string, List<(string, string)>)>();
        ParseBlock(text, decls, boxes);
        ResolveViewportUnits(decls);
        foreach ((string _, List<(string, string)> bd) in boxes)
        {
            ResolveViewportUnits(bd);
        }

        // §4.1: a selector list gives each selector the same declarations.
        foreach (string part in SplitCommas(node.PreludeText.ToString()))
        {
            Selector? sel = ParseSelector(part.Trim());
            if (sel is null)
            {
                Diagnostics.Add(DiagnosticKind.InvalidValue, "@page selector '" + part.Trim() + "' is not valid; the rule is ignored");
                continue;
            }

            HasNamedRules |= sel.Name is not null;
            _rules.Add(new Rule { Selector = sel, Order = order++, Decls = decls, Boxes = boxes });
        }
    }

    // Viewport units in a page rule are relative to the default page box (the size the user agent was given), not to the page the
    // rule describes, which would be circular (CSS Values 4 §6.1.2; CSS Paged Media 3 §7.1 leaves the size of the initial containing block open).
    private void ResolveViewportUnits(List<(string Name, string Value)> decls)
    {
        for (int d = 0; d < decls.Count; d++)
        {
            string v = decls[d].Value;
            if (v.IndexOf('v') < 0 && v.IndexOf('V') < 0)
            {
                continue;
            }

            var sb = new StringBuilder(v.Length + 8);
            int i = 0;
            bool changed = false;
            while (i < v.Length)
            {
                int s = i;
                bool prevOk = i == 0 || !(char.IsAsciiLetterOrDigit(v[i - 1]) || v[i - 1] is '.' or '_' or '-');
                if (prevOk && i < v.Length && v[i] is '+' or '-')
                {
                    i++;
                }

                while (i < v.Length && (char.IsAsciiDigit(v[i]) || v[i] == '.'))
                {
                    i++;
                }

                if (i > s && i < v.Length && double.TryParse(v.AsSpan(s, i - s), NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
                {
                    int u = i;
                    while (u < v.Length && char.IsAsciiLetter(v[u]))
                    {
                        u++;
                    }

                    string unit = v[i..u].ToLowerInvariantAscii();
                    double w = _defaults.Width, h = _defaults.Height;
                    double? k = unit switch { "vw" => w, "vh" => h, "vmin" => Math.Min(w, h), "vmax" => Math.Max(w, h), _ => null };
                    if (k is { } basis)
                    {
                        sb.Append((num * basis / 100).ToString("0.####", CultureInfo.InvariantCulture)).Append("px");
                        i = u;
                        changed = true;
                        continue;
                    }

                    sb.Append(v, s, u - s);
                    i = u;
                    continue;
                }

                if (i == s)
                {
                    sb.Append(v[i]);
                    i++;
                }
                else
                {
                    sb.Append(v, s, i - s);
                }
            }

            if (changed)
            {
                decls[d] = (decls[d].Name, sb.ToString());
            }
        }
    }

    private static List<string> SplitCommas(string s)
    {
        var list = new List<string>();
        int start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == ',')
            {
                list.Add(s[start..i]);
                start = i + 1;
            }
        }

        list.Add(s[start..]);
        return list;
    }

    // <page-selector> = [ <ident-token>? <pseudo-page>* ]!
    private static Selector? ParseSelector(string s)
    {
        var sel = new Selector();
        int i = 0;
        if (s.Length > 0 && s[0] != ':')
        {
            while (i < s.Length && s[i] != ':')
            {
                char c = s[i];
                if (!(char.IsLetterOrDigit(c) || c is '-' or '_' || c > 127))
                {
                    return null;
                }

                i++;
            }

            sel.Name = s[..i];
            if (sel.Name.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                return null; // auto is not a valid page name
            }

            sel.Specificity += 100;
        }

        if (i == 0 && s.Length == 0)
        {
            return sel; // plain @page
        }

        while (i < s.Length)
        {
            if (s[i] != ':')
            {
                return null;
            }

            int j = ++i;
            while (i < s.Length && s[i] != ':')
            {
                i++;
            }

            string pseudo = s[j..i].Trim().ToLowerInvariantAscii();
            switch (pseudo)
            {
                case "first":
                    sel.First = true;
                    sel.Specificity += 10;
                    break;
                case "blank":
                    sel.Blank = true;
                    sel.Specificity += 10;
                    break;
                case "left":
                    sel.Left = true;
                    sel.Specificity += 1;
                    break;
                case "right":
                    sel.Right = true;
                    sel.Specificity += 1;
                    break;
                default:
                    return null;
            }
        }

        return sel;
    }

    // Splits the body of an @page rule into declarations and margin-box at-rules, honouring strings, comments, parentheses and braces.
    private static void ParseBlock(string text, List<(string, string)> decls, List<(string, List<(string, string)>)> boxes)
    {
        int i = 0;
        int n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c) || c is ';' or '}')
            {
                i++; // a stray closing brace is skipped, as CSS Syntax 3 §5.4.4 does for an unmatched one
                continue;
            }

            if (c == '/' && i + 1 < n && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 2;
                continue;
            }

            if (c == '@')
            {
                int s = ++i;
                while (i < n && !char.IsWhiteSpace(text[i]) && text[i] != '{')
                {
                    i++;
                }

                string name = text[s..i].ToLowerInvariantAscii();
                while (i < n && text[i] != '{' && text[i] != ';')
                {
                    i++;
                }

                if (i >= n || text[i] == ';')
                {
                    continue;
                }

                int close = MatchBrace(text, i);
                string inner = text[(i + 1)..close];
                i = Math.Min(n, close + 1);
                if (Array.IndexOf(BoxNames, name) >= 0)
                {
                    var bd = new List<(string, string)>();
                    ParseDeclarations(inner, bd);
                    boxes.Add((name, bd));
                }

                continue;
            }

            int ds = i;
            int depth = 0;
            while (i < n)
            {
                char d = text[i];
                if (d is '"' or '\'')
                {
                    i = SkipString(text, i);
                    continue;
                }

                if (d == '(')
                {
                    depth++;
                }
                else if (d == ')')
                {
                    depth = Math.Max(0, depth - 1);
                }
                else if ((d == ';' && depth == 0) || d == '}')
                {
                    break;
                }

                i++;
            }

            AddDeclaration(text[ds..i], decls);
        }
    }

    private static void ParseDeclarations(string text, List<(string, string)> decls)
    {
        text = StripComments(text);
        int i = 0;
        int n = text.Length;
        while (i < n)
        {
            int start = i;
            int depth = 0;
            while (i < n)
            {
                char d = text[i];
                if (d is '"' or '\'')
                {
                    i = SkipString(text, i);
                    continue;
                }

                if (d == '(')
                {
                    depth++;
                }
                else if (d == ')')
                {
                    depth = Math.Max(0, depth - 1);
                }
                else if (d == ';' && depth == 0)
                {
                    break;
                }

                i++;
            }

            AddDeclaration(text[start..i], decls);
            i++;
        }
    }

    private static void AddDeclaration(string text, List<(string, string)> decls)
    {
        if (decls.Count >= MaxDeclarations)
        {
            return;
        }

        string stripped = StripComments(text);
        int colon = stripped.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return;
        }

        string name = stripped[..colon].Trim().ToLowerInvariantAscii();
        string value = stripped[(colon + 1)..].Trim();
        int imp = value.LastIndexOf('!');
        if (imp >= 0 && value[(imp + 1)..].Trim().Equals("important", StringComparison.OrdinalIgnoreCase))
        {
            value = value[..imp].Trim();
        }

        if (name.Length == 0 || value.Length == 0 || name.Length > 64)
        {
            return;
        }

        foreach (char ch in name)
        {
            if (!(ch is >= 'a' and <= 'z' || ch == '-' || ch is >= '0' and <= '9'))
            {
                return;
            }
        }

        decls.Add((name, value));
    }

    private static string StripComments(string s)
    {
        if (!s.Contains("/*", StringComparison.Ordinal))
        {
            return s;
        }

        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    break;
                }

                i = end + 1;
                continue;
            }

            sb.Append(s[i]);
        }

        return sb.ToString();
    }

    private static int SkipString(string s, int i)
    {
        char q = s[i++];
        while (i < s.Length && s[i] != q)
        {
            if (s[i] == '\\')
            {
                i++;
            }

            i++;
        }

        return Math.Min(s.Length, i + 1);
    }

    private static int MatchBrace(string s, int open)
    {
        int depth = 0;
        for (int i = open; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '"' or '\'')
            {
                i = SkipString(s, i) - 1;
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}' && --depth == 0)
            {
                return i;
            }
        }

        return s.Length;
    }

    /// <summary>
    /// The cascaded style of a page.
    /// </summary>
    /// <param name="name">The page name (Paged Media 3 §7.3), or null.</param>
    /// <param name="index">The 0-based index of the page in the document.</param>
    /// <param name="isRight">Whether it is a right-hand page.</param>
    /// <param name="blank">Whether it is a blank page inserted for a side break.</param>
    public PageStyle Resolve(string? name, int index, bool isRight, bool blank)
    {
        bool first = index == 0;
        string key = (name ?? string.Empty) + (first ? "|f" : "|") + (isRight ? "r" : "l") + (blank ? "b" : string.Empty);
        if (_cache.TryGetValue(key, out PageStyle? cached))
        {
            return cached;
        }

        var matching = new List<Rule>();
        foreach (Rule r in _rules)
        {
            Selector s = r.Selector;
            if ((s.Name is null || (name is not null && s.Name.Equals(name, StringComparison.Ordinal)))
                && (!s.First || first) && (!s.Left || !isRight) && (!s.Right || isRight) && (!s.Blank || blank))
            {
                matching.Add(r);
            }
        }

        matching.Sort(static (a, b) =>
        {
            int byLayer = a.Layer.CompareTo(b.Layer);
            if (byLayer != 0)
            {
                return byLayer;
            }

            int d = a.Selector.Specificity.CompareTo(b.Selector.Specificity);
            return d != 0 ? d : a.Order.CompareTo(b.Order);
        });

        string? size = null;
        var margin = new string?[4];
        var ctx = new Dictionary<string, string>(StringComparer.Ordinal);
        var ctxOrder = new List<string>();
        var boxDecls = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var boxOrder = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        // Writing Modes 4 section 6: the page context's own writing-mode, when it declares one, maps its logical sides.
        string mode = WritingMode;
        foreach (Rule r in matching)
        {
            foreach ((string declared, string pv) in r.Decls)
            {
                if (declared.Equals("writing-mode", StringComparison.Ordinal))
                {
                    mode = pv.Trim().ToLowerInvariantAscii();
                }
            }
        }

        foreach (Rule r in matching)
        {
            foreach ((string declared, string pv) in r.Decls)
            {
                string pn = PhysicalName(declared, mode);
                switch (pn)
                {
                    case "size":
                        size = pv;
                        break;
                    case "margin":
                        SetMargins(margin, pv);
                        break;
                    case "margin-top":
                        margin[0] = pv;
                        break;
                    case "margin-right":
                        margin[1] = pv;
                        break;
                    case "margin-bottom":
                        margin[2] = pv;
                        break;
                    case "margin-left":
                        margin[3] = pv;
                        break;
                    case "marks":
                    case "bleed":
                        break;
                    default:
                        if (ctx.TryAdd(pn, pv))
                        {
                            ctxOrder.Add(pn);
                        }
                        else
                        {
                            ctx[pn] = pv;
                        }

                        break;
                }
            }

            foreach ((string box, List<(string Name, string Value)> bd) in r.Boxes)
            {
                if (!boxDecls.TryGetValue(box, out Dictionary<string, string>? map))
                {
                    map = new Dictionary<string, string>(StringComparer.Ordinal);
                    boxDecls[box] = map;
                    boxOrder[box] = [];
                }

                foreach ((string pn, string pv) in bd)
                {
                    if (map.TryAdd(pn, pv))
                    {
                        boxOrder[box].Add(pn);
                    }
                    else
                    {
                        map[pn] = pv;
                    }
                }
            }
        }

        var style = new PageStyle { Geometry = ResolveGeometry(size, margin, ctx, ctxOrder, out string boxCss) };
        style.BoxCss = boxCss;
        var css = new StringBuilder();
        foreach (string pn in ctxOrder)
        {
            if (IsForwardable(pn) && !IsBoxProperty(pn))
            {
                AppendDeclaration(css, pn, ctx[pn]);
            }
        }

        style.Css = css.ToString();
        style.CounterIncrement = ctx.GetValueOrDefault("counter-increment");
        style.CounterSet = ctx.GetValueOrDefault("counter-set");
        style.CounterReset = ctx.GetValueOrDefault("counter-reset");
        for (int b = 0; b < BoxNames.Length; b++)
        {
            if (!boxDecls.TryGetValue(BoxNames[b], out Dictionary<string, string>? map))
            {
                continue;
            }

            var mb = new MarginBoxStyle();
            var bcss = new StringBuilder();
            foreach (string pn in boxOrder[BoxNames[b]])
            {
                string v = map[pn];
                switch (pn)
                {
                    case "content":
                        mb.Content = v.Equals("none", StringComparison.OrdinalIgnoreCase) || v.Equals("normal", StringComparison.OrdinalIgnoreCase) ? null : v;
                        break;
                    case "quotes": mb.Quotes = v; break;
                    case "width": mb.Width = NoneOrAuto(v); break;
                    case "height": mb.Height = NoneOrAuto(v); break;
                    case "min-width": mb.MinWidth = NoneOrAuto(v); break;
                    case "min-height": mb.MinHeight = NoneOrAuto(v); break;
                    case "max-width": mb.MaxWidth = NoneOrAuto(v); break;
                    case "max-height": mb.MaxHeight = NoneOrAuto(v); break;
                    case "margin": SetMargins(mb.Margin, v); break;
                    case "margin-top": mb.Margin[0] = v; break;
                    case "margin-right": mb.Margin[1] = v; break;
                    case "margin-bottom": mb.Margin[2] = v; break;
                    case "margin-left": mb.Margin[3] = v; break;
                    case "vertical-align":
                        mb.VerticalAlign = v.ToLowerInvariantAscii();
                        break;
                    case "page-margin-safety": mb.Safety = ParseSafety(v); break;
                    case "counter-reset": mb.CounterReset = v; break;
                    case "counter-increment": mb.CounterIncrement = v; break;
                    case "counter-set": mb.CounterSet = v; break;
                    default:
                        if (IsForwardable(pn))
                        {
                            AppendDeclaration(bcss, pn, v);
                        }

                        break;
                }
            }

            if (mb.Quotes is null && ctx.TryGetValue("quotes", out string? pageQuotes))
            {
                mb.Quotes = pageQuotes;
            }

            mb.Css = bcss.ToString();
            var bw = new double[4];
            var bp = new double[4];
            ResolveBox(map, boxOrder[BoxNames[b]], style.Geometry.Width, style.Geometry.Height, bw, bp, new StringBuilder());
            mb.BoxH = bw[1] + bw[3] + bp[1] + bp[3];
            mb.BoxV = bw[0] + bw[2] + bp[0] + bp[2];
            style.Boxes[b] = mb;
            style.HasBoxes |= mb.Content is not null;
        }

        _cache[key] = style;
        return style;
    }

    private static string? NoneOrAuto(string v) =>
        v.Equals("auto", StringComparison.OrdinalIgnoreCase) || v.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : v;

    // Properties that would break the geometry of a margin box or the page context are not copied to the generated markup.
    private static bool IsForwardable(string name)
    {
        switch (name)
        {
            case "page-orientation":
            case "content":
            case "width":
            case "height":
            case "min-width":
            case "min-height":
            case "max-width":
            case "max-height":
            case "position":
            case "top":
            case "right":
            case "bottom":
            case "left":
            case "display":
            case "float":
            case "clear":
            case "page-margin-safety":
            case "columns":
            case "column-count":
            case "column-width":
            case "column-gap":
            case "column-rule":
            case "column-fill":
            case "column-span":
            case "rotate":
            case "scale":
            case "translate":
            case "vertical-align":
            case "transform":
            case "margin":
            case "margin-top":
            case "margin-right":
            case "margin-bottom":
            case "margin-left":
            case "box-sizing":
            case "overflow":
            case "overflow-x":
            case "overflow-y":
            case "flex":
            case "flex-direction":
            case "justify-content":
            case "align-items":
                return false;
            default:
                return true;
        }
    }

    private static void AppendDeclaration(StringBuilder sb, string name, string value)
    {
        sb.Append(name).Append(':').Append(value).Append(';');
    }

    private static void SetMargins(string?[] margin, string value)
    {
        string[] parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 4)
        {
            return;
        }

        margin[0] = parts[0];
        margin[1] = parts.Length > 1 ? parts[1] : parts[0];
        margin[2] = parts.Length > 2 ? parts[2] : parts[0];
        margin[3] = parts.Length > 3 ? parts[3] : margin[1];
    }

    // The page box's own decoration (Paged Media 3 section 4.1): border, outline and padding are laid out by the layer around the page area.
    private static bool IsBoxProperty(string name) =>
        name.StartsWith("border", StringComparison.Ordinal) || name.StartsWith("outline", StringComparison.Ordinal) || name.StartsWith("padding", StringComparison.Ordinal);

    private static double BorderKeyword(string v, double em, out bool ok)
    {
        ok = true;
        switch (v.ToLowerInvariantAscii())
        {
            case "thin": return 1;
            case "medium": return 3;
            case "thick": return 5;
        }

        if (TryParseLength(v, em, 0, out double px) && px >= 0 && !v.EndsWith('%'))
        {
            return px;
        }

        ok = false;
        return 0;
    }

    private static bool IsBorderStyle(string v) => v.ToLowerInvariantAscii() is "none" or "hidden" or "dotted" or "dashed" or "solid" or "double" or "groove" or "ridge" or "inset" or "outset";

    // Reads the border widths and padding the page context declares. Percentages of vertical padding refer to the page box height and
    // those of horizontal padding to its width (Paged Media 3 section 4.1, unlike an ordinary box).
    private void ResolveBox(Dictionary<string, string> ctx, List<string> order, double w, double h, double[] border, double[] padding, StringBuilder boxCss)
    {
        var width = new double[4] { 3, 3, 3, 3 };
        var style = new bool[4];
        var pad = new double[4];
        string[] sides = ["top", "right", "bottom", "left"];

        void Four(string value, Action<int, string> set)
        {
            string[] parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is < 1 or > 4)
            {
                return;
            }

            for (int k = 0; k < 4; k++)
            {
                string pv = k switch { 0 => parts[0], 1 => parts.Length > 1 ? parts[1] : parts[0], 2 => parts.Length > 2 ? parts[2] : parts[0], _ => parts.Length > 3 ? parts[3] : parts.Length > 1 ? parts[1] : parts[0] };
                set(k, pv);
            }
        }

        void Shorthand(int k, string value)
        {
            foreach (string tok in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (IsBorderStyle(tok))
                {
                    style[k] = !tok.Equals("none", StringComparison.OrdinalIgnoreCase) && !tok.Equals("hidden", StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    double bw = BorderKeyword(tok, _em, out bool ok);
                    if (ok)
                    {
                        width[k] = bw;
                    }
                }
            }
        }

        foreach (string pn in order)
        {
            string pv = ctx[pn];
            if (pn == "border")
            {
                for (int k = 0; k < 4; k++)
                {
                    style[k] = false;
                    width[k] = 3;
                    Shorthand(k, pv);
                }
            }
            else if (pn == "border-width")
            {
                Four(pv, (k, v) => { double bw = BorderKeyword(v, _em, out bool ok); if (ok) { width[k] = bw; } });
            }
            else if (pn == "border-style")
            {
                Four(pv, (k, v) => style[k] = IsBorderStyle(v) && !v.Equals("none", StringComparison.OrdinalIgnoreCase) && !v.Equals("hidden", StringComparison.OrdinalIgnoreCase));
            }
            else if (pn.StartsWith("border-", StringComparison.Ordinal))
            {
                for (int k = 0; k < 4; k++)
                {
                    if (pn == "border-" + sides[k])
                    {
                        style[k] = false;
                        width[k] = 3;
                        Shorthand(k, pv);
                    }
                    else if (pn == "border-" + sides[k] + "-width")
                    {
                        double bw = BorderKeyword(pv, _em, out bool ok);
                        if (ok)
                        {
                            width[k] = bw;
                        }
                    }
                    else if (pn == "border-" + sides[k] + "-style")
                    {
                        style[k] = IsBorderStyle(pv) && !pv.Equals("none", StringComparison.OrdinalIgnoreCase) && !pv.Equals("hidden", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            else if (pn == "padding")
            {
                Four(pv, (k, v) => { if (TryParseLength(v, _em, k % 2 == 0 ? h : w, out double px) && px >= 0) { pad[k] = px; } });
            }
            else if (pn.StartsWith("padding-", StringComparison.Ordinal))
            {
                for (int k = 0; k < 4; k++)
                {
                    if (pn == "padding-" + sides[k] && TryParseLength(pv, _em, k % 2 == 0 ? h : w, out double px) && px >= 0)
                    {
                        pad[k] = px;
                    }
                }
            }
        }

        for (int k = 0; k < 4; k++)
        {
            border[k] = style[k] ? width[k] : 0;
            padding[k] = pad[k];
        }

        bool any = false;
        foreach (string pn in order)
        {
            if (IsBoxProperty(pn))
            {
                any = true;
                if (!pn.StartsWith("padding", StringComparison.Ordinal))
                {
                    AppendDeclaration(boxCss, pn, ctx[pn]);
                }
            }
        }

        for (int k = 0; any && k < 4; k++)
        {
            AppendDeclaration(boxCss, "padding-" + sides[k], Math.Round(pad[k], 4).ToString("0.####", CultureInfo.InvariantCulture) + "px");
        }
    }

    private double? AreaSize(Dictionary<string, string> ctx, string name, double basis)
    {
        if (ctx.TryGetValue(name, out string? v) && !v.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase) && TryParseLength(v, _em, basis, out double px) && px >= 0)
        {
            return px;
        }

        return null;
    }

    // One axis of the page box: the start and end margins (NaN for auto) around an area of the given size. Auto margins share the room
    // that the size leaves; with no auto margin the page box is resized to fit the margins, insets and area instead (which is how an
    // over-constrained page behaves in practice, rather than dropping a margin).
    private static (double Start, double End, double Extent) SolveAxis(double extent, double inset, double start, double end, double? size)
    {
        bool autoStart = double.IsNaN(start), autoEnd = double.IsNaN(end);
        if (size is not { } area)
        {
            return (autoStart ? 0 : start, autoEnd ? 0 : end, extent);
        }

        area = Math.Max(area, 1);
        if (!autoStart && !autoEnd)
        {
            // Negative margins can make the sum smaller than the page area itself; the page box keeps at least 1 px.
            return (start, end, Math.Clamp(start + inset + area + end, 1, 14400));
        }

        // The auto margins take what is left, which is negative when the page area is larger than the page (Paged Media 3 section 5.2).
        double rest = extent - inset - area;
        if (autoStart && autoEnd)
        {
            return (rest / 2, rest / 2, extent);
        }

        return autoStart ? (rest - end, end, extent) : (start, rest - start, extent);
    }

    private PageGeometry ResolveGeometry(string? size, string?[] margin, Dictionary<string, string> ctx, List<string> ctxOrder, out string boxCss)
    {
        double w = _defaults.Width, h = _defaults.Height;
        if (size is not null && !TryParseSize(size, out w, out h))
        {
            Diagnostics.Add(DiagnosticKind.InvalidValue, "page size '" + size + "' is not valid; the default size is used");
            w = _defaults.Width;
            h = _defaults.Height;
        }

        // A PDF page is at least 3 points (4 px) on a side.
        w = Math.Clamp(w, 4, 14400);
        h = Math.Clamp(h, 4, 14400);
        double Edge(int k, double fallback)
        {
            if (margin[k] is null)
            {
                return fallback;
            }

            if (margin[k]!.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                return double.NaN;
            }

            // Percentages of margins refer to the page box width, and vertical ones to its height (Paged Media 3 section 4.1).
            // Margins may be negative: the page area is then larger than the page and the content reaches past its edge.
            if (TryParseLength(margin[k]!, _em, k % 2 == 0 ? h : w, out double px))
            {
                return px;
            }

            Diagnostics.Add(DiagnosticKind.InvalidValue, "page margin '" + margin[k] + "' is not a length; the default is used");
            return fallback;
        }

        double mt = Edge(0, _defaults.MarginTop), mr = Edge(1, _defaults.MarginRight), mb = Edge(2, _defaults.MarginBottom), ml = Edge(3, _defaults.MarginLeft);
        var bsb = new StringBuilder();
        var border = new double[4];
        var padding = new double[4];
        ResolveBox(ctx, ctxOrder, w, h, border, padding, bsb);
        boxCss = bsb.ToString();
        double it = border[0] + padding[0], ir = border[1] + padding[1], ib = border[2] + padding[2], il = border[3] + padding[3];

        // Paged Media 3 section 5.2: the page area has the size the page context's width and height give, and the margins that are auto
        // share what is left (CSS2 section 10.3.3: an over-constrained set of values drops the right and bottom margin). Without a
        // size, auto margins are 0 and the page area fills the page.
        double? areaW = AreaSize(ctx, "width", w), areaH = AreaSize(ctx, "height", h);
        (ml, mr, w) = SolveAxis(w, il + ir, ml, mr, areaW);
        (mt, mb, h) = SolveAxis(h, it + ib, mt, mb, areaH);

        // Paged Media 3 section 7.6: page-margin-safety keeps the margins at the sheet's edges clear of the unprintable area.
        if (SafeInset > 0 && ParseSafety(ctx.GetValueOrDefault("page-margin-safety")) is int safety and > 0)
        {
            double inset = SafeInsetFor(w, h);
            double Safe(double m) => safety == 2 ? m + inset : Math.Max(m, inset);
            mt = Safe(mt);
            mr = Safe(mr);
            mb = Safe(mb);
            ml = Safe(ml);
        }

        // The page area keeps at least 1 px; an oversized margin pair is cut back evenly.
        if (w - ml - mr < 1)
        {
            double excess = ml + mr - (w - 1);
            double total = Math.Max(ml + mr, 1e-9);
            ml -= excess * ml / total;
            mr -= excess * mr / total;
        }

        if (h - mt - mb < 1)
        {
            double excess = mt + mb - (h - 1);
            double total = Math.Max(mt + mb, 1e-9);
            mt -= excess * mt / total;
            mb -= excess * mb / total;
        }

        // The border and padding come out of the page area (Paged Media 3 section 4.1); the margin boxes keep to the margins.
        if (w - ml - mr - il - ir < 1)
        {
            il = ir = 0;
        }

        if (h - mt - mb - it - ib < 1)
        {
            it = ib = 0;
        }

        int rotation = 0;
        if (ctx.TryGetValue("page-orientation", out string? po))
        {
            rotation = po.Trim().ToLowerInvariantAscii() switch { "rotate-right" => 90, "rotate-left" => 270, _ => 0 };
        }

        return new PageGeometry(w, h, mt + it, mr + ir, mb + ib, ml + il) { InsetTop = it, InsetRight = ir, InsetBottom = ib, InsetLeft = il, Rotation = rotation };
    }

    // CSS Page Size 3 §3: size: auto | <length>{1,2} | [ <page-size> || [ portrait | landscape ] ]
    private bool TryParseSize(string value, out double w, out double h)
    {
        w = h = 0;
        string[] parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2)
        {
            return false;
        }

        if (parts.Length == 1 && parts[0].Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            w = _defaults.Width;
            h = _defaults.Height;
            return true;
        }

        bool landscape = false, portrait = false, named = false;
        double pw = 0, ph = 0;
        int lengths = 0;
        double[] ls = new double[2];
        foreach (string raw in parts)
        {
            string p = raw.ToLowerInvariantAscii();
            if (p == "landscape")
            {
                landscape = true;
            }
            else if (p == "portrait")
            {
                portrait = true;
            }
            else if (PaperSize(p, out pw, out ph))
            {
                named = true;
            }
            else if (lengths < 2 && TryParseLength(p, _em, 0, out double px) && px > 0)
            {
                ls[lengths++] = px;
            }
            else
            {
                return false;
            }
        }

        if (landscape && portrait)
        {
            return false;
        }

        if (named && lengths == 0)
        {
            w = pw;
            h = ph;
        }
        else if (!named && lengths > 0 && !landscape && !portrait)
        {
            w = ls[0];
            h = lengths == 2 ? ls[1] : ls[0];
            return true;
        }
        else if (!named && lengths == 0)
        {
            // Only an orientation: keep the default size, turned.
            w = _defaults.Width;
            h = _defaults.Height;
        }
        else
        {
            return false;
        }

        if (landscape && w < h || portrait && w > h)
        {
            (w, h) = (h, w);
        }

        return true;
    }

    private static bool PaperSize(string name, out double w, out double h)
    {
        const double Mm = 96 / 25.4;
        const double In = 96;
        (w, h) = name switch
        {
            "a5" => (148 * Mm, 210 * Mm),
            "a4" => (210 * Mm, 297 * Mm),
            "a3" => (297 * Mm, 420 * Mm),
            "b5" => (176 * Mm, 250 * Mm),
            "b4" => (250 * Mm, 353 * Mm),
            "jis-b5" => (182 * Mm, 257 * Mm),
            "jis-b4" => (257 * Mm, 364 * Mm),
            "letter" => (8.5 * In, 11 * In),
            "legal" => (8.5 * In, 14 * In),
            "ledger" => (11 * In, 17 * In),
            _ => (0, 0),
        };
        return w > 0;
    }

    /// <summary>Parses a CSS length in px, in, cm, mm, Q, pt, pc, em, rem, ex, ch or a percentage of <paramref name="percentBase"/>; <c>0</c> without a unit is allowed.</summary>
    /// <param name="text">The value.</param>
    /// <param name="em">The size of em in px.</param>
    /// <param name="percentBase">What 100% is in px; 0 rejects percentages.</param>
    /// <param name="px">The length in px.</param>
    public static bool TryParseLength(string text, double em, double percentBase, out double px)
    {
        px = 0;
        string s = text.Trim().ToLowerInvariantAscii();
        int i = 0;
        while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] is '.' or '+' or '-'))
        {
            i++;
        }

        if (i == 0 || !double.TryParse(s.AsSpan(0, i), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !double.IsFinite(v))
        {
            return false;
        }

        string unit = s[i..];
        double k;
        switch (unit)
        {
            case "px": k = 1; break;
            case "in": k = 96; break;
            case "cm": k = 96 / 2.54; break;
            case "mm": k = 96 / 25.4; break;
            case "q": k = 96 / 101.6; break;
            case "pt": k = 96.0 / 72; break;
            case "pc": k = 16; break;
            case "em":
            case "rem": k = em; break;
            case "ex":
            case "ch": k = em / 2; break;
            case "%":
                if (!(percentBase > 0))
                {
                    return false;
                }

                k = percentBase / 100;
                break;
            case "":
                if (v != 0)
                {
                    return false;
                }

                k = 1;
                break;
            default:
                return false;
        }

        px = v * k;
        return double.IsFinite(px);
    }
}
