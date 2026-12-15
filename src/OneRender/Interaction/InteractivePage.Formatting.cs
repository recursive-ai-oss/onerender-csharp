using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Character formatting in editing hosts (Input Events Level 2 §5.1.2: formatBold, formatItalic, formatUnderline, formatStrikeThrough,
// formatSuperscript, formatSubscript). The sequence is the one of every other edit: a cancelable beforeinput at the host whose target range is
// the selection, then the markup change unless it was canceled, then input. The history keeps the change like any edit, so undo and redo cover it.
public sealed partial class InteractivePage
{
    /// <summary>
    /// Formats the selection of the editing host the keyboard is aimed at, as a host does for Ctrl/Cmd+B, I and U (the page also runs those
    /// keys itself). Runs <c>beforeinput</c> with the matching <c>format…</c> input type and the selection as its target range; if no
    /// listener cancels it, the text of the selection is wrapped in <c>b</c>, <c>i</c>, <c>u</c>, <c>s</c>, <c>sup</c> or <c>sub</c>, or the
    /// element is taken off when every text node of the selection already has it (<c>strong</c>, <c>em</c> and <c>strike</c>/<c>del</c> count as
    /// bold, italic and strike-through), and <c>input</c> follows. Superscript and subscript replace each other. The selection stays on the same text.
    /// A collapsed selection runs <c>beforeinput</c> and changes nothing else. Plain-text hosts and a selection that is not in an editing host do nothing.
    /// </summary>
    /// <param name="format">The format to toggle.</param>
    /// <param name="time">The host's time in milliseconds for the event time stamps; 0 keeps the page's last time.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page; <see cref="InputOutcome.DefaultPrevented"/> when a listener canceled <c>beforeinput</c>.</returns>
    public InputOutcome ApplyFormat(TextFormat format, double time = 0, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(format))
        {
            throw new ArgumentOutOfRangeException(nameof(format));
        }

        return HostFormatEdit(format, time <= 0 ? _lastTime : time, cancellationToken);
    }

    private InputOutcome HostFormatEdit(TextFormat format, double time, CancellationToken ct)
    {
        _hostEditDepth++;
        try
        {
            return HostFormatEditCore(format, time, ct);
        }
        finally
        {
            _hostEditDepth--;
        }
    }

    private InputOutcome HostFormatEditCore(TextFormat format, double time, CancellationToken ct)
    {
        if (!TryHostContext(out HostCtx c) || HostIsPlain(c.HostNode))
        {
            return InputOutcome.None;
        }

        _lastTime = Math.Max(_lastTime, time);
        _goalX = double.NaN;
        string inputType = HostFormat.InputType(format);
        MutableNode host = c.Host;
        if (!FireHostInput("beforeinput", true, inputType, null, false, c.HostNode, time, TargetRangesFor(inputType, in c)))
        {
            return InputOutcome.DefaultPrevented | FlushStates(ct);
        }

        if (!TryHostContext(out c) || !c.Host.Equals(host))
        {
            return Flush(ct);
        }

        if (c.Collapsed)
        {
            return FlushStates(ct);
        }

        bool backward = c.Backward;
        HostHistoryEntry? history = BeginHostHistory(host, inputType);
        if (!HostFormat.Apply(_mutable!, host, format, c.Start, c.End, IsBlockMutable, out MutableNode first, out MutableNode last))
        {
            return FlushStates(ct);
        }

        InputOutcome outcome = InputOutcome.EditChanged | Flush(ct);
        if (!first.IsNull && !last.IsNull)
        {
            int end = last.Data.Length;
            if (backward)
            {
                SetBaseAndExtent(last, end, first, 0);
            }
            else
            {
                SetBaseAndExtent(first, 0, last, end);
            }
        }

        _hostActivity = time;
        EndHostHistory(history);
        if (TryNodeOf(host, out Node hostNode) && !hostNode.IsNull)
        {
            FireHostInput("input", false, inputType, null, false, hostNode, time);
        }

        RefreshHostView(time, restart: true);
        return outcome | InputOutcome.Relaid | RevealHostCaret() | FlushStates(ct);
    }

    // Ctrl/Cmd+B, I and U in an editing host (UI Events / Input Events 2 §5: the keys the platform binds to the format commands).
    private static bool TryFormatKey(string key, out TextFormat format)
    {
        switch (key)
        {
            case "b" or "B":
                format = TextFormat.Bold;
                return true;
            case "i" or "I":
                format = TextFormat.Italic;
                return true;
            case "u" or "U":
                format = TextFormat.Underline;
                return true;
            default:
                format = default;
                return false;
        }
    }
}
