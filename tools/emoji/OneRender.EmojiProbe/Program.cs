using System.Text;
using OneFont;
using OneRender.Image;
using OneRender.Style;
using OneRender.Text;

// Usage:
//   EmojiProbe shape <font file> <face index> <text>      glyphs, advances and clusters the shaper gives the text in that font
//   EmojiProbe tables <font file> <face index>             which tables the face has, and the COLR header
//   EmojiProbe page <font file> <face index> <html file> <png file> [dpr]
//                                                           renders a page with the font as the installed colour emoji font
// The text may use \uXXXX and \UXXXXXXXX escapes.
return Probe.Run(args);

internal sealed class FileEmoji(string path, int faceIndex) : ISystemFontProvider
{
    private byte[]? _bytes;

    public IReadOnlyList<SystemFontFace> GetFaces(string family) => [];

    public SystemFontFace? FindByName(string name) => null;

    public SystemFontFace? FindFallback(int codePoint) => null;

    public SystemFontFace? FindColorEmojiFace() =>
        new("Probe Emoji", 400, FontStyleKind.Normal, 100, null, null, () => _bytes ??= File.ReadAllBytes(path), faceIndex) { FileKey = path };
}

internal static class Probe
{
    public static int Run(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("usage: EmojiProbe shape|tables|page <font file> <face index> ...");
            return 2;
        }

