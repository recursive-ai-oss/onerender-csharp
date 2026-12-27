using OneRender.Forms;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Undo, redo and execCommand for editing hosts (HTML §6.8, UI Events / Input Events Level 2 §5). The history is the host's own: each edit
// keeps the host's markup and the selection from before and after it, and undo or redo writes one of them back. A page that edits with its
// own model cancels the history* beforeinput event and never reaches this code. An edit made by anything but the host's keys (a script) is
// detected by comparing the markup, and ends the history instead of restoring a stale copy.
public sealed partial class InteractivePage
{
    private const int MaxHostHistory = 100;
    private const int MaxHostHistoryChars = 1 << 20;

    private readonly record struct HostSel(int[]? Anchor, int AnchorOffset, int[]? Focus, int FocusOffset);

    private sealed class HostHistoryEntry(MutableNode host, string type, string before, HostSel beforeSel)
    {
        public MutableNode Host { get; } = host;

        public string Type { get; } = type;

        public string Before { get; } = before;

        public HostSel BeforeSel { get; } = beforeSel;

        public string After { get; set; } = string.Empty;

        public HostSel AfterSel { get; set; }
    }

    private readonly List<HostHistoryEntry> _undoStack = [];
    private readonly List<HostHistoryEntry> _redoStack = [];
    private HostHistoryEntry? _compEntry;

    private static int[]? PathFrom(MutableNode node, MutableNode host)
    {
        if (node.IsNull)
        {
            return null;
        }

        var steps = new List<int>();
        MutableNode n = node;
        for (int guard = 0; !n.Equals(host); guard++)
        {
            if (n.IsNull || guard > 100_000)
            {
                return null;
            }

            steps.Add(HostDom.IndexOf(n));
            n = n.Parent;
        }

        steps.Reverse();
        return [.. steps];
    }

    private static DomPoint Resolve(MutableNode host, int[]? path, int offset)
    {
        MutableNode n = host;
        if (path is not null)
        {
            foreach (int i in path)
            {
                MutableNode c = HostDom.ChildAt(n, i);
                if (c.IsNull)
                {
                    break;
                }

                n = c;
            }
        }

        return new DomPoint(n, Math.Clamp(offset, 0, HostDom.Length(n)));
    }

    private HostSel TakeHostSelection(MutableNode host)
    {
        if (_selAnchor.IsNull || _selFocus.IsNull || _snap is null || !_snap.Contains(_snap.ToMutable(_selAnchor)) || !_snap.Contains(_snap.ToMutable(_selFocus)))
        {
            return default;
        }

        int[]? a = PathFrom(_snap.ToMutable(_selAnchor), host), f = PathFrom(_snap.ToMutable(_selFocus), host);
        return a is null || f is null ? default : new HostSel(a, _selAnchorOffset, f, _selFocusOffset);
    }

    // The entry for an edit about to be made at the host, or null when the host is too large to keep copies of.
    private HostHistoryEntry? BeginHostHistory(MutableNode host, string inputType)
    {
        string html = host.GetHtml();
        if (html.Length > MaxHostHistoryChars)
        {
            _undoStack.Clear();
            _redoStack.Clear();
            return null;
        }

        return new HostHistoryEntry(host, inputType, html, TakeHostSelection(host));
    }

    // Records the edit once the page shows it. Typing in a row at one host is one step, as in browsers.
    private void EndHostHistory(HostHistoryEntry? e)
    {
        if (e is null)
        {
            return;
        }

        string html = e.Host.GetHtml();
        if (string.Equals(html, e.Before, StringComparison.Ordinal))
        {
            return;
        }

        e.After = html;
        e.AfterSel = TakeHostSelection(e.Host);
        _redoStack.Clear();
        if (_undoStack.Count > 0 && e.Type == "insertText")
        {
            HostHistoryEntry last = _undoStack[^1];
            if (last.Type == "insertText" && last.Host.Equals(e.Host) && string.Equals(last.After, e.Before, StringComparison.Ordinal))
            {
                last.After = e.After;
                last.AfterSel = e.AfterSel;
                return;
            }
        }

        _undoStack.Add(e);
        if (_undoStack.Count > MaxHostHistory)
        {
            _undoStack.RemoveAt(0);
        }
    }

    private static bool HasHostHistory(List<HostHistoryEntry> from, MutableNode host)
    {
        for (int i = from.Count - 1; i >= 0; i--)
        {
            if (!from[i].Host.IsStale && from[i].Host.Equals(host))
            {
                return true;
            }
        }

        return false;
    }

    private InputOutcome HostHistoryStep(bool redo, double time, CancellationToken ct)
    {
        _hostEditDepth++;
        try
        {
            return HostHistoryStepCore(redo, time, ct);
        }
        finally
        {
            _hostEditDepth--;
        }
    }

