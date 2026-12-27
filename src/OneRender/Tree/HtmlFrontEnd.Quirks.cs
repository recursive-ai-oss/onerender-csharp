using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

// HTML rendering section, margin collapsing quirks: the elements whose default margins a quirks-mode page may drop are marked here, and
// layout decides where (BlockLayoutEngine.Quirks.cs).
public sealed partial class HtmlFrontEnd
{
    private bool Quirky => _tree.SourceDocument?.Mode == QuirksMode.Quirks;

    private static bool HasDefaultMargins(string tag) => tag is "blockquote" or "dir" or "dl" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "listing"
        or "menu" or "ol" or "p" or "plaintext" or "pre" or "ul" or "xmp"
        // A form has no start margin, but browsers treat that zero as a default one: an empty form drops its end margin with it.
        or "form";

    // Only a margin the user agent style sheet gave counts: one an author or user declared is theirs, whatever its value. The end margin
    // is dropped for fewer elements than the start margin (measured from Chrome 156).
    private void ApplyQuirkyMargins(Node element, int idx, string tag)
    {
        if (!Quirky || !HasDefaultMargins(tag) || _tree.ComputedSourceOf(idx) is not { } source)
        {
            return;
        }

        ComputedValues v = _tree.Styles[_tree.StyleOf(idx)];
        // The block axis of a vertical flow is horizontal on the page (CSS Writing Modes 4 section 6).
        (string start, string end) = v.WritingMode switch
        {
            WritingModeKind.HorizontalTb => ("margin-top", "margin-bottom"),
            WritingModeKind.VerticalLr or WritingModeKind.SidewaysLr => ("margin-left", "margin-right"),
            _ => ("margin-right", "margin-left"),
        };
        QuirkyMargin quirky = IsDefault(source, start) || (tag is "form" && source.GetSource(start) is null) ? QuirkyMargin.Start : QuirkyMargin.None;
        if (tag is "p" or "pre" or "listing" or "xmp" or "plaintext" && IsDefault(source, end))
        {
            quirky |= QuirkyMargin.End;
        }

        if (quirky != v.QuirkyMargins)
        {
            v.QuirkyMargins = quirky;
            _tree.ReplaceStyle(idx, _tree.Styles.Derive(_tree.StyleOf(idx), in v));
        }
    }

    private static bool IsDefault(ComputedStyle source, string property) => source.GetSource(property) is { Origin: StyleOrigin.UserAgent };
}
