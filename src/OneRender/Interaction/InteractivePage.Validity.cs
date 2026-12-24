using System.Globalization;
using System.Text.RegularExpressions;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using OneRender.Forms;
using RecursiveAI.OneHtml.Selectors;

namespace OneRender.Interaction;

/// <summary>The constraint validation flags of a control (HTML §4.10.20.3 <c>ValidityState</c>).</summary>
/// <remarks>Every flag is false for a valid control; <see cref="Valid"/> is true when no flag is set.</remarks>
public readonly struct ValidityState : IEquatable<ValidityState>
{
    private readonly ushort _bits;

    internal ValidityState(ushort bits) => _bits = bits;

    internal const ushort BitValueMissing = 1, BitTypeMismatch = 2, BitPatternMismatch = 4, BitTooLong = 8, BitTooShort = 16,
        BitRangeUnderflow = 32, BitRangeOverflow = 64, BitStepMismatch = 128, BitBadInput = 256, BitCustomError = 512;

    /// <summary>A required control has no value (<c>valueMissing</c>).</summary>
    public bool ValueMissing => (_bits & BitValueMissing) != 0;

    /// <summary>The value is not an e-mail address or URL where the type needs one (<c>typeMismatch</c>).</summary>
    public bool TypeMismatch => (_bits & BitTypeMismatch) != 0;

    /// <summary>The value does not match the <c>pattern</c> attribute (<c>patternMismatch</c>).</summary>
    public bool PatternMismatch => (_bits & BitPatternMismatch) != 0;

    /// <summary>The value is longer than <c>maxlength</c> (<c>tooLong</c>).</summary>
    public bool TooLong => (_bits & BitTooLong) != 0;

    /// <summary>The value is shorter than <c>minlength</c> (<c>tooShort</c>).</summary>
    public bool TooShort => (_bits & BitTooShort) != 0;

    /// <summary>The value is below <c>min</c> (<c>rangeUnderflow</c>).</summary>
    public bool RangeUnderflow => (_bits & BitRangeUnderflow) != 0;

    /// <summary>The value is above <c>max</c> (<c>rangeOverflow</c>).</summary>
    public bool RangeOverflow => (_bits & BitRangeOverflow) != 0;

    /// <summary>The value is not on the <c>step</c> grid (<c>stepMismatch</c>).</summary>
    public bool StepMismatch => (_bits & BitStepMismatch) != 0;

    /// <summary>The text cannot be converted to a value, such as letters in a number field (<c>badInput</c>).</summary>
    public bool BadInput => (_bits & BitBadInput) != 0;

    /// <summary>The host set a custom validity message (<c>customError</c>); see <see cref="InteractivePage.SetCustomValidity"/>.</summary>
    public bool CustomError => (_bits & BitCustomError) != 0;

    /// <summary>True when no flag is set (<c>valid</c>).</summary>
    public bool Valid => _bits == 0;

    /// <inheritdoc/>
    public bool Equals(ValidityState other) => _bits == other._bits;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ValidityState v && Equals(v);

    /// <inheritdoc/>
    public override int GetHashCode() => _bits;

    /// <summary>Whether two states have the same flags.</summary>
    /// <param name="left">A state.</param>
    /// <param name="right">Another.</param>
    /// <returns>True when equal.</returns>
    public static bool operator ==(ValidityState left, ValidityState right) => left.Equals(right);

    /// <summary>Whether two states differ.</summary>
    /// <param name="left">A state.</param>
    /// <param name="right">Another.</param>
    /// <returns>True when different.</returns>
    public static bool operator !=(ValidityState left, ValidityState right) => !left.Equals(right);
}

// Constraint validation (HTML §4.10.20.3): the per-flag state of a control, checkValidity() with its `invalid` event, and the custom
// validity message. The flags are computed from the control's current value (what the user typed, else the attributes), so they agree with
// the :valid and :invalid selectors for the same page.
public sealed partial class InteractivePage
{
    private readonly Dictionary<ulong, string> _customValidity = [];

    // A key that survives the renumbering of a mutable document's snapshots.
    private ulong ValidityKey(Node n) => _mutable is not null ? _bridge.ToMutable(n).Key : (ulong)n.Index;

