using RecursiveAI.OneHtml.Css;

namespace OneRender;

/// <summary>
/// What the modifiers of a <c>url()</c> ask of the request for it (CSS Values 5 "Request URL Modifiers"). The engine fetches nothing: a host
/// that does applies them.
/// </summary>
/// <param name="CrossOrigin"><c>cross-origin()</c>: <c>anonymous</c> or <c>use-credentials</c>; null when not given.</param>
/// <param name="Integrity"><c>integrity()</c>: the integrity metadata as written; null when not given.</param>
/// <param name="ReferrerPolicy"><c>referrer-policy()</c>: the policy keyword in lower case; null when not given.</param>
public readonly record struct UrlRequestModifiers(string? CrossOrigin, string? Integrity, string? ReferrerPolicy)
{
    // The modifiers after the address among the children of a url() function; null when there are none.
    internal static UrlRequestModifiers? Of(IEnumerable<ComponentValue> children)
    {
        UrlRequestModifiers? found = null;
        foreach (ComponentValue c in children)
        {
            if (c.Kind != ComponentValueKind.Function)
            {
                continue;
            }

            foreach (ComponentValue a in c.Children)
            {
                if (a.IsWhitespace || a.Kind != ComponentValueKind.Token)
                {
                    continue;
                }

                found = (found ?? default).With(c.Token.Value, a.Token.Value);
                break;
            }
        }

        return found;
    }

    internal UrlRequestModifiers With(string function, string argument) =>
        function.Equals("cross-origin", StringComparison.OrdinalIgnoreCase) ? this with { CrossOrigin = argument.ToLowerInvariant() }
        : function.Equals("integrity", StringComparison.OrdinalIgnoreCase) ? this with { Integrity = argument }
        : function.Equals("referrer-policy", StringComparison.OrdinalIgnoreCase) ? this with { ReferrerPolicy = argument.ToLowerInvariant() }
        : this;

    // The modifiers as they follow the address in a serialized url(), each with the space before it.
    internal string CssText() =>
        (CrossOrigin is null ? string.Empty : " cross-origin(" + CrossOrigin + ")")
        + (Integrity is null ? string.Empty : " integrity(" + CssSerializer.SerializeString(Integrity) + ")")
        + (ReferrerPolicy is null ? string.Empty : " referrer-policy(" + ReferrerPolicy + ")");
}
