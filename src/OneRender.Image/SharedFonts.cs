using System;
using System.Runtime.CompilerServices;
using OneImage.Text;
using FontFaceInfo = OneRender.Fonts.FontFaceInfo;

namespace OneRender.Image;

// A font that both the page's text (OneFont) and SVG text (OneImage) read is held in memory once: both read the same array in place,
// so nothing may write to it. The arrays handed out here are made here and never leave the two libraries.
internal static class SharedFonts
{
    // Held weakly: the bytes of a packaged file go when the last provider and the last set of SVG fonts that read them have gone.
    private static readonly ConditionalWeakTable<FontFaceInfo, WeakReference<byte[]>> s_files = [];
    private static readonly ConditionalWeakTable<byte[], FontCollection> s_parsed = [];
    private static readonly object s_gate = new();

    // The bytes of a packaged file. A collection holds several faces; callers name the file by its first face in the package.
    public static byte[] Bytes(FontFaceInfo face)
    {
        lock (s_gate)
        {
            WeakReference<byte[]> held = s_files.GetValue(face, static _ => new WeakReference<byte[]>(null!));
            if (!held.TryGetTarget(out byte[]? bytes))
            {
                bytes = face.ReadAllBytes();
                held.SetTarget(bytes);
            }

            return bytes;
        }
    }

    // The faces OneImage reads from an array, parsed once for each array.
    public static FontCollection Faces(byte[] data) => s_parsed.GetValue(data, static bytes =>
    {
        var faces = new FontCollection();
        faces.AddWithoutCopy(bytes);
        return faces;
    });
}
