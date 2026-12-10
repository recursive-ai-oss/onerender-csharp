using System.Globalization;
using OneRender.Forms;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// Reporting constraint problems (HTML §4.10.20.3 "report the problems" and reportValidity()): the first invalid control is focused and a bubble
// with its message shows under it. The bubble is the one popup the page can have open, so it goes when focus leaves, the value is edited or
// another popup opens.
public sealed partial class InteractivePage
{
    /// <summary>
    /// The message a user agent shows for a control's first constraint problem (<c>validationMessage</c>), in English as Chrome words it.
    /// </summary>
    /// <param name="control">A form control.</param>
    /// <returns>The custom message when one is set, else the message of the first flag in the order value missing, type mismatch, bad input,
    /// pattern, length, range, step; empty for a valid control or one barred from validation.</returns>
    public string GetValidationMessage(Node control)
    {
        if (control.IsNull || !control.IsElement)
        {
            return string.Empty;
        }

        string custom = GetCustomValidity(control);
        if (custom.Length > 0)
        {
            return custom;
        }

        ValidityState v = GetValidity(control);
        if (v.Valid)
        {
            return string.Empty;
        }

        string type = FocusRules.IsHtml(control, "input") ? TypeOf(control) : FocusRules.IsHtml(control, "select") ? "select" : "text";
        if (v.ValueMissing)
        {
            return type switch
            {
                "checkbox" => "Please check this box if you want to proceed.",
                "radio" => "Please select one of these options.",
                "file" => FocusRules.HasAttribute(control, "multiple") ? "Please select one or more files." : "Please select a file.",
                "select" => "Please select an item in the list.",
                _ => "Please fill out this field.",
            };
        }

        if (v.TypeMismatch)
        {
            return type == "email" ? "Please enter an email address." : "Please enter a URL.";
        }

        if (v.BadInput)
        {
            return type == "number" ? "Please enter a number." : "Please enter a valid value. The field is incomplete or has an invalid date.";
        }

        if (v.PatternMismatch)
        {
            string title = control.GetAttribute("title") ?? string.Empty;
            return title.Length > 0 ? "Please match the requested format: " + title : "Please match the requested format.";
        }

        string text = GetValue(control);
        if (v.TooLong)
        {
            return "Please shorten this text to " + control.GetAttribute("maxlength") + " characters or less (you are currently using " + text.Length.ToString(CultureInfo.InvariantCulture) + " characters).";
        }

        if (v.TooShort)
        {
            return "Please lengthen this text to " + control.GetAttribute("minlength") + " characters or more (you are currently using " + text.Length.ToString(CultureInfo.InvariantCulture) + " characters).";
        }

        if (v.RangeUnderflow)
        {
            return "Value must be greater than or equal to " + ShownLimit(control, "min") + ".";
        }

        if (v.RangeOverflow)
        {
            return "Value must be less than or equal to " + ShownLimit(control, "max") + ".";
        }

        return "Please enter a valid value.";
    }

    // A date limit as the user sees it (month/day/year); other limits as written.
    private static string ShownLimit(Node control, string attribute)
    {
        string raw = (control.GetAttribute(attribute) ?? string.Empty).Trim();
        if (TemporalInputs.TypeOf(control) == TemporalType.Date && TemporalValues.TryParseDate(raw, out int y, out int m, out int d))
        {
            return m.ToString("00", CultureInfo.InvariantCulture) + "/" + d.ToString("00", CultureInfo.InvariantCulture) + "/" + y.ToString("0000", CultureInfo.InvariantCulture);
        }

        return raw;
    }

    /// <summary>
    /// Checks a control, or every control of a <c>form</c> or <c>fieldset</c>, like <see cref="CheckValidity"/>, and then reports the problem the
    /// way a browser does (HTML §4.10.20.3 <c>reportValidity()</c>): the first invalid control whose <c>invalid</c> event was not canceled gets
    /// focus and a bubble with <see cref="GetValidationMessage"/> under it, which stays until focus moves, the value changes or another popup opens.
    /// </summary>
    /// <param name="element">A control, <c>form</c> or <c>fieldset</c>.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>True when nothing is invalid.</returns>
    public bool ReportValidity(Node element, CancellationToken cancellationToken = default)
    {
        if (element.IsNull || !element.IsElement)
        {
            return true;
        }

        FlushPending();
        var invalid = new List<Node>();
        if (FocusRules.IsHtml(element, "form") || FocusRules.IsHtml(element, "fieldset"))
        {
            foreach (Node n in element.Descendants)
            {
                if (n.IsElement && IsValidationCandidate(n) && !GetValidity(n).Valid)
                {
                    invalid.Add(n);
                }
            }
        }
        else if (IsValidationCandidate(element) && !GetValidity(element).Valid)
        {
            invalid.Add(element);
        }

        if (invalid.Count == 0)
        {
            return true;
        }

        _dcToken = cancellationToken;
        _dcOutcome = InputOutcome.None;
        Node first = FireInvalidAndPickFirst(invalid);
        if (!first.IsNull)
        {
            _dcOutcome |= ShowValidationBubble(first, cancellationToken);
        }

        _lastReport = _dcOutcome;
        _dcOutcome = InputOutcome.None;
        return false;
    }

    // The outcome of the most recent ReportValidity, for hosts that mirror the page: nothing reads it inside the library.
    private InputOutcome _lastReport;

    // Each invalid control gets its event in tree order; the first whose event was not canceled and that can take focus is the one to report.
    private Node FireInvalidAndPickFirst(List<Node> invalid)
    {
        Node first = default;
        foreach (Node listed in invalid)
        {
            // A listener may flush the page, which replaces the snapshot the rest of the list was taken from.
            Node n = Renode(listed);
            var e = new DomEvent("invalid", false, true);
            e.Reset("invalid", false, true, _lastTime);
            bool notCanceled = _events.Dispatch(e, TargetOf(n));
            n = Renode(n);
            if (notCanceled && first.IsNull && !n.IsNull && IsFocusableNode(n))
            {
                first = n;
            }
        }

        return Renode(first);
    }

    // Focuses the control and shows the bubble under it.
    private InputOutcome ShowValidationBubble(Node control, CancellationToken ct)
    {
        InputOutcome o = SetFocus(control, FocusReason.Script, true);
        control = Renode(control);
        string message = GetValidationMessage(control);
        if (control.IsNull || message.Length == 0)
        {
            return o;
        }

        _page.Form.OpenPicker(new PickerState(PickerKind.Validation, control.Index) { Message = message });
        return o | Rebuild(ct);
    }
}