    private InputOutcome HostHistoryStepCore(bool redo, double time, CancellationToken ct)
    {
        if (!TryHostContext(out HostCtx c))
        {
            return InputOutcome.None;
        }

        _lastTime = Math.Max(_lastTime, time);
        _goalX = double.NaN;
        string type = redo ? "historyRedo" : "historyUndo";
        // Asked only when the host has a step to undo or redo, as browsers do: with an empty history nothing is fired and no edit follows.
        if (!HasHostHistory(redo ? _redoStack : _undoStack, c.Host))
        {
            return InputOutcome.None;
        }

        // The range is the selection the step will act around (Input Events 2 leaves it to the user agent; browsers report the selection).
        StaticRange[]? ranges = c.Start.Node.IsNull || c.End.Node.IsNull ? null : new StaticRange[] { new(new BoundaryPoint(c.Start.Node, c.Start.Offset), new BoundaryPoint(c.End.Node, c.End.Offset)) };
        if (!FireHostInput("beforeinput", true, type, null, false, c.HostNode, time, ranges))
        {
            return InputOutcome.DefaultPrevented | FlushStates(ct);
        }

        if (!TryHostContext(out c))
        {
            return Flush(ct);
        }

        List<HostHistoryEntry> from = redo ? _redoStack : _undoStack, to = redo ? _undoStack : _redoStack;
        int at = -1;
        for (int i = from.Count - 1; i >= 0; i--)
        {
            if (from[i].Host.IsStale)
            {
                from.RemoveAt(i);
                continue;
            }

            if (from[i].Host.Equals(c.Host))
            {
                at = i;
                break;
            }
        }

        if (at < 0)
        {
            return InputOutcome.None;
        }

        HostHistoryEntry e = from[at];
        string expect = redo ? e.Before : e.After, target = redo ? e.After : e.Before;
        if (!string.Equals(c.Host.GetHtml(), expect, StringComparison.Ordinal))
        {
            _undoStack.Clear();
            _redoStack.Clear();
            return InputOutcome.None;
        }

        from.RemoveAt(at);
        to.Add(e);
        MutableNode host = c.Host;
        host.SetInnerHtml(target);
        HostSel sel = redo ? e.AfterSel : e.BeforeSel;
        _hostActivity = time;
        InputOutcome outcome = InputOutcome.EditChanged | Flush(ct);
        if (sel.Anchor is not null && sel.Focus is not null)
        {
            DomPoint a = Resolve(host, sel.Anchor, sel.AnchorOffset), f = Resolve(host, sel.Focus, sel.FocusOffset);
            SetBaseAndExtent(a.Node, a.Offset, f.Node, f.Offset);
        }
        else
        {
            CollapseSelection(host, 0);
        }

        if (TryNodeOf(host, out Node hostNode) && !hostNode.IsNull)
        {
            FireHostInput("input", false, type, null, false, hostNode, time);
        }

        RefreshHostView(time, restart: true);
        return outcome | InputOutcome.Relaid | RevealHostCaret() | FlushStates(ct);
    }

    /// <summary>
    /// <c>document.execCommand</c> for the commands editors still call (UI Events execCommand draft): <c>insertText</c> (with
    /// <paramref name="value"/>, where a line feed makes a paragraph), <c>insertHTML</c>, <c>insertImage</c> (with the address as <paramref name="value"/>), <c>defaultParagraphSeparator</c> (<c>div</c> or <c>p</c>, anywhere on the page), <c>delete</c>, <c>forwardDelete</c>, <c>insertParagraph</c>, <c>insertLineBreak</c>, <c>selectAll</c>,
    /// <c>undo</c>, <c>redo</c>, <c>styleWithCSS</c>, the inline formatting commands <c>bold</c>, <c>italic</c>, <c>underline</c>, <c>strikeThrough</c>, <c>superscript</c>, <c>subscript</c>, <c>foreColor</c>, <c>backColor</c>, <c>hiliteColor</c>, <c>fontName</c>, <c>fontSize</c>, <c>createLink</c>, <c>unlink</c> and <c>removeFormat</c>, and the block commands <c>justifyLeft</c>, <c>justifyRight</c>, <c>justifyCenter</c>, <c>justifyFull</c>, <c>indent</c>, <c>outdent</c>, <c>insertOrderedList</c>, <c>insertUnorderedList</c>, <c>formatBlock</c> and <c>insertHorizontalRule</c>. Command names compare without regard to case. Editing commands act on the selection of the editing host
    /// the selection is in and run the same <c>beforeinput</c> and <c>input</c> sequence as the keys.
    /// </summary>
    /// <param name="commandId">The command name.</param>
    /// <param name="value">The argument: the text, markup, address or element name of the commands above that take one. Null is the empty string.</param>
    /// <param name="outcome">What changed on the page, as for a key.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <remarks>A formatting or block command does nothing in a host of more than 10,000 nodes or 200 levels.</remarks>
    /// <returns>False when the command is not supported, the selection is not in an editing host (except <c>selectAll</c>), a listener canceled <c>beforeinput</c>, or the command had nothing to do; true when it ran.</returns>
    public bool ExecCommand(string commandId, string? value, out InputOutcome outcome, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        // A command run by a listener of another command's events does nothing.
        if (_scriptCommand > 0)
        {
            outcome = InputOutcome.None;
            return false;
        }

        _scriptCommand++;
        try
        {
            return ExecCommandCore(commandId, value, out outcome, cancellationToken);
        }
        finally
        {
            _scriptCommand--;
        }
    }

