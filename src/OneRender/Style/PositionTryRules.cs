using OneRender.Style;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

/// <summary>The declarations of one <c>@position-try</c> rule (CSS Anchor Positioning 1 §6.4).</summary>
internal sealed class PositionTryRule
{
    private StyleDeclaration? _declaration;
    private StyleDeclaration.Source? _source;
    private readonly List<PropertyId> _unsetIds = new();

    public PositionTryRule(string name, List<(string Property, string Value)> declarations)
    {
        Name = name;
        Declarations = declarations;
    }

    public string Name { get; }

    public List<(string Property, string Value)> Declarations { get; }

    /// <summary>Whether a declaration reads a custom property, so that what the rule says differs from box to box.</summary>
    public bool UsesVar => _usesVar ??= Declarations.Exists(static d => d.Value.Contains("var(", StringComparison.OrdinalIgnoreCase));

    private bool? _usesVar;

    private const int MaxSubstituted = 4096;

    // CSS Variables 1 section 3, for one value against the computed custom properties of the box, which hold no var() of their own. Null
    // when a name has neither a value nor a fallback, or the result would be too long.
    private static string? Substitute(string value, IReadOnlyDictionary<string, string>? custom, int depth)
    {
        int at = value.IndexOf("var(", StringComparison.OrdinalIgnoreCase);
        if (at < 0)
        {
            return value;
        }

        int open = 1, comma = -1, i = at + 4;
        for (; i < value.Length; i++)
        {
            char ch = value[i];
            open += ch == '(' ? 1 : ch == ')' ? -1 : 0;
            if (open == 0)
            {
                break;
            }

            if (ch == ',' && open == 1 && comma < 0)
            {
                comma = i;
            }
        }

        if (depth >= 16 || value.Length > MaxSubstituted)
        {
            return null;
        }

        string name = value[(at + 4)..(comma < 0 ? i : comma)].Trim();
        string? found = custom is not null && custom.TryGetValue(name, out string? v) ? v
            : comma >= 0 ? value[(comma + 1)..i].Trim()
            : null;
        return found is null ? null : Substitute(string.Concat(value.AsSpan(0, at), found, i < value.Length ? value.AsSpan(i + 1) : default), custom, depth + 1);
    }

    /// <summary>The declarations as a style source; logical property names are turned into physical ones for a horizontal-tb, left-to-right box.</summary>
    public StyleDeclaration.Source GetSource(bool rtl, IReadOnlyDictionary<string, string>? custom = null)
    {
        if (_source is not null && !rtl && !UsesVar)
        {
            return _source;
        }

        var d = new StyleDeclaration();
        _unsetIds.Clear();
        foreach ((string prop, string value) in Declarations)
        {
            string physical = PhysicalName(prop, rtl);
            if (UsesVar && Substitute(value, custom, 0) is var replaced && !ReferenceEquals(replaced, value))
            {
                // Invalid at computed-value time reads as unset (CSS Variables 1 section 3.1).
                if (replaced is null || !d.TrySet(physical, replaced))
                {
                    NoteUnset(physical);
                }

                continue;
            }

            d.TrySet(physical, value);
            if (value.AsSpan().Trim().Equals("unset", StringComparison.OrdinalIgnoreCase))
            {
                // A declared `unset` reads as not declared in the source, but it does remove what the base style set (§6.4: it is a
                // declaration like any other), so the ids it names are kept apart.
                NoteUnset(physical);
            }
        }

        _declaration = d;
        var s = new StyleDeclaration.Source { Declaration = d };
        if (!rtl && !UsesVar)
        {
            _source = s;
        }

        return s;
    }

    /// <summary>Whether the rule declared <paramref name="id"/> (built by <see cref="GetSource"/>).</summary>
    public bool Declares(PropertyId id) => _declaration is not null && (_declaration.Get(id, out _) != ValueOrigin.Unset || _unsetIds.Contains(id));

    private void NoteUnset(string name)
    {
        switch (name.ToLowerInvariant())
        {
            case "inset":
                _unsetIds.Add(PropertyId.Top);
                _unsetIds.Add(PropertyId.Right);
                _unsetIds.Add(PropertyId.Bottom);
                _unsetIds.Add(PropertyId.Left);
                return;
            case "margin":
                _unsetIds.Add(PropertyId.MarginTop);
                _unsetIds.Add(PropertyId.MarginRight);
                _unsetIds.Add(PropertyId.MarginBottom);
                _unsetIds.Add(PropertyId.MarginLeft);
                return;
        }

        if (Properties.TryGet(name, out PropertyId id))
        {
            _unsetIds.Add(id);
        }
    }

