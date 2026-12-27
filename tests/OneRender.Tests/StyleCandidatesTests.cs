using System.Linq;
using System.Numerics;
using System.Text;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;
using DeclarationSource = OneRender.Style.DeclarationSource;

namespace OneRender.Tests;

/// <summary>
/// <see cref="StyleComputer"/> asks a cascaded style only for the properties it lists as possibly set. These tests compare that with asking
/// for every property, on random style sheets, element by element down the tree.
/// </summary>
public class StyleCandidatesTests
{
    private static readonly string[] Names =
    [
        .. Enumerable.Range(0, Properties.Count).Select(i => Properties.NameOf((PropertyId)i)),
        "all", "margin", "padding", "border", "border-top", "background", "font", "white-space", "flex", "grid", "grid-area", "gap", "inset",
        "outline", "columns", "text-decoration", "text-emphasis", "mask", "offset", "place-items", "overflow", "list-style", "border-radius",
        "border-image", "border-spacing", "margin-inline", "margin-inline-start", "inline-size", "block-size", "inset-inline-start",
        "border-block-end", "padding-block", "-webkit-user-select", "-webkit-box-orient", "word-wrap", "corner-start-start-shape",
        "corner-block-start-shape", "-onerender-host-scope",
    ];

    // Shared keywords come up often: they are what leaves a property reading initial although it was declared.
    private static readonly string[] Values =
    [
        "initial", "initial", "inherit", "unset", "revert", "none", "auto", "normal", "0", "1", "2", "10px", "50%", "2em", "red",
        "transparent", "currentcolor", "solid", "hidden", "scroll", "block", "inline", "flex", "grid", "list-item", "math", "contents",
        "absolute", "left", "center", "bold", "italic", "uppercase", "underline", "vertical-rl", "rtl", "pre", "nowrap", "monospace",
        "var(--a)", "var(--none)", "1px solid red", "pointer", "bevel", "all", "text", "-webkit-box",
    ];

    // Answers as the source it wraps, but cannot tell which properties are set.
    private sealed class EveryProperty(DeclarationSource inner) : DeclarationSource
    {
        public override ValueOrigin Get(PropertyId id, out ComponentValueList value) => inner.Get(id, out value);

        public override string? SheetUrl(PropertyId id) => inner.SheetUrl(id);

        public override SpecifiedValue GetSpecified(PropertyId id) => inner.GetSpecified(id);

        public override int TreeOf(PropertyId id) => inner.TreeOf(id);
    }

    private static string Declarations(Random random)
    {
        var text = new StringBuilder();
        for (int n = random.Next(8); n >= 0; n--)
        {
            text.Append(Names[random.Next(Names.Length)]).Append(':').Append(Values[random.Next(Values.Length)]).Append(';');
        }

        if (random.Next(4) == 0)
        {
            text.Append("--a:").Append(Values[random.Next(Values.Length)]).Append(';');
        }

        return text.ToString();
    }

    private static string Page(Random random)
    {
        var sheet = new StringBuilder();
        for (int i = 0; i < 24; i++)
        {
            string selector = random.Next(6) switch { 0 => "div", 1 => "span", 2 => "p::first-letter", 3 => ".c" + random.Next(4) + "::before", _ => ".c" + random.Next(8) };
            sheet.Append(selector).Append('{').Append(Declarations(random)).Append('}');
        }

        var body = new StringBuilder();
        var open = new Stack<string>();
        for (int i = 0; i < 40; i++)
        {
            string tag = random.Next(8) switch { 0 => "p", 1 => "span", 2 => "table", 3 => "button", _ => "div" };
            body.Append('<').Append(tag).Append(" class='c").Append(random.Next(8)).Append(" c").Append(random.Next(8)).Append('\'');
            if (random.Next(5) == 0)
            {
                body.Append(" style='").Append(Declarations(random)).Append('\'');
            }

            body.Append(">text");
            open.Push(tag);
            while (open.Count > 0 && random.Next(3) == 0)
            {
                body.Append("</").Append(open.Pop()).Append('>');
            }
        }

        return "<!DOCTYPE html><style>" + sheet + "</style><body>" + body;
    }

    [Fact]
    public void ListedPropertiesGiveWhatAskingForEveryPropertyGives()
    {
        var listed = new StyleComputer();
        var every = new StyleComputer();
        var source = new OneHtmlSource();
        var env = new ComputeEnvironment(800, 600, 16);
        var candidates = new ulong[(Properties.Count + 63) / 64];
        int compared = 0, asked = 0;
        var failures = new List<string>();
        for (int seed = 0; seed < 300 && failures.Count < 5; seed++)
        {
            var random = new Random(seed);
            Document doc = Document.Parse(Page(random));
            DocumentStyles styles = DocumentStyles.Create(doc, new StyleContext(), new StyleSourceOptions { DeclarationValidator = StyleValidation.Validator });
            var computed = new Dictionary<int, ComputedValues>();
            foreach (Node element in Enumerable.Range(0, styles.Document.NodeCount).Select(styles.Document.GetNode).Where(n => n.IsElement))
            {
                bool hasParent = !element.Parent.IsNull && computed.ContainsKey(element.Parent.Index);
                ComputedValues parent = hasParent ? computed[element.Parent.Index] : ComputedValues.Initial;
                computed[element.Index] = Compare(styles.GetStyle(element), false, parent, hasParent, "element " + element.LocalName);
                foreach (PseudoElementKind kind in (PseudoElementKind[])[PseudoElementKind.Before, PseudoElementKind.FirstLetter])
                {
                    if (styles.GetPseudoStyle(element, kind) is { } pseudo)
                    {
                        Compare(pseudo, kind == PseudoElementKind.FirstLetter, computed[element.Index], true, kind.ToString());
                    }
                }
            }

            ComputedValues Compare(ComputedStyle style, bool inheritUndeclared, ComputedValues parent, bool hasParent, string what)
            {
                source.Reset(style, inheritUndeclared);
                ComputedValues a = listed.Compute(source, in parent, hasParent, in env, !hasParent);
                ComputedValues b = every.Compute(new EveryProperty(source), in parent, hasParent, in env, !hasParent);
                compared++;
                Array.Clear(candidates);
                Assert.True(source.TryMarkCandidates(candidates));
                foreach (ulong word in candidates)
                {
                    asked += BitOperations.PopCount(word);
                }

                if (!ComputedValues.ValueEquals(in a, in b) || listed.InvalidCount != every.InvalidCount)
                {
                    var names = new StringBuilder();
                    for (int i = 0; i < Properties.Count; i++)
                    {
                        ComputedValues one = a;
                        every.CopyProperty((PropertyId)i, ref one, in b, false);
                        if (!ComputedValues.ValueEquals(in one, in a))
                        {
                            names.Append(' ').Append(Properties.NameOf((PropertyId)i));
                        }
                    }

                    failures.Add("seed " + seed + " " + what + ":" + names);
                }

                return b;
            }
        }

        Assert.Empty(failures);
        Assert.True(compared > 5000, "too few styles compared: " + compared);
        Assert.True(asked / compared < 80, "the list does not narrow what is asked for: " + (asked / compared));
    }
}
