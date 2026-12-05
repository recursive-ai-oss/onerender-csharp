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

    /// <summary>
    /// Decodes a <c>data:</c> address (RFC 2397, base64 or percent-encoded) into its bytes, so a host's resource resolver can answer a
    /// document's inline images without a lookup of its own.
    /// </summary>
    /// <param name="address">The address as written, for example <c>data:image/png;base64,...</c>.</param>
    /// <param name="maxBytes">The most bytes accepted; larger payloads are refused before anything is allocated. At most 256 MiB.</param>
    /// <returns>The payload, or null when <paramref name="address"/> is not a well-formed <c>data:</c> address or is too large.</returns>
    public static byte[]? DecodeDataUrl(string address, int maxBytes = 64 << 20)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && maxBytes > 0 ? Text.FontCatalog.DecodeDataUrl(address, Math.Min(maxBytes, 256 << 20)) : null;
    }
}