    private static string PhysicalName(string name, bool rtl)
    {
        string n = name.ToLowerInvariant();
        string start = rtl ? "right" : "left", end = rtl ? "left" : "right";
        switch (n)
        {
            case "inset-block-start": return "top";
            case "inset-block-end": return "bottom";
            case "inset-inline-start": return start;
            case "inset-inline-end": return end;
            case "margin-block-start": return "margin-top";
            case "margin-block-end": return "margin-bottom";
            case "margin-inline-start": return "margin-" + start;
            case "margin-inline-end": return "margin-" + end;
            case "inline-size": return "width";
            case "block-size": return "height";
            case "min-inline-size": return "min-width";
            case "min-block-size": return "min-height";
            case "max-inline-size": return "max-width";
            case "max-block-size": return "max-height";
            default: return n;
        }
    }
}

/// <summary>The <c>@position-try</c> rules of a document, by name (a later rule of the same name wins, as with <c>@keyframes</c>).</summary>
internal sealed class PositionTryRules
{
    private const int MaxRules = 4096;
    private const int MaxRuleDepth = 32;
    private const int MaxDeclarations = 256;

    private readonly Dictionary<string, PositionTryRule> _rules = new(StringComparer.Ordinal);

    public int Count => _rules.Count;

    public bool TryGet(string name, out PositionTryRule rule) => _rules.TryGetValue(name, out rule!);

    /// <summary>The names whose rule came, went or declares something else; null when there are none.</summary>
    public static HashSet<string>? ChangedNames(PositionTryRules? was, PositionTryRules? now)
    {
        HashSet<string>? changed = null;
        if (was is not null)
        {
            foreach ((string name, PositionTryRule rule) in was._rules)
            {
                if (now is null || !now.TryGet(name, out PositionTryRule other) || !System.Linq.Enumerable.SequenceEqual(rule.Declarations, other.Declarations))
                {
                    (changed ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
                }
            }
        }

        if (now is not null)
        {
            foreach (string name in now._rules.Keys)
            {
                if (was is null || !was._rules.ContainsKey(name))
                {
                    (changed ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
                }
            }
        }

        return changed;
    }

    /// <summary>Reads the rules of a document's sheets; groups whose media condition fails are skipped. Null when there are none.</summary>
    public static PositionTryRules? Scan(DocumentStyles styles, MediaFeatures media, CancellationToken cancellationToken)
    {
        PositionTryRules? result = null;
        var stack = new Stack<IEnumerator<CssNode>>();
        foreach (StyleSheetInfo info in styles.Sheets)
        {
            // Most pages have no such rule, and walking every sheet for one reads each media query again.
            if (!info.Sheet.Mentions("position-try"))
            {
                continue;
            }

            stack.Push(((IEnumerable<CssNode>)info.Sheet.Rules).GetEnumerator());
            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IEnumerator<CssNode> rules = stack.Peek();
                if (!rules.MoveNext())
                {
                    rules.Dispose();
                    stack.Pop();
                    continue;
                }

                CssNode node = rules.Current;
                if (node.Kind != CssNodeKind.AtRule)
                {
                    continue;
                }

                if (node.AtRuleKind == AtRuleKind.Media)
                {
                    if (node.HasBlock && stack.Count < MaxRuleDepth && MediaQueryList.Parse(node.Prelude.Trimmed()).Matches(media))
                    {
                        stack.Push(node.Rules.GetEnumerator());
                    }

                    continue;
                }

                if (node.AtRuleKind is AtRuleKind.Layer or AtRuleKind.Supports)
                {
                    if (node.HasBlock && stack.Count < MaxRuleDepth && (node.AtRuleKind == AtRuleKind.Layer || HtmlPage.SupportsHolds(node)))
                    {
                        stack.Push(node.Rules.GetEnumerator());
                    }

                    continue;
                }

                if (node.AtRuleKind != AtRuleKind.Unknown || !node.NameEqualsIgnoreCase("position-try"))
                {
                    continue;
                }

                string name = node.PreludeText.Trim().ToString();
                if (name.Length < 3 || name[0] != '-' || name[1] != '-')
                {
                    continue;
                }

                result ??= new PositionTryRules();
                if (result._rules.Count >= MaxRules)
                {
                    continue;
                }

                var decls = new List<(string, string)>();
                foreach (CssNode d in node.Declarations)
                {
                    if (decls.Count >= MaxDeclarations)
                    {
                        break;
                    }

                    // 6.4: !important makes the property invalid, but not the rule.
                    if (d.IsImportant)
                    {
                        continue;
                    }

                    decls.Add((d.Name, d.ValueText.Trim().ToString()));
                }

                result._rules[name] = new PositionTryRule(name, decls);
            }
        }

        return result;
    }
}
