using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

internal static partial class ShorthandFallbacks
{
    private static readonly string[] TryOrderWords = ["normal", "most-width", "most-height", "most-block-size", "most-inline-size"];

    // CSS Anchor Positioning 1 §6.3: position-try = <'position-try-order'>? <'position-try-fallbacks'>. A missing order is the initial value.
    private static bool ExpandPositionTry(ComponentValueList value, List<(PropertyId, ComponentValueList)> output)
    {
        string text = value.Raw.ToString().Trim();
        string order = "normal";
        int space = text.IndexOfAny([' ', '\t', '\n', '\r']);
        string head = space < 0 ? text : text[..space];
        if (Array.Exists(TryOrderWords, w => w.Equals(head, StringComparison.OrdinalIgnoreCase)) && space > 0)
        {
            order = head;
            text = text[(space + 1)..].Trim();
        }

        if (text.Length == 0)
        {
            return false;
        }

        output.Add((PropertyId.PositionTryOrder, CssTree.ParseComponentValueList(order).Values));
        output.Add((PropertyId.PositionTryFallbacks, CssTree.ParseComponentValueList(text).Values));
        return true;
    }
}
