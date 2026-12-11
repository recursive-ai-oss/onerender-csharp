using OneRender.Layout;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>A file the user chose for a file input. The engine never reads file contents: it records what a script can see (<c>name</c>, <c>size</c>, <c>type</c>) and keeps the host's handle.</summary>
public sealed class HostFile
{
    /// <summary>Creates a chosen file.</summary>
    /// <param name="name">The file name without a directory; what <c>File.name</c> reports.</param>
    /// <param name="size">The size in bytes.</param>
    /// <param name="type">The MIME type, or the empty string when unknown.</param>
    /// <param name="lastModified">Milliseconds since the Unix epoch the file was last changed; 0 when unknown.</param>
    /// <param name="handle">Whatever the host needs to read the file later (a path, a stream factory); the engine passes it back untouched.</param>
    /// <param name="relativePath">For a file picked from a folder (<c>webkitdirectory</c>), its path below the picked folder's parent, starting with the folder's own
    /// name and separated by <c>/</c> (<c>photos/2024/a.jpg</c>); this is what <c>File.webkitRelativePath</c> reports. Empty for an ordinary pick.</param>
    /// <exception cref="ArgumentException"><paramref name="relativePath"/> is rooted, uses <c>\</c>, or has an empty, <c>.</c> or <c>..</c> segment, or does not end in <paramref name="name"/>.</exception>
    public HostFile(string name, long size, string type = "", long lastModified = 0, object? handle = null, string relativePath = "")
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(relativePath);
        if (relativePath.Length != 0)
        {
            ValidateRelativePath(relativePath, name);
        }

        RelativePath = relativePath;
        Name = name;
        Size = size;
        Type = type;
        LastModified = lastModified;
        Handle = handle;
    }

    /// <summary>The file name without a directory.</summary>
    public string Name { get; }

    /// <summary>The path of a file picked from a folder, as <c>File.webkitRelativePath</c> reports it; empty for an ordinary pick.</summary>
    public string RelativePath { get; }

    // File and Directory Entries API: webkitRelativePath is a '/'-separated path whose last segment is the file name. A host that hands over
    // anything else (an absolute path, a '..' climb) would let a page see where the folder lives, so it is refused here.
    private static void ValidateRelativePath(string relativePath, string name)
    {
        if (relativePath.Contains('\\') || relativePath[0] == '/' || relativePath[^1] == '/')
        {
            throw new ArgumentException("A relative path uses '/' between names and does not start or end with one.", nameof(relativePath));
        }

        foreach (string seg in relativePath.Split('/'))
        {
            if (seg.Length == 0 || seg == "." || seg == "..")
            {
                throw new ArgumentException("A relative path has no empty, '.' or '..' segment.", nameof(relativePath));
            }
        }

        if (!relativePath.EndsWith(name, StringComparison.Ordinal) || (relativePath.Length > name.Length && relativePath[relativePath.Length - name.Length - 1] != '/'))
        {
            throw new ArgumentException("A relative path ends in the file name.", nameof(relativePath));
        }
    }

    /// <summary>The size in bytes.</summary>
    public long Size { get; }

    /// <summary>The MIME type; empty when unknown.</summary>
    public string Type { get; }

    /// <summary>Milliseconds since the Unix epoch; 0 when unknown.</summary>
    public long LastModified { get; }

    /// <summary>The host's own handle for the file; null when it gave none.</summary>
    public object? Handle { get; }
}

/// <summary>The kinds of request a page makes of its host for a form control.</summary>
public enum HostRequestKind : byte
{
    /// <summary>No request.</summary>
    None,

    /// <summary>A file chooser for an <c>input type=file</c>.</summary>
    FileChooser,

    /// <summary>A color picker for an <c>input type=color</c>.</summary>
    ColorPicker,

    /// <summary>A date or time picker for a date, time, datetime-local, month or week input.</summary>
    DateTimePicker,
}

/// <summary>A request to choose files for a file input (activated by a click, Space or Enter).</summary>
public sealed class FileChooserRequest
{
    internal FileChooserRequest(Node input, bool multiple, string accept, bool directory = false)
    {
        Input = input;
        Multiple = multiple;
        Directory = directory;
        Accept = accept;
    }

