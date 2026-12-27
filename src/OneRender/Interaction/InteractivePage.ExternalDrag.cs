namespace OneRender.Interaction;

// HTML §6.11.5 for a drag that starts outside the page (the host's window system hands the page a file, some text or a link). The page runs
// the same processing model as for its own drags, minus what belongs to a source in the page: dragenter, dragover and dragleave at the
// elements under the pointer, drop at the one that accepted it, the default insertion of dropped text into a text control or editing host.
// The host moves the drag with MoveExternalDrag and ends it with DropExternalDrag or CancelDrag.
public sealed partial class InteractivePage
{
    /// <summary>True from <see cref="BeginExternalDrag"/> until the drag is dropped or canceled.</summary>
    public bool IsExternalDrag => _drag is { External: true };

    /// <summary>
    /// Starts a drag session over the page for a drag that began outside it, and fires <c>dragenter</c> and <c>dragover</c> at the element
    /// under <paramref name="input"/>. The page then takes the drag as it takes its own: <see cref="IsDragging"/> is true, keys other than
    /// Escape are ignored, <see cref="DragOperation"/> tells the cursor to show. Listeners see a <see cref="DataTransfer"/> over a copy of
    /// <paramref name="data"/>: <c>types</c> lists its formats (and <c>Files</c>) on every event, <c>getData</c> and <c>files</c> work on
    /// <c>drop</c> only. No <c>dragstart</c> fires and no <c>dragend</c> follows (HTML §6.11.5: those belong to the source).
    /// </summary>
    /// <param name="data">What the drag carries: a <see cref="DataTransfer"/> the host created and filled with <see cref="DataTransfer.SetData"/> and <see cref="DataTransfer.AddFile"/>. Its <see cref="DataTransfer.EffectAllowed"/> is what the source allows (<c>uninitialized</c>, the default, allows every operation).</param>
    /// <param name="input">The pointer: where it is, in viewport CSS px, with the host's time and modifier keys. The button state is not used.</param>
    /// <param name="cancellationToken">Cancels the relayout that follows.</param>
    /// <returns>What changed on the page.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> is null.</exception>
    /// <exception cref="InvalidOperationException">A drag is already running.</exception>
    /// <exception cref="OperationCanceledException">Cancelled while restyling.</exception>
    public InputOutcome BeginExternalDrag(DataTransfer data, in PointerInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (_drag is not null || _dragPending)
        {
            throw new InvalidOperationException("A drag is already running.");
        }

        FlushPending();
        var s = new DragSession { Kind = DragSourceKind.External, Last = input, LastIterationTime = input.Time };
        if (data.Store is { } from)
        {
            s.Store.Items.AddRange(from.Items);
            s.Store.Files.AddRange(from.Files);
        }

        s.Store.AllowedEffects = data.EffectAllowed is "none" or "copy" or "copyLink" or "copyMove" or "link" or "linkMove" or "move" or "all" ? data.EffectAllowed : "uninitialized";
        s.Store.Mode = DragDataMode.Protected;
        _drag = s;
        _dragEdit = false;
        _hostDrag = false;
        _active = default;
        _downTarget[0] = default;
        _suppressMouse = true;
        MarkDirty();
        InputOutcome o = Iterate(s, in input, fireDrag: false, cancellationToken);
        return o | s.Outcome | InputOutcome.StatesChanged | FlushStates(cancellationToken);
    }

    /// <summary>The drag moved: fires <c>dragleave</c> and <c>dragenter</c> when the element under the pointer changed and <c>dragover</c> at the one that takes it. Call it for every move and, as the browsers do, about every 350 ms while the pointer is still (the page's own clock repeats <c>dragover</c> when <see cref="Advance"/> is called).</summary>
    /// <param name="input">Where the pointer is now.</param>
    /// <param name="cancellationToken">Cancels the relayout that follows.</param>
    /// <returns>What changed; <see cref="InputOutcome.None"/> when no external drag is running.</returns>
    /// <exception cref="OperationCanceledException">Cancelled while restyling.</exception>
    public InputOutcome MoveExternalDrag(in PointerInput input, CancellationToken cancellationToken = default)
    {
        if (_drag is not { External: true } s)
        {
            return InputOutcome.None;
        }

        s.LastIterationTime = input.Time;
        InputOutcome o = Iterate(s, in input, fireDrag: false, cancellationToken);
        o |= s.Outcome;
        s.Outcome = InputOutcome.None;
        return o | FlushStates(cancellationToken);
    }

    /// <summary>
    /// Drops the external drag at <paramref name="input"/>: <c>drop</c> goes to the element that accepted the drag (its <c>dragover</c>
    /// was canceled, or it is a text control or editing host and the data holds <c>text/plain</c>), with the data readable. A drop that no
    /// listener cancels inserts dropped text into a text control or editing host. If no element accepts it, <c>dragleave</c> fires and
    /// nothing is dropped.
    /// </summary>
    /// <param name="input">Where the pointer is.</param>
    /// <param name="dropEffect">The operation performed — <c>copy</c>, <c>move</c>, <c>link</c> — or <c>none</c> when the drag was refused. The host reports it to the system.</param>
    /// <param name="cancellationToken">Cancels the relayout that follows.</param>
    /// <returns>What changed; <see cref="InputOutcome.None"/> when no external drag is running.</returns>
    /// <exception cref="OperationCanceledException">Cancelled while restyling.</exception>
    public InputOutcome DropExternalDrag(in PointerInput input, out string dropEffect, CancellationToken cancellationToken = default)
    {
        if (_drag is not { External: true } s)
        {
            dropEffect = "none";
            return InputOutcome.None;
        }

        FlushPending();
        InputOutcome o = EndDrag(s, in input, cancel: false, cancellationToken);
        dropEffect = s.Operation;
        return o;
    }
}
