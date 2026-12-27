using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// The formatting and block commands of the execCommand draft, run as editing-host edits.
public sealed partial class InteractivePage
{
    private readonly EditingOverrides _editing = new();

    private static string CommandInputType(string command) => command switch
    {
        "bold" => "formatBold",
        "italic" => "formatItalic",
        "underline" => "formatUnderline",
        "strikethrough" => "formatStrikeThrough",
        "superscript" => "formatSuperscript",
        "subscript" => "formatSubscript",
        "forecolor" => "formatFontColor",
        "backcolor" or "hilitecolor" => "formatBackColor",
        "fontname" => "formatFontName",
        "removeformat" => "formatRemove",
        "createlink" => "insertLink",
        "justifyleft" => "formatJustifyLeft",
        "justifyright" => "formatJustifyRight",
        "justifycenter" => "formatJustifyCenter",
        "justifyfull" => "formatJustifyFull",
        "indent" => "formatIndent",
        "outdent" => "formatOutdent",
        "insertorderedlist" => "insertOrderedList",
        "insertunorderedlist" => "insertUnorderedList",
        "inserthorizontalrule" => "insertHorizontalRule",
        _ => string.Empty,
    };

    // The computed value of a node at the last style pass, with its parent's then; null for a node made or restyled since.
    private Func<MutableNode, string, (string? Own, string? Parent)?> StyledValues()
    {
        var styles = _live is not null ? new StyleSource(_live) : new StyleSource(_view);
        return (node, property) =>
        {
            Node n = SnapNode(node);
            if (n.IsNull || !n.IsElement || !string.Equals(n.GetAttribute("style"), node.GetAttribute("style"), StringComparison.Ordinal))
            {
                return null;
            }

            if (property == "white-space")
            {
                return (WhiteSpaceOfMutable(node), null);
            }

            Node parent = n.Parent;
            return (styles.GetStyle(n)?.GetComputedValue(property), !parent.IsNull && parent.IsElement ? styles.GetStyle(parent)?.GetComputedValue(property) : null);
        };
    }

    private EditingCommands NewCommands(in HostCtx c, CancellationToken ct)
    {
        HostDom dom = c.Dom;
        return new EditingCommands(_mutable!, c.Host, _editing, StyledValues(), ct)
        {
            ParagraphTag = _paragraphSeparator,
            DeleteSelection = dom.DeleteRange,
        };
    }

    private (MutableNode, int, MutableNode, int) SelectionKey() =>
        _selAnchor.IsNull || _snap is null || !_snap.Contains(_snap.ToMutable(_selAnchor))
            ? default
            : (_snap.ToMutable(_selAnchor), _selAnchorOffset, _snap.ToMutable(_selFocus), _selFocusOffset);

    // Overrides lapse when the selection moves (draft, "state override").
    private void DropStaleOverrides()
    {
        if (_editing.Any && _editing.At != SelectionKey())
        {
            _editing.Clear();
        }
    }

    private InputOutcome HostCommand(string command, string value, double time, out bool ran, CancellationToken ct)
    {
        _hostEditDepth++;
        try
        {
            return HostCommandCore(command, value, time, out ran, ct);
        }
        finally
        {
            _hostEditDepth--;
        }
    }

    private InputOutcome HostCommandCore(string command, string value, double time, out bool ran, CancellationToken ct)
    {
        ran = false;
        if (!TryHostContext(out HostCtx c) || HostIsPlain(c.HostNode))
        {
            return InputOutcome.None;
        }

        _lastTime = Math.Max(_lastTime, time);
        _goalX = double.NaN;
        string inputType = CommandInputType(command);
        MutableNode host = c.Host;
        if (!FireHostInput("beforeinput", true, inputType, null, false, c.HostNode, time, TargetRangesFor(inputType, in c)))
        {
            return InputOutcome.DefaultPrevented | FlushStates(ct);
        }

        if (!TryHostContext(out c) || !c.Host.Equals(host))
        {
            return Flush(ct);
        }

        DropStaleOverrides();
        EditingCommands commands = NewCommands(in c, ct);
        if (!commands.WithinBounds())
        {
            return FlushStates(ct);
        }

        bool backward = c.Backward;
        HostHistoryEntry? history = BeginHostHistory(host, inputType);
        DomPoint start, end;
        bool changed;
        long version = _mutable!.TreeVersion;
        commands.SetRange(c.Start, c.End);
        try
        {
            ran = commands.Run(command, value);
            start = commands.Start;
            end = commands.End;
        }
        finally
        {
            commands.Release();
        }

        changed = HasPendingChanges || _mutable.TreeVersion != version;
        InputOutcome outcome = (changed ? InputOutcome.EditChanged : InputOutcome.None) | Flush(ct);
        if (changed)
        {
            if (backward)
            {
                SetBaseAndExtent(end.Node, end.Offset, start.Node, start.Offset);
            }
            else
            {
                SetBaseAndExtent(start.Node, start.Offset, end.Node, end.Offset);
            }
        }

        _editing.At = SelectionKey();
        _hostActivity = time;
        EndHostHistory(history);
        if (changed && TryNodeOf(host, out Node hostNode) && !hostNode.IsNull)
        {
            FireHostInput("input", false, inputType, null, false, hostNode, time);
        }

        RefreshHostView(time, restart: true);
        return changed ? outcome | InputOutcome.Relaid | RevealHostCaret() | FlushStates(ct) : outcome | FlushStates(ct);
    }

    // Gives the text just inserted before the caret the styles asked for while the selection was collapsed.
    private DomPoint ApplyTypingOverrides(MutableNode host, DomPoint caret, int length, CancellationToken ct)
    {
        if (caret.Node.IsNull || caret.Node.Kind != NodeKind.Text || caret.Offset < length || length == 0)
        {
            return caret;
        }

        var commands = new EditingCommands(_mutable!, host, _editing, StyledValues(), ct) { ParagraphTag = _paragraphSeparator };
        if (!commands.WithinBounds())
        {
            return caret;
        }

        commands.SetRange(new DomPoint(caret.Node, caret.Offset - length), caret);
        try
        {
            commands.ApplyOverrides();
            return commands.End;
        }
        finally
        {
            commands.Release();
        }
    }

    // Asks the commands about the selection in its editing host; false outside one.
    private bool TryQueryCommand<T>(Func<EditingCommands, T> query, out T result)
    {
        result = default!;
        _scriptCommand++;
        bool found = TryHostContext(out HostCtx c);
        _scriptCommand--;
        if (!found || HostIsPlain(c.HostNode))
        {
            return false;
        }

        DropStaleOverrides();
        EditingCommands commands = NewCommands(in c, default);
        if (!commands.WithinBounds())
        {
            return false;
        }

        commands.SetRange(c.Start, c.End);
        try
        {
            result = query(commands);
            return true;
        }
        finally
        {
            commands.Release();
        }
    }

    /// <summary>
    /// <c>document.queryCommandIndeterm</c> (execCommand draft): whether the selection in an editing host is mixed for a formatting,
    /// justification, list or <c>formatBlock</c> command. Command names compare without regard to case.
    /// </summary>
    /// <param name="commandId">The command name.</param>
    /// <returns>False without a selection in an editing host and for every other command.</returns>
    public bool QueryCommandIndeterm(string commandId)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        string command = commandId.ToLowerInvariant();
        return TryQueryCommand(c => c.QueryIndeterminate(command), out bool result) && result;
    }
}
