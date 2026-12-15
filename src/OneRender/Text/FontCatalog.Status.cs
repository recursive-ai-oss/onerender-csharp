using System.Globalization;
using System.Linq;
using System.Text;
using OneRender.Style;

namespace OneRender.Text;

public sealed partial class FontCatalog
{
    /// <summary>
    /// Increases whenever the set of faces or the status of a face changes, including a face that loaded without changing the matching
    /// result (which <see cref="Version"/> does not count). A page compares it to see whether its font faces need a second look.
    /// </summary>
    public int StatusVersion { get; private set; }

    internal void NoteFaceLoaded() => StatusVersion++;

    /// <summary>The <c>@font-face</c> faces of the collection in the order their rules were added, described as <c>document.fonts</c> lists them.</summary>
    /// <returns>A new list; empty when the collection holds none.</returns>
    public IReadOnlyList<PageFontFace> GetFontFaces()
    {
        var entries = new List<FaceEntry>();
        foreach (List<FaceEntry> l in _web.Values)
        {
            entries.AddRange(l);
        }

        entries.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        var result = new List<PageFontFace>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            FaceEntry e = entries[i];
            result.Add(Describe(i, e));
        }

        return result;
    }

    /// <summary>
    /// Loads the faces of <paramref name="family"/> whose <c>unicode-range</c> covers a character of <paramref name="text"/> (every face of the
    /// family when it is empty), as <c>document.fonts.load()</c> does. Files are read now, through the resolver, on the calling thread.
    /// </summary>
    /// <param name="family">A family name, compared without regard to ASCII case.</param>
    /// <param name="text">The text the faces have to cover; empty matches every face of the family.</param>
    /// <returns>The faces that matched, with their status after loading.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public IReadOnlyList<PageFontFace> LoadFontFaces(string family, string text)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(text);
        var matched = new List<PageFontFace>();
        if (!_web.TryGetValue(family, out List<FaceEntry>? list))
        {
            return matched;
        }

        foreach (FaceEntry e in MatchingDefaultFont(list))
        {
            if (!CoversAny(e, text))
            {
                continue;
            }

            e.EnsureLoaded(this);
            matched.Add(Describe(IndexOf(e), e));
        }

        return matched;
    }

    /// <summary>
    /// True when every face of <paramref name="family"/> that covers a character of <paramref name="text"/> is loaded (<c>document.fonts.check()</c>),
    /// and at least one face of the family exists; nothing is loaded by the call.
    /// </summary>
    /// <param name="family">A family name.</param>
    /// <param name="text">The text to cover.</param>
    /// <returns>Whether the text can be drawn with the loaded faces of the family.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public bool CheckFontFaces(string family, string text)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(text);
        if (!_web.TryGetValue(family, out List<FaceEntry>? list))
        {
            return true;
        }

        foreach (FaceEntry e in MatchingDefaultFont(list))
        {
            if (CoversAny(e, text) && e.Status == FontFaceStatus.Unloaded)
            {
                return false;
            }
        }

        return true;
    }

    // The faces of a family that font matching selects for the initial font (normal style, weight 400, stretch 100%; CSS Fonts 4 §5.2, which
    // CSS Font Loading 3 uses to find the faces check() and load() act on): stretch is narrowed first, then style, then weight, each to the
    // closest value any face has. Faces left with the same descriptors stay together, as unicode-range splits one font over several faces.
    private static FaceEntry[] MatchingDefaultFont(List<FaceEntry> list)
    {
        List<FaceEntry> c = [.. list];
        c = Narrow(c, static e => e.StretchMin, static e => e.StretchMax, 100f, widerFirst: false);
        c = c.Count > 1 && c.Any(static e => e.Style == FontStyleKind.Normal) ? [.. c.Where(static e => e.Style == FontStyleKind.Normal)]
            : c.Any(static e => e.Style == FontStyleKind.Oblique) ? [.. c.Where(static e => e.Style == FontStyleKind.Oblique)] : c;
        return [.. Narrow(c, static e => e.WeightMin, static e => e.WeightMax, 400f, widerFirst: true)];
    }

    // Keeps the faces whose range holds the wanted value, else those nearest it in the order the matching algorithm tries: for a wanted weight
    // of 400 the values from 400 to 500 first, then below 400 downwards, then above 500 upwards; for the others the smaller side first.
    private static List<FaceEntry> Narrow(List<FaceEntry> c, Func<FaceEntry, float> min, Func<FaceEntry, float> max, float want, bool widerFirst)
    {
        List<FaceEntry> exact = [.. c.Where(e => min(e) <= want && want <= max(e))];
        if (exact.Count > 0 || c.Count < 2)
        {
            return exact.Count > 0 ? exact : c;
        }

        // Distance of each face from the wanted value, ranked by the order of preference.
        static float Rank(float lo, float hi, float want, bool weight)
        {
            if (weight && lo > want && lo <= 500f)
            {
                return lo - want; // 400 to 500, ascending
            }

            if (hi < want)
            {
                return 1000f + (want - hi); // below, nearest first
            }

            return 2000f + (lo - want); // above, nearest first
        }

        float best = float.MaxValue;
        var r = new float[c.Count];
        for (int i = 0; i < c.Count; i++)
        {
            r[i] = Rank(min(c[i]), max(c[i]), want, widerFirst);
            best = Math.Min(best, r[i]);
        }

        List<FaceEntry> kept = [];
        for (int i = 0; i < c.Count; i++)
        {
            if (r[i] == best)
            {
                kept.Add(c[i]);
            }
        }

        return kept;
    }

    private int IndexOf(FaceEntry target)
    {
        int index = 0;
        foreach (List<FaceEntry> l in _web.Values)
        {
            foreach (FaceEntry e in l)
            {
                if (e.Id < target.Id)
                {
                    index++;
                }
            }
        }

        return index;
    }

    private static bool CoversAny(FaceEntry e, string text)
    {
        if (text.Length == 0 || e.Ranges is null)
        {
            return true;
        }

        for (int i = 0; i < text.Length; i++)
        {
            int cp = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }

            if (e.InRange(cp))
            {
                return true;
            }
        }

        return false;
    }

    private static PageFontFace Describe(int index, FaceEntry e)
    {
        FontFaceRule? rule = e.Rule;
        return new PageFontFace(index, e.Family, StyleText(e), Range(e.WeightMin, e.WeightMax, string.Empty), Range(e.StretchMin, e.StretchMax, "%"), RangesText(e), e.Display,
            rule?.Sources ?? [], e.Status, rule);
    }

    private static string Num(float v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Range(float min, float max, string unit) => min == max ? Num(min) + unit : Num(min) + unit + " " + Num(max) + unit;

    private static string StyleText(FaceEntry e) => e.Style switch
    {
        FontStyleKind.Italic => "italic",
        FontStyleKind.Oblique => e.ObliqueMin == 14 && e.ObliqueMax == 14 ? "oblique" : "oblique " + Num(e.ObliqueMin) + "deg " + Num(e.ObliqueMax) + "deg",
        _ => "normal",
    };

    private static string RangesText(FaceEntry e)
    {
        if (e.Ranges is null || e.Ranges.Length == 0)
        {
            return "U+0-10FFFF";
        }

        var sb = new StringBuilder();
        foreach (CodePointRange r in e.Ranges)
        {
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }

            sb.Append("U+").Append(r.Start.ToString("X", CultureInfo.InvariantCulture));
            if (r.End != r.Start)
            {
                sb.Append('-').Append(r.End.ToString("X", CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }
}