        string path = args[1];
        int index = int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
        switch (args[0])
        {
            case "shape":
                return Shape(path, index, Unescape(args[3]));
            case "colr":
                return Colr(path, index, int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture));
            case "gpos":
                return Gpos(path, index, int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture));
            case "gsub":
                return Gsub(path, index, int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture));
            case "chain":
                return Chain(path, index, int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture));
            case "tables":
                return Tables(path, index);
            case "page":
                return Page(path, index, args[3], args[4], args.Length > 5 ? float.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture) : 1f);
            default:
                return 2;
        }
    }

    private static string Unescape(string s)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length && (s[i + 1] == 'u' || s[i + 1] == 'U'))
            {
                int n = s[i + 1] == 'u' ? 4 : 8;
                sb.Append(char.ConvertFromUtf32(Convert.ToInt32(s.Substring(i + 2, n), 16)));
                i += 1 + n;
            }
            else
            {
                sb.Append(s[i]);
            }
        }

        return sb.ToString();
    }

    private static int Shape(string path, int index, string text)
    {
        var catalog = new FontCatalog();
        FontFace face = FontFace.Load(File.ReadAllBytes(path), index);
        catalog.AddFont(face, "Probe", 400, FontStyleKind.Normal);
        ShapedText run = new TextShaper(catalog).Shape(text, new FontRequest([new FontFamilyName("Probe")], 100));
        Console.WriteLine($"{face.FamilyName} upem {face.UnitsPerEm}, glyphs {face.GlyphCount}, width {run.Width}");
        for (int i = 0; i < run.GlyphCount; i++)
        {
            Console.WriteLine($"glyph {run.GlyphIds[i]} adv {run.Advances[i]} x {run.X[i]} cluster {run.GlyphClusters[i]} {ColrInfo(face, run.GlyphIds[i])}");
        }

        foreach (GlyphCluster c in run.Clusters)
        {
            Console.WriteLine($"cluster text {c.TextStart}+{c.TextLength} glyphs {c.GlyphStart}+{c.GlyphCount} adv {c.Advance} missing {c.HasMissingGlyph}");
        }

        return 0;
    }

    private static int U16(byte[] d, int at) => at >= 0 && at + 2 <= d.Length ? (d[at] << 8) | d[at + 1] : -1;

    private static long U32(byte[] d, int at) => at >= 0 && at + 4 <= d.Length ? ((long)d[at] << 24) | ((long)d[at + 1] << 16) | ((long)d[at + 2] << 8) | d[at + 3] : -1;

    // What the COLR table says about a glyph: its v0 layers, or the format of its v1 paint.
    private static string ColrInfo(FontFace face, int glyph)
    {
        byte[] colr = face.GetTable("COLR").ToArray();
        if (colr.Length < 14)
        {
            return "";
        }

        var sb = new StringBuilder();
        int n = U16(colr, 2);
        long baseOff = U32(colr, 4);
        for (int i = 0; i < n; i++)
        {
            int at = (int)baseOff + (6 * i);
            if (U16(colr, at) == glyph)
            {
                sb.Append($"[v0 layers {U16(colr, at + 4)} first {U16(colr, at + 2)}]");
            }
        }

        if (U16(colr, 0) >= 1)
        {
            long list = U32(colr, 14);
            if (list > 0)
            {
                long count = U32(colr, (int)list);
                for (long i = 0; i < count; i++)
                {
                    int at = (int)list + 4 + (int)(6 * i);
                    if (U16(colr, at) == glyph)
                    {
                        long paint = list + U32(colr, at + 2);
                        sb.Append($"[v1 paint format {colr[(int)paint]}]");
                    }
                }
            }
        }

        return sb.ToString();
    }

    // Prints a glyph's COLR v0 layers and its v1 paint tree: the structure a renderer has to walk.
    private static int Colr(string path, int index, int glyph)
    {
        FontFace face = FontFace.Load(File.ReadAllBytes(path), index);
        byte[] colr = face.GetTable("COLR").ToArray();
        Console.WriteLine($"glyph {glyph}: adv {face.GetAdvance(glyph)}  {ColrInfo(face, glyph)}");
        int n = U16(colr, 2);
        long baseOff = U32(colr, 4), layerOff = U32(colr, 8);
        for (int i = 0; i < n; i++)
        {
            int at = (int)baseOff + (6 * i);
            if (U16(colr, at) == glyph)
            {
                int first = U16(colr, at + 2), count = U16(colr, at + 4);
                for (int k = 0; k < count; k++)
                {
                    int lg = U16(colr, (int)layerOff + (4 * (first + k)));
                    Console.WriteLine($"  v0 layer {k}: glyph {lg} palette {U16(colr, (int)layerOff + (4 * (first + k)) + 2)} adv {face.GetAdvance(lg)} bounds {face.GetGlyphBounds(lg)}");
                }
            }
        }

        if (U16(colr, 0) >= 1)
        {
            long list = U32(colr, 14), layers = U32(colr, 18);
            long count = U32(colr, (int)list);
            for (long i = 0; i < count; i++)
            {
                int at = (int)list + 4 + (int)(6 * i);
                if (U16(colr, at) == glyph)
                {
                    Paint(face, colr, list + U32(colr, at + 2), layers, 1);
                }
            }
        }

        return 0;
    }

    private static void Paint(FontFace face, byte[] colr, long at, long layerList, int depth)
    {
        string pad = new(' ', depth * 2);
        if (depth > 8 || at < 0 || at >= colr.Length)
        {
            Console.WriteLine(pad + "...");
            return;
        }

        int format = colr[(int)at];
        long Off24(int rel) => (colr[(int)at + rel] << 16) | (colr[(int)at + rel + 1] << 8) | colr[(int)at + rel + 2];
        switch (format)
        {
            case 1:
            {
                int num = colr[(int)at + 1];
                long first = U32(colr, (int)at + 2);
                Console.WriteLine($"{pad}ColrLayers {num} layers from {first}");
                for (int k = 0; k < num; k++)
                {
                    long off = U32(colr, (int)layerList + 4 + (4 * (int)(first + k)));
                    Paint(face, colr, layerList + off, layerList, depth + 1);
                }

                break;
            }

            case 2 or 3:
                Console.WriteLine($"{pad}Solid palette {U16(colr, (int)at + 1)} alpha {U16(colr, (int)at + 3)}");
                break;
            case 10:
            {
                int g = U16(colr, (int)at + 4);
                Console.WriteLine($"{pad}Glyph {g} (adv {face.GetAdvance(g)}, bounds {face.GetGlyphBounds(g)})");
                Paint(face, colr, at + Off24(1), layerList, depth + 1);
                break;
            }

            case 11:
                Console.WriteLine($"{pad}ColrGlyph {U16(colr, (int)at + 1)}");
                break;
            case 14 or 15:
                Console.WriteLine($"{pad}Translate dx {(short)U16(colr, (int)at + 4)} dy {(short)U16(colr, (int)at + 6)}");
                Paint(face, colr, at + Off24(1), layerList, depth + 1);
                break;
            case 12 or 13:
                Console.WriteLine($"{pad}Transform");
                Paint(face, colr, at + Off24(1), layerList, depth + 1);
                break;
            case 32:
                Console.WriteLine($"{pad}Composite mode {colr[(int)at + 4]}");
                Paint(face, colr, at + Off24(1), layerList, depth + 1);
                Paint(face, colr, at + Off24(5), layerList, depth + 1);
                break;
            default:
                Console.WriteLine($"{pad}format {format}");
                if (format is >= 16 and <= 31)
                {
                    Paint(face, colr, at + Off24(1), layerList, depth + 1);
                }

                break;
        }
    }

    // Lists the GPOS single-adjustment and pair lookups that cover a glyph, with the features that use each lookup.
    private static int Gpos(string path, int index, int glyph)
    {
        FontFace face = FontFace.Load(File.ReadAllBytes(path), index);
        byte[] d = face.GetTable("GPOS").ToArray();
        int featureList = U16(d, 6), lookupList = U16(d, 8);
        int nf = U16(d, featureList);
        var users = new Dictionary<int, List<string>>();
        for (int f = 0; f < nf; f++)
        {
            string tag = Encoding.ASCII.GetString(d, featureList + 2 + (6 * f), 4);
            int ft = featureList + U16(d, featureList + 2 + (6 * f) + 4);
            int n = U16(d, ft + 2);
            for (int k = 0; k < n; k++)
            {
                int li = U16(d, ft + 4 + (2 * k));
                if (!users.TryGetValue(li, out List<string>? l))
                {
                    users[li] = l = [];
                }

                if (!l.Contains(tag))
                {
                    l.Add(tag);
                }
            }
        }

        int nl = U16(d, lookupList);
        for (int li = 0; li < nl; li++)
        {
            int lt = lookupList + U16(d, lookupList + 2 + (2 * li));
            int type = U16(d, lt), subCount = U16(d, lt + 4);
            for (int si = 0; si < subCount; si++)
            {
                int st = lt + U16(d, lt + 6 + (2 * si));
                int t = type;
                if (type == 9)
                {
                    t = U16(d, st + 2);
                    st += (int)U32(d, st + 4);
                }

                int cov = st + U16(d, st + 2);
                if (t is 1 or 2 && InCoverage(d, cov, glyph))
                {
                    Console.WriteLine($"lookup {li} type {t} features [{string.Join(' ', users.GetValueOrDefault(li) ?? [])}] subtable format {U16(d, st)} valueFormat {U16(d, st + 4):X}");
                    if (t == 1 && U16(d, st) == 1)
                    {
                        int vf = U16(d, st + 4);
                        int at = st + 6;
                        string v = "";
                        foreach (int bit in new[] { 0x1, 0x2, 0x4, 0x8 })
                        {
                            if ((vf & bit) != 0)
                            {
                                v += $" {bit:X}={(short)U16(d, at)}";
                                at += 2;
                            }
                        }

                        Console.WriteLine("  value" + v);
                    }
                }
            }
        }

        return 0;
    }

    private static bool InCoverage(byte[] d, int at, int glyph)
    {
        int format = U16(d, at), count = U16(d, at + 2);
        for (int i = 0; i < count; i++)
        {
            if (format == 1 && U16(d, at + 4 + (2 * i)) == glyph)
            {
                return true;
            }

            if (format == 2 && glyph >= U16(d, at + 4 + (6 * i)) && glyph <= U16(d, at + 4 + (6 * i) + 2))
            {
                return true;
            }
        }

        return false;
    }

    // Lists the GSUB features with their lookups and types, and the ligatures that start with a glyph.
    private static int Gsub(string path, int index, int first)
    {
        FontFace face = FontFace.Load(File.ReadAllBytes(path), index);
        byte[] d = face.GetTable("GSUB").ToArray();
        int scriptList = U16(d, 4), featureList = U16(d, 6), lookupList = U16(d, 8);
        int nf = U16(d, featureList);
        var users = new Dictionary<int, List<string>>();
        for (int f = 0; f < nf; f++)
        {
            string tag = Encoding.ASCII.GetString(d, featureList + 2 + (6 * f), 4);
            int ft = featureList + U16(d, featureList + 2 + (6 * f) + 4);
            int n = U16(d, ft + 2);
            var l = new List<int>();
            for (int k = 0; k < n; k++)
            {
                int li = U16(d, ft + 4 + (2 * k));
                l.Add(li);
                if (!users.TryGetValue(li, out List<string>? u))
                {
                    users[li] = u = [];
                }

                if (!u.Contains(tag))
                {
                    u.Add(tag);
                }
            }

            Console.WriteLine($"feature {tag}: lookups {string.Join(',', l)}");
        }

        _ = scriptList;
        int nl = U16(d, lookupList);
        for (int li = 0; li < nl; li++)
        {
            int lt = lookupList + U16(d, lookupList + 2 + (2 * li));
            int type = U16(d, lt), flag = U16(d, lt + 2), subCount = U16(d, lt + 4);
            Console.WriteLine($"lookup {li}: type {type} flags {flag:X} subtables {subCount} features [{string.Join(' ', users.GetValueOrDefault(li) ?? [])}]");
            for (int si = 0; si < subCount; si++)
            {
                int st = lt + U16(d, lt + 6 + (2 * si));
                int t = type;
                if (type == 7)
                {
                    t = U16(d, st + 2);
                    st += (int)U32(d, st + 4);
                }

                if (t == 4)
                {
                    int cov = st + U16(d, st + 2);
                    int setCount = U16(d, st + 4);
                    int ci = CoverageIndex(d, cov, first);
                    if (ci >= 0 && ci < setCount)
                    {
                        int set = st + U16(d, st + 6 + (2 * ci));
                        int lc = U16(d, set);
                        for (int k = 0; k < lc; k++)
                        {
                            int lig = set + U16(d, set + 2 + (2 * k));
                            int outG = U16(d, lig), comps = U16(d, lig + 2);
                            var parts = new List<int> { first };
                            for (int c = 0; c < comps - 1; c++)
                            {
                                parts.Add(U16(d, lig + 4 + (2 * c)));
                            }

                            Console.WriteLine($"    ligature [{string.Join(' ', parts)}] -> {outG}");
                        }
                    }
                }
            }
        }

        return 0;
    }

    private static int CoverageIndex(byte[] d, int at, int glyph)
    {
        int format = U16(d, at), count = U16(d, at + 2);
        for (int i = 0; i < count; i++)
        {
            if (format == 1 && U16(d, at + 4 + (2 * i)) == glyph)
            {
                return i;
            }

            if (format == 2 && glyph >= U16(d, at + 4 + (6 * i)) && glyph <= U16(d, at + 4 + (6 * i) + 2))
            {
                return U16(d, at + 4 + (6 * i) + 4) + glyph - U16(d, at + 4 + (6 * i));
            }
        }

        return -1;
    }

    // Describes the subtables of a GSUB chaining contextual lookup (type 6): their formats, the glyph sequences they match and the nested lookups.
    private static int Chain(string path, int index, int lookup)
    {
        FontFace face = FontFace.Load(File.ReadAllBytes(path), index);
        byte[] d = face.GetTable("GSUB").ToArray();
        int lookupList = U16(d, 8);
        int lt = lookupList + U16(d, lookupList + 2 + (2 * lookup));
        int subCount = U16(d, lt + 4);
        string Cov(int at)
        {
            int format = U16(d, at), count = U16(d, at + 2);
            var l = new List<string>();
            for (int i = 0; i < count && l.Count < 8; i++)
            {
                l.Add(format == 1 ? U16(d, at + 4 + (2 * i)).ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{U16(d, at + 4 + (6 * i))}-{U16(d, at + 6 + (6 * i))}");
            }

            return "{" + string.Join(',', l) + (count > 8 ? ",..." : "") + "}";
        }

        for (int si = 0; si < subCount; si++)
        {
            int st = lt + U16(d, lt + 6 + (2 * si));
            int format = U16(d, st);
            Console.WriteLine($"subtable {si}: format {format}");
            if (format == 3)
            {
                int p = st + 2;
                int nb = U16(d, p);
                var parts = new List<string>();
                p += 2;
                var back = new List<string>();
                for (int i = 0; i < nb; i++, p += 2)
                {
                    back.Add(Cov(st + U16(d, p)));
                }

                int ni = U16(d, p);
                p += 2;
                var inp = new List<string>();
                for (int i = 0; i < ni; i++, p += 2)
                {
                    inp.Add(Cov(st + U16(d, p)));
                }

                int na = U16(d, p);
                p += 2;
                var ahead = new List<string>();
                for (int i = 0; i < na; i++, p += 2)
                {
                    ahead.Add(Cov(st + U16(d, p)));
                }

                int nr = U16(d, p);
                p += 2;
                var recs = new List<string>();
                for (int i = 0; i < nr; i++, p += 4)
                {
                    recs.Add($"pos {U16(d, p)} -> lookup {U16(d, p + 2)}");
                }

                Console.WriteLine($"  back [{string.Join(' ', back)}] input [{string.Join(' ', inp)}] ahead [{string.Join(' ', ahead)}] actions {string.Join("; ", recs)}");
            }
            else if (format == 1)
            {
                int cov = st + U16(d, st + 2);
                int sets = U16(d, st + 4);
                Console.WriteLine($"  coverage {Cov(cov)} rule sets {sets}");
                for (int s = 0; s < Math.Min(sets, 3); s++)
                {
                    int set = st + U16(d, st + 6 + (2 * s));
                    int rules = U16(d, set);
                    for (int r = 0; r < Math.Min(rules, 3); r++)
                    {
                        int rule = set + U16(d, set + 2 + (2 * r));
                        int nb2 = U16(d, rule);
                        int p = rule + 2 + (2 * nb2);
                        int ni2 = U16(d, p);
                        var inp = new List<int>();
                        for (int i = 0; i < ni2 - 1; i++)
                        {
                            inp.Add(U16(d, p + 2 + (2 * i)));
                        }

                        p += 2 + (2 * (ni2 - 1));
                        int na2 = U16(d, p);
                        p += 2 + (2 * na2);
                        int nr = U16(d, p);
                        var recs = new List<string>();
                        for (int i = 0; i < nr; i++)
                        {
                            recs.Add($"pos {U16(d, p + 2 + (4 * i))} -> lookup {U16(d, p + 4 + (4 * i))}");
                        }

                        Console.WriteLine($"  set {s} rule {r}: back {nb2} input-rest [{string.Join(' ', inp)}] ahead {na2} actions {string.Join("; ", recs)}");
                    }
                }
            }
        }

        return 0;
    }

    private static int Tables(string path, int index)
    {
        FontFace face = FontFace.Load(File.ReadAllBytes(path), index);
        foreach (string t in new[] { "GSUB", "GPOS", "GDEF", "morx", "mort", "kerx", "COLR", "CPAL", "sbix", "SVG ", "CBDT", "CBLC", "glyf", "CFF ", "CFF2", "cmap", "hmtx", "ltag" })
        {
            Console.WriteLine($"{t,-5} {(face.HasTable(t) ? face.GetTable(t).Length.ToString(System.Globalization.CultureInfo.InvariantCulture) : "-")}");
        }

        byte[] colr = face.GetTable("COLR").ToArray();
        if (colr.Length >= 14)
        {
            Console.WriteLine($"COLR version {U16(colr, 0)}, base glyph records {U16(colr, 2)}, layer records {U16(colr, 12)}");
        }

        return 0;
    }

    private static int Page(string path, int index, string htmlFile, string png, float dpr)
    {
        TextFontProvider fonts = FontProviders.CreateDefault(null, new FileEmoji(path, index));
        RgbaImage img = HtmlRender.ToImage(File.ReadAllText(htmlFile), new HtmlRenderOptions { Width = 760, Height = 260, DevicePixelRatio = dpr, Fonts = fonts });
        File.WriteAllBytes(png, img.ToPng());
        Console.WriteLine($"{img.Width}x{img.Height} -> {png}");
        return 0;
    }
}
