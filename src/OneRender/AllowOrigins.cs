namespace OneRender;

// The content of <meta name="responsive-embedded-sizing"> (HTML, the meta name; CSP 3 §6.7 source lists): "allow-origins=" and the
// origins that may learn the document's size. Read for documents the engine shows in frames itself. Anything not understood matches nothing.
internal static class AllowOrigins
{
    private const string Prefix = "allow-origins=";
    private const int MaxLength = 4096;

    /// <summary>Whether the list names the origin of <paramref name="embedder"/>; <paramref name="embedded"/> is the address of the document holding it.</summary>
    public static bool Permits(string? content, string? embedder, string? embedded)
    {
        if (content is null || content.Length > MaxLength || !content.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        bool outerKnown = Uri.TryCreate(embedder, UriKind.Absolute, out Uri? outer);
        bool innerKnown = Uri.TryCreate(embedded, UriKind.Absolute, out Uri? inner);
        // Without addresses, a document is of its embedder's origin only when neither has one of its own.
        bool same = outerKnown && innerKnown ? SameOrigin(outer!, inner!) : !outerKnown && !innerKnown;
        ReadOnlySpan<char> list = content.AsSpan(Prefix.Length);
        foreach (Range range in list.SplitAny("\t\n\f\r "))
        {
            ReadOnlySpan<char> source = list[range];
            if (source.Equals("*", StringComparison.Ordinal) || (same && source.Equals("'self'", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (!outerKnown || source.IsEmpty)
            {
                continue;
            }

            // A scheme-source ("https:") or an origin written out; host wildcards are not matched.
            if (source[^1] == ':')
            {
                if (SchemeMatches(source[..^1], outer!.Scheme))
                {
                    return true;
                }
            }
            else if (source.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(source.ToString(), UriKind.Absolute, out Uri? listed)
                && listed.AbsolutePath == "/" && SchemeMatches(listed.Scheme, outer!.Scheme)
                && string.Equals(listed.IdnHost, outer.IdnHost, StringComparison.OrdinalIgnoreCase)
                && (listed.Scheme == outer.Scheme ? listed.Port == outer.Port : listed.IsDefaultPort && outer.IsDefaultPort))
            {
                return true;
            }
        }

        return false;
    }

    // CSP 3 §6.7.2.9: a listed scheme also covers its secure form.
    private static bool SchemeMatches(ReadOnlySpan<char> listed, string scheme) =>
        listed.Equals(scheme, StringComparison.OrdinalIgnoreCase) || (scheme == "https" && listed.Equals("http", StringComparison.OrdinalIgnoreCase));

    private static bool SameOrigin(Uri a, Uri b) =>
        a.Scheme is "http" or "https" && a.Scheme == b.Scheme && a.Port == b.Port && string.Equals(a.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase);
}
