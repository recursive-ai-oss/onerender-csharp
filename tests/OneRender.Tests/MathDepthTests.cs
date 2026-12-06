using OneRender.Style;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>math-depth, math-style and font-size: math (CSS Fonts 4 section 2.6, MathML Core section 3).</summary>
public class MathDepthTests
{
    private static StyleDeclaration D(string css)
    {
        var d = new StyleDeclaration();
        foreach (string part in css.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = part.IndexOf(':', StringComparison.Ordinal);
            Assert.True(d.TrySet(part[..colon].Trim(), part[(colon + 1)..].Trim()), "could not set " + part);
        }

        return d;
    }

    private static ComputedValues Compute(string css, string parentCss)
    {
        var tree = new StyledTree();
        tree.Styles.SetViewport(800, 600);
        StyledNode root = tree.AddRoot("html", D(string.Empty));
        StyledNode parent = tree.AddElement(root, "div", D(parentCss));
        return tree.AddElement(parent, "span", D(css)).Values;
    }

    [Fact]
    public void AutoAddCountsACompactParentOnly()
    {
        Assert.Equal(1, Compute("math-depth: auto-add", "math-style: compact").Ext.MathDepth);
        Assert.Equal(0, Compute("math-depth: auto-add", "math-style: normal").Ext.MathDepth);
        Assert.Equal(0, Compute("math-depth: auto-add", string.Empty).Ext.MathDepth);
    }

    [Fact]
    public void AddAndIntegerForms()
    {
        Assert.Equal(5, Compute("math-depth: add(2)", "math-depth: 3").Ext.MathDepth);
        Assert.Equal(1, Compute("math-depth: add(-2)", "math-depth: 3").Ext.MathDepth);
        Assert.Equal(7, Compute("math-depth: 7", "math-depth: 3").Ext.MathDepth);
        Assert.Equal(3, Compute(string.Empty, "math-depth: 3").Ext.MathDepth); // inherited
    }

    [Fact]
    public void FontSizeMathScalesByTheDepthChangeOnly()
    {
        Assert.Equal(100 * 0.71, Compute("font-size: math; math-depth: 1", "font-size: 100px").FontSize, 9);
        Assert.Equal(100, Compute("font-size: math", "font-size: 100px").FontSize);
        Assert.Equal(100 / 0.71, Compute("font-size: math; math-depth: add(-1)", "font-size: 100px").FontSize, 9);
        // Without font-size: math the depth does not touch the size (the size is inherited).
        Assert.Equal(100, Compute("math-depth: 1", "font-size: 100px").FontSize);
        // Descending and coming back is not clamped at one pixel on the way.
        ComputedValues down = Compute("font-size: math; math-depth: add(8)", "font-size: 12px");
        Assert.True(down.FontSize < 1);
    }
}
