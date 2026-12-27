using System.Linq;
using System.Threading.Tasks;
using OneRender.Image;
using OneRender.Style;
using OneRender.Tests.Text;
using OneRender.Text;

namespace OneRender.Tests;

public class SharedFontsTests
{
    private static OneFont.FontFace FaceOf(TextFontProvider provider) => provider.Catalog.Resolve(TestFonts.Request("serif")).PrimaryFace!.Face;

    [Fact]
    public async Task ProvidersOnSeveralThreadsReadOneParsedFace()
    {
        OneFont.FontFace[] faces = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => FaceOf(FontProviders.CreateDefault()), TestContext.Current.CancellationToken)));
        Assert.All(faces, f => Assert.Same(faces[0], f));
    }

    [Fact]
    public void AFontAddedToOneProviderIsNotSeenByAnother()
    {
        TextFontProvider first = FontProviders.CreateDefault(), second = FontProviders.CreateDefault();
        int count = second.Catalog.FaceCount;
        first.Catalog.AddFont(FaceOf(first), "Page Own", 400, FontStyleKind.Normal);
        Assert.Equal(count, second.Catalog.FaceCount);
        Assert.Equal(count + 1, first.Catalog.FaceCount);
    }
}