    /// <summary>Sets the custom validity message of a control (<c>setCustomValidity</c>). A non-empty message makes <see cref="ValidityState.CustomError"/> true.</summary>
    /// <param name="control">A form control.</param>
    /// <param name="message">The message; empty clears the error.</param>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> is null.</exception>
    public void SetCustomValidity(Node control, string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (control.IsNull || !control.IsElement)
        {
            return;
        }

        ulong key = ValidityKey(control);
        if (message.Length == 0)
        {
            _customValidity.Remove(key);
        }
        else
        {
            _customValidity[key] = message;
        }

        FeedCustomValidity(control, key, message.Length > 0);
    }

    // The controls whose Valid form state is the page's own report of a custom error, not the host's: it is taken back when the message is cleared.
    private readonly HashSet<ulong> _customInvalid = [];

    // A custom error makes the control suffer from a custom error, so :invalid matches it and the form that owns it (HTML §4.10.20.3, Selectors 4
    // §6.3). The cascade learns validity only through the Valid form state, so the error goes there; a validity the host reported itself wins.
    private void FeedCustomValidity(Node control, ulong key, bool error)
    {
        if (!error && !_customInvalid.Contains(key))
        {
            return;
        }

        MutableNode m = _bridge.ToMutable(control);
        if (m.IsNull)
        {
            return;
        }

        bool? now = _bridge.Doc.GetFormState(m, FormStateKind.Valid);
        if (error && now is null)
        {
            _customInvalid.Add(key);
            _carriedOutcome |= SetHostFormState(control, FormStateKind.Valid, false, default);
        }
        else if (!error && _customInvalid.Remove(key) && now == false)
        {
            _carriedOutcome |= SetHostFormState(control, FormStateKind.Valid, null, default);
        }
    }

    /// <summary>The custom validity message set with <see cref="SetCustomValidity"/> (<c>validationMessage</c> for a custom error).</summary>
    /// <param name="control">A form control.</param>
    /// <returns>The message, or an empty string.</returns>
    public string GetCustomValidity(Node control) =>
        !control.IsNull && control.IsElement && _customValidity.TryGetValue(ValidityKey(control), out string? m) ? m : string.Empty;

    /// <summary>
    /// The constraint validity flags of a control now (HTML §4.10.20.3 <c>validity</c>).
    /// </summary>
    /// <param name="control">An <c>input</c>, <c>textarea</c>, <c>select</c> or <c>button</c>.</param>
    /// <returns>
    /// The flags. A control that is barred from constraint validation (disabled, read-only, or an input of type
    /// hidden, reset, button or image) has only <see cref="ValidityState.CustomError"/> possibly set. An input inside a <c>datalist</c> is not validated by a form check but reports its flags. Any other node gives a valid state.
    /// <c>tooLong</c> and <c>tooShort</c> apply only when the value differs from its default, as a stand-in for "edited by the user". Date, time,
    /// month, week and <c>datetime-local</c> inputs report <c>badInput</c> (a partly filled field), <c>valueMissing</c>, the range flags and
    /// <c>stepMismatch</c>; a file input reports <c>valueMissing</c> while no file is chosen; <c>range</c> and <c>color</c> never report a flag
    /// besides <c>customError</c>.
    /// </returns>
    public ValidityState GetValidity(Node control)
    {
        if (control.IsNull || !control.IsElement || control.Namespace != ElementNamespace.Html)
        {
            return default;
        }

        FlushPending();
        if (IsFace(control))
        {
            return FaceValidity(control);
        }

        ushort bits = _customValidity.ContainsKey(ValidityKey(control)) ? ValidityState.BitCustomError : (ushort)0;
        if (IsBarredFromValidation(control, datalistBars: false))
        {
            return new ValidityState(bits);
        }

        if (FocusRules.IsHtml(control, "select"))
        {
            if (FocusRules.HasAttribute(control, "required") && SelectValueMissing(control))
            {
                bits |= ValidityState.BitValueMissing;
            }
        }
        else if (FocusRules.IsHtml(control, "textarea"))
        {
            string v = GetValue(control);
            if (FocusRules.HasAttribute(control, "required") && v.Length == 0)
            {
                bits |= ValidityState.BitValueMissing;
            }

            bits |= LengthBits(control, v, string.Empty);
        }
        else if (FocusRules.IsHtml(control, "input"))
        {
            bits |= InputBits(control);
        }

        return new ValidityState(bits);
    }

