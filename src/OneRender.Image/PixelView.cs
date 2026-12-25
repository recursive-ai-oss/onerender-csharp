using System.Runtime.InteropServices;
using OneImage;

namespace OneRender.Image;

internal static class PixelView
{
    // The decoder writes pixels of type Rgba32, which is four bytes in the order R, G, B, A, and RgbaImage holds those bytes: viewing the
    // array as pixels spares a second buffer and a copy of every pixel. This is the only reinterpretation of memory in the library.
    public static Span<Rgba32> Of(Span<byte> rgba) => MemoryMarshal.Cast<byte, Rgba32>(rgba);
}
