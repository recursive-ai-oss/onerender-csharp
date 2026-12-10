using System.IO;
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

/// <summary>
/// A file carried by a <see cref="DataTransfer"/> (File API <c>File</c>, as far as drag and drop and the clipboard need it): its name, media
/// type and size, and a way to read the content. The engine never reads it; the host that created the file decides where the bytes live.
/// </summary>
public sealed class DataTransferFile
{
    private readonly Func<Stream>? _open;

    /// <summary>Creates a file entry.</summary>
    /// <param name="name">The file name without a directory, as <c>File.name</c> reports it.</param>
    /// <param name="type">The media type such as <c>text/plain</c>; empty when unknown.</param>
    /// <param name="size">The size in bytes; 0 or more.</param>
    /// <param name="open">Opens a new readable stream over the content on each call; null for a file whose content the page cannot read.</param>
    /// <param name="handle">Anything the host wants back from a listener's file: a path, a platform object. The engine does not look at it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="type"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is negative.</exception>
    public DataTransferFile(string name, string type, long size, Func<Stream>? open = null, object? handle = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        Name = name;
        Type = type;
        Size = size;
        _open = open;
        Handle = handle;
    }

    /// <summary>The file name.</summary>
    public string Name { get; }

    /// <summary>The media type; empty when unknown.</summary>
    public string Type { get; }

    /// <summary>The size in bytes.</summary>
    public long Size { get; }

    /// <summary>The host's own handle for the file; null when none was given.</summary>
    public object? Handle { get; }

    /// <summary>Opens the content for reading.</summary>
    /// <returns>A new readable stream positioned at the start.</returns>
    /// <exception cref="NotSupportedException">The host gave no way to read the content.</exception>
    public Stream Open() => _open is null ? throw new NotSupportedException("The host gave no way to read this file.") : _open();
}

/// <summary>The drag data store (HTML §6.11.2): the items of one drag-and-drop operation, shared by the <see cref="DataTransfer"/> objects of its events.</summary>
internal sealed class DragDataStore
{
    public readonly List<(string Type, string Data)> Items = [];

    public readonly List<DataTransferFile> Files = [];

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
/// Formats compare in ASCII lower case; <c>text</c> is <c>text/plain</c> and <c>url</c> is <c>text/uri-list</c>. Files are carried as
/// <see cref="DataTransferFile"/> entries a host adds (<see cref="AddFile"/>); the <c>items</c> list is not provided.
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

    /// <summary>The formats in the store, in the order they were added, then <c>Files</c> when the store holds files; empty when the object is detached. Visible in every mode.</summary>
    public IReadOnlyList<string> Types
    {
        get
        {
            if (_store is null || _store.Items.Count + _store.Files.Count == 0)
            {
                return [];
            }

            int files = _store.Files.Count > 0 ? 1 : 0;
            string[] t = new string[_store.Items.Count + files];
            for (int i = 0; i < _store.Items.Count; i++)
            {
                t[i] = _store.Items[i].Type;
            }

            if (files != 0)
            {
                t[^1] = "Files";
            }

            return t;
        }
    }

    /// <summary>
    /// The files of the data (HTML §6.11.3, <c>files</c>). Empty while the data is protected (every drag event but <c>drop</c>; <see cref="Types"/>
    /// still lists <c>Files</c> so a page can tell a file drag from a text drag) and when the object is detached.
    /// </summary>
    public IReadOnlyList<DataTransferFile> Files => _store is null or { Mode: DragDataMode.Protected } || _store.Files.Count == 0 ? [] : _store.Files.ToArray();

    /// <summary>Adds a file to the data. A host fills a <see cref="DataTransfer"/> it created before it starts a drag or answers a paste; nothing happens outside read/write mode.</summary>
    /// <param name="file">The file.</param>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> is null.</exception>
    public void AddFile(DataTransferFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (_store is { Mode: DragDataMode.ReadWrite } s)
        {
            s.Files.Add(file);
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

    /// <summary>Removes the data of one format, or of every format and file when none is given. Nothing happens outside <c>dragstart</c>.</summary>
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
            s.Files.Clear();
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

/// <summary>A clipboard <c>ClipboardEvent</c> (Clipboard API and events): <c>copy</c>, <c>cut</c> or <c>paste</c> with the data in play.</summary>
public sealed class ClipboardEvent : DomEvent
{
    /// <summary>Creates a clipboard event.</summary>
    /// <param name="type">The type: <c>copy</c>, <c>cut</c> or <c>paste</c>.</param>
    /// <param name="clipboardData">The data, or null for none.</param>
    /// <param name="bubbles">Whether it bubbles. Default true, as the engine's own are.</param>
    /// <param name="cancelable">Whether it is cancelable. Default true.</param>
    public ClipboardEvent(string type, DataTransfer? clipboardData = null, bool bubbles = true, bool cancelable = true)
        : base(type, bubbles, cancelable) => ClipboardData = clipboardData;

    /// <summary>
    /// The data of the operation, valid while the event is dispatched; null for an event a caller created without one. On <c>paste</c> it
    /// holds what the clipboard holds and can be read, not changed. On <c>copy</c> and <c>cut</c> it starts empty: a listener that
    /// calls <see cref="DomEvent.PreventDefault"/> and puts data in it with <see cref="DataTransfer.SetData"/> decides what lands on the
    /// clipboard (the selection is then not copied, and <c>cut</c> deletes nothing); one that does not cancel the event leaves the
    /// selection to be copied.
    /// </summary>
    public DataTransfer? ClipboardData { get; internal set; }
}

/// <summary>
/// A clipboard that holds more than text. A host that sets <see cref="InteractivePage.Clipboard"/> to an object implementing it gives
/// <c>paste</c> listeners the clipboard's other formats and files, and receives what a <c>copy</c> or <c>cut</c> listener put in
/// <see cref="ClipboardEvent.ClipboardData"/>.
/// </summary>
public interface IDataClipboard : ITextClipboard
{
    /// <summary>Adds the formats and files the clipboard holds to <paramref name="data"/> for a <c>paste</c> event. <c>text/plain</c> from <see cref="ITextClipboard.GetText"/> is already there.</summary>
    /// <param name="data">The data of the event, open for adding.</param>
    void Read(DataTransfer data);

    /// <summary>Receives the data a <c>copy</c> or <c>cut</c> listener supplied after it canceled the event. <see cref="ITextClipboard.SetText"/> is not called in that case.</summary>
    /// <param name="data">The data, readable only for the duration of the call.</param>
    void Write(DataTransfer data);
}
