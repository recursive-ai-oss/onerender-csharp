using System.Collections.Generic;
using OneRender.Forms;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using ActivationBehavior = RecursiveAI.OneHtml.Events.ActivationBehavior;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Selectors;

namespace OneRender.Interaction;

// Form controls (HTML §4.10): the default actions of clicks and keys on checkboxes, radio buttons, buttons, ranges and selects, and the
// events they fire. The document is read-only, so what the user changed lives in a FormState beside it that the page reads when it
// styles a control. The cascade's `:checked`, `:indeterminate`, `:disabled` and related selectors follow the same state: every change
// is passed to the live cascade as a form-state override (HTML §4.16.3), so a restyled control equals a page parsed with that state.
public sealed partial class InteractivePage
{
    private static readonly SelectorList FormSelector = SelectorList.Parse("form");
    private static readonly SelectorList DisabledSelector = SelectorList.Parse(":disabled");

    private Node[] _formScratch = new Node[16];

    // ------------------------------------------------------------------ queries

    /// <summary>Whether a checkbox or radio button is checked now: what the user set, else the <c>checked</c> attribute.</summary>
    /// <param name="input">An <c>input</c> element.</param>
    /// <returns>True when checked; false for anything that is not a checkbox or radio button.</returns>
    public bool IsChecked(Node input)
    {
        if (!IsCheckable(input))
        {
            return false;
        }

        return _page.Form.TryGetChecked(input, out bool on) ? on : FocusRules.HasAttribute(input, "checked");
    }

    /// <summary>The value of a range input in its own units: what the user set, else the <c>value</c> attribute, else the midpoint.</summary>
    /// <param name="input">An <c>input type=range</c> element.</param>
    /// <returns>The value; 0 for anything else.</returns>
    public double GetRangeValue(Node input)
    {
        if (!IsRange(input))
        {
            return 0;
        }

        if (_page.Form.TryGetRangeValue(input, out double v))
        {
            return v;
        }

        FormValues.RangeSpec spec = RangeOf(input);
        return FormValues.TryParseNumber(DocumentSnapshots.Attr(input, "value"), out double a) ? spec.Snap(a) : spec.Default;
    }

