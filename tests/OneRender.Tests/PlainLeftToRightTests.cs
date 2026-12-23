using System;
using OneFont;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

public sealed class PlainLeftToRightTests
{
    // Whatever the check lets skip the algorithm must be what the algorithm would have answered: level 0 everywhere.
    [Fact]
    public void TextTakenAsLeftToRightResolvesToLevelZero()
    {
        string[] atoms =
        [
            "a", "Z", "1", "٣", " ", ".", ",", "+", "$", "(", ")", "\t", "\n", "\u00A0", "\u0300", "\u2013", "\u2019", "\u2192", "\u200B", "\u200D",
            "\u200E", "\u200F", "\u2028", "\u2029", "\u202A", "\u202B", "\u202C", "\u202D", "\u202E", "\u2066", "\u2067", "\u2068", "\u2069",
            "\u05D0", "\u0627", "\u0660", "\u061C", "\u3042", "\u6F22", "\uFB1D", "\uFB50", "\uFE70", "\uFEFF", "\uFFFC", "\uD83D\uDE00",
            "\uD802\uDC00", "\uD803\uDE60", "\uD83A\uDD00", "\uD83B\uDE00", "\uD835\uDFD9",
        ];
        var random = new Random(9);
        Span<char> text = stackalloc char[64];
        int plain = 0;
        for (int round = 0; round < 20_000; round++)
        {
            int n = 0;
            for (int i = random.Next(1, 9); i > 0; i--)
            {
                string atom = atoms[random.Next(atoms.Length)];
                atom.CopyTo(text[n..]);
                n += atom.Length;
            }

            if (!InlineWorker.IsPlainLeftToRight(text[..n]))
            {
                continue;
            }

            plain++;
            byte[] levels = TextShaping.GetBidiLevels(text[..n], TextDirection.LeftToRight, out int paragraph);
            Assert.Equal(0, paragraph);
            Assert.True(Array.TrueForAll(levels, level => level == 0), string.Join(' ', Array.ConvertAll(text[..n].ToArray(), c => ((int)c).ToString("X4"))));
        }

        Assert.True(plain > 1000);
        Assert.True(InlineWorker.IsPlainLeftToRight("Pages \u2013 the reader\u2019s list \u2192 \u6F22\u5B57 \uD83D\uDE00"));
        Assert.False(InlineWorker.IsPlainLeftToRight("abc \u05D0"));
    }
}
