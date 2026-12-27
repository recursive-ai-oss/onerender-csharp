using H = RecursiveAI.OneHtml.Events;

namespace OneRender.Interaction;

/// <summary>
/// The entry list a form submission sends (HTML §4.10.21.4 "constructing the entry list"): name and value pairs in tree order. A
/// <c>formdata</c> listener may change it before the submission goes on.
/// </summary>
public sealed class FormEntries
{
    private readonly List<KeyValuePair<string, string>> _items = [];

    /// <summary>The number of entries.</summary>
    public int Count => _items.Count;

    /// <summary>The entry at an index.</summary>
    /// <param name="index">0 to <see cref="Count"/> - 1.</param>
    /// <returns>The name and value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is out of range.</exception>
    public KeyValuePair<string, string> this[int index] => _items[index];

    /// <summary>Adds an entry at the end, as <c>FormData.append</c> does.</summary>
    /// <param name="name">The name.</param>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public void Append(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        _items.Add(new KeyValuePair<string, string>(name, value));
    }

    /// <summary>Removes every entry with the name, as <c>FormData.delete</c> does.</summary>
    /// <param name="name">The name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    public void Delete(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        _items.RemoveAll(e => string.Equals(e.Key, name, StringComparison.Ordinal));
    }

    /// <summary>The first value with the name, as <c>FormData.get</c> does.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The value, or null when there is none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    public string? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (KeyValuePair<string, string> e in _items)
        {
            if (string.Equals(e.Key, name, StringComparison.Ordinal))
            {
                return e.Value;
            }
        }

        return null;
    }

    /// <summary>Sets the first entry with the name and removes the others, or adds one, as <c>FormData.set</c> does.</summary>
    /// <param name="name">The name.</param>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public void Set(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        int at = _items.FindIndex(e => string.Equals(e.Key, name, StringComparison.Ordinal));
        if (at < 0)
        {
            _items.Add(new KeyValuePair<string, string>(name, value));
            return;
        }

        _items[at] = new KeyValuePair<string, string>(name, value);
        for (int i = _items.Count - 1; i > at; i--)
        {
            if (string.Equals(_items[i].Key, name, StringComparison.Ordinal))
            {
                _items.RemoveAt(i);
            }
        }
    }
}

/// <summary>The <c>formdata</c> event (HTML §4.10.21.4): fired at a form that is being submitted, after <c>submit</c>, with the entry list. It bubbles and cannot be canceled.</summary>
public sealed class FormDataEvent : DomEvent
{
    /// <summary>Creates the event.</summary>
    /// <param name="formData">The entry list the listeners see.</param>
    /// <exception cref="ArgumentNullException"><paramref name="formData"/> is null.</exception>
    public FormDataEvent(FormEntries formData)
        : base(new H.DomEvent(), "formdata", true, false)
    {
        ArgumentNullException.ThrowIfNull(formData);
        FormData = formData;
    }

    /// <summary>The entries being submitted; changes made by a listener are what the submission carries.</summary>
    public FormEntries FormData { get; }
}
