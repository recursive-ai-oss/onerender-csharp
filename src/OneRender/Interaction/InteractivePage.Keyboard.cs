using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    /// <summary>
    /// Handles a key input: fires <c>keydown</c> or <c>keyup</c> at the focused element (the <c>body</c> when nothing is focused) and,
    /// when no listener cancels a key press, runs its default action: Tab and Shift+Tab move focus, Enter and Space activate buttons,
    /// links and summaries with a <c>click</c>, and the arrow, Page Up/Down, Home, End and Space keys scroll the nearest scroll container
    /// of the focused element (or of the last pressed place), then the viewport. Keys that edit text are left to the focused control.
    /// </summary>
    /// <param name="input">The key input.</param>
    /// <param name="cancellationToken">Cancels a restyle that follows.</param>
    /// <returns>What happened.</returns>
    public InputOutcome HandleKey(in KeyInput input, CancellationToken cancellationToken = default)
    {
        if (!_deferredChange.IsNull && input.Down)
        {
            FireDeferredChange();
        }

        if (!_deferredSelect.IsNull && input.Down)
        {
            FireDeferredSelect();
        }

        // Like a pointer input: a listener's commit renumbers the page, and the key's own default action still holds nodes of the numbering it started with.
        _holdReplaced++;
        InputOutcome result;
        try
        {
            result = HandleKeyCore(in input, cancellationToken);
        }
        finally
        {
            if (--_holdReplaced == 0 && _events.Depth == 0)
            {
                _replacedInDispatch.Clear();
            }
        }

        SyncScrollControls(cancellationToken);
        result |= TakeControlsOutcome();
        if (!_deferredChange.IsNull && !input.Down)
        {
            FireDeferredChange();
        }

        if (!_deferredSelect.IsNull && !input.Down)
        {
            FireDeferredSelect();
        }

        return result;
    }

    // HTML §4.10.5.2 queues the select event of a text control that took focus from the keyboard as a task, never inside the keydown that moved
    // focus. It runs when the host says the input is over (DispatchQueuedEvents), and otherwise at the keyup: a host that sends the two
    // together, with nothing between them, gets it after the keyup, as a browser does for a key pressed and released at once.
    private Node _deferredSelect;

    private void FireDeferredSelect()
    {
        Node n = Renode(_deferredSelect);
        _deferredSelect = default;
        if (!n.IsNull && _edit is not null && _editElement.Equals(n))
        {
            FireSimple("select", true, false, n, _lastTime);
        }
    }

    private InputOutcome HandleKeyCore(in KeyInput input, CancellationToken cancellationToken)
    {
        FlushPending();
        if (TryRouteKeyToFrame(in input, cancellationToken, out InputOutcome framed))
        {
            return framed;
        }

        _lastTime = input.Time;
        _lastInputWasPointer = false;
        if (_drag is { } running)
        {
            // HTML §6.11.5: device input is suppressed during a drag; Escape cancels it.
            return input.Down && input.Key == "Escape" ? EndDrag(running, running.Last, cancel: true, cancellationToken) | FlushStates(cancellationToken) : InputOutcome.None;
        }

        Node target = _focused;
        if (target.IsNull)
        {
            target = KeyFallbackTarget();
        }

        if (target.IsNull)
        {
            return InputOutcome.None;
        }

        if (TryPopupHoldsKey(in input, cancellationToken, out InputOutcome held) || TryDataListHoldsKey(in input, cancellationToken, out held))
        {
            return held | FlushStates(cancellationToken);
        }

        string key = input.Key ?? string.Empty;
        KeyboardEvent e = _ke.IsDispatching ? new KeyboardEvent("keydown") : _ke;
        bool cancelable = true;
        if (DataListPickPending(in input))
        {
            cancelable = false;
            _nonCancelableUp = true;
        }
        else if (!input.Down && _nonCancelableUp && key == "Enter")
        {
            cancelable = false;
            _nonCancelableUp = false;
        }

        bool textFollows = input.Down && input.TextFollows && !input.IsComposing && IsTypedCharacter(key)
            && ((input.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 || (input.Modifiers & KeyModifiers.Alt) != 0 && (input.Modifiers & KeyModifiers.Meta) == 0);
        if (input.Down)
        {
            _suppressText = false;
        }

        e.Reset(input.Down ? "keydown" : "keyup", true, cancelable, input.Time);
        e.Detail = 0;
        e.Key = key;
        e.Code = input.Code ?? string.Empty;
        e.Repeat = input.Repeat;
        e.IsComposing = input.IsComposing;
        e.Location = LocationOf(input.Code);
        e.KeyCode = LegacyKeys.KeyCode(in input);
        e.CharCode = 0;
        e.Modifiers = input.Modifiers;
        bool notCanceled = _events.Dispatch(e, TargetOf(target));
        InputOutcome outcome = InputOutcome.None;
        if (!notCanceled)
        {
            _suppressText = textFollows;
            return outcome | InputOutcome.DefaultPrevented | FlushStates(cancellationToken);
        }

        if (input.IsComposing)
        {
            return outcome | FlushStates(cancellationToken);
        }

        // UI Events §4.5 (keypress, deprecated but still dispatched): a key that produces a character fires keypress after keydown and before
        // the editing and activation it leads to; canceling it cancels them. Enter counts (charCode 13); Tab, Escape and the arrows do not.
        if (input.Down && (input.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
        {
            int charCode = key.Length == 1 ? key[0] : key == "Enter" ? 13 : 0;
            if (charCode != 0 && !FireKeyPress(target, in input, key, charCode))
            {
                _suppressText = textFollows;
                return outcome | InputOutcome.DefaultPrevented | FlushStates(cancellationToken);
            }
        }

        if (textFollows)
        {
            // The character arrives through InsertText; the key itself edits and activates nothing.
            return outcome | FlushStates(cancellationToken);
        }

        bool plain = (input.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
        bool shift = (input.Modifiers & KeyModifiers.Shift) != 0;
        if (input.Down && plain && key == "Tab")
        {
            if (TryPickerTab(!shift, cancellationToken, out InputOutcome tabOutcome))
            {
                return outcome | tabOutcome | FlushStates(cancellationToken);
            }

            if (TryMediaTab(!shift, out InputOutcome mediaTab))
            {
                return outcome | mediaTab | FlushStates(cancellationToken);
            }

            if (TryScrollPartTab(!shift, out InputOutcome partTab))
            {
                return outcome | partTab | FlushStates(cancellationToken);
            }

            _focusBackward = shift;
            outcome |= MoveFocus(!shift, cancellationToken);
            _focusBackward = false;
            return outcome;
        }

        if (input.Down && plain && !shift && !_focused.IsNull && IsRadio(_focused) && IsRadioArrow(key))
        {
            return outcome | MoveRadio(key is "ArrowDown" or "ArrowRight", input.Time, cancellationToken) | FlushStates(cancellationToken);
        }

        if (TryMediaKey(in input, out InputOutcome mediaOutcome))
        {
            return outcome | mediaOutcome | FlushStates(cancellationToken);
        }

        if (TryPickerKey(in input, cancellationToken, out InputOutcome pickerOutcome))
        {
            return outcome | pickerOutcome | FlushStates(cancellationToken);
        }

        if (TryCloseRequest(in input, cancellationToken, out InputOutcome closeOutcome))
        {
            return outcome | closeOutcome | FlushStates(cancellationToken);
        }

        if (TryEditKey(in input, cancellationToken, out InputOutcome editOutcome))
        {
            return outcome | editOutcome | FlushStates(cancellationToken);
        }

        if (TryHostKey(in input, cancellationToken, out InputOutcome hostOutcome))
        {
            return outcome | hostOutcome | FlushStates(cancellationToken);
        }

        if (input.Down && TryCopyPageSelection(in input, out InputOutcome copyOutcome))
        {
            return outcome | copyOutcome | FlushStates(cancellationToken);
        }

        if (input.Down && TrySelectKey(key, input.ShortcutKey, input.Modifiers, cancellationToken, out InputOutcome selectOutcome))
        {
            return outcome | selectOutcome | FlushStates(cancellationToken);
        }

        if (input.Down && plain && TryRangeKey(key, cancellationToken, out InputOutcome rangeOutcome))
        {
            return outcome | rangeOutcome | FlushStates(cancellationToken);
        }

        if (TryScrollPartKey(in input, out InputOutcome partOutcome))
        {
            return outcome | partOutcome | FlushStates(cancellationToken);
        }

        // Enter and Space click whatever modifiers are held, and the click carries them, so that the host can open a new tab.
        if (ActivationKey(key, input.Down, input.Repeat, _focused))
        {
            outcome |= Activate(_focused, input.Time, input.Modifiers);
        }
        else if (input.Down && key == "Enter" && PressesDefaultButtonOnEnter(_focused))
        {
            outcome |= PressDefaultButton(_focused, input.Time, input.Modifiers);
        }
        else if (input.Down && plain && !(!_focused.IsNull && FocusRules.IsTextEntry(_focused)))
        {
            outcome |= ScrollByKey(key, shift);
        }

        return outcome | FlushStates(cancellationToken);
    }

    // Set when a key whose text follows was cancelled: the next InsertText is that key's character and is dropped.
    private bool _suppressText;

    private bool FireKeyPress(Node target, in KeyInput input, string key, int charCode)
    {
        KeyboardEvent e = _kp.IsDispatching ? new KeyboardEvent("keypress") : _kp;
        e.Reset("keypress", true, true, input.Time);
        e.Detail = 0;
        e.Key = key;
        e.Code = input.Code ?? string.Empty;
        e.Repeat = input.Repeat;
        e.IsComposing = false;
        e.Location = LocationOf(input.Code);
        e.KeyCode = charCode;
        e.CharCode = charCode;
        e.Modifiers = input.Modifiers;
        return _events.Dispatch(e, EventTarget.Of(Renode(target)));
    }

    // UI Events §3.7.3 (KeyboardEvent.location) and the code values table: Left and Right modifiers are 1 and 2, the numeric keypad is 3.
    private static int LocationOf(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return 0;
        }

        if (code.StartsWith("Numpad", StringComparison.Ordinal))
        {
            return 3;
        }

        bool modifier = code.StartsWith("Shift", StringComparison.Ordinal) || code.StartsWith("Control", StringComparison.Ordinal)
            || code.StartsWith("Alt", StringComparison.Ordinal) || code.StartsWith("Meta", StringComparison.Ordinal) || code.StartsWith("OS", StringComparison.Ordinal);
        if (modifier && code.EndsWith("Left", StringComparison.Ordinal))
        {
            return 1;
        }

        if (modifier && code.EndsWith("Right", StringComparison.Ordinal))
        {
            return 2;
        }

        return 0;
    }

    private static bool IsRadioArrow(string key) => key is "ArrowDown" or "ArrowUp" or "ArrowLeft" or "ArrowRight";

    // HTML "radio button group": arrow keys move to the next (Down/Right) or previous (Up/Left) enabled button of the group, wrapping, and
    // check it with a synthetic click, as activating it would. The key's default scroll is suppressed.
    private InputOutcome MoveRadio(bool forward, double time, CancellationToken ct)
    {
        List<Node> group = RadioGroup(_focused);
        int at = group.FindIndex(r => r.Equals(_focused));
        for (int step = 1; step < group.Count; step++)
        {
            Node r = group[((at + (forward ? step : group.Count - step)) % group.Count)];
            if (IsFocusableNode(r))
            {
                InputOutcome o = SetFocus(r, FocusReason.Keyboard, scroll: true);
                return o | Activate(r, time);
            }
        }

        return InputOutcome.None;
    }

    // The body is where key events go when nothing has focus (HTML: the focused area of the document is the document itself).
    private Node KeyFallbackTarget()
    {
        Node root = _page.Document.DocumentElement;
        for (Node c = root.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (FocusRules.IsHtml(c, "body"))
            {
                return c;
            }
        }

        return root;
    }

    // Enter on links, buttons and summaries activates on key down; Space on buttons and summaries on key up (HTML §4.10.5, §4.11.1). Which keys
    // activate is the browser's choice: as in Chrome, a held Enter clicks a button again with every repeat, but follows a link only once.
    private bool ActivationKey(string key, bool down, bool repeat, Node focused)
    {
        if (focused.IsNull)
        {
            return false;
        }

        bool link = (FocusRules.IsHtml(focused, "a") && FocusRules.HasAttribute(focused, "href")) || FocusRules.IsSvgLink(focused);
        bool button = FocusRules.IsHtml(focused, "button") || FocusRules.IsHtml(focused, "summary") || IsButtonInput(focused) || IsFileInput(focused) || IsColorInput(focused);
        if (key == "Enter" && down)
        {
            return (link && !repeat) || button;
        }

        // Space on a radio button that is already checked does nothing, not even a click, as in Chrome.
        return key == " " && !down && (button || (IsCheckable(focused) && !(IsRadio(focused) && IsChecked(focused))));
    }

    private static bool IsButtonInput(Node n)
    {
        if (!FocusRules.IsHtml(n, "input") || !FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> t))
        {
            return false;
        }

        return t.Equals("button", StringComparison.OrdinalIgnoreCase) || t.Equals("submit", StringComparison.OrdinalIgnoreCase)
            || t.Equals("reset", StringComparison.OrdinalIgnoreCase) || t.Equals("image", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCheckable(Node n) =>
        FocusRules.IsHtml(n, "input") && FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> t)
        && (t.Equals("checkbox", StringComparison.OrdinalIgnoreCase) || t.Equals("radio", StringComparison.OrdinalIgnoreCase));

    // A keyboard-synthesized click has no pointer position (detail 0), as HTML's "fire a synthetic pointer event" says.
    private InputOutcome Activate(Node target, double time, KeyModifiers modifiers = KeyModifiers.None)
    {
        var p = new PointerInput { Action = PointerAction.Up, X = 0, Y = 0, Button = 0, Buttons = MouseButtons.None, Modifiers = modifiers, Time = time };
        PointerEvent e = _pc.IsDispatching ? new PointerEvent("click", true, true) : _pc;
        e.Reset("click", true, true, time);
        FillMouse(e, in p, 0, default);
        e.PointerId = -1;
        e.PointerType = string.Empty;
        e.IsPrimary = false;
        e.Pressure = 0;
        InputOutcome outcome = InputOutcome.None;
        DispatchClick(target, e, ref outcome, default);
        return outcome;
    }

    private InputOutcome ScrollByKey(string key, bool shift)
    {
        double line = _io.LineScrollPixels;
        double dx = 0, dy = 0;
        bool page = false;
        switch (key)
        {
            case "ArrowDown": dy = line; break;
            case "ArrowUp": dy = -line; break;
            case "ArrowRight": dx = line; break;
            case "ArrowLeft": dx = -line; break;
            case "PageDown": dy = 1; page = true; break;
            case "PageUp": dy = -1; page = true; break;
            case " ": dy = shift ? -1 : 1; page = true; break;
            case "Home": dy = -1e9; break;
            case "End": dy = 1e9; break;
            default: return InputOutcome.None;
        }

        // Start from the focused element, else from the last place the user pressed, else from the viewport.
        Node from = !_focused.IsNull ? _focused : _navigationStart;
        int start = from.IsNull ? -1 : ScrollFragmentOf(from);
        return ScrollChain(start, dx, dy, page, SnapKind.Directional) ? InputOutcome.Scrolled | RefreshHover() : InputOutcome.None;
    }
}
