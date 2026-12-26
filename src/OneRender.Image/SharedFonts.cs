using System;
using System.Runtime.CompilerServices;
using OneFont;
using OneRender.Text;
using FontFaceInfo = OneRender.Fonts.FontFaceInfo;

namespace OneRender.Image;

// A packaged font that many providers read is held and parsed once: they all read the same array in place, so nothing may write to it.
// The arrays and faces handed out here are made here. Only the packaged files are kept, never a font a page or a host brings.
internal static class SharedFonts
{
    // Held weakly: the bytes of a packaged file, and each face parsed from them, go when the last provider that reads them has gone.
    private static readonly ConditionalWeakTable<FontFaceInfo, WeakReference<byte[]>> s_files = [];
    private static readonly ConditionalWeakTable<FontFaceInfo, WeakReference<FontFace>> s_faces = [];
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

    // The parsed face of a packaged font, safe to read from several threads (OneFont's faces are immutable). <file> names the
    // file it is in, as for Bytes. Null when the file cannot be read as a font; detail then says why.
    public static FontFace? Face(FontFaceInfo info, FontFaceInfo file, out string? detail)
    {
        lock (s_gate)
        {
            detail = null;
            WeakReference<FontFace> held = s_faces.GetValue(info, static _ => new WeakReference<FontFace>(null!));
            if (!held.TryGetTarget(out FontFace? face))
            {
                if (info.FaceIndex == 0)
                {
                    FontLoadResult loaded = FontLoader.Load(Bytes(file));
                    (face, detail) = (loaded.Face, loaded.Detail);
                }
                else
                {
                    face = FontFace.Load(Bytes(file), info.FaceIndex);
                }

                held.SetTarget(face!);
            }

            return face;
        }
    }
}
