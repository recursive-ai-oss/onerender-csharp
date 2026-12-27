using System.Globalization;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

/// <summary>
/// The custom properties set in the blocks of an <c>@keyframes</c> rule (CSS Animations 1 §3.1: a custom property is animatable when it is
/// registered, and animates discretely otherwise). The cascade's keyframe list leaves them out, so they are read from the rule itself:
/// the last rule of the name wins, blocks with the same offset merge with the later declaration winning.
/// </summary>
internal static class KeyframeCustomProperties
{
    private const int MaxBlocks = 4096;
    private const int MaxRuleDepth = 16;

    /// <summary>One offset of the rule: the custom property values at it, and the block's <c>animation-timing-function</c> and <c>animation-composition</c> when it names them.</summary>
    internal sealed class Block
    {
        public double Offset;
        public string? Timing;
        public string? Composition;
        public List<KeyValuePair<string, string>> Values = [];
    }

    /// <summary>The blocks of the <c>@keyframes</c> rule called <paramref name="animationName"/> that set a custom property, in offset order; empty when none.</summary>
    /// <param name="styles">The cascade whose sheets are read.</param>
    /// <param name="animationName">The animation name, as <c>animation-name</c> gives it.</param>
    internal static List<Block> Find(DocumentStyles styles, string animationName)
    {
        CssNode? found = null;
        var stack = new Stack<IEnumerator<CssNode>>();
        foreach (StyleSheetInfo info in styles.Sheets)
        {
            stack.Push(((IEnumerable<CssNode>)info.Sheet.Rules).GetEnumerator());
            while (stack.Count > 0)
            {
                IEnumerator<CssNode> rules = stack.Peek();
                if (!rules.MoveNext())
                {
                    rules.Dispose();
                    stack.Pop();
                    continue;
                }

                CssNode node = rules.Current;
                if (node.Kind != CssNodeKind.AtRule)
                {
                    continue;
                }

                if (node.AtRuleKind is AtRuleKind.Layer or AtRuleKind.Supports or AtRuleKind.Media && node.HasBlock && stack.Count < MaxRuleDepth && (node.AtRuleKind != AtRuleKind.Supports || HtmlPage.SupportsHolds(node)))
                {
                    stack.Push(node.Rules.GetEnumerator());
                    continue;
                }

                if (node.AtRuleKind == AtRuleKind.Keyframes && Unquote(node.PreludeText.Trim().ToString()).Equals(animationName, StringComparison.Ordinal))
                {
                    found = node;
                }
            }
        }

        var blocks = new List<Block>();
        if (found is not { } rule)
        {
            return blocks;
        }

        int count = 0;
        foreach (CssNode child in rule.Rules)
        {
            if (child.Kind != CssNodeKind.QualifiedRule || ++count > MaxBlocks)
            {
                continue;
            }

            var values = new List<KeyValuePair<string, string>>();
            string? timing = null, composition = null;
            foreach (CssNode d in child.Declarations)
            {
                string value = d.ValueText.Trim().ToString();
                if (d.IsCustomProperty)
                {
                    values.Add(new KeyValuePair<string, string>(d.Name, value));
                }
                else if (d.NameEqualsIgnoreCase("animation-timing-function"))
                {
                    timing = value;
                }
                else if (d.NameEqualsIgnoreCase("animation-composition"))
                {
                    composition = value;
                }
            }

            if (values.Count == 0)
            {
                continue;
            }

            foreach (string selector in child.PreludeText.ToString().Split(','))
            {
                if (!TryOffset(selector.Trim(), out double offset))
                {
                    continue;
                }

                Block? block = blocks.Find(b => b.Offset == offset);
                if (block is null)
                {
                    block = new Block { Offset = offset };
                    blocks.Add(block);
                }

                block.Timing = timing ?? block.Timing;
                block.Composition = composition ?? block.Composition;
                block.Values.AddRange(values);
            }
        }

        blocks.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
        return blocks;
    }

    private static bool TryOffset(string s, out double offset)
    {
        offset = 0;
        if (s.Equals("from", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (s.Equals("to", StringComparison.OrdinalIgnoreCase))
        {
            offset = 1;
            return true;
        }

        if (s.EndsWith('%') && double.TryParse(s.AsSpan(0, s.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double p) && p is >= 0 and <= 100)
        {
            offset = p / 100;
            return true;
        }

        return false;
    }

    private static string Unquote(string text) =>
        text.Length >= 2 && (text[0] == '"' || text[0] == '\'') && text[^1] == text[0] ? text.Substring(1, text.Length - 2) : text;
}
