using System.Globalization;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Execcommand draft, "Inline formatting commands". Commands are named in lower case here.
internal sealed partial class EditingCommands
{
    private const string Simple = "a b em font i s span strike strong sub sup u";

    // The values an HTML font size of 1 to 7 stands for (HTML rendering, "font size").
    private static readonly string[] SizeKeywords = ["x-small", "small", "medium", "large", "x-large", "xx-large", "xxx-large"];
    private static readonly string[] SizePixels = ["10px", "13px", "16px", "18px", "24px", "32px", "48px"];

    private static string? Property(string command) => command switch
    {
        "bold" => "font-weight",
        "italic" => "font-style",
        "fontname" => "font-family",
        "fontsize" => "font-size",
        "forecolor" => "color",
        "backcolor" or "hilitecolor" => "background-color",
        _ => null,
    };

    private static bool IsActivated(string command, string? value) => command switch
    {
        "bold" => value is "bold" or "600" or "700" or "800" or "900",
        "italic" => value is not null && (value == "italic" || value.StartsWith("oblique", StringComparison.Ordinal)),
        "underline" => value == "underline",
        "strikethrough" => value == "line-through",
        "subscript" => value == "subscript",
        "superscript" => value == "superscript",
        _ => false,
    };

    private static bool HasActivatedValues(string command) => command is "bold" or "italic" or "underline" or "strikethrough" or "subscript" or "superscript";

    private static bool TryColor(string? text, out (double R, double G, double B, double A) color)
    {
        color = default;
        if (string.IsNullOrEmpty(text) || text.Length > 100 || !CssColor.TryParse(text, out CssColor c) || c.IsCurrentColor)
        {
            return false;
        }

        (double r, double g, double b, double a) = c.ToSrgb();
        color = (Math.Round(r * 255), Math.Round(g * 255), Math.Round(b * 255), Math.Round(a, 2));
        return true;
    }

    // One spelling for each value, so that "bold" and "700" or "red" and "rgb(255, 0, 0)" compare equal.
    private static string? Canonical(string command, string? value)
    {
        if (value is null)
        {
            return null;
        }

        switch (command)
        {
            case "bold":
                return value.Equals("bold", StringComparison.OrdinalIgnoreCase) ? "700" : value.Equals("normal", StringComparison.OrdinalIgnoreCase) ? "400" : value;
            case "forecolor" or "backcolor" or "hilitecolor":
                return TryColor(value, out var c) ? string.Create(CultureInfo.InvariantCulture, $"{c.R},{c.G},{c.B},{c.A}") : "none";
            default:
                return value;
        }
    }

    private static bool Equivalent(string command, string? a, string? b) =>
        a is null || b is null ? a is null && b is null : string.Equals(Canonical(command, a), Canonical(command, b), StringComparison.Ordinal);

    private static bool Loosely(string command, string? a, string? b)
    {
        if (Equivalent(command, a, b))
        {
            return true;
        }

        if (command != "fontsize" || a is null || b is null)
        {
            return false;
        }

        int i = Array.IndexOf(SizeKeywords, a), j = Array.IndexOf(SizeKeywords, b);
        return (i >= 0 && SizePixels[i] == b) || (j >= 0 && SizePixels[j] == a);
    }

    // What an element says for a property itself, by its attributes and name.
    private static string? Own(MutableNode element, string property)
    {
        if (Declared(element, property) is { } declared)
        {
            return property == "font-size" && Array.IndexOf(SizeKeywords, declared) is int i and >= 0 ? SizePixels[i] : declared;
        }

        if (!IsHtml(element))
        {
            return null;
        }

        switch (element.LocalName)
        {
            case "b" or "strong" when property == "font-weight":
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "th" when property == "font-weight":
                return "700";
            case "i" or "em" or "cite" or "var" or "address" or "dfn" when property == "font-style":
                return "italic";
            case "u" or "ins" when property == "text-decoration":
                return "underline";
            case "s" or "strike" or "del" when property == "text-decoration":
                return "line-through";
            case "a" when element.GetAttribute("href") is not null && property == "text-decoration":
                return "underline";
            case "a" when element.GetAttribute("href") is not null && property == "color":
                return "rgb(0, 0, 238)";
            case "font":
                return property switch
                {
                    "color" => element.GetAttribute("color"),
                    "font-family" => element.GetAttribute("face"),
                    "font-size" => FontSizeAttribute(element) is int n and > 0 ? SizePixels[n - 1] : null,
                    _ => null,
                };
            default:
                return null;
        }
    }

