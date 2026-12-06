namespace OneRender.Text;

/// <summary>
/// The value of <c>font-variation-settings</c> (CSS Fonts 4 §7.1): axis tags with the values the author set, in source order.
/// Immutable. A face without a named axis ignores that entry; a later entry for the same tag wins.
/// </summary>
public sealed class FontVariationSettings : IEquatable<FontVariationSettings>
{
    /// <summary>The most entries a value may hold. A longer list is invalid.</summary>
    public const int MaxEntries = 64;

    private readonly string[] _tags;
    private readonly float[] _values;
    private readonly int _hash;

    /// <summary>Creates settings from tag and value pairs.</summary>
    /// <param name="tags">Four-character tags made of printable ASCII (U+0020 to U+007E), as <c>"wght"</c>.</param>
    /// <param name="values">One finite value per tag, in user-space units of the axis.</param>
    /// <exception cref="ArgumentException">The lists differ in length, hold more than <see cref="MaxEntries"/> entries, or an entry is not a valid tag or finite value.</exception>
    public FontVariationSettings(ReadOnlySpan<string> tags, ReadOnlySpan<float> values)
    {
        if (tags.Length != values.Length || tags.Length > MaxEntries)
        {
            throw new ArgumentException("The tags and values must pair up, at most " + MaxEntries + " of them.");
        }

        _tags = tags.ToArray();
        _values = values.ToArray();
        var h = new HashCode();
        for (int i = 0; i < _tags.Length; i++)
        {
            if (!IsValidTag(_tags[i]) || !float.IsFinite(_values[i]))
            {
                throw new ArgumentException("An axis tag is not four printable ASCII characters, or a value is not finite.");
            }

            h.Add(_tags[i], StringComparer.Ordinal);
            h.Add(_values[i]);
        }

        _hash = h.ToHashCode();
    }

    /// <summary>
    /// Parses the text of a <c>font-variation-settings</c> value or <c>@font-face</c> descriptor: <c>normal</c>, or a comma-separated list
    /// of a quoted tag and a number. Null when the text is invalid (an invalid descriptor is ignored whole).
    /// </summary>
    internal static FontVariationSettings? Parse(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || text.Equals("normal", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string[] items = text.Split(',');
        if (items.Length > MaxEntries)
        {
            return null;
        }

        var tags = new string[items.Length];
        var values = new float[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            string item = items[i].Trim();
            if (item.Length < 7 || (item[0] != '"' && item[0] != '\'') || item[5] != item[0])
            {
                return null;
            }

            string tag = item.Substring(1, 4);
            if (!IsValidTag(tag) || !float.TryParse(item.AsSpan(6).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) || !float.IsFinite(v))
            {
                return null;
            }

            tags[i] = tag;
            values[i] = v;
        }

        return new FontVariationSettings(tags, values);
    }

    /// <summary>The number of entries.</summary>
    public int Count => _tags.Length;

    /// <summary>The tag of an entry.</summary>
    /// <param name="index">0 to <see cref="Count"/> - 1.</param>
    /// <returns>The four-character tag.</returns>
    public string TagAt(int index) => _tags[index];

    /// <summary>The value of an entry.</summary>
    /// <param name="index">0 to <see cref="Count"/> - 1.</param>
    /// <returns>The value as written.</returns>
    public float ValueAt(int index) => _values[index];

    /// <summary>Whether <paramref name="tag"/> is four characters from U+0020 to U+007E (CSS Fonts 4 §7.1).</summary>
    /// <param name="tag">The text inside the quotes.</param>
    /// <returns>True for a valid tag.</returns>
    public static bool IsValidTag(string? tag)
    {
        if (tag is null || tag.Length != 4)
        {
            return false;
        }

        foreach (char c in tag)
        {
            if (c < ' ' || c > '~')
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public bool Equals(FontVariationSettings? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || _hash != other._hash || _tags.Length != other._tags.Length)
        {
            return false;
        }

        for (int i = 0; i < _tags.Length; i++)
        {
            if (!string.Equals(_tags[i], other._tags[i], StringComparison.Ordinal) || _values[i] != other._values[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as FontVariationSettings);

    /// <inheritdoc/>
    public override int GetHashCode() => _hash;

    /// <summary>The settings as CSS text, for example <c>"wght" 700, "opsz" 12</c>.</summary>
    /// <returns>The value text.</returns>
    public override string ToString()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < _tags.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append('"').Append(_tags[i]).Append("\" ").Append(_values[i].ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }
}
