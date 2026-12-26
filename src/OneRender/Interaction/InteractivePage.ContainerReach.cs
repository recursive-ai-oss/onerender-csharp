using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Whether a rule under @container can have a say in one property of one element (CSS Conditional 5 section 5). Only the rules under a
// query answer from laid-out sizes, so where none of them can declare the property for the element, or for an ancestor it may take it
// from, the value needs no layout. Every doubt answers yes: a needless layout costs time, a missing one gives a wrong value.
public sealed partial class InteractivePage
{
    // The properties whose computed value is a keyword (or a list of them) that only declarations decide: no unit, no percentage.
    [Flags]
    private enum QueryReach : ushort
    {
        None = 0,
        Display = 1,
        Float = 2,
        Position = 4,
        Visibility = 8,
        Direction = 16,
        PointerEvents = 32,
        Cursor = 64,

        // An animation or a transition. Its keyframes can declare any property, and a transition holds the old value of the property it is for.
        Motion = 128,
        All = 255,
    }

    // A compound selector as far as it is read here: what an element must have to be its subject. All null: any element.
    private readonly record struct Subject(string? Type, string? Id, string[]? Classes);

    // One block of declarations under a query: what it declares and whom it can apply to (null: anyone).
    private sealed record Queried(QueryReach Declares, bool Custom, Subject[]? Subjects);

    // What one sheet says about these properties.
    private sealed class SheetReach
    {
        public required Queried[] Queried;

        // The properties some declaration of the sheet gives through a function, which may read a custom property.
        public required QueryReach Indirect;
    }

    private static readonly ConditionalWeakTable<object, SheetReach> s_sheetReach = [];

    // The property and those its computed value is adjusted by (CSS Display 3 section 2.7: floats and positioned boxes are blockified,
    // CSS2 section 9.7: a positioned box does not float). None for a property this cannot answer for.
    private static QueryReach AdjustedBy(string property) =>
        property.Equals("display", StringComparison.OrdinalIgnoreCase) ? QueryReach.Display | QueryReach.Float | QueryReach.Position
        : property.Equals("float", StringComparison.OrdinalIgnoreCase) ? QueryReach.Float | QueryReach.Position
        : property.Equals("position", StringComparison.OrdinalIgnoreCase) ? QueryReach.Position
        : property.Equals("visibility", StringComparison.OrdinalIgnoreCase) ? QueryReach.Visibility
        : property.Equals("direction", StringComparison.OrdinalIgnoreCase) ? QueryReach.Direction
        : property.Equals("pointer-events", StringComparison.OrdinalIgnoreCase) ? QueryReach.PointerEvents
        : property.Equals("cursor", StringComparison.OrdinalIgnoreCase) ? QueryReach.Cursor
        : QueryReach.None;

    // Ancestors are asked for every property: visibility, direction, pointer-events and cursor inherit, the display of a parent
    // blockifies its child, and any property can say `inherit`.
    private static bool QueriesMayReach(StyleStep step, MutableNode element, string property)
    {
        QueryReach wanted = AdjustedBy(property);
        if (wanted == QueryReach.None)
        {
            return true;
        }

        Node first = step.To.ToNode(element);

        // The rules of a shadow tree are not among the document's sheets. They reach its own elements, its host (:host) and what the host's
        // children are slotted as (::slotted), all of which have the host on the way up.
        for (Node n = first; !n.IsNull; n = n.FlatParent)
        {
            if (n.IsElement && !n.ShadowRoot.IsNull)
            {
                return true;
            }
        }
        IReadOnlyList<StyleSheetInfo> sheets = step.Styles.Sheets;
        bool custom = false, indirect = false;
        for (int i = 0; i < sheets.Count; i++)
        {
            StyleSheetInfo info = sheets[i];
            if (info.Origin == StyleOrigin.UserAgent)
            {
                continue;
            }

            SheetReach reach = ReachOf(info);
            indirect |= (reach.Indirect & wanted) != 0;
            foreach (Queried block in reach.Queried)
            {
                bool declares = (block.Declares & (wanted | QueryReach.Motion)) != 0;
                if (!declares && (!block.Custom || custom))
                {
                    continue;
                }

                for (Node n = first; !n.IsNull; n = n.FlatParent)
                {
                    if (n.IsElement && MayBeSubject(block.Subjects, n))
                    {
                        if (declares)
                        {
                            return true;
                        }

                        custom = true;
                        break;
                    }
                }
            }
        }

        if (!custom)
        {
            return false;
        }

        // A query sets a custom property on the way down: it matters where the asked property may be given through one.
        for (Node n = first; !indirect && !n.IsNull; n = n.FlatParent)
        {
            indirect = n.IsElement && n.GetAttribute("style") is { } style && (style.Contains('(', StringComparison.Ordinal) || style.Contains('\\', StringComparison.Ordinal));
        }

        return indirect;
    }

