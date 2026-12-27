using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Forms;

// The selectedness options start with (HTML §4.10.7, the selectedness setting algorithm). In a select without `multiple` the last option with
// the `selected` attribute wins; with none, a select that shows one row selects its first enabled option. The answer for the last select asked
// about is kept, so walking its options stays linear; nodes of a snapshot never change.
internal sealed class Selectedness
{
    private Node _select, _default;

    public bool IsSelectedByDefault(Node option)
    {
        option = DocumentSnapshots.Current(option);
        Node select = option.Parent;
        if (!select.IsNull && Is(select, "optgroup"))
        {
            select = select.Parent;
        }

        if (select.IsNull || !Is(select, "select") || select.HasAttribute("multiple"))
        {
            return option.HasAttribute("selected");
        }

        if (!select.Equals(_select))
        {
            _default = DefaultOf(select);
            _select = select;
        }

        return option.Equals(_default);
    }

    private static Node DefaultOf(Node select)
    {
        Node selected = default, enabled = default;
        foreach (Node child in select.Children)
        {
            if (Is(child, "option"))
            {
                Note(child, false, ref selected, ref enabled);
            }
            else if (Is(child, "optgroup"))
            {
                bool disabled = child.HasAttribute("disabled");
                foreach (Node option in child.Children)
                {
                    if (Is(option, "option"))
                    {
                        Note(option, disabled, ref selected, ref enabled);
                    }
                }
            }
        }

        if (!selected.IsNull)
        {
            return selected;
        }

        return int.TryParse(select.GetAttribute("size"), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int size) && size > 1
            ? default
            : enabled;
    }

    private static void Note(Node option, bool inDisabledGroup, ref Node selected, ref Node enabled)
    {
        if (option.HasAttribute("selected"))
        {
            selected = option;
        }

        if (enabled.IsNull && !inDisabledGroup && !option.HasAttribute("disabled"))
        {
            enabled = option;
        }
    }

    private static bool Is(Node n, string name) => n.IsElement && n.Namespace == ElementNamespace.Html && n.LocalName == name;
}
