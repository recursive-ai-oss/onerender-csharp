using RecursiveAI.OneHtml.Mutation;
using H = RecursiveAI.OneHtml.Events;

namespace OneRender.Interaction;

/// <summary>The drag data store mode (HTML §6.11.2): what a <see cref="DataTransfer"/> lets a listener do with the dragged data.</summary>
public enum DragDataMode : byte
{
    /// <summary>The <c>dragstart</c> event: data can be added, read and changed.</summary>
    ReadWrite = 0,

    /// <summary>The <c>drop</c> event: data can be read, not added.</summary>
    ReadOnly = 1,

    /// <summary>Every other drag event: the formats can be listed, the data is hidden and nothing can be added.</summary>
    Protected = 2,
}

/// <summary>The drag data store (HTML §6.11.2): the items of one drag-and-drop operation, shared by the <see cref="DataTransfer"/> objects of its events.</summary>
internal sealed class DragDataStore
{
    public readonly List<(string Type, string Data)> Items = [];

    public DragDataMode Mode = DragDataMode.Protected;

    public string AllowedEffects = "uninitialized";

    public MutableNode DragImage;

    public int HotX, HotY;

    public int IndexOf(string type)
    {
        for (int i = 0; i < Items.Count; i++)
        {
            if (Items[i].Type.Equals(type, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    public string? Text(string type)
    {
        int i = IndexOf(type);
        return i < 0 ? null : Items[i].Data;
    }

    public void Put(string type, string data)
    {
        int i = IndexOf(type);
        if (i >= 0)
        {
            Items.RemoveAt(i);
        }

        Items.Add((type, data));
    }
}

/// <summary>
/// A drag event's <c>DataTransfer</c> (HTML §6.11.3): the dragged data by format, the operations the source allows and the one the target
/// chose. The object is valid while its event is dispatched; after that every member behaves as the spec says for an object with no drag
/// data store (nothing is stored, reads return empty values, <see cref="EffectAllowed"/> is <c>none</c>).
/// </summary>
/// <remarks>
/// Formats compare in ASCII lower case; <c>text</c> is <c>text/plain</c> and <c>url</c> is <c>text/uri-list</c>. File items and the
/// <c>items</c> list are not provided: the engine has no OS drag session and no files.
/// </remarks>
public sealed class DataTransfer
{
    private DragDataStore? _store;
    private string _dropEffect = "none";
    private string _effectAllowed = "none";

    /// <summary>Creates a <c>DataTransfer</c> with its own empty drag data store, in read/write mode (HTML §6.11.3, the constructor).</summary>
    public DataTransfer()
    {
        _store = new DragDataStore { Mode = DragDataMode.ReadWrite };
        _effectAllowed = "uninitialized";
    }

    internal DataTransfer(DragDataStore store, string dropEffect)
    {
        _store = store;
        _dropEffect = dropEffect;
        _effectAllowed = store.AllowedEffects;
    }

    internal DragDataStore? Store => _store;

    // After the event the object is no longer associated with the store; the values it holds stay readable to the engine.
    internal void Detach()
    {
        if (_store is { } s && s.Mode == DragDataMode.ReadWrite)
        {
            s.AllowedEffects = _effectAllowed;
        }

        _store = null;
    }

    /// <summary>
    /// The operation the target chose: <c>none</c>, <c>copy</c>, <c>link</c> or <c>move</c>. Listeners of <c>dragenter</c> and
    /// <c>dragover</c> set it; it starts from <see cref="EffectAllowed"/> and the modifier keys. Any other value is ignored when set.
    /// </summary>
    public string DropEffect
    {
        get => _dropEffect;
        set
        {
            if (value is "none" or "copy" or "link" or "move")
            {
                _dropEffect = value;
            }
        }
    }

    /// <summary>
    /// The operations the source allows: <c>none</c>, <c>copy</c>, <c>copyLink</c>, <c>copyMove</c>, <c>link</c>, <c>linkMove</c>,
    /// <c>move</c>, <c>all</c> or <c>uninitialized</c> (the default). Only a <c>dragstart</c> listener can set it; other values and other
    /// events are ignored.
    /// </summary>
    public string EffectAllowed
    {
        get => _store is null ? "none" : _effectAllowed;
        set
        {
            if (_store is { Mode: DragDataMode.ReadWrite } && value is "none" or "copy" or "copyLink" or "copyMove" or "link" or "linkMove" or "move" or "all" or "uninitialized")
            {
                _effectAllowed = value;
            }
        }
    }

    /// <summary>The formats in the store, in the order they were added; empty when the object is detached. Visible in every mode.</summary>
    public IReadOnlyList<string> Types
    {
        get
        {
            if (_store is null || _store.Items.Count == 0)
            {
                return [];
            }

            string[] t = new string[_store.Items.Count];
            for (int i = 0; i < t.Length; i++)
            {
                t[i] = _store.Items[i].Type;
            }

            return t;
        }
    }

    private static string Normalize(string format)
    {
        string f = AsciiLower(format);
        return f == "text" ? "text/plain" : f == "url" ? "text/uri-list" : f;
    }

    private static string AsciiLower(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] is >= 'A' and <= 'Z')
            {
                return string.Create(s.Length, s, static (span, src) =>
                {
                    for (int k = 0; k < span.Length; k++)
                    {
                        char c = src[k];
                        span[k] = c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
                    }
                });
            }
        }

        return s;
    }

    /// <summary>The data of a format, or the empty string: none of that format, protected mode, or a detached object. <c>url</c> returns the first address of a <c>text/uri-list</c>.</summary>
    /// <param name="format">The format, such as <c>text/plain</c>.</param>
    /// <returns>The data.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="format"/> is null.</exception>
    public string GetData(string format)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (_store is null or { Mode: DragDataMode.Protected })
        {
            return string.Empty;
        }

        bool url = AsciiLower(format) == "url";
        string? data = _store.Text(Normalize(format));
        if (data is null)
        {
            return string.Empty;
        }

        if (!url)
        {
            return data;
        }

        // RFC 2483: one address per line, lines that start with # are comments.
        foreach (string line in data.Split('\n'))
        {
            string l = line.TrimEnd('\r');
            if (l.Length > 0 && l[0] != '#')
            {
                return l;
            }
        }

        return string.Empty;
    }