    private static int FontSizeAttribute(MutableNode font) => ParseLegacySize(font.GetAttribute("size")?.Trim());

    // HTML, "rules for parsing a legacy font size"; 0 for no size.
    private static int ParseLegacySize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return 0;
        }

        int at = value[0] is '+' or '-' ? 1 : 0;
        int n = 0, digits = 0;
        for (; at < value.Length && char.IsAsciiDigit(value[at]); at++, digits++)
        {
            n = Math.Min(n * 10 + (value[at] - '0'), 1000);
        }

        if (digits == 0)
        {
            return 0;
        }

        n = value[0] == '+' ? 3 + n : value[0] == '-' ? 3 - n : n;
        return Math.Clamp(n, 1, 7);
    }

    // The resolved value of a property: what the element says, else what the last style pass found to differ from its parent, else the parent's.
    private string? Effective(string property, MutableNode node)
    {
        MutableNode n = IsElement(node) ? node : node.Parent;
        for (; IsElement(n); n = n.Parent)
        {
            if (Own(n, property) is { } own && !own.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            {
                return own;
            }

            if (_styled(n, property) is { } styled && styled.Own is not null && (styled.Parent is null || styled.Own != styled.Parent))
            {
                return styled.Own;
            }
        }

        return null;
    }

    // Draft, "effective command value".
    private string? EffectiveValue(string command, MutableNode node)
    {
        if (!IsElement(node))
        {
            node = node.Parent;
        }

        if (!IsElement(node))
        {
            return null;
        }

        switch (command)
        {
            case "createlink" or "unlink":
                for (; IsElement(node); node = node.Parent)
                {
                    if (Is(node, "a") && node.GetAttribute("href") is { } href)
                    {
                        return href;
                    }
                }

                return null;
            case "backcolor" or "hilitecolor":
                for (; IsElement(node); node = node.Parent)
                {
                    string? color = Own(node, "background-color") ?? _styled(node, "background-color")?.Own;
                    if (TryColor(color, out var c) && c.A != 0)
                    {
                        return color;
                    }
                }

                return "rgba(0, 0, 0, 0)";
            case "subscript" or "superscript":
                bool sub = false, sup = false;
                for (; IsInline(node); node = node.Parent)
                {
                    sub |= Is(node, "sub");
                    sup |= Is(node, "sup");
                }

                return sub && sup ? "mixed" : sub ? "subscript" : sup ? "superscript" : null;
            case "strikethrough" or "underline":
                string line = command == "underline" ? "underline" : "line-through";
                for (; IsElement(node); node = node.Parent)
                {
                    string? decoration = Own(node, "text-decoration") ?? _styled(node, "text-decoration-line")?.Own;
                    if (decoration is not null && decoration.Contains(line, StringComparison.OrdinalIgnoreCase))
                    {
                        return line;
                    }
                }

                return null;
            default:
                return Property(command) is { } property
                    ? Effective(property, node) ?? (command == "bold" ? "400" : command == "italic" ? "normal" : command == "fontsize" ? "16px" : null)
                    : null;
        }
    }

    // Draft, "specified command value".
    private string? SpecifiedValue(string command, MutableNode element)
    {
        if (!IsElement(element))
        {
            return null;
        }

        if (command is "backcolor" or "hilitecolor" && Display(element) != "inline")
        {
            return null;
        }

        switch (command)
        {
            case "createlink" or "unlink":
                return Is(element, "a") ? element.GetAttribute("href") : null;
            case "subscript" or "superscript":
                return Is(element, "sup") ? "superscript" : Is(element, "sub") ? "subscript" : null;
            case "strikethrough":
                return Declared(element, "text-decoration") is { } s ? s.Contains("line-through", StringComparison.OrdinalIgnoreCase) ? "line-through" : null
                    : IsAny(element, "s strike") ? "line-through" : null;
            case "underline":
                return Declared(element, "text-decoration") is { } u ? u.Contains("underline", StringComparison.OrdinalIgnoreCase) ? "underline" : null
                    : Is(element, "u") ? "underline" : null;
        }

        if (Property(command) is not { } property)
        {
            return null;
        }

        if (Declared(element, property) is { } declared)
        {
            return declared;
        }

        if (Is(element, "font"))
        {
            if (command == "forecolor" && element.GetAttribute("color") is { } color)
            {
                return color;
            }

            if (command == "fontname" && element.GetAttribute("face") is { } face)
            {
                return face;
            }

            if (command == "fontsize" && FontSizeAttribute(element) is int n and > 0)
            {
                return SizeKeywords[n - 1];
            }
        }

        return command == "bold" && IsAny(element, "b strong") ? "bold" : command == "italic" && IsAny(element, "i em") ? "italic" : null;
    }

    private static bool IsModifiable(MutableNode e) =>
        (IsAny(e, "b em i s span strike strong sub sup u") && OnlyAttributes(e, "style"))
        || (Is(e, "font") && OnlyAttributes(e, "style color face size"))
        || (Is(e, "a") && OnlyAttributes(e, "style href"));

    private static bool IsSimpleModifiable(MutableNode e)
    {
        if (!IsAny(e, Simple))
        {
            return false;
        }

        if (e.AttributeCount == 0)
        {
            return true;
        }

        if (e.AttributeCount != 1)
        {
            return false;
        }

        string name = e.AttributeNodeAt(0).Name;
        if ((name == "href" && Is(e, "a")) || (name is "color" or "face" or "size" && Is(e, "font")))
        {
            return true;
        }

        if (name != "style")
        {
            return false;
        }

        List<(string Name, string Value)> d = Declarations(e);
        if (d.Count == 0)
        {
            return true;
        }

        if (d.Count != 1)
        {
            return false;
        }

        (string property, string value) = d[0];
        return (IsAny(e, "b strong") && property == "font-weight") || (IsAny(e, "i em") && property == "font-style")
            || (IsAny(e, "a font span") && property != "text-decoration")
            || (IsAny(e, "a font s span strike u") && property == "text-decoration" && value is "line-through" or "underline" or "overline" or "none");
    }

    // Draft, "clear the value": returns the nodes left in the element's place when it goes.
    private void ClearValue(string command, MutableNode element)
    {
        if (!IsEditable(element) || SpecifiedValue(command, element) is null)
        {
            return;
        }

        if (IsSimpleModifiable(element))
        {
            while (!element.FirstChild.IsNull)
            {
                MovePreserving(element.FirstChild, element.Parent, element);
            }

            Remove(element);
            return;
        }

        if (command is "strikethrough" or "underline" && Declared(element, "text-decoration") is { } decoration)
        {
            string drop = command == "underline" ? "underline" : "line-through";
            string rest = string.Join(' ', Array.FindAll(decoration.Split(' ', StringSplitOptions.RemoveEmptyEntries), v => !v.Equals(drop, StringComparison.OrdinalIgnoreCase)));
            Unset(element, "text-decoration");
            if (rest.Length > 0)
            {
                SetProperty(element, "text-decoration", rest);
            }
        }

        if (Property(command) is { } property)
        {
            Unset(element, property);
        }

        if (Is(element, "font"))
        {
            string? attribute = command switch { "forecolor" => "color", "fontname" => "face", "fontsize" => "size", _ => null };
            if (attribute is not null)
            {
                element.RemoveAttribute(attribute);
            }
        }

        if (Is(element, "a") && command is "createlink" or "unlink")
        {
            element.RemoveAttribute("href");
        }

        if (SpecifiedValue(command, element) is not null)
        {
            SetTagName(element, "span");
        }
    }

    // Draft, "push down values".
    private void PushDown(string command, MutableNode node, string? value)
    {
        if (!IsElement(node.Parent) || Loosely(command, EffectiveValue(command, node), value))
        {
            return;
        }

        var ancestors = new List<MutableNode>();
        for (MutableNode a = node.Parent; IsEditable(a) && IsElement(a) && !Loosely(command, EffectiveValue(command, a), value); a = a.Parent)
        {
            ancestors.Add(a);
        }

        if (ancestors.Count == 0)
        {
            return;
        }

        string? propagated = SpecifiedValue(command, ancestors[^1]);
        if ((propagated is null && value is not null) || (value is not null && command != "fontname" && !Loosely(command, EffectiveValue(command, ancestors[^1].Parent), value)))
        {
            return;
        }

        while (ancestors.Count > 0)
        {
            MutableNode current = ancestors[^1];
            ancestors.RemoveAt(ancestors.Count - 1);
            string? specified = SpecifiedValue(command, current);
            propagated = specified ?? propagated;
            List<MutableNode> children = Children(current);
            if (specified is not null)
            {
                ClearValue(command, current);
            }

            foreach (MutableNode child in children)
            {
                if (child.Equals(node) || (ancestors.Count > 0 && child.Equals(ancestors[^1]))
                    || (IsElement(child) && SpecifiedValue(command, child) is { } own && !Equivalent(command, own, propagated)))
                {
                    continue;
                }

                ForceValue(command, child, propagated);
            }
        }
    }

    // Draft, "reorder modifiable descendants".
    private void Reorder(string command, MutableNode node, string value)
    {
        if (node.IsNull)
        {
            return;
        }

        MutableNode candidate = node;
        while (IsModifiable(candidate) && !candidate.FirstChild.IsNull && candidate.FirstChild.Equals(candidate.LastChild) && IsModifiable(candidate.FirstChild)
            && (!IsSimpleModifiable(candidate) || !Equivalent(command, SpecifiedValue(command, candidate), value)))
        {
            candidate = candidate.FirstChild;
        }

        if (candidate.Equals(node) || !IsSimpleModifiable(candidate) || !Equivalent(command, SpecifiedValue(command, candidate), value)
            || !Loosely(command, EffectiveValue(command, candidate), value))
        {
            return;
        }

        while (!candidate.FirstChild.IsNull)
        {
            MovePreserving(candidate.FirstChild, candidate.Parent, candidate);
        }

        InsertAfter(candidate, node);
        MovePreserving(node, candidate, default);
    }

    // Draft, "force the value".
    private void ForceValue(string command, MutableNode node, string? value)
    {
        _ct.ThrowIfCancellationRequested();
        if (node.Parent.IsNull || value is null || node.Kind == NodeKind.Comment)
        {
            return;
        }

        if (Allowed(node, Create("span")) && !IsAny(node, ProhibitedInParagraph))
        {
            Reorder(command, node.PreviousSibling, value);
            Reorder(command, node.NextSibling, value);
            Wrap([node], s => IsSimpleModifiable(s) && Equivalent(command, SpecifiedValue(command, s), value) && Loosely(command, EffectiveValue(command, s), value));
        }

        if (node.Parent.IsNull || IsInvisible(node) || Loosely(command, EffectiveValue(command, node), value))
        {
            return;
        }

        if (IsAny(node, ProhibitedInParagraph) || !Allowed(node, Create("span")))
        {
            foreach (MutableNode child in Children(node))
            {
                if (!IsElement(child) || SpecifiedValue(command, child) is not { } own || Equivalent(command, own, value))
                {
                    ForceValue(command, child, value);
                }
            }

            return;
        }

        MutableNode parent = default;
        if (!_overrides.StyleWithCss)
        {
            if (command == "bold" && Canonical(command, value) == "700")
            {
                parent = Create("b");
            }
            else if (command == "italic" && value == "italic")
            {
                parent = Create("i");
            }
            else if (command == "strikethrough" && value == "line-through")
            {
                parent = Create("strike");
            }
            else if (command == "underline" && value == "underline")
            {
                parent = Create("u");
            }
            else if (command == "forecolor" && TryColor(value, out var c) && c.A == 1)
            {
                parent = Create("font");
                parent.SetAttribute("color", string.Create(CultureInfo.InvariantCulture, $"#{(int)c.R:x2}{(int)c.G:x2}{(int)c.B:x2}"));
            }
            else if (command == "fontname")
            {
                parent = Create("font");
                parent.SetAttribute("face", value);
            }
        }

        if (command is "createlink" or "unlink")
        {
            parent = Create("a");
            parent.SetAttribute("href", value);
            for (MutableNode a = node.Parent; !a.IsNull && IsEditable(a); a = a.Parent)
            {
                if (Is(a, "a"))
                {
                    a = SetTagName(a, "span");
                }
            }
        }

        if (command == "fontsize" && Array.IndexOf(SizeKeywords, value) is int size and >= 0 && (!_overrides.StyleWithCss || value == "xxx-large"))
        {
            parent = Create("font");
            parent.SetAttribute("size", (size + 1).ToString(CultureInfo.InvariantCulture));
        }

        if (command is "subscript" or "superscript")
        {
            parent = Create(value == "subscript" ? "sub" : "sup");
        }

        if (parent.IsNull)
        {
            parent = Create("span");
        }

        InsertBefore(parent, node);
        if (parent.Parent.IsNull)
        {
            return;
        }

        if (Property(command) is { } property && value != "xxx-large" && !Loosely(command, EffectiveValue(command, parent), value))
        {
            SetProperty(parent, property, command is "forecolor" or "backcolor" or "hilitecolor" ? CssColorText(value) : value);
        }

        if (command == "strikethrough" && value == "line-through" && EffectiveValue(command, parent) != value)
        {
            SetProperty(parent, "text-decoration", value);
        }

        if (command == "underline" && value == "underline" && EffectiveValue(command, parent) != value)
        {
            SetProperty(parent, "text-decoration", value);
        }

        MovePreserving(node, parent, default);
        if (IsElement(node) && !Loosely(command, EffectiveValue(command, node), value))
        {
            MovePreserving(node, parent.Parent, parent);
            Remove(parent);
            foreach (MutableNode child in Children(node))
            {
                if (!IsElement(child) || SpecifiedValue(command, child) is not { } own || Equivalent(command, own, value))
                {
                    ForceValue(command, child, value);
                }
            }
        }
    }

    // CSSOM §6.7.2: an opaque colour reads as rgb(), else rgba().
    private static string CssColorText(string value)
    {
        if (!TryColor(value, out var c))
        {
            return value;
        }

        return c.A == 1
            ? string.Create(CultureInfo.InvariantCulture, $"rgb({c.R}, {c.G}, {c.B})")
            : string.Create(CultureInfo.InvariantCulture, $"rgba({c.R}, {c.G}, {c.B}, {c.A})");
    }

    private void SplitEnds()
    {
        DomPoint s = Start;
        if (IsText(s.Node) && IsEditable(s.Node) && s.Offset != 0 && s.Offset != s.Node.Data.Length)
        {
            DomPoint e = End;
            MutableNode rest = s.Node.SplitText(s.Offset);
            Select(new DomPoint(rest, 0), e.Node.Equals(s.Node) ? new DomPoint(rest, e.Offset - s.Offset) : End);
        }

        DomPoint end = End;
        if (IsText(end.Node) && IsEditable(end.Node) && end.Offset != 0 && end.Offset != end.Node.Data.Length)
        {
            DomPoint start = Start;
            end.Node.SplitText(end.Offset);
            Select(start, end);
        }
    }

    // Draft, "set the selection's value".
    private void SetSelectionValue(string command, string? value)
    {
        if (Formattable().Count == 0)
        {
            if (HasActivatedValues(command))
            {
                _overrides.States[command] = IsActivated(command, value);
            }

            if (command == "subscript")
            {
                _overrides.States.Remove("superscript");
            }
            else if (command == "superscript")
            {
                _overrides.States.Remove("subscript");
            }

            if (value is null)
            {
                _overrides.Values.Remove(command);
            }
            else if (command is "createlink" or "fontname" or "fontsize" or "forecolor" or "backcolor" or "hilitecolor")
            {
                _overrides.Values[command] = value;
                if (command == "backcolor")
                {
                    _overrides.Values["hilitecolor"] = value;
                }
                else if (command == "hilitecolor")
                {
                    _overrides.Values["backcolor"] = value;
                }
            }

            return;
        }

        SplitEnds();
        foreach (MutableNode element in Nodes(n => IsElement(n) && IsEditable(n) && EffectivelyContained(n)))
        {
            ClearValue(command, element);
        }

        foreach (MutableNode node in Nodes(n => IsEditable(n) && EffectivelyContained(n)))
        {
            if (node.Parent.IsNull)
            {
                continue;
            }

            PushDown(command, node, value);
            if (!node.Parent.IsNull && Allowed(node, Create("span")) && !IsAny(node, ProhibitedInParagraph))
            {
                ForceValue(command, node, value);
            }
        }
    }

    private bool State(string command)
    {
        if (_overrides.States.TryGetValue(command, out bool state))
        {
            return state;
        }

        if (HasActivatedValues(command))
        {
            List<MutableNode> nodes = Formattable();
            return nodes.Count == 0 ? IsActivated(command, EffectiveValue(command, Start.Node)) : nodes.TrueForAll(n => IsActivated(command, EffectiveValue(command, n)));
        }

        return false;
    }

    private static string LegacySize(double px)
    {
        int size = px < 11.5 ? 1 : px < 14.5 ? 2 : px < 17 ? 3 : px < 21 ? 4 : px < 28 ? 5 : px < 40 ? 6 : 7;
        return size.ToString(CultureInfo.InvariantCulture);
    }

    private string InlineValue(string command)
    {
        List<MutableNode> nodes = Formattable();
        string? value = EffectiveValue(command, nodes.Count > 0 ? nodes[0] : Start.Node);
        if (command == "fontsize")
        {
            return value is not null && value.EndsWith("px", StringComparison.Ordinal) && double.TryParse(value.AsSpan(0, value.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out double px)
                ? LegacySize(px)
                : Array.IndexOf(SizeKeywords, value) is int i and >= 0 ? (i + 1).ToString(CultureInfo.InvariantCulture) : string.Empty;
        }

        return value is null ? string.Empty : command is "forecolor" or "backcolor" or "hilitecolor" ? CssColorText(value) : value;
    }

    private bool Indeterminate(string command)
    {
        if (command is not ("bold" or "italic" or "underline" or "strikethrough" or "subscript" or "superscript" or "fontname" or "fontsize" or "forecolor" or "backcolor" or "hilitecolor"))
        {
            return false;
        }

        List<MutableNode> nodes = Formattable();
        bool yes = false, no = false;
        string? first = null;
        for (int i = 0; i < nodes.Count; i++)
        {
            string? v = EffectiveValue(command, nodes[i]);
            if (command is "subscript" or "superscript" && v == "mixed")
            {
                return true;
            }

            if (HasActivatedValues(command))
            {
                bool on = IsActivated(command, v);
                yes |= on;
                no |= !on;
            }
            else if (i == 0)
            {
                first = v;
            }
            else if (!Equivalent(command, first, v))
            {
                return true;
            }
        }

        return yes && no;
    }

    // The value a command that takes a colour was given: a CSS colour, with or without its number sign.
    private static string? ColorArgument(string value) =>
        TryColor(value, out _) ? value : TryColor("#" + value, out _) ? "#" + value : null;

    private bool InlineAction(string command, string value)
    {
        switch (command)
        {
            case "bold":
                SetSelectionValue(command, State(command) ? "normal" : "bold");
                return true;
            case "italic":
                SetSelectionValue(command, State(command) ? "normal" : "italic");
                return true;
            case "underline":
                SetSelectionValue(command, State(command) ? null : "underline");
                return true;
            case "strikethrough":
                SetSelectionValue(command, State(command) ? null : "line-through");
                return true;
            case "subscript" or "superscript":
                bool state = State(command);
                SetSelectionValue(command, null);
                if (!state)
                {
                    SetSelectionValue(command, command);
                }

                return true;
            case "forecolor" or "backcolor" or "hilitecolor":
                if (ColorArgument(value) is not { } color)
                {
                    return false;
                }

                SetSelectionValue(command, color);
                return true;
            case "fontname":
                SetSelectionValue(command, value);
                return true;
            case "fontsize":
                int size = ParseLegacySize(value.Trim());
                if (size == 0)
                {
                    return false;
                }

                SetSelectionValue(command, SizeKeywords[size - 1]);
                return true;
            case "createlink":
                if (value.Length == 0)
                {
                    return false;
                }

                foreach (MutableNode a in Nodes(n => Is(n, "a") && n.GetAttribute("href") is not null && IsEditable(n)))
                {
                    if (Formattable().Exists(n => IsDescendant(n, a)))
                    {
                        a.SetAttribute("href", value);
                    }
                }

                SetSelectionValue(command, value);
                return true;
            case "unlink":
                foreach (MutableNode a in Nodes(n => Is(n, "a") && n.GetAttribute("href") is not null && (Contained(n) || IsInclusiveAncestor(n, Start.Node) || IsInclusiveAncestor(n, End.Node))))
                {
                    ClearValue(command, a);
                }

                return true;
            default:
                return RemoveFormat();
        }
    }

    private bool RemoveFormat()
    {
        const string Candidates = "abbr acronym b bdi bdo big blink cite code dfn em font i ins kbd mark nobr q s samp small span strike strong sub sup tt u var";
        foreach (MutableNode element in Nodes(n => IsAny(n, Candidates) && IsEditable(n) && EffectivelyContained(n)))
        {
            while (!element.FirstChild.IsNull)
            {
                MovePreserving(element.FirstChild, element.Parent, element);
            }

            Remove(element);
        }

        SplitEnds();
        foreach (MutableNode node in Nodes(n => IsEditable(n) && EffectivelyContained(n)))
        {
            while (!node.Parent.IsNull && IsAny(node.Parent, Candidates) && IsEditable(node.Parent))
            {
                MutableNode parent = node.Parent;
                SplitParent([node]);
                if (node.Parent.Equals(parent))
                {
                    break;
                }
            }
        }

        foreach (string command in (ReadOnlySpan<string>)["subscript", "bold", "fontname", "fontsize", "forecolor", "hilitecolor", "italic", "strikethrough", "underline"])
        {
            SetSelectionValue(command, null);
        }

        return true;
    }

    // Draft, "record the values" and "restore the values".
    private static readonly string[] Recorded = ["subscript", "bold", "fontname", "fontsize", "forecolor", "hilitecolor", "italic", "strikethrough", "underline"];

    private List<(MutableNode Node, string Command, string? Value)> RecordValues(List<MutableNode> nodes)
    {
        var values = new List<(MutableNode, string, string?)>();
        foreach (MutableNode node in nodes)
        {
            foreach (string command in Recorded)
            {
                MutableNode a = IsElement(node) ? node : node.Parent;
                while (IsElement(a) && SpecifiedValue(command, a) is null)
                {
                    a = a.Parent;
                }

                values.Add((node, command, IsElement(a) ? SpecifiedValue(command, a) : null));
            }
        }

        return values;
    }

    private void RestoreValues(List<(MutableNode Node, string Command, string? Value)> values)
    {
        foreach ((MutableNode node, string command, string? value) in values)
        {
            _ct.ThrowIfCancellationRequested();
            if (node.Parent.IsNull)
            {
                continue;
            }

            MutableNode a = IsElement(node) ? node : node.Parent;
            while (IsElement(a) && SpecifiedValue(command, a) is null)
            {
                a = a.Parent;
            }

            if (value is null && IsElement(a))
            {
                PushDown(command, node, null);
            }
            else if ((IsElement(a) && !Equivalent(command, SpecifiedValue(command, a), value)) || (!IsElement(a) && value is not null))
            {
                ForceValue(command, node, value);
            }
        }
    }
}
