using System.Globalization;
using System.Text;

namespace OneRender.Tree;

/// <summary>
/// Formats counter values in the predefined counter styles that <c>counter()</c>, <c>counters()</c> and <c>list-style-type</c> name
/// (CSS Counter Styles 3). The styles are the spec's own <c>@counter-style</c> rules, read once from <see cref="CounterStyleDefinitions"/>,
/// plus the algorithms the spec describes in prose (section 7.1.3 Chinese longhand, section 7.2 Ethiopic).
/// </summary>
internal static class CounterStyles
{
    internal enum CounterSystem : byte
    {
        Cyclic,
        Numeric,
        Alphabetic,
        Symbolic,
        Additive,
        Fixed,
        Extends,
        Special,
    }

    internal sealed class Style
    {
        public string Name = string.Empty;
        public CounterSystem System = CounterSystem.Symbolic;
        public int FirstSymbolValue = 1;
        public string? Base;           // extends: the style whose algorithm this one reuses
        public string[]? Symbols;
        public int[]? Weights;         // additive: the weights, largest first, beside Symbols
        public string? NegativePrefix;
        public string? NegativeSuffix;
        public string? Prefix;
        public string? Suffix;
        public bool HasRange;
        public long Lower;
        public long Upper;
        public long[]? MoreRanges;     // further lower/upper pairs of a range list, after the first
        public int PadLength = -1;
        public string? PadSymbol;
        public string? Fallback;
    }

    private static Dictionary<string, Style>? _styles;
    private const int MaxLength = 256; // a representation longer than this is cut off: bounds additive and symbolic output for huge values

    private static Dictionary<string, Style> Styles => _styles ??= Parse(CounterStyleDefinitions.Text);

    internal static bool IsPredefined(string name) => Styles.ContainsKey(name);

    /// <summary>
    /// Appends <paramref name="value"/> in <paramref name="style"/> without the style's prefix and suffix (CSS Counter Styles 3 section 3.2: range check,
    /// system, negative sign, padding, fallback). An unknown style falls back to decimal, as the spec says for a name that is not a counter style.
    /// </summary>
    public static void Append(StringBuilder sb, long value, string style, UserSet? user = null)
    {
        if (style.Equals("none", StringComparison.OrdinalIgnoreCase) && (user is null || !user.Map.ContainsKey(style)))
        {
            return;
        }

        Format(sb, value, style, 0, user);
    }

    /// <summary>
    /// The counter styles a document's own <c>@counter-style</c> rules define (CSS Counter Styles 3 section 2). Names are case-sensitive and a
    /// rule with a predefined name (other than <c>decimal</c> and the symbolic markers, which the cascade refuses) replaces the predefined style.
    /// </summary>
    internal sealed class UserSet
    {
        internal readonly Dictionary<string, Style> Map = new(StringComparer.Ordinal);

        /// <summary>
        /// The direction and writing mode of the element whose counter is being formatted: bit 0 <c>rtl</c>, bit 1 vertical, bit 2 <c>vertical-rl</c>.
        /// The disclosure styles point toward where text goes or blocks stack (section 7.3), so their symbol depends on it.
        /// </summary>
        public int Mode;

        /// <summary>True when a rule extends a disclosure style, so that every evaluation must read the mode.</summary>
        public bool NeedsMode;

        /// <summary>Reads the effective rules of <paramref name="styles"/>; null when the document has none.</summary>
        public static UserSet? From(RecursiveAI.OneHtml.Css.DocumentStyles? styles)
        {
            if (styles is null)
            {
                return null;
            }

            var set = new UserSet();
            foreach (RecursiveAI.OneHtml.Css.CounterStyleRule rule in styles.GetCounterStyleRules())
            {
                var st = new Style { Name = rule.Name };
                foreach (RecursiveAI.OneHtml.Css.CounterStyleDescriptor d in rule.Descriptors)
                {
                    try
                    {
                        Declare(st, d.Name, Tokens(WithMathResolved(d).AsSpan()));
                    }
                    catch (Exception e) when (e is FormatException or OverflowException)
                    {
                        // A descriptor whose numbers don't fit is ignored like any other invalid descriptor (section 3).
                    }
                }

                set.Map[rule.Name] = st;
                set.NeedsMode |= st.System == CounterSystem.Extends && st.Base is not null && st.Base.StartsWith("disclosure-", StringComparison.OrdinalIgnoreCase);
            }

            return set;
        }
    }

