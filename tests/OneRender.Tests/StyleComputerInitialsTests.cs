using OneRender.Style;
using RecursiveAI.OneHtml.Css;
using Xunit;
using DeclarationSource = OneRender.Style.DeclarationSource;

namespace OneRender.Tests;

/// <summary>
/// <see cref="StyleComputer"/> leaves the initial value of a property that is not inherited unwritten. These tests compare that with
/// writing every one of them, for each property declared alone with a range of values and for random mixes of declarations.
/// </summary>
public class StyleComputerInitialsTests
{
    private static readonly string[] Values =
    [
        "inherit", "initial", "none", "auto", "normal", "0", "1", "2", "3", "0.5", "10px", "-2px", "50%", "2em", "12px 4px", "1 2 3",
        "red", "transparent", "currentcolor", "solid", "dashed", "hidden", "visible", "scroll", "clip", "block", "inline", "flex", "grid",
        "table", "contents", "list-item", "math", "absolute", "relative", "fixed", "sticky", "left", "right", "center", "start", "end",
        "top", "bottom", "baseline", "middle", "sub", "super", "stretch", "space-between", "row", "column", "wrap", "nowrap", "reverse",
        "bold", "italic", "small-caps", "uppercase", "underline", "line-through", "wavy", "both", "x", "y", "inline-start", "inline-end",
        "vertical-rl", "vertical-lr", "rtl", "ltr", "isolate", "plaintext", "break-all", "anywhere", "pre", "balance", "contain", "cover",
        "strict", "size", "inline-size", "layout", "paint", "style", "content", "border-box", "content-box", "padding-box", "text",
        "multiply", "screen", "preserve-3d", "flat", "pointer", "crosshair", "textfield", "button", "page", "avoid", "all", "always",
        "smooth", "mandatory", "proximity", "thin", "thick", "medium", "large", "from-font", "slice", "clone", "forwards", "infinite",
        "ease-in", "paused", "running", "alternate", "1s", "90deg", "1fr", "repeat(2, 1fr)", "span 2", "dense", "\"a\"", "\"a b\"",
        "url(a.png)", "linear-gradient(red, blue)", "rotate(10deg)", "blur(2px)", "drop-shadow(1px 1px red)", "1px 1px 2px red",
        "1px solid red", "circle(10px)", "inset(1px)", "path(\"M0 0L1 1\")", "rect(1px, 2px, 3px, 4px)", "--a", "fit-content",
        "min-content", "max-content", "-webkit-box", "round", "bevel", "notch", "scoop", "square", "disc", "decimal", "outside", "inside",
        "2 / 3", "counter(c)", "c 1", "thumb", "stable", "both-edges", "nearest", "x mandatory", "legacy", "match-parent", "evenodd",
        "nonzero", "butt", "miter", "painted", "economy", "exact", "light dark", "dark", "bar", "block-start", "self-start",
        "anchor-center", "most-height", "flip-block", "text-bottom", "ruby", "ruby-text", "over", "under", "spell-out", "discrete",
    ];

    private sealed class Declarations : DeclarationSource
    {
        public Dictionary<PropertyId, ComponentValueList> Specified { get; } = [];

        public HashSet<PropertyId> Inherited { get; } = [];

        public override ValueOrigin Get(PropertyId id, out ComponentValueList value)
        {
            value = default;
            if (Specified.TryGetValue(id, out ComponentValueList own))
            {
                value = own;
                return ValueOrigin.Specified;
            }

            return Inherited.Contains(id) ? ValueOrigin.Inherit : ValueOrigin.Initial;
        }
    }

    private static readonly ComputeEnvironment Env = new(800, 600, 16);

    private static ComponentValueList Parse(string text) => CssTree.ParseComponentValueList(text).Values;

    // The parent takes the same declarations, so that what a child takes or must not take from it is not initial either.
    private static List<string> Compare(StyleComputer skipping, StyleComputer writing, Declarations declarations, string label)
    {
        var failures = new List<string>();
        ComputedValues parent = writing.Compute(declarations, in ComputedValues.Initial, false, in Env, false);
        Check(declarations, "declared");
        Check(new Declarations(), "below");
        var inherits = new Declarations();
        inherits.Inherited.UnionWith(declarations.Specified.Keys);
        Check(inherits, "inherit");
        return failures;

        void Check(Declarations child, string what)
        {
            ComputedValues a = skipping.Compute(child, in parent, true, in Env, false);
            ComputedValues b = writing.Compute(child, in parent, true, in Env, false);
            if (!ComputedValues.ValueEquals(in a, in b))
            {
                failures.Add(label + " (" + what + ")");
            }
        }
    }

    private static (StyleComputer Skipping, StyleComputer Writing) Computers() =>
        (new StyleComputer(), new StyleComputer { Unwritten = new bool[Properties.Count] });

    [Fact]
    public void EachPropertyAloneComputesAsWithEveryInitialWritten()
    {
        (StyleComputer skipping, StyleComputer writing) = Computers();
        var failures = new List<string>();
        int declared = 0;
        for (int i = 0; i < Properties.Count; i++)
        {
            var id = (PropertyId)i;
            foreach (string text in Values)
            {
                ComponentValueList value = Parse(text);
                if (!writing.IsValid(id, value))
                {
                    continue;
                }

                declared++;
                var declarations = new Declarations();
                declarations.Specified[id] = value;
                List<string> found = Compare(skipping, writing, declarations, Properties.NameOf(id) + ": " + text);
                if (found.Count > 0)
                {
                    failures.Add(found[0]);
                    break;
                }
            }
        }

        Assert.True(declared > Properties.Count, "too few of the values parse");
        Assert.Empty(failures);
    }

    [Fact]
    public void MixedDeclarationsComputeAsWithEveryInitialWritten()
    {
        (StyleComputer skipping, StyleComputer writing) = Computers();
        var valid = new List<(PropertyId Id, ComponentValueList Value, string Text)>();
        for (int i = 0; i < Properties.Count; i++)
        {
            foreach (string text in Values)
            {
                ComponentValueList value = Parse(text);
                if (writing.IsValid((PropertyId)i, value))
                {
                    valid.Add(((PropertyId)i, value, text));
                }
            }
        }

        var random = new Random(1);
        for (int round = 0; round < 3000; round++)
        {
            var declarations = new Declarations();
            var label = new System.Text.StringBuilder();
            for (int k = random.Next(2, 24); k > 0; k--)
            {
                (PropertyId id, ComponentValueList value, string text) = valid[random.Next(valid.Count)];
                declarations.Specified[id] = value;
                label.Append(Properties.NameOf(id)).Append(": ").Append(text).Append("; ");
            }

            Assert.Empty(Compare(skipping, writing, declarations, label.ToString()));
        }
    }

    [Theory]
    [InlineData("flow-tolerance")]
    [InlineData("fit-tolerance")]
    public void EitherNameOfTheToleranceTakesEffect(string name)
    {
        var declarations = new Declarations();
        Assert.True(Properties.TryGet(name, out PropertyId id));
        declarations.Specified[id] = Parse("7px");
        ComputedValues values = new StyleComputer().Compute(declarations, in ComputedValues.Initial, false, in Env, false);
        Assert.Equal(Length.FromPx(7), values.FlowTolerance);
    }
}
