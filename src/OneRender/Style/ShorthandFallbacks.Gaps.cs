using System.Text;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

internal static partial class ShorthandFallbacks
{
    // CSS Gaps 1 §3 and §4: the shorthands of the gap decoration properties. The cascade keeps each as one token list.
    private static bool IsGapShorthand(string name) => name.ToLowerInvariant() switch
    {
        "column-rule" or "row-rule" or "rule" or "rule-width" or "rule-style" or "rule-color" or "rule-break" or "rule-visibility-items"
            or "column-rule-inset" or "row-rule-inset" or "rule-inset"
            or "column-rule-inset-cap" or "column-rule-inset-junction" or "column-rule-inset-start" or "column-rule-inset-end"
            or "row-rule-inset-cap" or "row-rule-inset-junction" or "row-rule-inset-start" or "row-rule-inset-end"
            or "rule-inset-cap" or "rule-inset-junction" or "rule-inset-start" or "rule-inset-end" => true,
        _ => false,
    };

    private static ReadOnlySpan<PropertyId> GapLonghands(string name)
    {
        string n = name.ToLowerInvariant();
        bool col = !n.StartsWith("row-", StringComparison.Ordinal), row = !n.StartsWith("column-", StringComparison.Ordinal);
        var list = new List<PropertyId>();
        void Add(PropertyId c, PropertyId r)
        {
            if (col)
            {
                list.Add(c);
            }

            if (row)
            {
                list.Add(r);
            }
        }

        string tail = n.StartsWith("row-", StringComparison.Ordinal) ? n[4..] : n.StartsWith("column-", StringComparison.Ordinal) ? n[7..] : n;
        switch (tail)
        {
            case "rule":
                Add(PropertyId.ColumnRuleWidth, PropertyId.RowRuleWidth);
                Add(PropertyId.ColumnRuleStyle, PropertyId.RowRuleStyle);
                Add(PropertyId.ColumnRuleColor, PropertyId.RowRuleColor);
                break;
            case "rule-width": Add(PropertyId.ColumnRuleWidth, PropertyId.RowRuleWidth); break;
            case "rule-style": Add(PropertyId.ColumnRuleStyle, PropertyId.RowRuleStyle); break;
            case "rule-color": Add(PropertyId.ColumnRuleColor, PropertyId.RowRuleColor); break;
            case "rule-break": Add(PropertyId.ColumnRuleBreak, PropertyId.RowRuleBreak); break;
            case "rule-visibility-items": Add(PropertyId.ColumnRuleVisibilityItems, PropertyId.RowRuleVisibilityItems); break;
            default:
                // rule-inset, rule-inset-cap, -junction, -start, -end
                if (tail is "rule-inset" or "rule-inset-cap" or "rule-inset-start")
                {
                    Add(PropertyId.ColumnRuleInsetCapStart, PropertyId.RowRuleInsetCapStart);
                }

                if (tail is "rule-inset" or "rule-inset-cap" or "rule-inset-end")
                {
                    Add(PropertyId.ColumnRuleInsetCapEnd, PropertyId.RowRuleInsetCapEnd);
                }

                if (tail is "rule-inset" or "rule-inset-junction" or "rule-inset-start")
                {
                    Add(PropertyId.ColumnRuleInsetJunctionStart, PropertyId.RowRuleInsetJunctionStart);
                }

                if (tail is "rule-inset" or "rule-inset-junction" or "rule-inset-end")
                {
                    Add(PropertyId.ColumnRuleInsetJunctionEnd, PropertyId.RowRuleInsetJunctionEnd);
                }

                break;
        }

        return list.ToArray();
    }

