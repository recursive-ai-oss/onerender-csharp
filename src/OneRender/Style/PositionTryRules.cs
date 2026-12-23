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

    /// <summary>The declarations as a style source; logical property names are turned into physical ones for a horizontal-tb, left-to-right box.</summary>
    public StyleDeclaration.Source GetSource(bool rtl)
    {
        if (_source is not null && !rtl)
        {
            return _source;
        }

        var d = new StyleDeclaration();
        _unsetIds.Clear();
        foreach ((string prop, string value) in Declarations)
        {
            string physical = PhysicalName(prop, rtl);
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
        if (!rtl)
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
                    if (node.HasBlock && stack.Count < MaxRuleDepth)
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
