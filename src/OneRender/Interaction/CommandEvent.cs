using H = RecursiveAI.OneHtml.Events;

namespace OneRender.Interaction;

/// <summary>
/// The <c>command</c> event of an invoker button (HTML §4.10.6, <c>command</c> and <c>commandfor</c>): fired at the element the button names, before the
/// button's action runs. It is cancelable, does not bubble and is not composed; capturing listeners on the ancestors still hear it. A listener that cancels it
/// stops the action.
/// </summary>
public sealed class CommandEvent : DomEvent
{
    /// <summary>Creates the event.</summary>
    /// <param name="command">The button's command: a built-in one in lower case (<c>show-modal</c>, <c>close</c>, <c>request-close</c>, <c>show-popover</c>,
    /// <c>hide-popover</c>, <c>toggle-popover</c>) or a custom one starting with <c>--</c>, as the author wrote it.</param>
    /// <param name="source">The button that was activated; may be default for an event a host makes itself.</param>
    /// <exception cref="ArgumentNullException"><paramref name="command"/> is null.</exception>
    public CommandEvent(string command, RecursiveAI.OneHtml.Node source = default)
        : base(new H.DomEvent(), "command", false, true)
    {
        ArgumentNullException.ThrowIfNull(command);
        Command = command;
        Source = source;
    }

    /// <summary>The command, as <see cref="CommandEvent(string, RecursiveAI.OneHtml.Node)"/> describes it.</summary>
    public string Command { get; }

    /// <summary>The button that was activated.</summary>
    public RecursiveAI.OneHtml.Node Source { get; }
}