    /// <summary>
    /// Reads <c>symbols( &lt;type&gt;? &lt;string&gt;+ )</c> (CSS Counter Styles 3 section 8): the anonymous style it stands for, with the suffix
    /// <c>" "</c>; false when the text is not a valid symbols() function (an identifier or number as a symbol, a system that needs more symbols, additive).
    /// </summary>
    internal static bool TryParseSymbols(string text, out Style? style)
    {
        style = null;
        string t = text.Trim();
        if (t.Length < 9 || !t.StartsWith("symbols(", StringComparison.OrdinalIgnoreCase) || t[^1] != ')')
        {
            return false;
        }

        ReadOnlySpan<char> v = t.AsSpan(8, t.Length - 9);
        var symbols = new List<string>();
        var sb = new StringBuilder();
        CounterSystem sys = CounterSystem.Symbolic;
        bool first = true;
        int i = 0;
        while (i < v.Length)
        {
            char c = v[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (symbols.Count > 4096)
            {
                return false;
            }

            sb.Clear();
            if (c is '"' or '\'')
            {
                i++;
                while (i < v.Length && v[i] != c)
                {
                    if (v[i] == '\\')
                    {
                        i = Escape(v, i, sb);
                    }
                    else
                    {
                        sb.Append(v[i++]);
                    }
                }

                if (i >= v.Length)
                {
                    return false;
                }

                i++;
                symbols.Add(sb.ToString());
            }
            else
            {
                int from = i;
                while (i < v.Length && !char.IsWhiteSpace(v[i]))
                {
                    i++;
                }

                string word = v.Slice(from, i - from).ToString().ToLowerInvariantAscii();
                if (!first)
                {
                    return false;
                }

                switch (word)
                {
                    case "cyclic": sys = CounterSystem.Cyclic; break;
                    case "numeric": sys = CounterSystem.Numeric; break;
                    case "alphabetic": sys = CounterSystem.Alphabetic; break;
                    case "symbolic": sys = CounterSystem.Symbolic; break;
                    case "fixed": sys = CounterSystem.Fixed; break;
                    default: return false;
                }
            }

            first = false;
        }

        int need = sys is CounterSystem.Numeric or CounterSystem.Alphabetic ? 2 : 1;
        if (symbols.Count < need)
        {
            return false;
        }

        style = new Style { Name = t, System = sys, Symbols = [.. symbols], Suffix = " " };
        return true;
    }

    // CSS Counter Styles 3 section 3: integer descriptors may be written as math functions (calc(), sign(), min() ...). Each one is
    // resolved to its integer here (lengths against the initial font size), so that the descriptor reader sees plain numbers.
    private static string WithMathResolved(RecursiveAI.OneHtml.Css.CounterStyleDescriptor d)
    {
        if (!d.Value.Contains('(', StringComparison.Ordinal) || d.Name is "symbols" or "negative" or "prefix" or "suffix" or "fallback" or "speak-as")
        {
            return d.Value;
        }

        var sb = new StringBuilder();
        bool changed = false;
        foreach (RecursiveAI.OneHtml.Css.ComponentValue part in d.Components)
        {
            string raw = part.Raw.ToString();
            if (part.Kind == RecursiveAI.OneHtml.Css.ComponentValueKind.Function
                && RecursiveAI.OneHtml.Css.CssQuantity.TryParse(RecursiveAI.OneHtml.Css.CssTree.ParseComponentValueList(raw).Values,
                    RecursiveAI.OneHtml.Css.QuantityKinds.Number | RecursiveAI.OneHtml.Css.QuantityKinds.IntegerOnly, out RecursiveAI.OneHtml.Css.CssQuantity q)
                )
            {
                RecursiveAI.OneHtml.Css.LengthContext ctx = RecursiveAI.OneHtml.Css.LengthContext.Default;
                double n = q.Calc is not null ? q.Calc.Resolve(in ctx, 0) : q.Value;
                sb.Append(double.IsNaN(n) ? 0 : (long)Math.Clamp(Math.Round(n), -1e15, 1e15));
                changed = true;
            }
            else
            {
                sb.Append(raw);
            }
        }

        return changed ? sb.ToString() : d.Value;
    }

    private static bool TryFind(string name, UserSet? user, out Style? s)
    {
        if (name.Length > 8 && name[7] == '(' && name.StartsWith("symbols(", StringComparison.OrdinalIgnoreCase))
        {
            return TryParseSymbols(name, out s);
        }

        if (user is not null && user.Map.TryGetValue(name, out s))
        {
            return true;
        }

        // Predefined names are ASCII case-insensitive (section 2), so a rule that redefines one answers to every spelling of it.
        string lowered = name.ToLowerInvariantAscii();
        return user is not null && user.Map.TryGetValue(lowered, out s) && Styles.ContainsKey(lowered) || Styles.TryGetValue(lowered, out s);
    }

    /// <summary>The prefix the style puts before a marker's representation; empty for every predefined style.</summary>
    public static string Prefix(string style, UserSet? user = null) => (TryFind(style, user, out Style? p) ? p : null)?.Prefix ?? string.Empty;

    /// <summary>The suffix the style puts after a marker's representation (section 3.1.4); <c>". "</c> where the style gives none, and for an unknown name.</summary>
    public static string Suffix(string style, UserSet? user = null)
    {
        Style? s = TryFind(style, user, out Style? first) ? first : null;
        for (int guard = 0; s is not null && guard < 8; guard++)
        {
            if (s.Suffix is not null)
            {
                return s.Suffix;
            }

            s = s.System == CounterSystem.Extends ? ParentOf(s, user) : null;
        }

        return ". ";
    }

    private static void Format(StringBuilder sb, long value, string name, int depth, UserSet? user)
    {
        if (!TryFind(name, user, out Style? s) || s is null || depth > 8)
        {
            sb.Append(value.ToString(CultureInfo.InvariantCulture));
            return;
        }

        // Descriptors the style leaves out come from the style it extends (section 3.1.7).
        Style eff = s;
        CounterSystem sys = s.System;
        for (int guard = 0; sys == CounterSystem.Extends && guard < 64; guard++)
        {
            s = ParentOf(s, user);
            sys = s.System;
        }

        // `s` is now the style that holds the algorithm; `eff` the one asked for.
        if (s.Name.StartsWith("disclosure-", StringComparison.Ordinal))
        {
            s = Disclosure(s.Name == "disclosure-open", user?.Mode ?? 0, s);
            sys = s.System;
        }

        (long lo, long hi) = RangeOf(eff, s, sys);
        if ((value < lo || value > hi) && !InMoreRanges(eff.HasRange ? eff : s, value))
        {
            Fallback(sb, value, eff, s, depth, user);
            return;
        }

        int start = sb.Length;
        int padAt = start;
        bool negative = value < 0 && sys is CounterSystem.Symbolic or CounterSystem.Alphabetic or CounterSystem.Numeric or CounterSystem.Additive or CounterSystem.Special;
        long n = negative ? -value : value;
        if (!Represent(sb, n, value, s, sys, s.Name))
        {
            sb.Length = start;
            Fallback(sb, value, eff, s, depth, user);
            return;
        }

        if (negative)
        {
            string np = eff.NegativePrefix ?? s.NegativePrefix ?? "-";
            string ns = eff.NegativeSuffix ?? s.NegativeSuffix ?? string.Empty;
            sb.Insert(start, np);
            sb.Append(ns);
            padAt = start + np.Length;
        }

        int padLen = eff.PadLength >= 0 ? eff.PadLength : s.PadLength;
        if (padLen > 0)
        {
            string pad = eff.PadSymbol ?? s.PadSymbol ?? string.Empty;
            int length = new StringInfo(sb.ToString(start, sb.Length - start)).LengthInTextElements;
            int need = Math.Min(padLen, MaxLength) - length;
            if (pad.Length > 0)
            {
                for (int i = 0; i < need; i++)
                {
                    sb.Insert(padAt, pad);
                }
            }
        }
    }

    private static void Fallback(StringBuilder sb, long value, Style eff, Style s, int depth, UserSet? user)
    {
        string fb = eff.Fallback ?? s.Fallback ?? "decimal";
        if (fb.Equals(eff.Name, StringComparison.Ordinal))
        {
            fb = "decimal";
        }

        Format(sb, value, fb, depth + 1, user);
    }

    // Section 3.1.5: the range a style covers when it gives none depends on its system.
    /// <summary>
    /// The style <paramref name="x"/> extends (section 3.1.7): decimal when the name is unknown or <paramref name="x"/> is part of a cycle of
    /// styles that extend each other, so that a style outside the cycle that extends into it still ends at decimal.
    /// </summary>
    private static Style ParentOf(Style x, UserSet? user)
    {
        Style decimalStyle = Styles["decimal"];
        if (x.Base is null || !TryFind(x.Base, user, out Style? b) || b is null)
        {
            return decimalStyle;
        }

        Style cur = b;
        for (int i = 0; i < 64; i++)
        {
            if (ReferenceEquals(cur, x))
            {
                return decimalStyle;
            }

            if (cur.System != CounterSystem.Extends || cur.Base is null || !TryFind(cur.Base, user, out Style? nxt) || nxt is null)
            {
                break;
            }

            cur = nxt;
        }

        return b;
    }

    // CSS Counter Styles 3 section 7.3: disclosure-closed points toward the inline end (the block end in a vertical mode, where text reads
    // downward: down for ltr, up for rtl); disclosure-open points down in a horizontal mode and toward the block end in a vertical one.
    /// <summary>Whether a style name is one of the two disclosure styles (CSS Counter Styles 3 section 7.3).</summary>
    internal static bool IsDisclosure(string type) =>
        type.Equals("disclosure-open", StringComparison.OrdinalIgnoreCase) || type.Equals("disclosure-closed", StringComparison.OrdinalIgnoreCase);

    private static Style Disclosure(bool open, int mode, Style basis)
    {
        bool rtl = (mode & 1) != 0, vertical = (mode & 2) != 0, verticalRl = (mode & 4) != 0;
        char c = open ? (!vertical ? '\u25BE' : verticalRl ? '\u25C2' : '\u25B8') : (!vertical ? (rtl ? '\u25C2' : '\u25B8') : (rtl ? '\u25B4' : '\u25BE'));
        return new Style { Name = basis.Name, System = CounterSystem.Cyclic, Symbols = [c.ToString()], Suffix = " " };
    }

    private static bool InMoreRanges(Style st, long value)
    {
        long[]? more = st.MoreRanges;
        for (int i = 0; more is not null && i + 1 < more.Length; i += 2)
        {
            if (value >= more[i] && value <= more[i + 1])
            {
                return true;
            }
        }

        return false;
    }

    private static (long Lower, long Upper) RangeOf(Style eff, Style s, CounterSystem sys)
    {
        if (eff.HasRange)
        {
            return (eff.Lower, eff.Upper);
        }

        if (s.HasRange)
        {
            return (s.Lower, s.Upper);
        }

        return sys switch
        {
            CounterSystem.Cyclic or CounterSystem.Numeric or CounterSystem.Fixed => (long.MinValue, long.MaxValue),
            CounterSystem.Alphabetic or CounterSystem.Symbolic => (1, long.MaxValue),
            CounterSystem.Additive => (0, long.MaxValue),
            _ => (long.MinValue, long.MaxValue),
        };
    }

    // The initial representation of a non-negative `n` (section 3.1 for each system); false when the style cannot represent it.
    private static bool Represent(StringBuilder sb, long n, long signed, Style s, CounterSystem sys, string name)
    {
        string[]? sym = s.Symbols;
        switch (sys)
        {
            case CounterSystem.Cyclic:
                if (sym is null || sym.Length == 0)
                {
                    return false;
                }

                sb.Append(sym[(int)(((signed - 1) % sym.Length + sym.Length) % sym.Length)]);
                return true;
            case CounterSystem.Fixed:
            {
                if (sym is null)
                {
                    return false;
                }

                long k = signed - s.FirstSymbolValue;
                if (k < 0 || k >= sym.Length)
                {
                    return false;
                }

                sb.Append(sym[k]);
                return true;
            }

            case CounterSystem.Symbolic:
            {
                if (sym is null || sym.Length == 0 || n < 1)
                {
                    return false;
                }

                long idx = (n - 1) % sym.Length;
                long reps = ((n - 1) / sym.Length) + 1;
                if (reps > MaxLength)
                {
                    return false;
                }

                for (long i = 0; i < reps; i++)
                {
                    sb.Append(sym[idx]);
                }

                return true;
            }

            case CounterSystem.Alphabetic:
            {
                if (sym is null || sym.Length < 2 || n < 1)
                {
                    return false;
                }

                int start = sb.Length;
                long m = n;
                int count = 0;
                while (m > 0 && count++ < MaxLength)
                {
                    m--;
                    sb.Insert(start, sym[m % sym.Length]);
                    m /= sym.Length;
                }

                return true;
            }

            case CounterSystem.Numeric:
            {
                if (sym is null || sym.Length < 2)
                {
                    return false;
                }

                if (n == 0)
                {
                    sb.Append(sym[0]);
                    return true;
                }

                int start = sb.Length;
                long m = n;
                int count = 0;
                while (m > 0 && count++ < MaxLength)
                {
                    sb.Insert(start, sym[m % sym.Length]);
                    m /= sym.Length;
                }

                return true;
            }

            case CounterSystem.Additive:
            {
                if (sym is null || s.Weights is null)
                {
                    return false;
                }

                if (n == 0)
                {
                    for (int i = 0; i < s.Weights.Length; i++)
                    {
                        if (s.Weights[i] == 0)
                        {
                            sb.Append(sym[i]);
                            return true;
                        }
                    }

                    return false;
                }

                long rest = n;
                int start = sb.Length;
                for (int i = 0; i < s.Weights.Length && rest > 0; i++)
                {
                    int w = s.Weights[i];
                    if (w <= 0 || w > rest)
                    {
                        continue;
                    }

                    long times = rest / w;
                    if (sb.Length - start + (times * sym[i].Length) > MaxLength)
                    {
                        return false;
                    }

                    for (long t = 0; t < times; t++)
                    {
                        sb.Append(sym[i]);
                    }

                    rest -= times * w;
                }

                return rest == 0;
            }

            case CounterSystem.Special:
                return name switch
                {
                    "ethiopic-numeric" => Ethiopic(sb, n),
                    _ => CjkSets.TryGetValue(name, out CjkSet? cs) && Longhand(sb, n, cs),
                };
            default:
                return false;
        }
    }

    // CSS Counter Styles 3 section 7.1.2 (extended implementation): the longhand East Asian styles over -10^16 to 10^16, exclusive. The value is split
    // into groups of four digits; each digit and each group gets its marker; the styles differ in their characters and in which digits they drop.
    private enum Cjk : byte { Chinese, Japanese, Korean }

    private sealed class CjkSet
    {
        public required Cjk Kind;
        public required bool Informal;
        public required string[] Digits;
        public required string[] DigitMarkers; // for the tens, hundreds and thousands digits
        public required string[] GroupMarkers; // for the groups of ten thousands, hundred millions and trillions
    }

    private static readonly Dictionary<string, CjkSet> CjkSets = new(StringComparer.Ordinal)
    {
        ["simp-chinese-informal"] = new CjkSet { Kind = Cjk.Chinese, Informal = true, Digits = ["零", "一", "二", "三", "四", "五", "六", "七", "八", "九"], DigitMarkers = ["十", "百", "千"], GroupMarkers = ["万", "亿", "万亿"] },
        ["simp-chinese-formal"] = new CjkSet { Kind = Cjk.Chinese, Informal = false, Digits = ["零", "壹", "贰", "叁", "肆", "伍", "陆", "柒", "捌", "玖"], DigitMarkers = ["拾", "佰", "仟"], GroupMarkers = ["万", "亿", "万亿"] },
        ["trad-chinese-informal"] = new CjkSet { Kind = Cjk.Chinese, Informal = true, Digits = ["零", "一", "二", "三", "四", "五", "六", "七", "八", "九"], DigitMarkers = ["十", "百", "千"], GroupMarkers = ["萬", "億", "兆"] },
        ["trad-chinese-formal"] = new CjkSet { Kind = Cjk.Chinese, Informal = false, Digits = ["零", "壹", "貳", "參", "肆", "伍", "陸", "柒", "捌", "玖"], DigitMarkers = ["拾", "佰", "仟"], GroupMarkers = ["萬", "億", "兆"] },
        ["japanese-informal"] = new CjkSet { Kind = Cjk.Japanese, Informal = true, Digits = ["〇", "一", "二", "三", "四", "五", "六", "七", "八", "九"], DigitMarkers = ["十", "百", "千"], GroupMarkers = ["万", "億", "兆"] },
        ["japanese-formal"] = new CjkSet { Kind = Cjk.Japanese, Informal = false, Digits = ["零", "壱", "弐", "参", "四", "伍", "六", "七", "八", "九"], DigitMarkers = ["拾", "百", "阡"], GroupMarkers = ["萬", "億", "兆"] },
        ["korean-hangul-formal"] = new CjkSet { Kind = Cjk.Korean, Informal = false, Digits = ["영", "일", "이", "삼", "사", "오", "육", "칠", "팔", "구"], DigitMarkers = ["십", "백", "천"], GroupMarkers = ["만", "억", "조"] },
        ["korean-hanja-informal"] = new CjkSet { Kind = Cjk.Korean, Informal = true, Digits = ["零", "一", "二", "三", "四", "五", "六", "七", "八", "九"], DigitMarkers = ["十", "百", "千"], GroupMarkers = ["萬", "億", "兆"] },
        ["korean-hanja-formal"] = new CjkSet { Kind = Cjk.Korean, Informal = false, Digits = ["零", "壹", "貳", "參", "四", "五", "六", "七", "八", "九"], DigitMarkers = ["拾", "百", "仟"], GroupMarkers = ["萬", "億", "兆"] },
    };

    private const long CjkLimit = 10_000_000_000_000_000L;

    private static bool Longhand(StringBuilder sb, long n, CjkSet set)
    {
        if (n == 0)
        {
            sb.Append(set.Digits[0]);
            return true;
        }

        if (n >= CjkLimit)
        {
            return false;
        }

        Span<int> groups = stackalloc int[4];
        int top = 0;
        for (int i = 0; i < 4; i++)
        {
            groups[i] = (int)(n % 10000);
            n /= 10000;
            if (groups[i] != 0)
            {
                top = i;
            }
        }

        bool chinese = set.Kind == Cjk.Chinese;
        string zero = set.Digits[0];
        var tokens = new List<string>(24);
        bool firstGroup = true;
        for (int gi = top; gi >= 0; gi--)
        {
            int gv = groups[gi];
            if (gv == 0)
            {
                if (chinese)
                {
                    tokens.Add(zero); // a run of zero groups reads as one zero
                }

                continue;
            }

            if (set.Kind == Cjk.Korean && !firstGroup)
            {
                tokens.Add(" ");
            }

            firstGroup = false;
            int groupStart = tokens.Count;
            for (int pos = 3; pos >= 0; pos--)
            {
                int dv = (gv / (pos == 3 ? 1000 : pos == 2 ? 100 : pos == 1 ? 10 : 1)) % 10;
                if (dv == 0)
                {
                    if (chinese && tokens.Count > 0)
                    {
                        tokens.Add(zero);
                    }

                    continue;
                }

                // A digit dropped before its marker: the tens digit of 10 to 19 in the Chinese informal styles, and a 1 before a digit
                // marker in the Japanese and Korean informal styles.
                bool drop = set.Informal && dv == 1 && ((chinese && pos == 1 && gv is >= 10 and <= 19) || (!chinese && pos > 0));
                if (!drop)
                {
                    tokens.Add(set.Digits[dv]);
                }

                if (pos > 0)
                {
                    tokens.Add(set.DigitMarkers[pos - 1]);
                }
            }

            if (chinese)
            {
                while (tokens.Count > groupStart && tokens[^1] == zero)
                {
                    tokens.RemoveAt(tokens.Count - 1); // trailing zeros of a non-zero group are not read
                }
            }

            if (gi > 0)
            {
                // The Korean informal styles drop the 1 of the ten-thousands group as well: 10000 is just the marker.
                if (set.Kind == Cjk.Korean && set.Informal && gi == 1 && gv == 1 && tokens.Count == groupStart + 1 && tokens[groupStart] == set.Digits[1])
                {
                    tokens.RemoveAt(groupStart);
                }

                tokens.Add(set.GroupMarkers[gi - 1]);
            }
        }

        bool previousZero = false;
        int end = tokens.Count;
        while (chinese && end > 0 && tokens[end - 1] == zero)
        {
            end--;
        }

        for (int i = 0; i < end; i++)
        {
            bool isZero = chinese && tokens[i] == zero;
            if (isZero && previousZero)
            {
                continue;
            }

            sb.Append(tokens[i]);
            previousZero = isZero;
        }

        return true;
    }

    // CSS Counter Styles 3 section 7.2: two-digit groups, each with its tens and units characters, joined by the 100 and 10000 marks.
    private static bool Ethiopic(StringBuilder sb, long n)
    {
        if (n < 1)
        {
            return false;
        }

        if (n == 1)
        {
            sb.Append('\u1369');
            return true;
        }

        Span<int> groups = stackalloc int[12];
        int count = 0;
        long m = n;
        while (m > 0 && count < groups.Length)
        {
            groups[count++] = (int)(m % 100);
            m /= 100;
        }

        for (int i = count - 1; i >= 0; i--)
        {
            int g = groups[i];
            bool odd = (i & 1) == 1;
            bool dropDigits = g == 0 || (i == count - 1 && g == 1) || (odd && g == 1);
            if (!dropDigits)
            {
                int tens = g / 10, units = g % 10;
                if (tens > 0)
                {
                    sb.Append((char)(0x1371 + tens));
                }

                if (units > 0)
                {
                    sb.Append((char)(0x1368 + units));
                }
            }

            if (odd && g != 0)
            {
                sb.Append('\u137B');
            }
            else if (!odd && i != 0)
            {
                sb.Append('\u137C');
            }
        }

        return true;
    }

    // ------------------------------------------------------------------ reading the rules

    private static Dictionary<string, Style> Parse(string text)
    {
        var styles = new Dictionary<string, Style>(StringComparer.Ordinal);
        int i = 0;
        const string Rule = "@counter-style";
        while (true)
        {
            int at = text.IndexOf(Rule, i, StringComparison.Ordinal);
            if (at < 0)
            {
                break;
            }

            int open = text.IndexOf('{', at);
            int close = open < 0 ? -1 : text.IndexOf('}', open);
            if (open < 0 || close < 0)
            {
                break;
            }

            var s = new Style { Name = text.Substring(at + Rule.Length, open - at - Rule.Length).Trim() };
            int pos = open + 1;
            while (pos < close)
            {
                int colon = text.IndexOf(':', pos);
                if (colon < 0 || colon > close)
                {
                    break;
                }

                string prop = text.Substring(pos, colon - pos).Trim();
                int end = DeclarationEnd(text, colon + 1, close);
                Declare(s, prop, Tokens(text.AsSpan(colon + 1, end - colon - 1)));
                pos = end + 1;
            }

            styles[s.Name] = s;
            i = close + 1;
        }

        return styles;
    }

    // The ';' that ends a declaration, skipping any inside a string.
    private static int DeclarationEnd(string text, int from, int limit)
    {
        char quote = '\0';
        for (int k = from; k < limit; k++)
        {
            char c = text[k];
            if (quote != '\0')
            {
                if (c == '\\')
                {
                    k++;
                }
                else if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == ';')
            {
                return k;
            }
        }

        return limit;
    }

    private static void Declare(Style s, string prop, List<string> t)
    {
        switch (prop)
        {
            case "system":
                if (t.Count > 0)
                {
                    switch (t[0])
                    {
                        case "cyclic": s.System = CounterSystem.Cyclic; break;
                        case "numeric": s.System = CounterSystem.Numeric; break;
                        case "alphabetic": s.System = CounterSystem.Alphabetic; break;
                        case "symbolic": s.System = CounterSystem.Symbolic; break;
                        case "additive": s.System = CounterSystem.Additive; break;
                        case "special": s.System = CounterSystem.Special; break;
                        case "fixed":
                            s.System = CounterSystem.Fixed;
                            if (t.Count > 1 && int.TryParse(t[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int first))
                            {
                                s.FirstSymbolValue = first;
                            }

                            break;
                        case "extends":
                            s.System = CounterSystem.Extends;
                            s.Base = t.Count > 1 ? t[1] : null;
                            break;
                        default: break;
                    }
                }

                break;
            case "symbols":
                s.Symbols = [.. t];
                break;
            case "additive-symbols":
            {
                int pairs = t.Count / 2;
                s.Weights = new int[pairs];
                s.Symbols = new string[pairs];
                for (int k = 0; k < pairs; k++)
                {
                    s.Weights[k] = Math.Max(0, int.Parse(t[2 * k], CultureInfo.InvariantCulture)); // a negative calc() clamps to 0 (css-values negative-calc test)
                    s.Symbols[k] = t[(2 * k) + 1];
                }

                break;
            }

            case "negative":
                s.NegativePrefix = t.Count > 0 ? t[0] : null;
                s.NegativeSuffix = t.Count > 1 ? t[1] : null;
                break;
            case "prefix":
                s.Prefix = t.Count > 0 ? t[0] : null;
                break;
            case "suffix":
                s.Suffix = t.Count > 0 ? t[0] : null;
                break;
            case "range":
                if (t.Count >= 2)
                {
                    s.HasRange = true;
                    s.Lower = t[0] == "infinite" ? long.MinValue : long.Parse(t[0], CultureInfo.InvariantCulture);
                    s.Upper = t[1] == "infinite" ? long.MaxValue : long.Parse(t[1], CultureInfo.InvariantCulture);
                    s.MoreRanges = null;
                    if (t.Count > 3)
                    {
                        // CSS Counter Styles 3 section 3.1.6: a range is a list of bounds pairs; a value in any of them is in range.
                        int extra = Math.Min(t.Count / 2 - 1, 32) * 2;
                        s.MoreRanges = new long[extra];
                        for (int k = 0; k < extra; k++)
                        {
                            string bound = t[2 + k];
                            s.MoreRanges[k] = bound == "infinite" ? ((k & 1) == 0 ? long.MinValue : long.MaxValue) : long.Parse(bound, CultureInfo.InvariantCulture);
                        }
                    }
                }

                break;
            case "pad":
                if (t.Count >= 2)
                {
                    s.PadLength = int.Parse(t[0], CultureInfo.InvariantCulture);
                    s.PadSymbol = t[1];
                }

                break;
            case "fallback":
                s.Fallback = t.Count > 0 ? t[0] : null;
                break;
            default:
                break;
        }
    }

    // Splits a descriptor value into its strings, identifiers and numbers. Strings and identifiers have their CSS escapes resolved.
    private static List<string> Tokens(ReadOnlySpan<char> v)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        int i = 0;
        while (i < v.Length)
        {
            char c = v[i];
            if (char.IsWhiteSpace(c) || c == ',')
            {
                i++;
                continue;
            }

            sb.Clear();
            if (c is '"' or '\'')
            {
                i++;
                while (i < v.Length && v[i] != c)
                {
                    if (v[i] == '\\')
                    {
                        i = Escape(v, i, sb);
                    }
                    else
                    {
                        sb.Append(v[i++]);
                    }
                }

                i++;
            }
            else
            {
                while (i < v.Length && !char.IsWhiteSpace(v[i]) && v[i] != ',')
                {
                    if (v[i] == '\\')
                    {
                        i = Escape(v, i, sb);
                    }
                    else
                    {
                        sb.Append(v[i++]);
                    }
                }
            }

            list.Add(sb.ToString());
        }

        return list;
    }

    // A CSS escape at v[i] == '\\': up to six hex digits and one white space after them, or the next character itself.
    private static int Escape(ReadOnlySpan<char> v, int i, StringBuilder sb)
    {
        i++;
        int code = 0, digits = 0;
        while (i < v.Length && digits < 6 && Uri.IsHexDigit(v[i]))
        {
            code = (code * 16) + Convert.ToInt32(v[i].ToString(), 16);
            i++;
            digits++;
        }

        if (digits > 0)
        {
            if (i < v.Length && char.IsWhiteSpace(v[i]))
            {
                i++;
            }

            sb.Append(char.ConvertFromUtf32(code));
        }
        else if (i < v.Length)
        {
            sb.Append(v[i++]);
        }

        return i;
    }
}
