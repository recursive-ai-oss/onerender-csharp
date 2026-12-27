namespace OneRender.Interaction;

// Letting go of the document. A page that follows a MutableDocument registers with it in a few places: the shared form-state feed, the
// document's event hooks, the window click guard and every listener added through the page's dispatcher. Several pages can show one
// document (a game UI and its debug view, two viewports), so one page going away must take only its own registrations with it.
public sealed partial class InteractivePage
{
    private bool _disposed;

    /// <summary>True once <see cref="Dispose"/> was called.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>
    /// Stops the page following its document: leaves the form-state feed, gives back the document's event hooks if this page holds them,
    /// and removes the listeners added through <see cref="Events"/> and the page's own window listener. Other pages on the same
    /// <see cref="MutableDocument"/> keep working, and their listeners stay. Nothing in the document refers to the page afterwards.
    /// </summary>
    /// <remarks>
    /// The page keeps its last frame: queries and painting still answer from it, but <see cref="Flush"/> no longer takes changes from the
    /// document and returns <see cref="InputOutcome.None"/>. Calling it again does nothing. Edits of the document made through the page's
    /// input after disposal are not supported.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisposeMedia();
        _page.Styled.Frames?.DisposeDocuments();
        _page.Styled.Frames?.ForgetLivePages();
        _pointerFrame = null;
        _focusFrame = null;
        _feed?.Leave();
        _feed = null;
        _events.RemoveAllListeners();
        _clickGuard.Remove();
        _clickGuard = default;
        if (_bridge.IsLive && ReferenceEquals(_bridge.Doc.EventHooks, _bridge))
        {
            _bridge.Doc.EventHooks = null;
        }
    }
}
