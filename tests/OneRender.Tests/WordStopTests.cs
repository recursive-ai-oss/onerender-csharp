using System;
using System.Collections.Generic;
using OneRender.Forms;
using Xunit;

namespace OneRender.Tests;

/// <summary>Where Ctrl+arrow stops in a text field. The stops are those Chrome 156 makes for the same values.</summary>
public class WordStopTests
{
    [Theory]
    [InlineData("foo..bar -- __ a._b can\u2019t", "20,16,15,12,9,5,3,0", "3,5,8,11,14,16,19,25")]
    [InlineData("a.b", "2,1,0", "1,2,3")]
    [InlineData("a. b", "3,1,0", "1,2,4")]
    [InlineData("a .b", "3,2,0", "1,3,4")]
    [InlineData("a.. b", "4,1,0", "1,3,5")]
    [InlineData("a ... b", "6,2,0", "1,5,7")]
    [InlineData("a._b", "1,0", "1,4")]
    [InlineData("a.,b", "3,1,0", "1,3,4")]
    [InlineData("a-b", "2,1,0", "1,2,3")]
    [InlineData("a - b", "4,2,0", "1,3,5")]
    [InlineData("a  --  b", "7,3,0", "1,5,8")]
    [InlineData("x (y) z", "6,4,3,2,0", "1,3,4,5,7")]
    [InlineData("(abc) d", "6,4,1,0", "1,4,5,7")]
    [InlineData("a,b c", "4,2,1,0", "1,2,3,5")]
    [InlineData("1,000.5 x", "8,0", "7,9")]
    [InlineData("$5.00 x", "6,1,0", "1,5,7")]
    [InlineData("a/b/c", "4,3,2,1,0", "1,2,3,4,5")]
    [InlineData("http://x.y/z", "11,10,9,8,7,4,0", "4,7,8,9,10,11,12")]
    [InlineData("hello, world!", "12,7,5,0", "5,6,12,13")]
    [InlineData("hi!!! there", "6,2,0", "2,5,11")]
    [InlineData("--a", "2,0", "2,3")]
    [InlineData("a--", "1,0", "1,3")]
    [InlineData("a .", "2,0", "1,3")]
    [InlineData(". a", "2,0", "1,3")]
    [InlineData("...   x", "6,0", "3,7")]
    [InlineData("a!?b", "3,1,0", "1,3,4")]
    [InlineData("don't stop", "6,0", "5,10")]
    [InlineData("foo_bar baz", "8,0", "7,11")]
    [InlineData("a   ", "0", "1,4")]
    [InlineData("   a", "3,0", "4")]
    [InlineData("\ud83d\ude00\ud83d\ude00 a", "5,0", "4,6")]
    [InlineData("a\ud83d\ude00b", "3,1,0", "1,3,4")]
    [InlineData("a + = b", "6,4,2,0", "1,3,5,7")]
    [InlineData("a ._. b", "6,2,0", "1,5,7")]
    [InlineData("ab: cd", "4,2,0", "2,3,6")]
    [InlineData("a@b.com x", "8,4,3,2,1,0", "1,2,3,4,7,9")]
    [InlineData("3.14 x", "5,0", "4,6")]
    [InlineData("v1.2-rc x", "8,5,4,0", "4,5,7,9")]
    [InlineData("a  \t b", "5,0", "1,6")]
    [InlineData("e.g. x", "5,3,2,1,0", "1,2,3,4,6")]
    [InlineData("''a''", "3,2,0", "2,3,5")]
    [InlineData("a _ b", "4,2,0", "1,3,5")]
    [InlineData("a:b c", "4,2,1,0", "1,2,3,5")]
    [InlineData("a1.b", "3,2,0", "2,3,4")]
    [InlineData("1.a", "2,1,0", "1,2,3")]
    [InlineData("ab'1", "3,2,0", "2,3,4")]
    [InlineData("a\u00b7b", "0", "3")]
    [InlineData("1_000", "0", "5")]
    [InlineData("a_.", "2,0", "3")]
    [InlineData("_ a _b", "4,2,0", "1,3,6")]
    [InlineData("e.1", "2,1,0", "1,2,3")]
    [InlineData("1,a", "2,1,0", "1,2,3")]
    [InlineData("a\u2014b", "2,1,0", "1,2,3")]
    [InlineData("a\u00a0b", "2,0", "1,3")]
    [InlineData("3\u00b0C x", "4,2,1,0", "1,2,3,5")]
    [InlineData("\u0430\u0431.\u0432", "3,2,0", "2,3,4")]
    [InlineData("caf\u00e9.au", "5,4,0", "4,5,7")]
    [InlineData("a''b", "3,1,0", "1,3,4")]
    [InlineData("1..2", "3,1,0", "1,3,4")]
    public void StopsAreChromes(string value, string left, string right)
    {
        Assert.Equal(left, Stops(value, value.Length, WordStops.Previous));
        Assert.Equal(right, Stops(value, 0, WordStops.Next));
    }

    private delegate int Step(ReadOnlySpan<char> text, int offset);

    private static string Stops(string value, int at, Step step)
    {
        var stops = new List<int>();
        for (int next = step(value, at); next != at; next = step(value, at))
        {
            stops.Add(at = next);
        }

        return string.Join(',', stops);
    }

    [Theory]
    [InlineData("ab  \n  cd", 7, 5)] // to the start of the line first
    [InlineData("a\n  b", 4, 2)]
    [InlineData("a\n\nb", 3, 2)]
    public void BackwardStopsAtTheStartOfAnIndentedLine(string value, int from, int to) => Assert.Equal(to, WordStops.Previous(value, from));

    [Theory]
    [InlineData("ab  \n  cd", 2, 4)] // spaces before a line break are a step of their own
    [InlineData("a \nb", 1, 2)]
    public void ForwardStopsBeforeALineBreak(string value, int from, int to) => Assert.Equal(to, WordStops.Next(value, from));

    [Fact]
    public void ADoubleClickPastTheEndOfALineTakesItsBreak()
    {
        var editor = new TextEditor();
        editor.SetValue("gamma\nlast");
        editor.WordAt(5, out int start, out int end);
        Assert.Equal((5, 6), (start, end));
    }
}
