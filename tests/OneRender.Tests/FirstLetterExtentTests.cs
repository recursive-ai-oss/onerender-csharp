using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>The characters ::first-letter takes (CSS Pseudo-Elements 4 section 2.2).</summary>
public class FirstLetterExtentTests
{
    private static string Taken(string text)
    {
        FirstLetterExtent.Phase phase = FirstLetterExtent.Phase.Start;
        return FirstLetterExtent.Step(text, ref phase, out int start, out int length) ? text.Substring(start, length) : "";
    }

    [Theory]
    [InlineData("\" Test", "\" T")]
    [InlineData("\"   Test", "\"   T")]
    [InlineData("\"\u2000Test", "\"\u2000T")]
    [InlineData("\"\u00A0Test", "\"\u00A0T")]
    [InlineData("T\u2000\"est", "T\u2000\"")]
    [InlineData("\" ", "\"")]
    public void PunctuationTakesTheTypographicSpacesBeforeTheLetter(string text, string expected) => Assert.Equal(expected, Taken(text));
}
