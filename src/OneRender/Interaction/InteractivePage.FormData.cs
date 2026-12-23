using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Form submission's entry list and its formdata event (HTML §4.10.21.4 and §4.10.21.3 "submit"). The page sends nothing anywhere: the
// entries go to the host through FormSubmitted after the listeners have had their say.
public sealed partial class InteractivePage
{
    /// <summary>
    /// Raised when a form is submitted and no <c>submit</c> listener canceled it, after the <c>formdata</c> event: the form and the entries
    /// the submission carries. The page itself navigates and sends nothing. Runs on the thread that delivered the input.
    /// </summary>
    public event Action<Node, FormEntries>? FormSubmitted;

    // The step of "submit" that follows the submit event: construct the entry list, fire formdata at the form, hand the result to the host.
    internal void SubmitEntries(MutableNode formNode, MutableNode submitterNode)
    {
        Node form = _bridge.ToNode(formNode);
        if (form.IsNull)
        {
            return;
        }

        Node submitter = _bridge.ToNode(submitterNode);
        if (TrySubmitToDialog(form, submitter))
        {
            return;
        }

        var entries = new FormEntries();
        foreach (Node n in FormControls(form))
        {
            AppendEntries(entries, n, submitter);
        }

        var e = new FormDataEvent(entries);
        _events.Dispatch(e, TargetOf(form));
        FormSubmitted?.Invoke(form, entries);
    }

    // The elements associated with the form in tree order: its descendants without a form attribute naming another form, and any
    // element of the document whose form attribute names this one.
    private List<Node> FormControls(Node form)
    {
        string? id = form.GetAttribute("id");
        var list = new List<Node>();
        foreach (Node n in form.Document!.Root.Descendants)
        {
            if (!n.IsElement || _page.IsRemoved(n) || !IsListedControl(n))
            {
                continue;
            }

            string? owner = n.GetAttribute("form");
            bool inside = IsDescendantOf(n, form);
            if (owner is null ? inside : id is { Length: > 0 } && string.Equals(owner, id, StringComparison.Ordinal))
            {
                list.Add(n);
            }
        }

        return list;
    }

    private static bool IsListedControl(Node n) =>
        FocusRules.IsHtml(n, "input") || FocusRules.IsHtml(n, "select") || FocusRules.IsHtml(n, "textarea") || FocusRules.IsHtml(n, "button");

    private void AppendEntries(FormEntries entries, Node n, Node submitter)
    {
        string? name = n.GetAttribute("name");
        if (string.IsNullOrEmpty(name) || FocusRules.IsDisabled(n) || IsInDisabledFieldset(n) || HasAncestor(n, "datalist"))
        {
            return;
        }

        if (FocusRules.IsHtml(n, "button"))
        {
            // Only the button that submitted the form contributes, and a reset or plain button never does.
            if (n.Equals(submitter))
            {
                entries.Append(name, n.GetAttribute("value") ?? string.Empty);
            }

            return;
        }

        if (FocusRules.IsHtml(n, "select"))
        {
            bool multiple = FocusRules.HasAttribute(n, "multiple");
            Node first = default;
            bool any = false;
            foreach (Node o in n.Descendants)
            {
                if (!FocusRules.IsHtml(o, "option") || FocusRules.IsDisabled(o))
                {
                    continue;
                }

                if (first.IsNull)
                {
                    first = o;
                }

                if (IsOptionSelectedCore(o))
                {
                    any = true;
                    entries.Append(name, OptionValue(o));
                }
            }

            // HTML §4.10.7: a drop-down with nothing selected shows, and so sends, its first enabled option.
            if (!any && !multiple && !first.IsNull)
            {
                entries.Append(name, OptionValue(first));
            }

            return;
        }

        if (FocusRules.IsHtml(n, "textarea"))
        {
            entries.Append(name, NormalizeNewlines(GetValue(n)));
            return;
        }

        string type = TypeOf(n);
        switch (type)
        {
            case "submit" or "button" or "reset" or "image":
                if (type == "submit" && n.Equals(submitter))
                {
                    entries.Append(name, n.GetAttribute("value") ?? "Submit");
                }
                else if (type == "image" && n.Equals(submitter))
                {
                    entries.Append(name + ".x", "0");
                    entries.Append(name + ".y", "0");
                }

                break;
            case "checkbox" or "radio":
                if (IsChecked(n))
                {
                    entries.Append(name, n.GetAttribute("value") ?? "on");
                }

                break;
            case "file":
                HostFile[] files = FilesOf(n);
                if (files.Length == 0)
                {
                    // HTML "constructing the entry list": no selected file is one entry with an empty application/octet-stream file, whose name,
                    // the entry's value here, is empty.
                    entries.Append(name, string.Empty);
                }

                foreach (HostFile f in files)
                {
                    entries.Append(name, f.RelativePath.Length != 0 ? f.RelativePath : f.Name);
                }

                break;
            case "color" or "date" or "time" or "month" or "week" or "datetime-local":
                entries.Append(name, type == "color" ? ColorValueOf(n) : TemporalValueOf(n));
                break;
            case "hidden":
                entries.Append(name, n.GetAttribute("value") ?? string.Empty);
                break;
            default:
                entries.Append(name, NormalizeNewlines(IsEditableText(n) ? GetValue(n) : n.GetAttribute("value") ?? string.Empty));
                break;
        }
    }

    private static string OptionValue(Node option) => option.GetAttribute("value") ?? CollapseSpaces(option.TextContent ?? string.Empty);

    private static string CollapseSpaces(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Entry values keep line breaks as LF, as the entry list a formdata listener sees does; the CRLF form is the encoding's business (HTML
    // §4.10.21.7, the form submission encodings), so the host applies it when it builds the request body.
    private static string NormalizeNewlines(string s) =>
        s.IndexOf('\r') < 0 ? s : s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static bool HasAncestor(Node n, string tag)
    {
        for (Node a = n.Parent; a.IsElement; a = a.Parent)
        {
            if (FocusRules.IsHtml(a, tag))
            {
                return true;
            }
        }

        return false;
    }

    // A control is disabled by a disabled fieldset around it, unless it sits in that fieldset's first legend.
    private static bool IsInDisabledFieldset(Node n)
    {
        Node from = n;
        for (Node a = n.Parent; a.IsElement; from = a, a = a.Parent)
        {
            if (!FocusRules.IsHtml(a, "fieldset") || !FocusRules.HasAttribute(a, "disabled"))
            {
                continue;
            }

            Node legend = default;
            for (Node c = a.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (FocusRules.IsHtml(c, "legend"))
                {
                    legend = c;
                    break;
                }
            }

            if (legend.IsNull || !legend.Equals(from))
            {
                return true;
            }
        }

        return false;
    }
}
