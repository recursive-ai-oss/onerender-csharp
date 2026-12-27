using OneRender.Style;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

// One pass over a sheet answers for every word what a search for that word alone answers.
public class SheetWordsTests
{
    [Fact]
    public void OnePassFindsWhatASearchForEachWordFinds()
    {
        var random = new Random(7);
        for (int round = 0; round < 500; round++)
        {
            var text = new System.Text.StringBuilder();
            for (int piece = random.Next(12); piece > 0; piece--)
            {
                string word = SheetWords.Words[random.Next(SheetWords.Words.Length)];
                int from = random.Next(3) == 0 ? random.Next(word.Length) : 0;
                string part = word[from..(random.Next(4) == 0 ? random.Next(from, word.Length) : word.Length)];
                text.Append(random.Next(3) == 0 ? part.ToUpperInvariant() : part).Append(random.Next(2) == 0 ? " " : string.Empty);
            }

            string css = text.ToString();
            ulong found = SheetWords.Read(css);
            for (int i = 0; i < SheetWords.Words.Length; i++)
            {
                Assert.True(css.Contains(SheetWords.Words[i], StringComparison.OrdinalIgnoreCase) == ((found & (1UL << i)) != 0), SheetWords.Words[i] + " in " + css);
            }
        }
    }

    [Fact]
    public void AWordOutsideTheListIsStillAnswered()
    {
        Stylesheet sheet = Stylesheet.Parse("a { color: red }");
        Assert.True(sheet.Mentions("COLOR"));
        Assert.False(sheet.Mentions("animation"));
        Assert.False(sheet.Mentions("outline"));
    }
}