    /// <summary>The <c>input type=file</c> element. Answer with <see cref="InteractivePage.ChooseFiles"/> or <see cref="InteractivePage.CancelFileChooser"/>.</summary>
    public Node Input { get; }

    /// <summary>Whether the input has the <c>multiple</c> attribute; a single input without <c>webkitdirectory</c> keeps only the first file given.</summary>
    public bool Multiple { get; }

    /// <summary>
    /// Whether the input has the <c>webkitdirectory</c> attribute: the user picks a folder and the answer is every file below it, each with its
    /// <see cref="HostFile.RelativePath"/>. Such an input keeps all the files whether or not it has <c>multiple</c>.
    /// </summary>
    public bool Directory { get; }

    /// <summary>The <c>accept</c> attribute, or the empty string. It is a hint for the chooser; the engine keeps what the host returns.</summary>
    public string Accept { get; }
}

/// <summary>A request to pick a color for an <c>input type=color</c>.</summary>
public sealed class ColorPickerRequest
{
    internal ColorPickerRequest(Node input, string value, Rect anchor)
    {
        Input = input;
        Value = value;
        Anchor = anchor;
    }

    /// <summary>The element. Answer with <see cref="InteractivePage.ChooseColor"/>.</summary>
    public Node Input { get; }

    /// <summary>The current value, <c>#rrggbb</c>.</summary>
    public string Value { get; }

    /// <summary>The border box of the input in viewport CSS px, for placing a native popup.</summary>
    public Rect Anchor { get; }
}

/// <summary>A request to pick a date or time for a date, time, datetime-local, month or week input.</summary>
public sealed class DateTimePickerRequest
{
    internal DateTimePickerRequest(Node input, string type, string value, string min, string max, string step, Rect anchor)
    {
        Input = input;
        InputType = type;
        Value = value;
        Min = min;
        Max = max;
        Step = step;
        Anchor = anchor;
    }

    /// <summary>The element. Answer with <see cref="InteractivePage.ChooseDateTime"/>.</summary>
    public Node Input { get; }

    /// <summary>The input's type in lower case: <c>date</c>, <c>time</c>, <c>datetime-local</c>, <c>month</c> or <c>week</c>.</summary>
    public string InputType { get; }

    /// <summary>The current valid value, or the empty string.</summary>
    public string Value { get; }

    /// <summary>The <c>min</c> attribute, or the empty string.</summary>
    public string Min { get; }

    /// <summary>The <c>max</c> attribute, or the empty string.</summary>
    public string Max { get; }

    /// <summary>The <c>step</c> attribute, or the empty string.</summary>
    public string Step { get; }

    /// <summary>The border box of the input in viewport CSS px, for placing a native popup.</summary>
    public Rect Anchor { get; }
}

/// <summary>
/// What a page asks of the host for form controls that need the operating system: choosing files, and optionally a native color or date picker.
/// Every method has a default that declines, so a host implements only what it supports. Set it on <see cref="InteractivePage.FormHost"/>.
/// </summary>
public interface IFormHost
{
    /// <summary>
    /// Asks the host to let the user choose files for <paramref name="request"/>. Return true when the host takes the request: it answers later,
    /// on any thread-safe schedule of its own, with <see cref="InteractivePage.ChooseFiles"/> or <see cref="InteractivePage.CancelFileChooser"/>.
    /// Return false to decline; the page then reports the request as unavailable (<see cref="InputOutcome.HostUnavailable"/>).
    /// </summary>
    bool RequestFiles(FileChooserRequest request) => false;

    /// <summary>
    /// Asks the host for a native color picker. Return true to take the request and answer with <see cref="InteractivePage.ChooseColor"/>; return
    /// false to let the page show its own color popup.
    /// </summary>
    bool RequestColor(ColorPickerRequest request) => false;

    /// <summary>
    /// Asks the host for a native date or time picker. Return true to take the request and answer with <see cref="InteractivePage.ChooseDateTime"/>; return
    /// false to let the page show its own calendar popup.
    /// </summary>
    bool RequestDateTime(DateTimePickerRequest request) => false;

    /// <summary>
    /// The host's clock in the user's local time, read when a calendar popup opens. The engine has no wall clock of its own, so a date popup shows its
    /// "Today" button only when this returns a value; its calendar date (the offset's own year, month and day) is what the button picks.
    /// </summary>
    DateTimeOffset? Now => null;
}