    private bool ExecCommandCore(string commandId, string? value, out InputOutcome outcome, CancellationToken cancellationToken)
    {
        double t = _lastTime;
        outcome = InputOutcome.None;
        if (commandId.Equals("selectAll", StringComparison.OrdinalIgnoreCase))
        {
            if (TryHostContext(out HostCtx c))
            {
                outcome = SelectAllInHost(c);
                return true;
            }

            if (_mutable is null)
            {
                return false;
            }

            FlushPending();
            outcome = SelectAllChildren(_page.Document.DocumentElement) ? InputOutcome.EditChanged : InputOutcome.None;
            return outcome != InputOutcome.None;
        }

        if (commandId.Equals("defaultParagraphSeparator", StringComparison.OrdinalIgnoreCase))
        {
            return SetParagraphSeparator(value);
        }

        if (commandId.Equals("insertText", StringComparison.OrdinalIgnoreCase))
        {
            // A focused text control is what the command is about, also where it is marked as an editing host.
            outcome = string.IsNullOrEmpty(value) ? InputOutcome.None
                : Active() is not null ? RunEdit(s => s.Insert(_editHost!, value, "insertText", value, TextEditor.EditKind.Typing, t), t, cancellationToken)
                : HostInsertCommandText(value, t, cancellationToken);
        }
        else if (commandId.Equals("insertHTML", StringComparison.OrdinalIgnoreCase))
        {
            outcome = HostInsertHtml(value ?? string.Empty, t, cancellationToken);
        }
        else if (commandId.Equals("insertImage", StringComparison.OrdinalIgnoreCase))
        {
            outcome = string.IsNullOrEmpty(value) ? InputOutcome.None : HostInsertImage(value, t, cancellationToken);
        }
        else if (commandId.Equals("delete", StringComparison.OrdinalIgnoreCase) || commandId.Equals("forwardDelete", StringComparison.OrdinalIgnoreCase))
        {
            // The command runs, as browsers report it, also where nothing lies in its direction.
            bool host = TryHostContext(out _);
            outcome = HostDelete(commandId.Length > "delete".Length, false, t, cancellationToken);
            return host && (outcome & InputOutcome.DefaultPrevented) == 0;
        }
        else if (commandId.Equals("insertParagraph", StringComparison.OrdinalIgnoreCase))
        {
            outcome = HostInsertParagraph(t, cancellationToken);
        }
        else if (commandId.Equals("insertLineBreak", StringComparison.OrdinalIgnoreCase))
        {
            outcome = HostInsertLineBreak(t, cancellationToken);
        }
        else if (commandId.Equals("styleWithCSS", StringComparison.OrdinalIgnoreCase))
        {
            _editing.StyleWithCss = !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
            return true;
        }
        else if (commandId.ToLowerInvariant() is { } command && (EditingCommands.IsInlineCommand(command) || EditingCommands.IsBlockCommand(command)))
        {
            outcome = HostCommand(command, value ?? string.Empty, t, out bool ran, cancellationToken);
            return ran && (outcome & InputOutcome.DefaultPrevented) == 0;
        }
        else if (commandId.Equals("undo", StringComparison.OrdinalIgnoreCase))
        {
            outcome = HostHistoryStep(false, t, cancellationToken);
        }
        else if (commandId.Equals("redo", StringComparison.OrdinalIgnoreCase))
        {
            outcome = HostHistoryStep(true, t, cancellationToken);
        }

        return outcome != InputOutcome.None && (outcome & InputOutcome.DefaultPrevented) == 0;
    }

    /// <summary><see cref="ExecCommand(string, string?, out InputOutcome, CancellationToken)"/> without the outcome, for a caller that repaints every frame.</summary>
    /// <param name="commandId">The command name.</param>
    /// <param name="value">The argument of <c>insertText</c>.</param>
    /// <returns>Whether the command ran.</returns>
    public bool ExecCommand(string commandId, string? value = null) => ExecCommand(commandId, value, out _);

    // Scrolls the containers of the host (and the viewport) the least that shows the caret line.
    private InputOutcome RevealHostCaret()
    {
        if (!TryHostContext(out HostCtx c) || !TryCaretViewportRect(HostDom.Canonical(c.Focus), out Rect r))
        {
            return InputOutcome.None;
        }

        return ScrollIntoViewCore(c.HostNode, new Rect(r.X, r.Y, Math.Max(r.Width, 1), Math.Max(r.Height, 1)));
    }
}