    private static bool ExpandGaps(string name, ComponentValueList value, List<(PropertyId, ComponentValueList)> output)
    {
        string n = name.ToLowerInvariant();
        bool col = !n.StartsWith("row-", StringComparison.Ordinal), row = !n.StartsWith("column-", StringComparison.Ordinal);
        string tail = n.StartsWith("row-", StringComparison.Ordinal) ? n[4..] : n.StartsWith("column-", StringComparison.Ordinal) ? n[7..] : n;
        if (tail == "rule")
        {
            if (!ExpandRuleList(value, out string w, out string s, out string c))
            {
                return false;
            }

            if (col)
            {
                output.Add((PropertyId.ColumnRuleWidth, Text(w)));
                output.Add((PropertyId.ColumnRuleStyle, Text(s)));
                output.Add((PropertyId.ColumnRuleColor, Text(c)));
            }

            if (row)
            {
                output.Add((PropertyId.RowRuleWidth, Text(w)));
                output.Add((PropertyId.RowRuleStyle, Text(s)));
                output.Add((PropertyId.RowRuleColor, Text(c)));
            }

            return true;
        }

        ReadOnlySpan<PropertyId> targets = GapLonghands(name);
        string text = TrimmedText(value);
        if (text.Length == 0)
        {
            return false;
        }

        if (tail is "rule-width" or "rule-style" or "rule-color" or "rule-break" or "rule-visibility-items")
        {
            foreach (PropertyId id in targets)
            {
                output.Add((id, Text(text)));
            }

            return true;
        }

        // Insets: <inset-value> <inset-value>? for -cap and -junction, one value for -start and -end, and for the whole property
        // cap-start cap-end? [ / junction-start junction-end? ]?.
        var parts = new List<string>(4);
        var junction = new List<string>(2);
        bool slash = false;
        foreach (ComponentValue p in value)
        {
            if (p.IsWhitespace)
            {
                continue;
            }

            if (p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Delim && p.Raw.Length == 1 && p.Raw[0] == '/')
            {
                if (slash || tail != "rule-inset" || parts.Count == 0)
                {
                    return false;
                }

                slash = true;
                continue;
            }

            (slash ? junction : parts).Add(p.Raw.ToString());
        }

        int max = tail is "rule-inset-start" or "rule-inset-end" ? 1 : 2;
        if (parts.Count is 0 || parts.Count > max || (slash && (junction.Count is 0 or > 2)))
        {
            return false;
        }

        string capStart = parts[0], capEnd = parts.Count > 1 ? parts[1] : parts[0];
        string junStart = slash ? junction[0] : capStart, junEnd = slash ? (junction.Count > 1 ? junction[1] : junction[0]) : capEnd;
        foreach (PropertyId id in targets)
        {
            string v = id switch
            {
                PropertyId.ColumnRuleInsetCapStart or PropertyId.RowRuleInsetCapStart => capStart,
                PropertyId.ColumnRuleInsetCapEnd or PropertyId.RowRuleInsetCapEnd => capEnd,
                PropertyId.ColumnRuleInsetJunctionStart or PropertyId.RowRuleInsetJunctionStart => junStart,
                _ => junEnd,
            };
            if (tail is "rule-inset-start" or "rule-inset-end")
            {
                v = capStart;
            }

            output.Add((id, Text(v)));
        }

        return true;
    }

    private static string TrimmedText(ComponentValueList value)
    {
        var sb = new StringBuilder();
        foreach (ComponentValue p in value)
        {
            sb.Append(p.Raw);
        }

        return sb.ToString().Trim();
    }

