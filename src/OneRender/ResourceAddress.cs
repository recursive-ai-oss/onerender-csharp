namespace OneRender;

/// <summary>Resolves the relative references of a document against its base address. No I/O: it only joins strings.</summary>
public static class ResourceAddress
{
    /// <summary>Resolves <paramref name="reference"/> against <paramref name="baseAddress"/> as a URL reference (RFC 3986 §5).</summary>
    /// <param name="baseAddress">An absolute address, or null for none.</param>
    /// <param name="reference">The reference as written in the document.</param>
    /// <returns>The absolute address; <paramref name="reference"/> unchanged when it is already absolute, when there is no usable base, or when it cannot be parsed.</returns>
    public static string Resolve(string? baseAddress, string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (string.IsNullOrEmpty(baseAddress) || reference.Length == 0 || reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return reference;
        }

        if (Uri.TryCreate(baseAddress, UriKind.Absolute, out Uri? b) && Uri.TryCreate(b, reference, out Uri? r))
        {
            return r.OriginalString.Length > 0 && r.IsAbsoluteUri ? r.AbsoluteUri : reference;
        }

        return reference;
    }

    /// <summary>Decodes an RFC 2397 <c>data:</c> URL into its bytes (base64 or percent-encoded). Nothing is fetched.</summary>
    /// <param name="url">The URL; it must start with <c>data:</c>.</param>
    /// <param name="maxBytes">The most decoded bytes accepted; checked before the buffer is allocated. Default 64 MiB.</param>
    /// <returns>The payload, or null when the URL is malformed or larger than <paramref name="maxBytes"/>.</returns>
    public static byte[]? DecodeDataUrl(string url, int maxBytes = 1 << 26)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? Text.FontCatalog.DecodeDataUrl(url, maxBytes) : null;
    }
}
