using H = RecursiveAI.OneHtml.Events;

namespace OneRender.Interaction;

/// <summary>
/// The <c>beforetoggle</c> and <c>toggle</c> events of a popover or <c>details</c> element (HTML popover API): the state it was in and the state
/// it is going to or has reached, <c>"open"</c> or <c>"closed"</c>. <c>beforetoggle</c> comes first and can be canceled only when a popover is
/// about to open; <c>toggle</c> follows when the host runs <see cref="InteractivePage.DispatchQueuedEvents"/>. Neither bubbles.
/// </summary>
public sealed class ToggleEvent : DomEvent
{
    /// <summary>Creates the event.</summary>
    /// <param name="type"><c>beforetoggle</c> or <c>toggle</c>.</param>
    /// <param name="oldState"><c>open</c> or <c>closed</c>: where the element was.</param>
    /// <param name="newState"><c>open</c> or <c>closed</c>: where it is going or has got to.</param>
    /// <param name="cancelable">True for a <c>beforetoggle</c> that opens a popover.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public ToggleEvent(string type, string oldState, string newState, bool cancelable = false)
        : base(new H.DomEvent(), type, false, cancelable)
    {
        ArgumentNullException.ThrowIfNull(oldState);
        ArgumentNullException.ThrowIfNull(newState);
        OldState = oldState;
        NewState = newState;
    }

    /// <summary>The state before: <c>open</c> or <c>closed</c>.</summary>
    public string OldState { get; }

    /// <summary>The state after: <c>open</c> or <c>closed</c>.</summary>
    public string NewState { get; }
}