    /// <summary>
    /// Splits a <c>&lt;gap-rule-list&gt;</c> into the width, style and color lists it stands for (CSS Gaps 1 §4.4), keeping
    /// <c>repeat()</c> notations: <c>1px solid red, repeat(2, 2px dashed blue)</c> becomes <c>1px, repeat(2, 2px)</c> and so on.
    /// </summary>
    private static bool ExpandRuleList(ComponentValueList value, out string widths, out string styles, out string colors)
    {
        widths = styles = colors = string.Empty;
        var w = new StringBuilder();
        var s = new StringBuilder();
        var c = new StringBuilder();
        var items = new List<List<ComponentValue>>();
        var cur = new List<ComponentValue>();
        foreach (ComponentValue p in value)
        {
            if (p.IsWhitespace)
            {
                continue;
            }

            if (p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Comma)
            {
                if (cur.Count == 0)
                {
                    return false;
                }

                items.Add(cur);
                cur = [];
                continue;
            }

            cur.Add(p);
        }

        if (cur.Count == 0)
        {
            return false;
        }

        items.Add(cur);
        if (items.Count > 64)
        {
            return false;
        }

        foreach (List<ComponentValue> item in items)
        {
            if (w.Length > 0)
            {
                w.Append(", ");
                s.Append(", ");
                c.Append(", ");
            }

            if (item.Count == 1 && item[0].IsFunctionNamed("repeat"))
            {
                var inner = new List<List<ComponentValue>>();
                var seg = new List<ComponentValue>();
                string? count = null;
                foreach (ComponentValue p in item[0].Children)
                {
                    if (p.IsWhitespace)
                    {
                        continue;
                    }

                    if (p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Comma)
                    {
                        if (seg.Count == 0)
                        {
                            return false;
                        }

                        if (count is null)
                        {
                            if (seg.Count != 1)
                            {
                                return false;
                            }

                            count = seg[0].Raw.ToString();
                        }
                        else
                        {
                            inner.Add(seg);
                        }

                        seg = [];
                        continue;
                    }

                    seg.Add(p);
                }

                if (seg.Count == 0 || count is null || inner.Count + 1 > 64)
                {
                    return false;
                }

                inner.Add(seg);
                w.Append("repeat(").Append(count);
                s.Append("repeat(").Append(count);
                c.Append("repeat(").Append(count);
                foreach (List<ComponentValue> r in inner)
                {
                    if (!SplitGapRule(r, out string rw, out string rs, out string rc))
                    {
                        return false;
                    }

                    w.Append(", ").Append(rw);
                    s.Append(", ").Append(rs);
                    c.Append(", ").Append(rc);
                }

                w.Append(')');
                s.Append(')');
                c.Append(')');
            }
            else
            {
                if (!SplitGapRule(item, out string iw, out string iss, out string ic))
                {
                    return false;
                }

                w.Append(iw);
                s.Append(iss);
                c.Append(ic);
            }
        }

        widths = w.ToString();
        styles = s.ToString();
        colors = c.ToString();
        return true;
    }

    // <gap-rule> = <line-width> || <line-style> || <color>, with the omitted ones at their initial values.
    private static bool SplitGapRule(List<ComponentValue> parts, out string width, out string style, out string color)
    {
        string? w = null, s = null, c = null;
        foreach (ComponentValue part in parts)
        {
            string text = part.Raw.ToString();
            bool isIdent = part.Kind == ComponentValueKind.Token && part.Token.Kind == CssTokenKind.Ident;
            if (isIdent && Array.Exists(RuleStyles, x => x.Equals(text, StringComparison.OrdinalIgnoreCase)))
            {
                if (s is not null)
                {
                    width = style = color = string.Empty;
                    return false;
                }

                s = text;
            }
            else if ((isIdent && (text.Equals("thin", StringComparison.OrdinalIgnoreCase) || text.Equals("medium", StringComparison.OrdinalIgnoreCase) || text.Equals("thick", StringComparison.OrdinalIgnoreCase)))
                || (part.Kind == ComponentValueKind.Token && part.Token.Kind is CssTokenKind.Dimension or CssTokenKind.Number)
                || (part.Kind == ComponentValueKind.Function && (part.IsFunctionNamed("calc") || part.IsFunctionNamed("min") || part.IsFunctionNamed("max") || part.IsFunctionNamed("clamp"))))
            {
                if (w is not null)
                {
                    width = style = color = string.Empty;
                    return false;
                }

                w = text;
            }
            else
            {
                if (c is not null)
                {
                    width = style = color = string.Empty;
                    return false;
                }

                c = text;
            }
        }

        width = w ?? "medium";
        style = s ?? "none";
        color = c ?? "currentcolor";
        return w is not null || s is not null || c is not null;
    }
}
