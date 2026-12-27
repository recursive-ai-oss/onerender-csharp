using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The label of a submit or reset <c>input</c> is its <c>value</c> attribute, also an empty one; "Submit" and "Reset" stand in only for a
/// missing attribute (HTML, the input element in the Submit Button and Reset Button states).
/// </summary>
public class ButtonInputLabelTests
{
    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    [Theory]
    [InlineData("submit")]
    [InlineData("reset")]
    public void AnEmptyValueIsAnEmptyLabel(string type)
    {
        MutableDocument md = MutableDocument.Parse(
            $"<!DOCTYPE html><body><input id=missing type={type}> <input id=empty type={type} value=''> <input id=plain type=button value=''>"
            + $" <input id=given type={type} value=Go>");
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode empty = md.Root.QuerySelector("#empty");
        double bare = p.GetBoundingClientRect(md.Root.QuerySelector("#plain")).Width;
        double labelled = p.GetBoundingClientRect(md.Root.QuerySelector("#missing")).Width;
        double height = p.GetBoundingClientRect(md.Root.QuerySelector("#given")).Height;
        Assert.True(labelled > bare + 10);
        Assert.Equal(bare, p.GetBoundingClientRect(empty).Width);
        Assert.Equal(height, p.GetBoundingClientRect(empty).Height);

        // A script sets the attribute, empties it and takes it away.
        foreach ((string? value, double width) in new (string?, double)[] { ("Go", double.NaN), (string.Empty, bare), (null, labelled), (string.Empty, bare) })
        {
            if (value is null)
            {
                empty.RemoveAttribute("value");
            }
            else
            {
                empty.SetAttribute("value", value);
            }

            double now = p.GetBoundingClientRect(empty).Width;
            if (!double.IsNaN(width))
            {
                Assert.Equal(width, now);
            }
            else
            {
                Assert.True(now > bare);
            }

            Assert.Equal(height, p.GetBoundingClientRect(empty).Height);
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, value ?? "removed", Options());
        }
    }
}
