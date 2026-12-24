using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

/// <summary>
/// The engine's declaration grammar, offered to OneHtml's cascade so that a declaration the engine cannot parse is dropped
/// while the cascade collects declarations (CSS Syntax 3 §5.4.6, CSS Cascade 4 §4.3): it neither wins nor counts as
/// <c>!important</c>, and an earlier valid declaration of the property stands.
/// </summary>
/// <remarks>
/// Pass <see cref="Validator"/> as <c>StyleSourceOptions.DeclarationValidator</c> wherever a <c>DocumentStyles</c> is
/// created for this engine. <see cref="HtmlPage"/> does so itself. Without it an invalid value that the cascade already
/// selected computes as <c>unset</c> and raises an <see cref="DiagnosticKind.InvalidValue"/> diagnostic.
/// OneHtml asks only about properties it does not type itself, and not about values that contain <c>var()</c>; those are
/// checked at computed-value time (CSS Variables 1 §3.2) and still end up as <c>unset</c>.
/// </remarks>
public static class StyleValidation
{
    private static readonly Checker Shared = new(quirks: false);
    private static readonly Checker SharedQuirks = new(quirks: true);

    /// <summary>
    /// A deterministic, thread-safe <c>StyleSourceOptions.DeclarationValidator</c> that accepts exactly the values the engine
    /// parses for the properties it computes, and the declared name of every property it does not know (the engine ignores those).
    /// </summary>
    public static DeclarationValidator Validator => Shared.Validate;

    // The validator of a document in quirks mode, which also takes a unitless length (CSS Values 4 appendix C).
    internal static DeclarationValidator QuirksValidator => SharedQuirks.Validate;

    private sealed class Checker(bool quirks)
    {
        private readonly object _gate = new();
        private readonly StyleComputer _computer = new() { QuirkyLengths = quirks };
        private readonly List<(PropertyId Id, ComponentValueList Value)> _scratch = new(8);

        public bool Validate(string property, TokenRange value, StyleOrigin origin)
        {
            bool isLonghand = Properties.TryGet(property, out PropertyId id);
            if (!isLonghand && ShorthandFallbacks.LogicalCornerShapeGrammar(property) is { } grammar)
            {
                // The flow-relative corner shapes (CSS Borders 4 section 3.7) take the grammar of their physical counterparts.
                property = grammar;
                isLonghand = Properties.TryGet(property, out id);
            }

            if (!isLonghand && !ShorthandFallbacks.IsHandledForCascade(property))
            {
                return true;
            }

            // The range is a view over OneHtml's own token tree, so the engine's parsers read it without re-parsing the text.
            ComponentValueList list = value.ToList();
            lock (_gate)
            {
                if (isLonghand)
                {
                    return _computer.IsValid(id, list);
                }

                _scratch.Clear();
                if (!ShorthandFallbacks.Expand(property, list, _scratch))
                {
                    return false;
                }

                foreach ((PropertyId Id, ComponentValueList Value) item in _scratch)
                {
                    // Expansion repeats a CSS-wide keyword into every longhand; those need no grammar.
                    if (CssWideKeywords.Detect(item.Value) == CssWideKeyword.None && !_computer.IsValid(item.Id, item.Value))
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }
}
