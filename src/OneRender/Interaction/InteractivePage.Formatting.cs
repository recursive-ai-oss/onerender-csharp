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

        return HostCommand(format.ToString().ToLowerInvariant(), string.Empty, time <= 0 ? _lastTime : time, out _, cancellationToken);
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
