using H = RecursiveAI.OneHtml.Events;

namespace OneRender.Interaction;

/// <summary>An Input Events Level 2 <c>InputEvent</c>: <c>beforeinput</c> and <c>input</c> on an editable control.</summary>
public sealed class InputEvent : UIEvent
{
    private readonly H.InputEvent _i;

    /// <summary>Creates an input event.</summary>
    /// <param name="type"><c>beforeinput</c> or <c>input</c>.</param>
    /// <param name="bubbles">Whether it bubbles.</param>
    /// <param name="cancelable">Whether <c>preventDefault</c> has an effect.</param>
    public InputEvent(string type, bool bubbles = true, bool cancelable = false)
        : base(new H.InputEvent(), type, bubbles, cancelable)
    {
        _i = (H.InputEvent)Inner;
    }

    internal InputEvent(H.InputEvent inner, EventBridge ctx)
        : base(inner, ctx) => _i = inner;

    /// <summary>The inserted text (<c>insertText</c>, <c>insertFromPaste</c>, composition events), or null when the operation carries none.</summary>
    public string? Data
    {
        get => _i.Data;
        internal set => _i.Data = value;
    }

    /// <summary>The kind of edit, as Input Events Level 2 §5.1.2 names it: <c>insertText</c>, <c>deleteContentBackward</c>, <c>historyUndo</c> and so on.</summary>
    public string InputType
    {
        get => _i.InputType;
        internal set => _i.InputType = value;
    }

    /// <summary>True while an IME composition is in progress.</summary>
    public bool IsComposing
    {
        get => _i.IsComposing;
        internal set => _i.IsComposing = value;
    }
}

/// <summary>A UI Events <c>CompositionEvent</c>: <c>compositionstart</c>, <c>compositionupdate</c> and <c>compositionend</c> (UI Events §5.7).</summary>
public sealed class CompositionEvent : UIEvent
{
    private readonly H.CompositionEvent _c;

    /// <summary>Creates a composition event.</summary>
    /// <param name="type">The type.</param>
    public CompositionEvent(string type)
        : base(new H.CompositionEvent(), type, true, false)
    {
        _c = (H.CompositionEvent)Inner;
    }

    internal CompositionEvent(H.CompositionEvent inner, EventBridge ctx)
        : base(inner, ctx) => _c = inner;

    /// <summary>The selected text for <c>compositionstart</c>, the preedit for <c>compositionupdate</c>, the committed text for <c>compositionend</c>.</summary>
    public string Data
    {
        get => _c.Data;
        internal set => _c.Data = value;
    }
}

/// <summary>Where the host's clipboard text comes from and goes to. The engine never touches a system clipboard.</summary>
public interface ITextClipboard
{
    /// <summary>The text to paste, or null when the clipboard holds none.</summary>
    /// <returns>The text.</returns>
    string? GetText();

    /// <summary>Receives text the user copied or cut.</summary>
    /// <param name="text">The text.</param>
    void SetText(string text);
}