    /// <summary>Stores data under a format, replacing what that format held. Nothing happens outside <c>dragstart</c> (read/write mode).</summary>
    /// <param name="format">The format.</param>
    /// <param name="data">The data.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public void SetData(string format, string data)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(data);
        if (_store is { Mode: DragDataMode.ReadWrite } s)
        {
            s.Put(Normalize(format), data);
        }
    }

    /// <summary>Removes the data of one format, or of every format when none is given. Nothing happens outside <c>dragstart</c>.</summary>
    /// <param name="format">The format, or null for all.</param>
    public void ClearData(string? format = null)
    {
        if (_store is not { Mode: DragDataMode.ReadWrite } s)
        {
            return;
        }

        if (format is null)
        {
            s.Items.Clear();
            return;
        }

        int i = s.IndexOf(Normalize(format));
        if (i >= 0)
        {
            s.Items.RemoveAt(i);
        }
    }

    /// <summary>
    /// Records the element that stands for the dragged data and the pointer's position inside it (<c>setDragImage</c>). The engine draws no drag
    /// image; a host reads it through <see cref="InteractivePage.GetDragImage(out MutableNode, out int, out int)"/>. Nothing happens outside <c>dragstart</c>.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="x">Distance from the element's left edge in CSS px.</param>
    /// <param name="y">Distance from the element's top edge in CSS px.</param>
    public void SetDragImage(MutableNode element, int x, int y)
    {
        if (_store is { Mode: DragDataMode.ReadWrite } s)
        {
            s.DragImage = element;
            s.HotX = x;
            s.HotY = y;
        }
    }
}

/// <summary>A drag-and-drop <c>DragEvent</c> (HTML §6.11.4): a mouse event with a <see cref="DataTransfer"/>.</summary>
public sealed class DragEvent : MouseEvent
{
    /// <summary>Creates a drag event with no data transfer.</summary>
    /// <param name="type">The type, such as <c>dragover</c>.</param>
    /// <param name="bubbles">Whether it bubbles.</param>
    /// <param name="cancelable">Whether it is cancelable.</param>
    public DragEvent(string type, bool bubbles = false, bool cancelable = false)
        : base(new H.DragEvent(), type, bubbles, cancelable)
    {
    }

    internal DragEvent(H.DragEvent inner, EventBridge ctx)
        : base(inner, ctx)
    {
    }

    /// <summary>The data of the drag; null for an event that was created by a caller without one. Valid only while the event is dispatched.</summary>
    public DataTransfer? DataTransfer { get; internal set; }
}
