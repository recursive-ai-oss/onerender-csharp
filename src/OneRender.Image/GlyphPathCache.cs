using System.Runtime.CompilerServices;
using OneFont;
using Path = OneImage.Drawing.Path;

namespace OneRender.Image;

/// <summary>A glyph of a run and where its origin lands, after snapping.</summary>
internal readonly record struct PlacedGlyph(int Id, float X, float Y);

/// <summary>Everything besides the glyphs themselves that decides the outlines of a run.</summary>
internal readonly record struct GlyphRunKey(int Face, float Scale, float BoldExtra, bool Bold, bool Blurred, bool Turned);

/// <summary>The built outlines of a run: the paths filled one after the other, and the shifted copy that makes synthetic bold.</summary>
internal sealed record GlyphPaths(Path[] Batches, Path? Bold);

/// <summary>
/// Keeps the glyph outlines of drawn runs, so that drawing them again (a scrolled strip, a repaint) builds nothing. Shared by every
/// drawing of the process and safe from any thread: entries never change after they are stored, and a fill only reads a path.
/// </summary>
/// <remarks>
/// At most <see cref="ImageMemory.GlyphOutlineLimit"/> bytes (<see cref="MaxBytes"/> unless the host lowers it) are kept, in two halves: new entries fill the young half, and when it is full the old half is dropped
/// and the young one takes its place; an old entry that is used again moves back. A run larger than <see cref="MaxEntryBytes"/> is
/// not kept, so one huge outline cannot push out a page's text. An entry holds no font face, and goes when its face is collected.
/// </remarks>
internal static class GlyphPathCache
{
    public const int MaxBytes = 24 << 20;
    public const int MaxEntryBytes = 512 << 10;

    // Longer runs are drawn without being kept: their outlines would rarely fit, and the look-up reads every glyph.
    public const int MaxGlyphs = 4096;

    private static readonly Lock Gate = new();
    private static readonly ConditionalWeakTable<FontFace, FaceTag> Faces = [];
    private static Dictionary<int, Entry> s_young = [];
    private static Dictionary<int, Entry> s_old = [];
    private static long s_youngBytes;
    private static long s_oldBytes;
    private static int s_faces;

    /// <summary>The bytes counted for the entries now kept.</summary>
    internal static long Bytes
    {
        get
        {
            lock (Gate)
            {
                return s_youngBytes + s_oldBytes;
            }
        }
    }

    /// <summary>Drops every entry.</summary>
    internal static void Clear()
    {
        lock (Gate)
        {
            // New maps: clearing keeps the tables at the size they grew to.
            s_young = [];
            s_old = [];
            s_youngBytes = s_oldBytes = 0;
        }
    }

    public static int FaceId(FontFace face) => Faces.GetValue(face, static _ => new FaceTag(Interlocked.Increment(ref s_faces))).Id;

    public static int Hash(in GlyphRunKey key, ReadOnlySpan<PlacedGlyph> glyphs)
    {
        HashCode hash = default;
        hash.Add(key);
        foreach (PlacedGlyph g in glyphs)
        {
            hash.Add(g.Id);
            hash.Add(g.X);
            hash.Add(g.Y);
        }

        return hash.ToHashCode();
    }

    public static GlyphPaths? Find(int hash, in GlyphRunKey key, ReadOnlySpan<PlacedGlyph> glyphs)
    {
        lock (Gate)
        {
            if (s_young.TryGetValue(hash, out Entry? entry))
            {
                return entry.Is(in key, glyphs) ? entry.Paths : null;
            }

            if (!s_old.TryGetValue(hash, out entry) || !entry.Is(in key, glyphs))
            {
                return null;
            }

            s_old.Remove(hash);
            s_oldBytes -= entry.Bytes;
            Put(hash, entry);
            return entry.Paths;
        }
    }

    /// <summary>Keeps the paths of a run; <paramref name="pathBytes"/> is what their verbs and coordinates take.</summary>
    public static void Store(int hash, in GlyphRunKey key, ReadOnlySpan<PlacedGlyph> glyphs, GlyphPaths paths, long pathBytes)
    {
        // The entry, its arrays and the paths' own objects, rounded up.
        long bytes = 256 + pathBytes + (glyphs.Length * 12L) + (paths.Batches.Length * 128L);
        if (bytes > MaxEntryBytes)
        {
            return;
        }

        Entry entry = new(key, glyphs.ToArray(), paths, bytes);
        lock (Gate)
        {
            if (s_young.Remove(hash, out Entry? previous))
            {
                s_youngBytes -= previous.Bytes;
            }

            if (s_old.Remove(hash, out previous))
            {
                s_oldBytes -= previous.Bytes;
            }

            if (bytes <= ImageMemory.GlyphOutlineLimit / 2)
            {
                Put(hash, entry);
            }
        }
    }

    // Under the lock.
    private static void Put(int hash, Entry entry)
    {
        if (s_youngBytes + entry.Bytes > ImageMemory.GlyphOutlineLimit / 2)
        {
            (s_young, s_old) = (s_old, s_young);
            s_oldBytes = s_youngBytes;
            s_young.Clear();
            s_youngBytes = 0;
        }

        s_young[hash] = entry;
        s_youngBytes += entry.Bytes;
    }

    private static void Drop(int face)
    {
        lock (Gate)
        {
            DropFrom(s_young, face, ref s_youngBytes);
            DropFrom(s_old, face, ref s_oldBytes);
        }
    }

    private static void DropFrom(Dictionary<int, Entry> map, int face, ref long bytes)
    {
        foreach ((int hash, Entry entry) in map)
        {
            if (entry.Key.Face == face)
            {
                map.Remove(hash);
                bytes -= entry.Bytes;
            }
        }
    }

    private sealed class Entry(GlyphRunKey key, PlacedGlyph[] glyphs, GlyphPaths paths, long bytes)
    {
        public GlyphRunKey Key { get; } = key;

        public GlyphPaths Paths { get; } = paths;

        public long Bytes { get; } = bytes;

        public bool Is(in GlyphRunKey other, ReadOnlySpan<PlacedGlyph> run) => Key == other && run.SequenceEqual(glyphs);
    }

    // Lives as long as its face does.
    private sealed class FaceTag(int id)
    {
        public int Id { get; } = id;

        ~FaceTag() => Drop(Id);
    }
}
