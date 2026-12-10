using RecursiveAI.OneHtml;
using OneRender.Tree;

namespace OneRender.Forms;

/// <summary>One suggestion of a <c>datalist</c>.</summary>
internal readonly struct DataListItem
{
    public DataListItem(Node option, string value, string label)
    {
        Option = option;
        Value = value;
        Label = label;
    }

    /// <summary>The <c>option</c> element.</summary>
    public Node Option { get; }

    /// <summary>What picking the suggestion puts into the input.</summary>
    public string Value { get; }

    /// <summary>The label that is shown beside the value, or the empty string.</summary>
    public string Label { get; }
}

/// <summary>The suggestions a text input offers through its <c>list</c> attribute (HTML §4.10.8, §4.10.10).</summary>
internal static class DataLists
{
    /// <summary>Whether an input of this type shows suggestions: text, search, url, tel, email and number (a number steps with the arrow keys instead).</summary>
    public static bool SupportsList(Node input)
    {
        input = DocumentSnapshots.Current(input);
        if (!input.IsElement || input.Namespace != ElementNamespace.Html || !input.LocalName.Equals("input", StringComparison.Ordinal) || input.GetAttribute("list") is not { Length: > 0 })
        {
            return false;
        }

        string? t = input.GetAttribute("type");
        return t is null || t.Length == 0 || t.Equals("text", StringComparison.OrdinalIgnoreCase) || t.Equals("search", StringComparison.OrdinalIgnoreCase)
            || t.Equals("url", StringComparison.OrdinalIgnoreCase) || t.Equals("tel", StringComparison.OrdinalIgnoreCase)
            || t.Equals("email", StringComparison.OrdinalIgnoreCase) || t.Equals("number", StringComparison.OrdinalIgnoreCase)
            || !IsKnownOtherType(t);
    }

    private static bool IsKnownOtherType(string t) =>
        t.Equals("password", StringComparison.OrdinalIgnoreCase) || t.Equals("checkbox", StringComparison.OrdinalIgnoreCase) || t.Equals("radio", StringComparison.OrdinalIgnoreCase)
        || t.Equals("range", StringComparison.OrdinalIgnoreCase) || t.Equals("color", StringComparison.OrdinalIgnoreCase) || t.Equals("file", StringComparison.OrdinalIgnoreCase)
        || t.Equals("hidden", StringComparison.OrdinalIgnoreCase) || t.Equals("image", StringComparison.OrdinalIgnoreCase) || t.Equals("button", StringComparison.OrdinalIgnoreCase)
        || t.Equals("submit", StringComparison.OrdinalIgnoreCase) || t.Equals("reset", StringComparison.OrdinalIgnoreCase) || TemporalValues.TypeOf(t) != TemporalType.None;

    /// <summary>The <c>datalist</c> an input names, or the null node.</summary>
    public static Node ListOf(Node input)
    {
        input = DocumentSnapshots.Current(input);
        string? id = input.GetAttribute("list");
        if (string.IsNullOrEmpty(id))
        {
            return default;
        }

        Node root = input;
        while (!root.Parent.IsNull)
        {
            root = root.Parent;
        }

        foreach (Node n in root.Descendants)
        {
            if (n.IsElement && n.Namespace == ElementNamespace.Html && n.LocalName.Equals("datalist", StringComparison.Ordinal) && string.Equals(n.GetAttribute("id"), id, StringComparison.Ordinal))
            {
                return n;
            }
        }

        return default;
    }

    private static string Collapse(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        bool space = false;
        foreach (char c in s)
        {
            if (c is ' ' or '\t' or '\n' or '\r' or '\f')
            {
                space = sb.Length > 0;
                continue;
            }

            if (space)
            {
                sb.Append(' ');
                space = false;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>
    /// The suggestions that match <paramref name="text"/>: the enabled options of the list whose value or label contains it, ignoring case (an empty text
    /// matches all). An option's value is its <c>value</c> attribute or its text; its label is its <c>label</c> attribute, else (when it has a
    /// value attribute) its text.
    /// </summary>
    public static List<DataListItem> Items(Node input, string text)
    {
        var items = new List<DataListItem>();
        Node list = ListOf(input);
        if (list.IsNull)
        {
            return items;
        }

        foreach (Node o in list.Descendants)
        {
            if (!o.IsElement || o.Namespace != ElementNamespace.Html || !o.LocalName.Equals("option", StringComparison.Ordinal) || o.HasAttribute("disabled"))
            {
                continue;
            }

            string body = Collapse(o.TextContent ?? string.Empty);
            string? valueAttr = o.GetAttribute("value");
            string value = valueAttr ?? body;
            string label = o.GetAttribute("label") is { Length: > 0 } la ? la : valueAttr is not null ? body : string.Empty;
            if (value.Length == 0)
            {
                continue;
            }

            if (text.Length == 0 || value.Contains(text, StringComparison.OrdinalIgnoreCase) || label.Contains(text, StringComparison.OrdinalIgnoreCase))
            {
                items.Add(new DataListItem(o, value, label));
            }
        }

        return items;
    }
}
