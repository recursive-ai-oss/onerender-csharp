using System;
using System.IO;
using OneRender.Text;
using Xunit;

namespace OneRender.Tests.Text;

// WOFF2 section 4: no extra data between or after the blocks (a decoder rejects it), and the loca entry's original length matches the
// table the glyf data rebuilds. A file with up to three bytes of padding after its last block is fine.
public class Woff2StructureTests
{
    private static byte[] Font()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 12 && !Directory.Exists(Path.Combine(dir, "testdata", "fonts")); i++)
        {
            dir = Path.GetFullPath(Path.Combine(dir, ".."));
        }

        return File.ReadAllBytes(Path.Combine(dir, "testdata", "fonts", "NotoSansHebrew-Subset-Regular.woff2"));
    }

    private static byte[] WithExtra(byte[] d, int extra)
    {
        byte[] r = new byte[d.Length + extra];
        d.CopyTo(r, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(r.AsSpan(8), (uint)r.Length);
        return r;
    }

    [Fact]
    public void TheShippedFileLoads() => Assert.Equal(FontLoadStatus.Ok, FontLoader.Load(Font()).Status);

    [Fact]
    public void FourExtraBytesAfterTheLastBlockAreRejected()
    {
        byte[] d = Font();
        FontLoadResult r = FontLoader.Load(WithExtra(d, 4));
        Assert.Equal(FontLoadStatus.InvalidContainer, r.Status);
    }

    [Fact]
    public void PaddingToTheNextFourByteBoundaryIsAccepted()
    {
        byte[] d = Font();
        int pad = ((d.Length + 3) & ~3) - d.Length;
        Assert.Equal(FontLoadStatus.Ok, FontLoader.Load(WithExtra(d, pad)).Status);
    }
}