    /// <summary>
    /// Whether <c>:user-invalid</c> (Selectors 4 §6.3) matches a control now: it is subject to constraint validation, the host marked it as
    /// interacted with (<see cref="SetUserInteracted"/>) and it is invalid, by the host's report (<see cref="SetValidity"/>) or else by
    /// <see cref="GetValidity"/>. It is the answer the style cascade uses, for hosts that act on it (an error message beside the field).
    /// </summary>
    /// <param name="control">The control.</param>
    /// <returns>True when the control matches <c>:user-invalid</c>; false for anything else, including a null or non-control node.</returns>
    public bool IsUserInvalid(Node control) => UserValidity(control) == false;

    /// <summary>
    /// Whether <c>:user-valid</c> (Selectors 4 §6.3) matches a control now: the same test as <see cref="IsUserInvalid"/>, for a valid control.
    /// </summary>
    /// <param name="control">The control.</param>
    /// <returns>True when the control matches <c>:user-valid</c>; false for anything else, including a null or non-control node.</returns>
    public bool IsUserValid(Node control) => UserValidity(control) == true;

    // null: neither pseudo-class matches (not a candidate, or not interacted with).
    private bool? UserValidity(Node control)
    {
        if (control.IsNull || !control.IsElement)
        {
            return null;
        }

        FlushPending();
        MutableNode m = _bridge.ToMutable(control);
        if (m.IsNull || _bridge.Doc.GetFormState(m, FormStateKind.UserInteracted) != true || !IsValidationCandidate(control))
        {
            return null;
        }

        return _bridge.Doc.GetFormState(m, FormStateKind.Valid) ?? GetValidity(control).Valid;
    }

    /// <summary>
    /// Checks a control, or every control of a <c>form</c> or <c>fieldset</c>, against its constraints (HTML §4.10.20.3 <c>checkValidity()</c>).
    /// Each invalid control that is subject to validation gets a cancelable <c>invalid</c> event that does not bubble.
    /// </summary>
    /// <param name="element">A control, <c>form</c> or <c>fieldset</c>.</param>
    /// <returns>True when nothing is invalid, or when the control is barred from constraint validation.</returns>
    public bool CheckValidity(Node element)
    {
        if (element.IsNull || !element.IsElement)
        {
            return true;
        }

        FlushPending();
        if (FocusRules.IsHtml(element, "form") || FocusRules.IsHtml(element, "fieldset"))
        {
            var invalid = new List<Node>();
            foreach (Node n in element.Descendants)
            {
                if (IsValidationCandidate(n) && !GetValidity(n).Valid)
                {
                    invalid.Add(n);
                }
            }

            foreach (Node n in invalid)
            {
                FireInvalid(n);
            }

            return invalid.Count == 0;
        }

        if (!IsValidationCandidate(element) || GetValidity(element).Valid)
        {
            return true;
        }

        FireInvalid(element);
        return false;
    }

    private void FireInvalid(Node n)
    {
        var e = new DomEvent("invalid", false, true);
        e.Reset("invalid", false, true, _lastTime);
        _events.Dispatch(e, TargetOf(n));
    }

    // HTML §4.13.7.4: a form-associated custom element is valid until its ElementInternals.setValidity says otherwise; the host reports that
    // through the Valid form state (the library cannot reach the element's internals, so the state is the only source). The library gives
    // such an element the state when it becomes form-associated, so a custom element carrying it is one.
    private bool IsFace(Node n)
    {
        if (_mutable is null || !n.IsElement || n.Namespace != ElementNamespace.Html || n.LocalName.IndexOf('-') < 0)
        {
            return false;
        }

        MutableNode m = _bridge.ToMutable(n);
        return !m.IsNull && _bridge.Doc.GetFormState(m, FormStateKind.Valid) is not null;
    }