    /// <summary>The index of the selected option of a drop-down or single-selection list (HTML §4.10.7 <c>selectedIndex</c>), or -1 when none is selected.</summary>
    /// <param name="select">A <c>select</c> element.</param>
    /// <returns>The index among the select's options.</returns>
    public int GetSelectedIndex(Node select)
    {
        int index = 0, chosen = -1, last = -1;
        for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o), index++)
        {
            if (IsOptionSelectedCore(o))
            {
                // HTML §4.10.7: selectedIndex is the index of the first selected option.
                if (chosen < 0)
                {
                    chosen = index;
                }

                if (!FocusRules.HasAttribute(select, "multiple"))
                {
                    last = index;
                }
            }
        }

        if (last >= 0)
        {
            return last;
        }

        return chosen;
    }

    /// <summary>Whether a drop-down's list is showing.</summary>
    /// <param name="select">A <c>select</c> element.</param>
    /// <returns>True while it is open.</returns>
    public bool IsDropdownOpen(Node select) => _page.Form.IsOpen(select);

    // ------------------------------------------------------------------ programmatic changes

    /// <summary>
    /// Sets the checkedness of a checkbox or radio button as a script would (no events). Checking a radio button unchecks the others of
    /// its group.
    /// </summary>
    /// <param name="input">An <c>input</c> element.</param>
    /// <param name="value">The new checkedness.</param>
    /// <param name="cancellationToken">Cancels the restyle.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome SetChecked(Node input, bool value, CancellationToken cancellationToken = default)
    {
        if (!IsCheckable(input))
        {
            return InputOutcome.None;
        }

        int n = 0;
        if (!SetCheckedCore(input, value, ref n))
        {
            return InputOutcome.None;
        }

        return ApplyFormChange(n, cancellationToken);
    }

    /// <summary>Whether a checkbox is in the indeterminate state its <c>indeterminate</c> property gives (HTML §4.10.5.1.15); a click or <see cref="SetChecked"/> clears it.</summary>
    /// <param name="input">An <c>input</c> element.</param>
    /// <returns>True for a checkbox set indeterminate; false for anything else.</returns>
    public bool IsIndeterminate(Node input) => IsCheckbox(input) && _page.Form.IsIndeterminate(input);

    /// <summary>Sets a checkbox's <c>indeterminate</c> property. The native look and the <c>:indeterminate</c> selector follow it.</summary>
    /// <param name="input">An <c>input type=checkbox</c> element.</param>
    /// <param name="value">The new state.</param>
    /// <param name="cancellationToken">Cancels the restyle.</param>
    /// <returns>What changed on the page; nothing for anything that is not a checkbox.</returns>
    public InputOutcome SetIndeterminate(Node input, bool value, CancellationToken cancellationToken = default)
    {
        if (!IsCheckbox(input) || _page.Form.IsIndeterminate(input) == value)
        {
            return InputOutcome.None;
        }

        _page.Form.SetIndeterminate(input, value);
        int n = 0;
        AddScratch(ref n, input);
        return ApplyFormChange(n, cancellationToken);
    }

    private static bool IsCheckbox(Node n) =>
        FocusRules.IsHtml(n, "input") && FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> t) && t.Equals("checkbox", StringComparison.OrdinalIgnoreCase);

    /// <summary>Sets the value of a range input as a script would (no events): snapped to the step and clamped to the range.</summary>
    /// <param name="input">An <c>input type=range</c> element.</param>
    /// <param name="value">The new value.</param>
    /// <param name="cancellationToken">Cancels the restyle.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome SetRangeValue(Node input, double value, CancellationToken cancellationToken = default)
    {
        if (!IsRange(input) || double.IsNaN(value))
        {
            return InputOutcome.None;
        }

        double snapped = RangeOf(input).Snap(value);
        if (snapped.Equals(GetRangeValue(input)))
        {
            return InputOutcome.None;
        }

        _page.Form.SetRangeValue(input, snapped);
        int n = 0;
        AddScratch(ref n, input);
        return ApplyFormChange(n, cancellationToken);
    }

    /// <summary>Selects one option of a drop-down or list by index, as <c>selectedIndex</c> does (no events), deselecting the others.</summary>
    /// <param name="select">A <c>select</c> element.</param>
    /// <param name="index">The option's index; out of range selects nothing (a drop-down then shows nothing).</param>
    /// <param name="cancellationToken">Cancels the restyle.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome SetSelectedIndex(Node select, int index, CancellationToken cancellationToken = default)
    {
        if (!FocusRules.IsHtml(select, "select"))
        {
            return InputOutcome.None;
        }

        int n = 0;
        return SelectCore(select, index, ref n) ? ApplyFormChange(n, cancellationToken) : InputOutcome.None;
    }

    // ------------------------------------------------------------------ the state changes themselves

    private static bool IsRange(Node n) =>
        FocusRules.IsHtml(n, "input") && FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> t) && t.Equals("range", StringComparison.OrdinalIgnoreCase);

    private static bool IsRadio(Node n) =>
        FocusRules.IsHtml(n, "input") && FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> t) && t.Equals("radio", StringComparison.OrdinalIgnoreCase);

    private static FormValues.RangeSpec RangeOf(Node input) =>
        FormValues.RangeSpec.From(DocumentSnapshots.Attr(input, "min"), DocumentSnapshots.Attr(input, "max"), DocumentSnapshots.Attr(input, "step"));

    private void AddScratch(ref int count, Node n)
    {
        if (count == _formScratch.Length)
        {
            Array.Resize(ref _formScratch, count * 2);
        }

        _formScratch[count++] = n;
    }

    // Sets checkedness, unchecking the rest of a radio group. Returns whether anything changed; the changed controls go to the scratch list.
    private bool SetCheckedCore(Node input, bool value, ref int count)
    {
        if (IsChecked(input) == value && !_page.Form.IsIndeterminate(input))
        {
            return false;
        }

        if (IsRadio(input))
        {
            if (!value)
            {
                // A radio group keeps its one checked button; unchecking it directly is allowed for scripts and changes only that button.
                _page.Form.SetChecked(input, false);
                AddScratch(ref count, input);
                return true;
            }

            foreach (Node other in RadioGroup(input))
            {
                if (!other.Equals(input) && IsChecked(other))
                {
                    _page.Form.SetChecked(other, false);
                    AddScratch(ref count, other);
                }
            }
        }

        _page.Form.SetChecked(input, value);
        AddScratch(ref count, input);
        return true;
    }

    // HTML §4.10.5.1.17: the radio buttons with the same name, form owner and tree root.
    private List<Node> RadioGroup(Node radio)
    {
        var group = new List<Node>();
        string? name = DocumentSnapshots.Attr(radio, "name");
        if (string.IsNullOrEmpty(name))
        {
            group.Add(radio);
            return group;
        }

        Node owner = FormOwner(radio);
        foreach (Node n in _page.Document.DocumentElement.Descendants)
        {
            if (n.IsElement && IsRadio(n) && !_page.IsRemoved(n) && string.Equals(DocumentSnapshots.Attr(n, "name"), name, StringComparison.Ordinal) && FormOwner(n).Equals(owner))
            {
                group.Add(n);
            }
        }

        return group;
    }

    private Node FormOwner(Node control)
    {
        string? id = DocumentSnapshots.Attr(control, "form");
        if (!string.IsNullOrEmpty(id))
        {
            Node f = DocumentSnapshots.Original(DocumentSnapshots.Of(_page.Document).GetElementById(id), _page.Document);
            return !f.IsNull && !_page.IsRemoved(f) && FocusRules.IsHtml(f, "form") ? f : default;
        }

        return DocumentSnapshots.Original(DocumentSnapshots.Current(control).Closest(FormSelector), _page.Document);
    }

    // Selects the option at `index` and deselects the others. Returns whether anything changed; the select and its options go to the scratch list.
    private bool SelectCore(Node select, int index, ref int count)
    {
        int i = 0;
        bool changed = false;
        for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o), i++)
        {
            bool want = i == index;
            if (IsOptionSelectedCore(o) != want)
            {
                _page.Form.SetSelected(o, want);
                AddScratch(ref count, o);
                changed = true;
            }
        }

        if (changed)
        {
            AddScratch(ref count, select);
        }

        return changed;
    }

    /// <summary>
    /// The selectedness of an option (HTML §4.10.10 <c>option.selected</c>): what the user chose, else the <c>selected</c> attribute, else, for the
    /// first enabled option of a drop-down with no <c>selected</c> attribute, true (the selectedness setting algorithm).
    /// </summary>
    /// <param name="option">An <c>option</c> element.</param>
    /// <returns>True when the option is selected; false for anything else.</returns>
    public bool IsOptionSelected(Node option)
    {
        return IsOptionSelectedCore(option);
    }

    // What the user or the document chose, else what the attributes and the selectedness setting algorithm select.
    private bool IsOptionSelectedCore(Node option) =>
        _page.Form.TryGetSelected(option, out bool on) ? on : _selectedness.IsSelectedByDefault(option);

    private readonly Selectedness _selectedness = new();

    /// <summary>Sets one option's selectedness as <c>option.selected = value</c> does (no events): in a drop-down choosing an option deselects the others.</summary>
    /// <param name="option">An <c>option</c> element of a <c>select</c>.</param>
    /// <param name="selected">The new selectedness. Deselecting the option a drop-down shows selects its first enabled option, which may be that one (HTML §4.10.7, ask for a reset).</param>
    /// <param name="cancellationToken">Cancels the restyle.</param>
    /// <returns>What changed on the page; <see cref="InputOutcome.None"/> when nothing did or the node is not an option of a select.</returns>
    public InputOutcome SetOptionSelected(Node option, bool selected, CancellationToken cancellationToken = default)
    {
        if (!FocusRules.IsHtml(option, "option"))
        {
            return InputOutcome.None;
        }

        Node select = option.Parent;
        if (!select.IsNull && FocusRules.IsHtml(select, "optgroup"))
        {
            select = select.Parent;
        }

        if (select.IsNull || !FocusRules.IsHtml(select, "select"))
        {
            return InputOutcome.None;
        }

        FlushPending();
        if (!IsMultipleOrList(select))
        {
            int index = IndexOfOption(select, option);
            if (selected)
            {
                return SetSelectedIndex(select, index, cancellationToken);
            }

            // As Chrome: deselecting an option that is not the shown one changes nothing, also when none is shown.
            return GetSelectedIndex(select) == index ? SetSelectedIndex(select, NextEnabledOption(select, -1, 1), cancellationToken) : InputOutcome.None;
        }

        if (IsOptionSelectedCore(option) == selected)
        {
            return InputOutcome.None;
        }

        _page.Form.SetSelected(option, selected);
        int n = 0;
        AddScratch(ref n, option);
        return ApplyFormChange(n, cancellationToken);
    }

    // HTML §4.10.7: a drop-down asks for a reset when options come or go. What was chosen stays; with nothing selected, because the chosen
    // option left or because none was chosen, the options follow their attributes again, which selects one. The label is written again either
    // way: the option it showed may be gone.
    private InputOutcome ResetChangedSelects(DocumentChanges changes, CancellationToken ct)
    {
        int count = 0;
        foreach (MutableNode m in changes.ChildListChanged)
        {
            Node select = _snap!.ToNode(m);
            if (!select.IsNull && FocusRules.IsHtml(select, "optgroup"))
            {
                select = select.Parent;
            }

            if (select.IsNull || !FocusRules.IsHtml(select, "select") || IsMultipleOrList(select))
            {
                continue;
            }

            if (GetSelectedIndex(select) < 0)
            {
                for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o))
                {
                    _page.Form.ClearSelected(o);
                    AddScratch(ref count, o);
                }
            }

            AddScratch(ref count, select);
        }

        if (count == 0)
        {
            return InputOutcome.None;
        }

        StyleFormState(count);
        return ApplyFormChangeStyled(count, ct);
    }

    private static bool IsMultipleOrList(Node select) =>
        FocusRules.HasAttribute(select, "multiple") || (int.TryParse(DocumentSnapshots.Attr(select, "size"), out int s) && s > 1);

    private static Node FirstOption(Node select) => NextOptionFrom(select, select.FirstChild);

    private static Node NextOption(Node select, Node current)
    {
        Node next = current.NextSibling;
        if (next.IsNull && !current.Parent.IsNull && !current.Parent.Equals(select))
        {
            next = current.Parent.NextSibling;
        }

        return NextOptionFrom(select, next);
    }

    private static Node NextOptionFrom(Node select, Node cursor)
    {
        while (!cursor.IsNull)
        {
            if (cursor.IsElement)
            {
                if (FocusRules.IsHtml(cursor, "option"))
                {
                    return cursor;
                }

                if (FocusRules.IsHtml(cursor, "optgroup") && !cursor.FirstChild.IsNull)
                {
                    cursor = cursor.FirstChild;
                    continue;
                }
            }

            Node n = cursor.NextSibling;
            if (n.IsNull && !cursor.Parent.IsNull && !cursor.Parent.Equals(select))
            {
                n = cursor.Parent.NextSibling;
            }

            cursor = n;
        }

        return cursor;
    }

    private FormStateChange[] _formChanges = new FormStateChange[32];

    // Passes the state of the controls in the scratch list to the live cascade, as overrides of what their attributes say (null: the
    // attribute again, after a reset). Returns how many elements' styles changed; they are listed in the cascade's changed list.
    // `also` are changes to apply with them: the cascade says which elements its latest call reached, so one change to the page is one call.
    private void StyleFormState(int count, ReadOnlySpan<FormStateChange> also = default)
    {
        if (_formChanges.Length < (count * 2) + also.Length)
        {
            _formChanges = new FormStateChange[(count * 4) + also.Length];
        }

        also.CopyTo(_formChanges);
        int n = also.Length;
        for (int i = 0; i < count; i++)
        {
            Node control = _formScratch[i];
            Node inSnapshot = InSnapshot(control);
            if (IsCheckable(control))
            {
                _formChanges[n++] = FormStateChange.Checked(inSnapshot, _page.Form.TryGetChecked(control, out bool on) ? on : null);
                _formChanges[n++] = FormStateChange.Indeterminate(inSnapshot, _page.Form.IsIndeterminate(control) ? true : null);
            }
            else if (FocusRules.IsHtml(control, "option"))
            {
                _formChanges[n++] = FormStateChange.Checked(inSnapshot, _page.Form.TryGetSelected(control, out bool selected) ? selected : null);
            }
        }

        LiveDocumentStyles live = EnsureLive();
        live.ApplyFormState(new ReadOnlySpan<FormStateChange>(_formChanges, 0, n));
        _viewStale = true;
    }

    // Brings the page up to date with the controls in the scratch list.
    private InputOutcome ApplyFormChange(int count, CancellationToken ct)
    {
        if (count == 0)
        {
            return InputOutcome.None;
        }

        PublishChoices(count);
        StyleFormState(count);
        return ApplyFormChangeStyled(count, ct);
    }

    // The second half of ApplyFormChange: the live cascade already holds the new state; the page restyles and relays out what it reached.
    private InputOutcome ApplyFormChangeStyled(int count, CancellationToken ct, bool rebuild = false, int applied = 0)
    {
        LiveDocumentStyles live = _live!;
        var span = new ReadOnlySpan<Node>(_formScratch, 0, count);
        _motionNow = Math.Max(_motionNow, _lastTime);
        if (rebuild || !_page.TryApplyFormChange(span, new StyleSource(live), live.ChangedElementIndices, ct, _motionNow, CheckboxRoots(count, applied)))
        {
            _page = Rebuilt(_page, CurrentView(), "control state", ct);
            _hits = NewHitTester(_page);
            _queries = new LayoutQueries(_page, _hits, this);
        }
        else
        {
            if (_page.LastRestyleRelaid)
            {
                _hits.Invalidate();
            }
            else
            {
                _hits.StylesMoved();
            }

            SettleContainers(ct);
        }

        _generation++;
        return InputOutcome.Relaid;
    }

    // The elements a change of state can reach from, when that is known: a checkbox that is not required changes its own :checked and
    // :indeterminate and nothing else, so selectors lead from it to what is inside it and after it (Selectors 4 section 15), unless a sheet
    // looks back (:has, :nth-child of a selector), which the page knows. The siblings are the document's: slots and legends can show them
    // elsewhere. Empty, for every other change (a radio unchecks its group, validity reaches forms), to look at the whole page.
    private ReadOnlySpan<int> CheckboxRoots(int count, int applied)
    {
        _checkboxRoots.Clear();
        if (count == 0 || applied < 0)
        {
            return default;
        }

        for (int i = 0; i < count; i++)
        {
            Node n = _formScratch[i];
            if (!FocusRules.IsHtml(n, "input") || !FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> type)
                || !type.Equals("checkbox", StringComparison.OrdinalIgnoreCase) || FocusRules.HasAttribute(n, "required"))
            {
                return default;
            }
        }

        for (int i = 0; i < applied; i++)
        {
            int named = _domFormApply[i].Element.Index, at = 0;
            while (at < count && _formScratch[at].Index != named)
            {
                at++;
            }

            if (at == count)
            {
                return default;
            }
        }

        for (int i = 0; i < count; i++)
        {
            for (Node n = DocumentSnapshots.Current(_formScratch[i]); !n.IsNull; n = n.NextSibling)
            {
                if (n.IsElement)
                {
                    _checkboxRoots.Add(n.Index);
                }
            }
        }

        if (_checkboxRootArray.Length < _checkboxRoots.Count)
        {
            _checkboxRootArray = new int[_checkboxRoots.Capacity];
        }

        _checkboxRoots.CopyTo(_checkboxRootArray);
        return new ReadOnlySpan<int>(_checkboxRootArray, 0, _checkboxRoots.Count);
    }

    private readonly List<int> _checkboxRoots = [];
    private int[] _checkboxRootArray = [];

    // ------------------------------------------------------------------ activation

    private static bool IsDisabledControl(Node n) => DocumentSnapshots.Current(n).Matches(DisabledSelector);

    private static bool IsSubmitter(Node n)
    {
        if (FocusRules.IsHtml(n, "button"))
        {
            // HTML §4.10.6: without a type keyword a button submits only when it has neither command nor commandfor and is no child of a select.
            if (FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> t))
            {
                if (t.Equals("submit", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (t.Equals("button", StringComparison.OrdinalIgnoreCase) || t.Equals("reset", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return !FocusRules.HasAttribute(n, "command") && !FocusRules.HasAttribute(n, "commandfor") && !(n.Parent.IsElement && FocusRules.IsHtml(n.Parent, "select"));
        }

        return FocusRules.IsHtml(n, "input") && FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> ty) && (ty.Equals("submit", StringComparison.OrdinalIgnoreCase) || ty.Equals("image", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsResetter(Node n) =>
        (FocusRules.IsHtml(n, "button") || FocusRules.IsHtml(n, "input")) && FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> t) && t.Equals("reset", StringComparison.OrdinalIgnoreCase);

    // The element whose activation behavior a click on `target` runs (DOM §2.5, HTML §4.10): the nearest inclusive ancestor that has one.
    private static Node ActivationTarget(Node target)
    {
        for (Node n = target; n.IsElement; n = n.Parent)
        {
            if (IsCheckable(n) || IsSubmitter(n) || IsResetter(n) || FocusRules.IsHtml(n, "label"))
            {
                return n;
            }

            // HTML §4.10.4: a click on interactive content inside a label is that content's own click; the label's activation is not run.
            if (IsLabelable(n) && !FocusRules.IsHtml(n, "meter") && !FocusRules.IsHtml(n, "progress"))
            {
                return default;
            }

            if (FocusRules.IsHtml(n, "a") || FocusRules.IsHtml(n, "summary") || FocusRules.IsHtml(n, "select") || FocusRules.IsHtml(n, "option"))
            {
                return default;
            }
        }

        return default;
    }

    // What a click does to the DOM and the form is OneHtml's (DOM §2.9 activation, HTML §4.10): a checkbox or radio button is changed before
    // the event travels and put back when a listener cancels it, a label forwards a click to its control, a submit or reset button
    // reaches its form. The page registers the parts that need it: it shows the new checkedness through an activation behaviour on the
    // control, focuses a label's control, and answers the reset and submission requests (EventBridge). What lies outside the DOM, the
    // select popup and the caret, runs here after an uncanceled click.
    private bool DispatchClick(Node target, DomEvent click, ref InputOutcome outcome, CancellationToken ct)
    {
        Node activation = ActivationTarget(target);
        bool label = !activation.IsNull && FocusRules.IsHtml(activation, "label");
        if (activation.IsNull || (!label && IsDisabledControl(activation)))
        {
            bool ok = _events.Dispatch(click, TargetOf(target));
            target = Renode(target);
            if (ok && activation.IsNull && !target.IsNull)
            {
                outcome |= PickerActivation(target, click, ct);
                outcome |= SelectActivation(target, ct);
                outcome |= MediaActivation(target);
            }

            if (ok && !target.IsNull)
            {
                outcome |= RunPopoverInvoker(target, ct);
            }

            return ok;
        }

        Node control = label ? LabeledControl(activation) : default;
        _clickBlocked = default;
        if (label && !control.IsNull && IsDisabledControl(control))
        {
            // HTML §4.10.18.5: a disabled control gets no click. OneHtml forwards the label's click regardless; the guard below drops it.
            EnsureClickGuard();
            _clickBlocked = _bridge.ToMutable(control);
            control = default;
        }
        else if (label && (control.IsNull || IsInclusive(activation, target, control)))
        {
            control = default;
        }

        _dcOutcome = InputOutcome.None;
        _dcToken = ct;
        Node toggled = label ? control : activation;
        if (!toggled.IsNull)
        {
            PrepareActivation(toggled);
        }

        bool submitter = !label && IsSubmitter(activation);
        if (submitter)
        {
            _submitRequested = false;
            _submitInvalid = false;
        }

        // The control the label names when the click has been through its listeners, which may change it, is known only when OneHtml forwards
        // the click (FocusLabeledControl).
        _labelClicked = label ? _bridge.ToMutable(activation) : default;
        _labelForwarded = default;
        bool notCanceled;
        try
        {
            notCanceled = _events.Dispatch(click, TargetOf(target));
        }
        finally
        {
            _labelClicked = default;
            _clickBlocked = default;
        }

        outcome |= _dcOutcome;
        _dcOutcome = InputOutcome.None;
        if (!notCanceled)
        {
            return false;
        }

        MutableNode labeled = _labelForwarded;
        _labelForwarded = default;
        if (label && !labeled.IsNull)
        {
            // The click a label forwards opens what a click on a file or color input opens.
            Node forwarded = _bridge.Snap.Contains(labeled) ? _bridge.ToNode(labeled) : default;
            if (!forwarded.IsNull && (IsFileInput(forwarded) || IsColorInput(forwarded)))
            {
                outcome |= PickerActivation(forwarded, click, ct);
            }
        }

        if (submitter && !_submitRequested && !_submitInvalid)
        {
            // A listener canceled the submit event.
            outcome |= InputOutcome.DefaultPrevented;
        }

        if (!label)
        {
            outcome |= RunPopoverInvoker(Renode(target), ct);
        }

        return true;
    }

    private InputOutcome _dcOutcome;
    private CancellationToken _dcToken;
    private MutableNode _labelClicked;
    private MutableNode _labelForwarded;
    private bool _submitRequested;
    private bool _submitInvalid;
    private bool _clickGuardAdded;
    private RecursiveAI.OneHtml.Events.ListenerToken _clickGuard;
    private MutableNode _clickBlocked;
    private FormActivation? _formActivation;

    // HTML §4.10.4: a click on a label focuses its labeled control, when that is focusable, before the control is clicked. OneHtml says which
    // control that is once the label's listeners have run.
    internal void FocusLabeledControl(MutableNode label, MutableNode control)
    {
        if (_labelClicked.IsNull || label != _labelClicked)
        {
            return;
        }

        _labelClicked = default;
        _labelForwarded = control;

        // What the label's listeners edited is shown first. Left pending it would be applied half way through the focusing below, whose focus
        // fixup would take the focus away before the document has been told of it.
        if (_mutable is not null && HasPendingChanges)
        {
            FlushPending();
        }

        Node n = _bridge.ToNode(control);
        if (n.IsNull)
        {
            return;
        }

        // A control the listeners have just named has not been made ready for the click yet.
        PrepareActivation(n);
        if (IsFocusableNode(n))
        {
            _dcOutcome |= SetFocus(n, FocusReason.PointingDevice, scroll: false);
        }
    }

    // Brings the mutable twin's checkedness (what OneHtml toggles) in line with what the page shows, and registers the behaviour that
    // shows the toggled state back. A parsed page's form state lives in the page, so the twin follows it before each click. Any other
    // control is left alone: its activation behaviour, or its lack of one, is the host's (a text field a label names inside a link
    // lets the link be followed).
    private void PrepareActivation(Node control)
    {
        if (control.IsNull || !IsCheckable(control))
        {
            return;
        }

        if (IsRadio(control))
        {
            foreach (Node r in RadioGroup(control))
            {
                PushChecked(r);
            }
        }
        else
        {
            PushChecked(control);
        }

        RecursiveAI.OneHtml.Events.NodeEvents.SetActivationBehavior(_bridge.ToMutable(control), _formActivation ??= new FormActivation(this));
    }

    private void PushChecked(Node n)
    {
        // Checkedness lives on the node, not in the `checked` attribute (HTML §4.10.5.4); setting it raises the dirty checkedness flag.
        MutableNode m = _bridge.ToMutable(n);
        bool want = IsChecked(n);
        if (m.Checked != want)
        {
            m.Checked = want;
        }
    }

    // The page shows the checkedness OneHtml put on the control (and, for a radio, on its group).
    private void MirrorChecked(MutableNode element)
    {
        Node n = _bridge.ToNode(element);
        if (n.IsNull || !IsCheckable(n))
        {
            return;
        }

        int count = 0;
        if (IsRadio(n))
        {
            foreach (Node r in RadioGroup(n))
            {
                bool attr = _bridge.ToMutable(r).Checked;
                if (IsChecked(r) != attr)
                {
                    _page.Form.SetChecked(r, attr);
                    AddScratch(ref count, r);
                }
            }
        }
        else
        {
            bool attr = element.Checked;
            if (IsChecked(n) != attr)
            {
                _page.Form.SetChecked(n, attr);
                AddScratch(ref count, n);
            }
        }

        _dcOutcome |= ApplyFormChange(count, _dcToken);
    }

    // The activation behaviour the page adds to the controls it clicks (DOM §2.9 legacy-pre-activation and legacy-canceled-activation).
    private sealed class FormActivation(InteractivePage page) : ActivationBehavior
    {
        public override object? LegacyPreActivation(MutableNode element, RecursiveAI.OneHtml.Events.DomEvent e)
        {
            page.MirrorChecked(element);
            return null;
        }

        public override void LegacyCanceledActivation(MutableNode element, RecursiveAI.OneHtml.Events.DomEvent e, object? state) => page.MirrorChecked(element);

        public override void Activate(MutableNode element, RecursiveAI.OneHtml.Events.DomEvent e)
        {
        }
    }

    private void EnsureClickGuard()
    {
        if (_clickGuardAdded)
        {
            return;
        }

        _clickGuardAdded = true;
        _clickGuard = _bridge.Window.AddEventListener("click", e =>
        {
            // While a label click is being delivered, the only untrusted click is the one OneHtml forwards to its control.
            if (!_clickBlocked.IsNull && !e.IsTrusted)
            {
                e.StopImmediatePropagation();
                e.PreventDefault();
            }
        }, new RecursiveAI.OneHtml.Events.ListenerOptions { Capture = true });
    }

    // HTML §4.10.21.3 "submit": interactively validate the constraints before the submit event. Each invalid control gets a cancelable
    // `invalid` event, in tree order; the first one whose event was not canceled is focused ("report the problems"); no submit event follows.
    internal bool ValidateBeforeSubmit(MutableNode formNode, MutableNode submitterNode)
    {
        Node form = _bridge.ToNode(formNode);
        Node submitter = _bridge.ToNode(submitterNode);

        // A click listener may just have changed the form or the button, and activation reads them as they are now (HTML §4.10.6), so the
        // attributes here come from the live nodes: the page's snapshot takes them in only after the event.
        // OneHtml takes every button without a type for a submit button; one that is none submits nothing.
        if (!submitterNode.IsNull && IsCommandButton(submitterNode))
        {
            return false;
        }

        if (form.IsNull || formNode.HasAttribute("novalidate") || (!submitterNode.IsNull && submitterNode.HasAttribute("formnovalidate")))
        {
            return true;
        }

        var invalid = new List<Node>();
        foreach (Node n in form.Descendants)
        {
            // The same validity source as CheckValidity, so form-associated custom elements count.
            if (n.IsElement && !_page.IsRemoved(n) && IsValidationCandidate(n) && !GetValidity(n).Valid)
            {
                invalid.Add(n);
            }
        }

        if (invalid.Count == 0)
        {
            return true;
        }

        Node first = FireInvalidAndPickFirst(invalid);
        _submitInvalid = true;
        if (!first.IsNull)
        {
            _dcOutcome |= ShowValidationBubble(first, _dcToken);
        }

        return false;
    }

    // A button with no type keyword that has a command or commandfor, or is a child of a select, and so submits nothing (see IsSubmitter).
    private static bool IsCommandButton(MutableNode n)
    {
        if (n.Namespace != ElementNamespace.Html || n.LocalName != "button")
        {
            return false;
        }

        string? type = n.GetAttribute("type");
        if (type is not null && (type.Equals("submit", StringComparison.OrdinalIgnoreCase) || type.Equals("button", StringComparison.OrdinalIgnoreCase) || type.Equals("reset", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        MutableNode parent = n.Parent;
        return n.HasAttribute("command") || n.HasAttribute("commandfor")
            || (!parent.IsNull && parent.Kind == NodeKind.Element && parent.Namespace == ElementNamespace.Html && parent.LocalName == "select");
    }

    // The submit and reset requests of OneHtml's form buttons (EventBridge calls these when the events were not canceled).
    internal void ResetFormFromDom(MutableNode formNode)
    {
        Node form = _bridge.ToNode(formNode);
        if (form.IsNull)
        {
            return;
        }

        // Every control goes back to what its attributes say (HTML §4.10.21.4).
        var changed = new List<Node>();
        foreach (Node n in form.Descendants)
        {
            if (n.IsElement && !_page.IsRemoved(n) && (IsCheckable(n) || IsRange(n) || FocusRules.IsHtml(n, "select") || FocusRules.IsHtml(n, "option")))
            {
                changed.Add(n);
            }
        }

        _page.Form.ClearUnder(form);

        // The text fields, date and time fields, colors and file lists were dropped with their state, so the page is built again from the
        // attributes; the field being edited, if it is one of them, starts a fresh session on its default value.
        bool editedInside = _edit is not null && !_editElement.IsNull && IsDescendantOf(_editElement, form);
        if (editedInside)
        {
            _edit = null;
            _page.Form.ActiveView = null;
        }

        _dcOutcome |= Rebuild(_dcToken);
        if (editedInside && !_focused.IsNull)
        {
            Node again = Renode(_focused);
            _editElement = default;
            BeginEditing(again, FocusReason.Script, _lastTime);
        }

        int count = 0;
        foreach (Node n in changed)
        {
            AddScratch(ref count, n);
            if (IsCheckable(n))
            {
                PushChecked(n);
            }
        }

        _dcOutcome |= ApplyFormChange(count, _dcToken);
    }

    private static bool IsDescendantOf(Node n, Node ancestor)
    {
        for (Node a = n; !a.IsNull; a = a.Parent)
        {
            if (a.Equals(ancestor))
            {
                return true;
            }
        }

        return false;
    }

    internal void SubmitRequestedFromDom() => _submitRequested = true;

    internal bool IsFocusableForDom(MutableNode element)
    {
        Node n = _bridge.ToNode(element);
        return !n.IsNull && IsFocusableNode(n);
    }

    // A click that started inside the labeled control is already that control's click.
    private static bool IsInclusive(Node label, Node target, Node control)
    {
        for (Node n = target; !n.IsNull && !n.Equals(label); n = n.Parent)
        {
            if (n.Equals(control))
            {
                return true;
            }
        }

        return false;
    }

    // HTML §4.10.4: the labeled control is the element the for attribute names (looked up in the label's own tree, so a label inside a
    // shadow root finds a control of that root), else the first labelable descendant.
    private Node LabeledControl(Node label)
    {
        string? id = DocumentSnapshots.Attr(label, "for");
        if (!string.IsNullOrEmpty(id))
        {
            Node root = label.GetRootNode(false);
            Node c = default;
            if (root.Kind == NodeKind.Document)
            {
                c = DocumentSnapshots.Original(DocumentSnapshots.Of(_page.Document).GetElementById(id), _page.Document);
            }
            else
            {
                foreach (Node d in root.Descendants)
                {
                    if (d.IsElement && string.Equals(DocumentSnapshots.Attr(d, "id"), id, StringComparison.Ordinal))
                    {
                        c = d;
                        break;
                    }
                }
            }

            return !c.IsNull && !_page.IsRemoved(c) && IsLabelable(c) ? c : default;
        }

        foreach (Node n in label.Descendants)
        {
            if (n.IsElement && IsLabelable(n))
            {
                return n;
            }
        }

        return default;
    }

    private static bool IsLabelable(Node n)
    {
        if (FocusRules.IsHtml(n, "input"))
        {
            return !(FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> t) && t.Equals("hidden", StringComparison.OrdinalIgnoreCase));
        }

        return FocusRules.IsHtml(n, "button") || FocusRules.IsHtml(n, "select") || FocusRules.IsHtml(n, "textarea") || FocusRules.IsHtml(n, "meter") || FocusRules.IsHtml(n, "progress");
    }

    // The input event and then the change event of one control. A listener of the first may flush the page, which numbers its nodes anew and
    // leaves the handle the caller holds in an older snapshot, so the control is found again through its mutable node for the second.
    private void FireInputThenChange(Node target)
    {
        PublishValue(target);
        MutableNode key = _mutable is not null && !target.IsNull && ReferenceEquals(_snap!.Document, target.Document) ? _snap.ToMutable(target) : default;
        FireSimple("input", true, false, target, _lastTime);
        Node again = key.IsNull ? Renode(target) : SnapNode(key);
        if (!again.IsNull)
        {
            FireSimple("change", true, false, again, _lastTime);
        }
    }

    private void FireSimple(string type, bool bubbles, bool cancelable, Node target, double time)
    {
        // Events the engine fires for the user's action (change after a commit or a pick) are trusted (DOM Standard §2.2 isTrusted; HTML §4.10.5.5).
        var e = new DomEvent(type, bubbles, cancelable);
        e.Reset(type, bubbles, cancelable, time);
        _events.Dispatch(e, TargetOf(target));
    }
}

// Range inputs: dragging the thumb and the keyboard (HTML §4.10.5.1.13).
public sealed partial class InteractivePage
{
    private Node _dragRange;
    private double _dragStartValue;

    // The thumb's center follows the pointer along the room the track's content box gives it: from half a thumb inside the start edge to half a
    // thumb inside the end edge, for the thumb as laid out (a styled one has the author's size). Probe: 16 px, 8 px in, for the native look.
    private InputOutcome RangeFromPointer(Node input, double x, CancellationToken ct)
    {
        double start, room, thumbWidth;
        bool rtl = false;
        StyledNode track = default, thumb = default;
        StyledNode n = _page.Styled.FindBySource(input.Index);
        if (!n.IsNull)
        {
            StyledNode container = n.FirstChild;
            track = container.IsNull || container.Kind != StyledNodeKind.SliderContainer ? default : container.FirstChild;
            thumb = track.IsNull || track.Kind != StyledNodeKind.SliderTrack ? default : track.FirstChild;
            rtl = n.Values.Direction == DirectionKind.Rtl;
        }

        if (!thumb.IsNull && thumb.Kind == StyledNodeKind.SliderThumb)
        {
            Layout.Rect tr = _queries.GetBoundingClientRect(track);
            ref readonly ComputedValues tv = ref track.Values;
            double left = tv.BorderLeftWidth + tv.PaddingLeft.Resolve(tr.Width);
            double right = tv.BorderRightWidth + tv.PaddingRight.Resolve(tr.Width);
            thumbWidth = _queries.GetBoundingClientRect(thumb).Width;
            start = tr.X + left + (thumbWidth / 2);
            room = Math.Max(1, tr.Width - left - right - thumbWidth);
        }
        else
        {
            Layout.Rect r = _queries.GetBoundingClientRect(input);
            start = r.X + 8;
            room = Math.Max(1, r.Width - 16);
        }

        double fraction = (x - start) / room;
        FormValues.RangeSpec spec = RangeOf(input);
        double value = spec.FromFraction(rtl ? 1 - fraction : fraction);
        return ChangeRange(input, value, false, ct);
    }

    // Moves the value, firing `input` when it changed and, at the end of a key press, `change`.
    private InputOutcome ChangeRange(Node input, double value, bool fireChange, CancellationToken ct)
    {
        InputOutcome o = InputOutcome.None;
        if (!value.Equals(GetRangeValue(input)))
        {
            _page.Form.SetRangeValue(input, value);
            int n = 0;
            AddScratch(ref n, input);
            o |= ApplyFormChange(n, ct);
            FireSimple("input", true, false, input, _lastTime);
            if (fireChange)
            {
                FireSimple("change", true, false, input, _lastTime);
            }
        }

        return o;
    }

    private InputOutcome BeginRangeDrag(Node target, in PointerInput p, CancellationToken ct)
    {
        if (!IsRange(target) || IsDisabledControl(target))
        {
            return InputOutcome.None;
        }

        _dragRange = target;
        _dragStartValue = GetRangeValue(target);
        return RangeFromPointer(target, p.X, ct);
    }

    private InputOutcome ContinueRangeDrag(in PointerInput p, CancellationToken ct)
    {
        Node input = _dragRange;
        switch (p.Action)
        {
            case PointerAction.Move:
                return RangeFromPointer(input, p.X, ct);
            case PointerAction.Up:
            {
                _dragRange = default;
                InputOutcome o = RangeFromPointer(input, p.X, ct);
                if (!GetRangeValue(input).Equals(_dragStartValue))
                {
                    FireSimple("change", true, false, input, _lastTime);
                }

                return o;
            }

            case PointerAction.Cancel:
                _dragRange = default;
                return ChangeRange(input, _dragStartValue, false, ct);
            default:
                return InputOutcome.None;
        }
    }

    // Arrow keys move by one step (direction as below), Page Up and Page Down by a tenth of the range, Home and End to the ends.
    private bool TryRangeKey(string key, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        Node input = _focused;
        if (!IsRange(input) || IsDisabledControl(input))
        {
            return false;
        }

        FormValues.RangeSpec spec = RangeOf(input);
        double step = spec.Step > 0 ? spec.Step : Math.Max((spec.Max - spec.Min) / 100, 1e-9);
        double cur = GetRangeValue(input), next;
        // The arrows follow the slider's direction as Chrome's do (probed): in a horizontal slider right-to-left flips Left and Right and leaves
        // Up and Down alone; in a vertical writing mode the slider runs top to bottom, so Right and Down increase and Up decreases, and
        // right-to-left reverses only Up and Down.
        bool rtl = false, vertical = false;
        StyledNode sn = _page.Styled.FindBySource(input.Index);
        if (!sn.IsNull)
        {
            rtl = sn.Values.Direction == DirectionKind.Rtl;
            vertical = sn.Values.WritingMode != WritingModeKind.HorizontalTb;
        }

        int sign = key switch
        {
            "ArrowRight" => vertical || !rtl ? 1 : -1,
            "ArrowLeft" => vertical || !rtl ? -1 : 1,
            "ArrowUp" => vertical && !rtl ? -1 : 1,
            "ArrowDown" => vertical && !rtl ? 1 : -1,
            _ => 0,
        };
        switch (key)
        {
            case "ArrowRight":
            case "ArrowLeft":
            case "ArrowUp":
            case "ArrowDown": next = cur + (sign * step); break;
            case "PageUp": next = cur + Math.Max(step, (spec.Max - spec.Min) / 10); break;
            case "PageDown": next = cur - Math.Max(step, (spec.Max - spec.Min) / 10); break;
            case "Home": next = spec.Min; break;
            case "End": next = spec.Max; break;
            default: return false;
        }

        outcome = ChangeRange(input, spec.Snap(next), true, ct);
        return true;
    }
}

// Selects: the drop-down list and list boxes (HTML §4.10.7, §15.5.14).
public sealed partial class InteractivePage
{
    // The select an event target belongs to (the target is the select, an option, an optgroup or something inside the popup), and the option when there is one.
    private static Node SelectOfTarget(Node target, out Node option)
    {
        option = default;
        for (Node n = target; n.IsElement; n = n.Parent)
        {
            if (FocusRules.IsHtml(n, "option") && option.IsNull)
            {
                option = n;
            }
            else if (FocusRules.IsHtml(n, "select"))
            {
                return n;
            }
        }

        option = default;
        return default;
    }

    private static int IndexOfOption(Node select, Node option)
    {
        int i = 0;
        for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o), i++)
        {
            if (o.Equals(option))
            {
                return i;
            }
        }

        return -1;
    }

    private static Node OptionAt(Node select, int index)
    {
        int i = 0;
        for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o), i++)
        {
            if (i == index)
            {
                return o;
            }
        }

        return default;
    }

    private static int OptionCount(Node select)
    {
        int i = 0;
        for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o))
        {
            i++;
        }

        return i;
    }

    // The next option from `from` in a direction that can be chosen (not disabled).
    private static int NextEnabledOption(Node select, int from, int step)
    {
        int count = OptionCount(select);
        for (int i = from + step; i >= 0 && i < count; i += step)
        {
            Node o = OptionAt(select, i);
            if (!o.IsNull && !IsDisabledControl(o))
            {
                return i;
            }
        }

        return -1;
    }

    // Chrome's drop-down shows twenty rows and pages by one less.
    private const int DropdownPage = 19;

    // The option a page key goes to: so many options on, or the ends; past a disabled one in the same direction, else the last one before it.
    private static int PagedOption(Node select, int from, int by)
    {
        int count = OptionCount(select);
        if (count == 0)
        {
            return -1;
        }

        int step = by > 0 ? 1 : -1;
        int target = (int)Math.Clamp((long)from + by, 0, count - 1);
        int next = NextEnabledOption(select, target - step, step);
        return next >= 0 ? next : NextEnabledOption(select, target, -step);
    }

    private InputOutcome Rebuild(CancellationToken ct, [System.Runtime.CompilerServices.CallerMemberName] string reason = "")
    {
        FeedTemporalValues();
        _motionNow = Math.Max(_motionNow, _lastTime);
        _page = Rebuilt(_page, CurrentView(), reason, ct);
        if (!_focused.IsNull)
        {
            // The rebuilt page's tree starts without the focus marks; put them back for readers of the tree's states.
            MirrorFocusState(_focused, true, _focusVisible);
        }

        _hits = NewHitTester(_page);
        _queries = new LayoutQueries(_page, _hits, this);
        _generation++;
        return InputOutcome.Relaid;
    }

    // The host's own picker, when it takes the request (see IFormHost.RequestSelect).
    private bool HostTakesSelect(Node select, bool multiple)
    {
        if (FormHost is not { } host)
        {
            return false;
        }

        var options = new List<SelectPickerOption>();
        int first = GetSelectedIndex(select), i = 0;
        for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o), i++)
        {
            // A drop-down always shows an option (HTML §4.10.7 selectedness setting algorithm), even when none is marked selected.
            bool on = multiple ? IsOptionSelectedCore(o) : i == first;

            Node group = DocumentSnapshots.Current(o).Parent;
            string? groupLabel = !group.IsNull && FocusRules.IsHtml(group, "optgroup") ? DocumentSnapshots.Attr(group, "label") ?? string.Empty : null;
            string? valueAttr = DocumentSnapshots.Attr(o, "value");
            string label = HtmlFrontEnd.OptionLabel(o);
            options.Add(new SelectPickerOption(label, valueAttr ?? label, IsDisabledControl(o), groupLabel, on));
        }

        return host.RequestSelect(new SelectPickerRequest(select, multiple, [.. options], first, _queries.GetBoundingClientRect(select)));
    }

    /// <summary>
    /// Gives a <c>select</c> the options the user chose (the answer to <see cref="IFormHost.RequestSelect"/>): exactly those become selected, and
    /// <c>input</c> then <c>change</c> fire when the selection differs. A disabled option, a number out of range or a second number for a select
    /// without <c>multiple</c> (only the first number counts) is ignored.
    /// </summary>
    /// <param name="select">A <c>select</c> element.</param>
    /// <param name="indices">Positions in <see cref="SelectPickerRequest.Options"/> of the chosen options.</param>
    /// <param name="cancellationToken">Cancels the restyle.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome ChooseSelectOptions(Node select, ReadOnlySpan<int> indices, CancellationToken cancellationToken = default)
    {
        select = Renode(select);
        if (select.IsNull || !FocusRules.IsHtml(select, "select") || IsDisabledControl(select))
        {
            return InputOutcome.None;
        }

        bool multiple = FocusRules.HasAttribute(select, "multiple");
        int n = 0, i = 0;
        bool changed = false;
        if (!multiple)
        {
            // One option: the first number. An option that is missing or disabled changes nothing.
            if (indices.Length == 0 || indices[0] < 0 || indices[0] >= OptionCount(select) || IsDisabledControl(OptionAt(select, indices[0])))
            {
                return InputOutcome.None;
            }

            if (!SelectCore(select, indices[0], ref n))
            {
                return InputOutcome.None;
            }

            InputOutcome one = ApplyFormChange(n, cancellationToken);
            FireInputThenChange(select);
            return one;
        }

        for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o), i++)
        {
            // A disabled option keeps the state it has: the user could not have changed it.
            bool want = IsOptionSelectedCore(o);
            if (!IsDisabledControl(o))
            {
                want = false;
                foreach (int k in indices)
                {
                    if (k == i)
                    {
                        want = true;
                        break;
                    }
                }
            }

            if (IsOptionSelectedCore(o) != want)
            {
                _page.Form.SetSelected(o, want);
                AddScratch(ref n, o);
                changed = true;
            }
        }

        if (!changed)
        {
            return InputOutcome.None;
        }

        AddScratch(ref n, select);
        InputOutcome outcome = ApplyFormChange(n, cancellationToken);
        FireInputThenChange(select);
        return outcome;
    }

    private InputOutcome OpenDropdown(Node select, CancellationToken ct)
    {
        if (_page.Form.IsOpen(select) || IsDisabledControl(select))
        {
            return InputOutcome.None;
        }

        if (HostTakesSelect(select, false))
        {
            return InputOutcome.None;
        }

        _page.Form.SetOpen(select, true);
        int sel = GetSelectedIndex(select);
        _page.Form.SetHighlight(sel >= 0 ? OptionAt(select, sel) : default);
        InputOutcome opened = Rebuild(ct);
        if (ListNeedsFlip(select))
        {
            _page.Form.PopupAbove = true;
            opened |= Rebuild(ct);
        }

        return opened;
    }

    // The list opens below its select; when that runs past the bottom of the viewport and there is more room above, it opens above.
    private bool ListNeedsFlip(Node select)
    {
        int count = OptionCount(select);
        if (count == 0)
        {
            return false;
        }

        Layout.Rect box = _queries.GetBoundingClientRect(select);
        Layout.Rect first = _queries.GetBoundingClientRect(OptionAt(select, 0));
        Layout.Rect last = _queries.GetBoundingClientRect(OptionAt(select, count - 1));
        double height = Math.Min(300, (last.Y + last.Height) - first.Y + 2);
        double below = ViewportHeight - (box.Y + box.Height) - 1, above = box.Y - 1;
        return height > below && above > below;
    }

    private InputOutcome CloseDropdown(CancellationToken ct)
    {
        int open = _page.Form.OpenIndex;
        if (open < 0)
        {
            return InputOutcome.None;
        }

        _page.Form.SetOpen(_page.Document.GetNode(open), false);
        return Rebuild(ct);
    }

    // Moves the highlight inside the open popup, restyling the two options involved.
    private InputOutcome Highlight(Node select, Node option, CancellationToken ct)
    {
        // The option may come from before a listener committed (the `change` that choosing it fired): its node is of the numbering the
        // page has left, and the cascade only takes nodes of the current one.
        option = Renode(option);
        int old = _page.Form.HighlightIndex;
        if (option.IsNull || old == option.Index)
        {
            return InputOutcome.None;
        }

        int n = 0;
        if (old >= 0)
        {
            AddScratch(ref n, _page.Document.GetNode(old));
        }

        _page.Form.SetHighlight(option);
        AddScratch(ref n, option);
        return ApplyFormChange(n, ct);
    }

    // After a click that no listener canceled: open or close a drop-down, or choose an option.
    private InputOutcome SelectActivation(Node target, CancellationToken ct)
    {
        Node select = SelectOfTarget(target, out Node option);
        if (select.IsNull || IsDisabledControl(select) || (!option.IsNull && IsDisabledControl(option)))
        {
            return InputOutcome.None;
        }

        InputOutcome o = InputOutcome.None;
        if (!IsMultipleOrList(select))
        {
            if (!_page.Form.IsOpen(select))
            {
                return OpenDropdown(select, ct);
            }

            if (!option.IsNull)
            {
                o |= ChooseOption(select, IndexOfOption(select, option), ct);
            }

            return o | CloseDropdown(ct);
        }

        if (option.IsNull)
        {
            return InputOutcome.None;
        }

        bool multiple = FocusRules.HasAttribute(select, "multiple");
        if (multiple && (_lastModifiers & (KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Meta)) == 0 && HostTakesSelect(select, true))
        {
            return InputOutcome.None;
        }

        int clicked = IndexOfOption(select, option);
        if (multiple && (_lastModifiers & KeyModifiers.Shift) != 0)
        {
            // A shift-click selects the range from the anchor to the clicked option (the anchor stays), keeping the rest with Ctrl.
            int anchor = _listAnchorSelect == select.Index && _listAnchor >= 0 ? _listAnchor : Math.Max(0, GetSelectedIndex(select));
            return RangeSelect(select, anchor, clicked, (_lastModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0, ct);
        }

        _listAnchor = clicked;
        _listAnchorSelect = select.Index;
        bool toggle = multiple && (_lastModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (toggle)
        {
            int n = 0;
            _page.Form.SetSelected(option, !IsOptionSelectedCore(option));
            AddScratch(ref n, select);
            AddScratch(ref n, option);
            o |= ApplyFormChange(n, ct);
            FireInputThenChange(select);
            return o;
        }

        return ChooseOption(select, IndexOfOption(select, option), ct);
    }

    // The options from `a` to `b` (inclusive, either order) become the selection; with `keep` the options already selected stay selected.
    private InputOutcome RangeSelect(Node select, int a, int b, bool keep, CancellationToken ct)
    {
        int lo = Math.Min(a, b), hi = Math.Max(a, b), n = 0, i = 0;
        bool changed = false;
        for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o), i++)
        {
            bool want = (i >= lo && i <= hi && !IsDisabledControl(o)) || (keep && IsOptionSelectedCore(o));
            if (IsOptionSelectedCore(o) != want)
            {
                _page.Form.SetSelected(o, want);
                AddScratch(ref n, o);
                changed = true;
            }
        }

        if (!changed)
        {
            return InputOutcome.None;
        }

        AddScratch(ref n, select);
        InputOutcome outcome = ApplyFormChange(n, ct);
        FireInputThenChange(select);
        return outcome;
    }

    private int _listAnchor = -1;
    private int _listAnchorSelect = -1;
    private int _listFocus = -1;
    private readonly char[] _typeAhead = new char[32];
    private int _typeAheadLength;
    private double _typeAheadTime = double.NegativeInfinity;

    // Type-ahead (HTML §4.10.7 and what Chrome does): printable keys typed within a second of each other form a prefix; the first enabled
    // option whose label starts with it (ignoring case) is chosen, starting from the current one. Typing one letter repeatedly cycles
    // through the options that start with it.
    private bool TypeAhead(Node select, string key, bool open, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        bool continuing = _lastTime - _typeAheadTime <= 1000 && _typeAheadLength > 0;
        if (key.Length != 1 || char.IsControl(key[0]) || (key[0] == ' ' && !continuing))
        {
            return false;
        }

        if (!continuing)
        {
            _typeAheadLength = 0;
        }

        _typeAheadTime = _lastTime;
        if (_typeAheadLength < _typeAhead.Length)
        {
            _typeAhead[_typeAheadLength++] = char.ToLowerInvariant(key[0]);
        }

        bool same = true;
        for (int k = 1; k < _typeAheadLength; k++)
        {
            same &= _typeAhead[k] == _typeAhead[0];
        }

        ReadOnlySpan<char> prefix = same ? _typeAhead.AsSpan(0, 1) : _typeAhead.AsSpan(0, _typeAheadLength);
        int count = OptionCount(select);
        int current = open && _page.Form.HighlightIndex >= 0 ? IndexOfOption(select, _page.Document.GetNode(_page.Form.HighlightIndex)) : GetSelectedIndex(select);
        int start = same ? current + 1 : Math.Max(current, 0);
        for (int k = 0; k < count; k++)
        {
            int idx = (((start + k) % count) + count) % count;
            Node o = OptionAt(select, idx);
            if (o.IsNull || IsDisabledControl(o) || !HtmlFrontEnd.OptionLabel(o).AsSpan().TrimStart().StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            outcome = open ? Highlight(select, o, ct) : ChooseOption(select, idx, ct);
            return true;
        }

        return true;
    }

    // In the open list the arrow keys, Home and End select the option they land on as well as highlight it (Chrome on Linux), so Escape
    // closes with that option still selected.
    private InputOutcome MoveInOpenList(Node select, int index, CancellationToken ct) =>
        ChooseOption(select, index, ct) | Highlight(select, OptionAt(select, index), ct);

    // Selects an option as the user does: the selection changes, then `input` and `change` fire when it did.
    private InputOutcome ChooseOption(Node select, int index, CancellationToken ct)
    {
        int n = 0;
        if (index < 0 || !SelectCore(select, index, ref n))
        {
            return InputOutcome.None;
        }

        InputOutcome o = ApplyFormChange(n, ct);
        FireInputThenChange(select);
        return o;
    }

    // A press outside an open drop-down closes it.
    private InputOutcome CloseDropdownOnOutsidePress(Node target, CancellationToken ct)
    {
        int open = _page.Form.OpenIndex;
        if (open < 0)
        {
            return InputOutcome.None;
        }

        Node select = SelectOfTarget(target, out _);
        return !select.IsNull && select.Index == open ? InputOutcome.None : CloseDropdown(ct);
    }

    // The pointer over an option of the open popup highlights it.
    private InputOutcome HighlightUnderPointer(Node target, CancellationToken ct)
    {
        int open = _page.Form.OpenIndex;
        if (open < 0)
        {
            return InputOutcome.None;
        }

        Node select = SelectOfTarget(target, out Node option);
        return !select.IsNull && select.Index == open && !option.IsNull && !IsDisabledControl(option) ? Highlight(select, option, ct) : InputOutcome.None;
    }

    // Keys on a focused select (HTML §4.10.7, and what Chrome does): arrows change the choice of a closed drop-down, Space and Alt+Down
    // open it; in the open list arrows move the highlight, Enter and Space choose it and Escape closes the list.
    private bool TrySelectKey(string key, string shortcutKey, KeyModifiers mods, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        Node select = _focused;
        if (!FocusRules.IsHtml(select, "select") || IsDisabledControl(select))
        {
            return false;
        }

        bool alt = mods == KeyModifiers.Alt;
        bool shift = (mods & KeyModifiers.Shift) != 0;
        bool command = (mods & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (command || (mods & KeyModifiers.Alt) != 0 && !alt)
        {
            if (command && shortcutKey is "a" or "A" && FocusRules.HasAttribute(select, "multiple"))
            {
                outcome = RangeSelect(select, 0, OptionCount(select) - 1, false, ct);
                return true;
            }

            return false;
        }

        bool list = IsMultipleOrList(select);
        bool open = _page.Form.IsOpen(select);
        int count = OptionCount(select);
        if (count == 0 && !open)
        {
            return key is " " or "ArrowDown" or "ArrowUp";
        }

        int sel = GetSelectedIndex(select);
        if (!alt && TypeAhead(select, key, open, ct, out InputOutcome typed))
        {
            outcome = typed;
            return true;
        }

        if (shift && !open && FocusRules.HasAttribute(select, "multiple") && key is "ArrowDown" or "ArrowUp")
        {
            // Shift+arrow extends the selection from the anchor.
            int from = _listFocus >= 0 && _listAnchorSelect == select.Index ? _listFocus : Math.Max(sel, 0);
            int next = NextEnabledOption(select, from, key == "ArrowDown" ? 1 : -1);
            if (next >= 0)
            {
                if (_listAnchorSelect != select.Index || _listAnchor < 0)
                {
                    _listAnchor = Math.Max(sel, 0);
                    _listAnchorSelect = select.Index;
                }

                _listFocus = next;
                outcome = RangeSelect(select, _listAnchor, next, false, ct);
            }

            return true;
        }

        _listFocus = -1;
        if (open)
        {
            Node hl = _page.Form.HighlightIndex >= 0 ? _page.Document.GetNode(_page.Form.HighlightIndex) : default;
            int hi = hl.IsNull ? sel : IndexOfOption(select, hl);
            switch (key)
            {
                case "ArrowDown":
                case "ArrowRight":
                {
                    int next = NextEnabledOption(select, hi, 1);
                    outcome = next >= 0 ? MoveInOpenList(select, next, ct) : InputOutcome.None;
                    return true;
                }

                case "ArrowUp":
                case "ArrowLeft":
                {
                    int next = NextEnabledOption(select, hi, -1);
                    outcome = next >= 0 ? MoveInOpenList(select, next, ct) : InputOutcome.None;
                    return true;
                }

                case "PageDown":
                case "PageUp":
                {
                    int next = PagedOption(select, hi, key == "PageDown" ? DropdownPage : -DropdownPage);
                    outcome = next >= 0 ? MoveInOpenList(select, next, ct) : InputOutcome.None;
                    return true;
                }

                case "Home":
                {
                    int next = NextEnabledOption(select, -1, 1);
                    outcome = next >= 0 ? MoveInOpenList(select, next, ct) : InputOutcome.None;
                    return true;
                }

                case "End":
                {
                    int next = NextEnabledOption(select, count, -1);
                    outcome = next >= 0 ? MoveInOpenList(select, next, ct) : InputOutcome.None;
                    return true;
                }

                case "Enter":
                case " ":
                    outcome = (hi >= 0 ? ChooseOption(select, hi, ct) : InputOutcome.None) | CloseDropdown(ct);
                    return true;
                case "Escape":
                    outcome = CloseDropdown(ct);
                    return true;
                default:
                    return false;
            }
        }

        switch (key)
        {
            case " " when !list:
                outcome = OpenDropdown(select, ct);
                return true;
            case "ArrowDown" when alt && !list:
                outcome = OpenDropdown(select, ct);
                return true;
            case "F4" when !list:
                outcome = OpenDropdown(select, ct);
                return true;
            case "ArrowDown":
            case "ArrowRight":
            {
                int next = NextEnabledOption(select, sel, 1);
                outcome = next >= 0 ? ChooseOption(select, next, ct) : InputOutcome.None;
                return true;
            }

            case "ArrowUp":
            case "ArrowLeft":
            {
                int next = NextEnabledOption(select, sel < 0 ? count : sel, -1);
                outcome = next >= 0 ? ChooseOption(select, next, ct) : InputOutcome.None;
                return true;
            }

            case "PageDown":
            case "PageUp":
            {
                // A list box pages by one row less than it shows, a closed drop-down by three options, as in Chrome.
                int page = list && int.TryParse(DocumentSnapshots.Attr(select, "size"), out int size) && size > 1 ? size - 1 : 3;
                int next = PagedOption(select, sel, key == "PageDown" ? page : -page);
                outcome = next >= 0 && next != sel ? ChooseOption(select, next, ct) : InputOutcome.None;
                return true;
            }

            case "Home":
            {
                int next = NextEnabledOption(select, -1, 1);
                outcome = next >= 0 ? ChooseOption(select, next, ct) : InputOutcome.None;
                return true;
            }

            case "End":
            {
                int next = NextEnabledOption(select, count, -1);
                outcome = next >= 0 ? ChooseOption(select, next, ct) : InputOutcome.None;
                return true;
            }

            default:
                return false;
        }
    }
}