    private static bool MayBeSubject(Subject[]? subjects, Node element)
    {
        if (subjects is null)
        {
            return true;
        }

        foreach (Subject subject in subjects)
        {
            // Names are compared without case, as in quirks mode: that only ever finds more matches.
            if (subject.Type is { } type && !element.LocalName.Equals(type, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (subject.Id is { } id && !string.Equals(element.GetAttribute("id"), id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (subject.Classes is { } classes && !HasClasses(element.GetAttribute("class"), classes))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static bool HasClasses(string? attribute, string[] wanted)
    {
        foreach (string name in wanted)
        {
            ReadOnlySpan<char> rest = attribute;
            bool found = false;
            while (!found && !rest.IsEmpty)
            {
                int end = rest.IndexOfAny(" \t\n\f\r");
                found = (end < 0 ? rest : rest[..end]).Equals(name, StringComparison.OrdinalIgnoreCase);
                rest = end < 0 ? default : rest[(end + 1)..];
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    private static SheetReach ReachOf(StyleSheetInfo info)
    {
        if (s_sheetReach.TryGetValue(info.Sheet, out SheetReach? known))
        {
            return known;
        }

        var queried = new List<Queried>();
        QueryReach indirect = QueryReach.None;
        var stack = new Stack<(CssNode Rule, bool Queried, Subject[]? Subjects)>();
        foreach (CssNode rule in info.Sheet.Rules)
        {
            stack.Push((rule, false, null));
        }

        while (stack.Count > 0)
        {
            (CssNode rule, bool under, Subject[]? subjects) = stack.Pop();
            if (rule.Kind == CssNodeKind.AtRule)
            {
                if (rule.AtRuleKind == AtRuleKind.Keyframes)
                {
                    continue;
                }

                under |= rule.AtRuleKind == AtRuleKind.Container;

                // A conditional group rule leaves the subject of the style rule around it; any other may move it.
                if (rule.AtRuleKind is not (AtRuleKind.Container or AtRuleKind.Media or AtRuleKind.Supports or AtRuleKind.Layer))
                {
                    subjects = null;
                }
            }
            else
            {
                subjects = SubjectsOf(rule.PreludeText);
            }

            if (!rule.HasBlock)
            {
                continue;
            }

            QueryReach declares = QueryReach.None;
            bool custom = false;
            foreach (CssNode declaration in rule.Declarations)
            {
                if (declaration.IsCustomProperty)
                {
                    custom = true;
                    continue;
                }

                QueryReach property = declaration.NameEqualsIgnoreCase("all") ? QueryReach.All : Declared(declaration);
                if (property == QueryReach.None)
                {
                    continue;
                }

                declares |= property;
                string value = declaration.ValueText.ToString();
                if (property == QueryReach.Motion)
                {
                    // What an animation or transition is made of may be given through a custom property, and it then stands for any property.
                    // A timing function is a function too, so only a reference to a custom name counts.
                    if (value.Contains("--", StringComparison.Ordinal) || value.Contains('\\') || value.Contains("if(", StringComparison.OrdinalIgnoreCase))
                    {
                        indirect |= QueryReach.All;
                    }
                }
                else if (value.Contains('(', StringComparison.Ordinal) || value.Contains('\\', StringComparison.Ordinal))
                {
                    indirect |= property;
                }
            }

            if (under && (declares != QueryReach.None || custom))
            {
                queried.Add(new Queried(declares, custom, subjects));
            }

            foreach (CssNode child in rule.Rules)
            {
                stack.Push((child, under, subjects));
            }
        }

        var read = new SheetReach { Queried = [.. queried], Indirect = indirect };
        s_sheetReach.AddOrUpdate(info.Sheet, read);
        return read;
    }

    private static QueryReach Declared(CssNode d) =>
        d.NameEqualsIgnoreCase("display") ? QueryReach.Display
        : d.NameEqualsIgnoreCase("float") ? QueryReach.Float
        : d.NameEqualsIgnoreCase("position") ? QueryReach.Position
        : d.NameEqualsIgnoreCase("visibility") ? QueryReach.Visibility
        : d.NameEqualsIgnoreCase("direction") ? QueryReach.Direction
        : d.NameEqualsIgnoreCase("pointer-events") ? QueryReach.PointerEvents
        : d.NameEqualsIgnoreCase("cursor") ? QueryReach.Cursor
        : IsMotion(d.Name) ? QueryReach.Motion
        : QueryReach.None;

    private static bool IsMotion(ReadOnlySpan<char> name)
    {
        if (name.StartsWith("-webkit-", StringComparison.OrdinalIgnoreCase))
        {
            name = name[8..];
        }

        return name.StartsWith("animation", StringComparison.OrdinalIgnoreCase) || name.StartsWith("transition", StringComparison.OrdinalIgnoreCase);
    }

    // What the subject of each selector of a list must have. Null (anyone) for a list this does not read for certain.
    private static Subject[]? SubjectsOf(ReadOnlySpan<char> list)
    {
        // Escapes, comments and strings can hide any of the characters split at below.
        if (list.ContainsAny("\\\"'") || list.Contains("/*", StringComparison.Ordinal))
        {
            return null;
        }

        var subjects = new List<Subject>();
        int depth = 0, compound = 0;
        list = list.Trim();
        for (int i = 0; i <= list.Length; i++)
        {
            char c = i < list.Length ? list[i] : ',';
            if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth--;
            }
            else if (depth == 0 && c == ',')
            {
                if (SubjectOf(list[compound..i].Trim()) is not { } subject)
                {
                    return null;
                }

                subjects.Add(subject);
                compound = i + 1;
            }
            else if (depth == 0 && (c is '>' or '+' or '~' || char.IsWhiteSpace(c)))
            {
                // A combinator, or space before a comma, which leaves the compound before it.
                int next = i + 1;
                while (next < list.Length && char.IsWhiteSpace(list[next]))
                {
                    next++;
                }

                if (next < list.Length && list[next] != ',')
                {
                    compound = i + 1;
                }
            }
        }

        return [.. subjects];
    }

    // Null when the compound asks nothing that can be read here: no type, id or class outside its functions, or a pseudo-element whose
    // subject is in another tree (CSS Scoping 2.1, CSS Shadow Parts 3).
    private static Subject? SubjectOf(ReadOnlySpan<char> compound)
    {
        if (compound.Contains("::slotted", StringComparison.OrdinalIgnoreCase) || compound.Contains("::part", StringComparison.OrdinalIgnoreCase)
            || compound.Contains('|'))
        {
            return null;
        }

        string? type = null, id = null;
        List<string>? classes = null;
        int depth = 0;
        for (int i = 0; i < compound.Length; i++)
        {
            char c = compound[i];
            if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth--;
            }
            else if (depth == 0 && (c is '.' or '#' || (i == 0 && IsNameChar(c))))
            {
                int start = c is '.' or '#' ? i + 1 : i, end = start;
                while (end < compound.Length && IsNameChar(compound[end]))
                {
                    end++;
                }

                string name = compound[start..end].ToString();
                if (c == '.')
                {
                    (classes ??= []).Add(name);
                }
                else if (c == '#')
                {
                    id = name;
                }
                else
                {
                    type = name;
                }

                i = end - 1;
            }
        }

        return type is null && id is null && classes is null ? null : new Subject(type, id, classes?.ToArray());
    }

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c >= 0x80;
}