    // HTML §4.13.7.4: a disabled, read-only or datalist-descendant element is barred from validation (willValidate false) and reports valid.
    private ValidityState FaceValidity(Node n)
    {
        ushort bits = _customValidity.ContainsKey(ValidityKey(n)) ? ValidityState.BitCustomError : (ushort)0;
        if (!IsFaceCandidate(n) && bits == 0)
        {
            return default;
        }

        if (IsFaceCandidate(n) && _bridge.Doc.GetFormState(_bridge.ToMutable(n), FormStateKind.Valid) == false)
        {
            // The host reported only that the element is invalid; custom error is the closest flag that does not claim a native cause.
            bits |= ValidityState.BitCustomError;
        }

        return new ValidityState(bits);
    }

    private static bool IsFaceCandidate(Node n)
    {
        if (IsDisabledControl(n) || FocusRules.HasAttribute(n, "readonly"))
        {
            return false;
        }

        for (Node a = n.Parent; !a.IsNull; a = a.Parent)
        {
            if (FocusRules.IsHtml(a, "datalist"))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsValidationCandidate(Node n) =>
        n.IsElement && n.Namespace == ElementNamespace.Html
        && (IsFace(n) ? IsFaceCandidate(n) : (FocusRules.IsHtml(n, "input") || FocusRules.IsHtml(n, "textarea") || FocusRules.IsHtml(n, "select") || FocusRules.IsHtml(n, "button")) && !IsBarredFromValidation(n));

    // HTML §4.10.20.1: a disabled control, an input of a type that has no value to check, a read-only field and anything inside a datalist
    // is barred from constraint validation.
    // An input inside a datalist is barred from being validated (willValidate is false) but still reports its flags, as browsers do,
    // so GetValidity passes datalistBars: false.
    private static bool IsBarredFromValidation(Node n, bool datalistBars = true)
    {
        if (IsDisabledControl(n))
        {
            return true;
        }

        for (Node a = datalistBars ? n.Parent : default; !a.IsNull; a = a.Parent)
        {
            if (FocusRules.IsHtml(a, "datalist"))
            {
                return true;
            }
        }

        if (FocusRules.IsHtml(n, "button"))
        {
            string bt = n.GetAttribute("type") ?? string.Empty;
            return bt.Equals("button", StringComparison.OrdinalIgnoreCase) || bt.Equals("reset", StringComparison.OrdinalIgnoreCase);
        }

        if (FocusRules.IsHtml(n, "input"))
        {
            string t = TypeOf(n);
            if (t is "hidden" or "reset" or "button" or "image")
            {
                return true;
            }

            return FocusRules.HasAttribute(n, "readonly") && t is not ("checkbox" or "radio" or "range" or "color" or "file");
        }

        if (FocusRules.IsHtml(n, "textarea"))
        {
            return FocusRules.HasAttribute(n, "readonly");
        }

        return !FocusRules.IsHtml(n, "select");
    }

    private static string TypeOf(Node input)
    {
        string t = (input.GetAttribute("type") ?? string.Empty).Trim();
        return t.ToLowerInvariant() switch
        {
            "text" or "search" or "url" or "tel" or "email" or "password" or "number" or "range" or "color" or "checkbox" or "radio" or "file"
                or "hidden" or "reset" or "button" or "image" or "submit" or "date" or "time" or "month" or "week" or "datetime-local" => t.ToLowerInvariant(),
            _ => "text",
        };
    }

    private ushort InputBits(Node input)
    {
        string type = TypeOf(input);
        bool required = FocusRules.HasAttribute(input, "required");
        ushort bits = 0;
        switch (type)
        {
            case "checkbox":
                if (required && !IsChecked(input))
                {
                    bits |= ValidityState.BitValueMissing;
                }

                return bits;
            case "radio":
                if (required && !RadioGroupHasChecked(input))
                {
                    bits |= ValidityState.BitValueMissing;
                }

                return bits;
            case "file":
                return required && FilesOf(input).Length == 0 ? ValidityState.BitValueMissing : (ushort)0;
            case "date" or "time" or "month" or "week" or "datetime-local":
                return TemporalBits(input, required);
            case "range" or "color" or "submit":
                return 0;
        }

        string v = TextOf(input);

        // A number that does not parse leaves the value empty, so a required field is also missing one, as in Chrome.
        if (required && (v.Length == 0 || (type == "number" && SanitizedNumber(input, v).Length == 0)))
        {
            bits |= ValidityState.BitValueMissing;
        }

        if (v.Length == 0)
        {
            return bits;
        }

        switch (type)
        {
            case "email":
                if (!EmailsValid(v, FocusRules.HasAttribute(input, "multiple")))
                {
                    bits |= ValidityState.BitTypeMismatch;
                }

                break;
            case "url":
                if (!Uri.TryCreate(v.Trim(), UriKind.Absolute, out _))
                {
                    bits |= ValidityState.BitTypeMismatch;
                }

                break;
            case "number":
                bits |= NumberBits(input, v);
                break;
        }

        if (type is "text" or "search" or "url" or "tel" or "email" or "password")
        {
            if (!PatternMatches(input.GetAttribute("pattern") ?? string.Empty, v))
            {
                bits |= ValidityState.BitPatternMismatch;
            }

            bits |= LengthBits(input, v, HtmlInitial(input));
        }

        return bits;
    }

    // HTML §4.10.5.1.7-11: a date or time control whose fields do not make a value is a bad input; a value outside min and max or off the step grid fails.
    private ushort TemporalBits(Node input, bool required)
    {
        TemporalType t = TemporalInputs.TypeOf(input);
        ushort bits = 0;
        string v = TemporalValueOf(input);
        if (TemporalIsBad(input))
        {
            bits |= ValidityState.BitBadInput;
        }

        if (v.Length == 0)
        {
            return required ? (ushort)(bits | ValidityState.BitValueMissing) : bits;
        }

        if (!TemporalValues.TryToNumber(t, v, out long number))
        {
            return bits;
        }

        string? min = input.GetAttribute("min");
        TemporalValues.RangeFlags(t, number, min, input.GetAttribute("max"), out bool under, out bool over);
        if (under)
        {
            bits |= ValidityState.BitRangeUnderflow;
        }

        if (over)
        {
            bits |= ValidityState.BitRangeOverflow;
        }

        if (TemporalValues.IsStepMismatch(t, number, min, input.GetAttribute("value"), input.GetAttribute("step")))
        {
            bits |= ValidityState.BitStepMismatch;
        }

        return bits;
    }

    private static string HtmlInitial(Node input) => input.GetAttribute("value") ?? string.Empty;

    // HTML §4.10.5.3.4 and .5: the length rules apply only after the user changed the value; a value that equals the default is not "edited".
    private ushort LengthBits(Node n, string value, string defaultValue)
    {
        if (value.Equals(defaultValue, StringComparison.Ordinal) && defaultValue.Length > 0)
        {
            return 0;
        }

        ushort bits = 0;
        if (value.Length > 0 && FocusRules.TryParseInteger((n.GetAttribute("maxlength") ?? string.Empty).AsSpan(), out int max) && max >= 0 && value.Length > max && _page.Form.TryGetText(n, out Forms.TextEditSession? edited) && edited!.UserEdited)
        {
            bits |= ValidityState.BitTooLong;
        }

        if (value.Length > 0 && FocusRules.TryParseInteger((n.GetAttribute("minlength") ?? string.Empty).AsSpan(), out int min) && min > 0 && value.Length < min)
        {
            bits |= ValidityState.BitTooShort;
        }

        return bits;
    }

    // HTML §4.10.5.1.12 (number): the text must be a valid floating-point number; then min, max and step apply.
    private static ushort NumberBits(Node input, string v)
    {
        if (!TryDecimal(v, out decimal value))
        {
            return ValidityState.BitBadInput;
        }

        ushort bits = 0;
        bool hasMin = TryDecimal(input.GetAttribute("min") ?? string.Empty, out decimal min);
        bool hasMax = TryDecimal(input.GetAttribute("max") ?? string.Empty, out decimal max);
        if (hasMin && value < min)
        {
            bits |= ValidityState.BitRangeUnderflow;
        }

        if (hasMax && value > max)
        {
            bits |= ValidityState.BitRangeOverflow;
        }

        string stepText = (input.GetAttribute("step") ?? string.Empty).Trim();
        if (!stepText.Equals("any", StringComparison.OrdinalIgnoreCase))
        {
            decimal step = 1;
            if (TryDecimal(stepText, out decimal s) && s > 0)
            {
                step = s;
            }

            decimal origin = hasMin ? min : TryDecimal(input.GetAttribute("value") ?? string.Empty, out decimal d) ? d : 0;
            if ((value - origin) % step != 0)
            {
                bits |= ValidityState.BitStepMismatch;
            }
        }

        return bits;
    }

    private static bool TryDecimal(string text, out decimal value)
    {
        value = 0;
        ReadOnlySpan<char> s = text.AsSpan();
        // HTML §2.3.4.3 "valid floating-point number": an optional minus, digits with an optional fraction or an exponent; no plus, no spaces.
        if (s.Length == 0 || s.Length > 64 || s[0] == '+' || s[^1] == '.' || s[0] == '.' && s.Length == 1)
        {
            return false;
        }

        foreach (char c in s)
        {
            if (!(c is >= '0' and <= '9' or '-' or '.' or 'e' or 'E' or '+'))
            {
                return false;
            }
        }

        return decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static bool PatternMatches(string pattern, string value)
    {
        if (pattern.Length == 0 || pattern.Length > 4096)
        {
            return true;
        }

        try
        {
            // HTML §4.10.5.3.6: the value must match ^(?:pattern)$; a pattern that does not compile is ignored.
            return Regex.IsMatch(value, "^(?:" + pattern + ")$", RegexOptions.ECMAScript, TimeSpan.FromMilliseconds(50));
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    // HTML §4.10.5.1.5: a valid e-mail address, per comma-separated item for `multiple`.
    private static bool EmailsValid(string value, bool multiple)
    {
        if (!multiple)
        {
            return IsEmail(value);
        }

        foreach (string part in value.Split(','))
        {
            if (!IsEmail(part.Trim(' ', '\t', '\n', '\f', '\r')))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsEmail(string s)
    {
        int at = s.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == s.Length - 1 || s.IndexOf('@', at + 1) >= 0)
        {
            return false;
        }

        for (int i = 0; i < at; i++)
        {
            char c = s[i];
            if (!(char.IsAsciiLetterOrDigit(c) || ".!#$%&'*+/=?^_`{|}~-".Contains(c, StringComparison.Ordinal)))
            {
                return false;
            }
        }

        int labelStart = at + 1;
        for (int i = at + 1; i <= s.Length; i++)
        {
            if (i < s.Length && s[i] != '.')
            {
                if (!(char.IsAsciiLetterOrDigit(s[i]) || s[i] == '-'))
                {
                    return false;
                }

                continue;
            }

            int len = i - labelStart;
            if (len < 1 || len > 63 || s[labelStart] == '-' || s[i - 1] == '-')
            {
                return false;
            }

            labelStart = i + 1;
        }

        return true;
    }

    // HTML §4.10.5.1.16 (radio group): the radio buttons with the same name in the same form (or the same tree when they have no form).
    private bool RadioGroupHasChecked(Node radio)
    {
        string name = radio.GetAttribute("name") ?? string.Empty;
        if (name.Length == 0)
        {
            return IsChecked(radio);
        }

        Node scope = radio;
        for (Node a = radio.Parent; !a.IsNull; a = a.Parent)
        {
            scope = a;
            if (FocusRules.IsHtml(a, "form"))
            {
                break;
            }
        }

        foreach (Node n in scope.Descendants)
        {
            if (FocusRules.IsHtml(n, "input") && TypeOf(n) == "radio" && name.Equals(n.GetAttribute("name"), StringComparison.Ordinal) && IsChecked(n))
            {
                return true;
            }
        }

        return false;
    }

    // HTML §4.10.7: a required select is missing a value when no option is selected, or when the only selection is the first option of a
    // single-selection drop-down and that option is the placeholder label option (empty value).
    private bool SelectValueMissing(Node select)
    {
        bool multiple = FocusRules.HasAttribute(select, "multiple");
        int index = GetSelectedIndex(select);
        if (index < 0)
        {
            return true;
        }

        if (multiple || IsMultipleOrList(select))
        {
            for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o))
            {
                if (IsOptionSelectedCore(o))
                {
                    return false;
                }
            }

            return true;
        }

        if (index != 0)
        {
            return false;
        }

        Node first = FirstOption(select);
        if (first.IsNull)
        {
            return true;
        }

        string value = first.GetAttribute("value") ?? (first.TextContent ?? string.Empty).Trim(' ', '\t', '\n', '\f', '\r');
        return value.Length == 0 && first.Parent.Equals(select);
    }
}
