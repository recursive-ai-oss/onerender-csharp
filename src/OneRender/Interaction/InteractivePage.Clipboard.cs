using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// Clipboard API and events: copy, cut and paste carry a DataTransfer. The host's clipboard is the engine's only source and sink.
public sealed partial class InteractivePage
{
    // Fires copy, cut or paste at a node; false when a listener canceled it. A canceled copy or cut writes what the listener put in
    // clipboardData to the host clipboard (Clipboard events, "fire a clipboard event": the listener's data replaces the selection).
    private bool FireClipboard(string type, Node target, double time)
    {
        bool paste = type == "paste";
        var store = new DragDataStore { Mode = DragDataMode.ReadWrite, AllowedEffects = "none" };
        var data = new DataTransfer(store, "none");
        ITextClipboard? clip = Clipboard;
        if (paste && clip is not null)
        {
            if (clip.GetText() is { } text)
            {
                store.Put("text/plain", text);
            }

            (clip as IDataClipboard)?.Read(data);
        }

        // On paste the data can be read and not changed; on copy and cut a listener fills it.
        store.Mode = paste ? DragDataMode.ReadOnly : DragDataMode.ReadWrite;
        ClipboardEvent e = _clipEvent.IsDispatching ? new ClipboardEvent("copy") : _clipEvent;
        e.Ctx ??= _bridge;
        e.Reset(type, true, true, time);
        e.ClipboardData = data;
        bool notCanceled;
        try
        {
            notCanceled = _events.Dispatch(e, EventTarget.Of(target));
            if (!notCanceled && !paste && clip is not null && store.Items.Count + store.Files.Count > 0)
            {
                store.Mode = DragDataMode.ReadOnly;
                if (clip is IDataClipboard dc)
                {
                    dc.Write(data);
                }
                else if (store.Text("text/plain") is { } text)
                {
                    clip.SetText(text);
                }
            }
        }
        finally
        {
            e.ClipboardData = null;
            data.Detach();
            store.Mode = DragDataMode.Protected;
        }

        return notCanceled;
    }
}
