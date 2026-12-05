using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OneRender.WptRunner;

/// <summary>One module of the module list: an id and the WPT directories that make it up.</summary>
/// <remarks>
/// A directory is searched recursively unless it is written <c>&lt;dir&gt;/.</c>, which means the files directly inside it only.
/// <see cref="Set"/> is the group the module belongs to (<c>core</c>: the original thirty modules; <c>css</c>: the rest of <c>css/</c>).
/// </remarks>
public sealed record ModuleDef(string Id, IReadOnlyList<string> Dirs, string Set = "core");

/// <summary>Reads and caches test files from a WPT checkout, and discovers the tests of each module.</summary>
public sealed partial class ReftestStore
{
    private static readonly string[] Extensions = [".html", ".htm", ".xht", ".xhtml", ".svg"];

    // The directories WPT's manifest treats as support files, never tests (tools/manifest/sourcefile.py: dir_non_test and dir_path_non_test).
    private static readonly HashSet<string> SupportDirs = new(StringComparer.Ordinal) { "support", "resources", "tools" };

    private static readonly string[] SupportPaths = ["css/common/", "css/CSS2/archive/", "css21/archive/"];

    private readonly ConcurrentDictionary<string, ReftestFile?> _cache = new(StringComparer.Ordinal);

    /// <summary>Opens a checkout whose root is <paramref name="root"/>.</summary>
    public ReftestStore(string root) => Root = Path.GetFullPath(root);

    /// <summary>The checkout directory.</summary>
    public string Root { get; }

    /// <summary>Loads the module list from <paramref name="file"/>.</summary>
    public static List<ModuleDef> LoadModules(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var list = new List<ModuleDef>();
        foreach (JsonElement m in doc.RootElement.GetProperty("modules").EnumerateArray())
        {
            var dirs = new List<string>();
            foreach (JsonElement d in m.GetProperty("dirs").EnumerateArray())
            {
                dirs.Add(d.GetString()!);
            }

            string set = m.TryGetProperty("set", out JsonElement se) ? se.GetString()! : "core";
            list.Add(new ModuleDef(m.GetProperty("id").GetString()!, dirs, set));
        }

        return list;
    }

    /// <summary>The parsed file at WPT-relative <paramref name="path"/>, or null when it does not exist.</summary>
    public ReftestFile? Get(string path) => _cache.GetOrAdd(path, p =>
    {
        if (p == ReftestParser.BlankDocument)
        {
            return ReftestParser.Parse(p, string.Empty);
        }

        string full = FullPath(p);
        return File.Exists(full) ? ReftestParser.Parse(p, File.ReadAllText(full)) : null;
    });

    /// <summary>The absolute path for a WPT-relative path.</summary>
    public string FullPath(string wptPath) => Path.Combine(Root, wptPath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// All tests of <paramref name="module"/>, sorted by ordinal path: every file that links a reference, plus every
    /// testharness.js file (reported as skipped). Reference files are never tests.
    /// </summary>
    public List<string> Discover(ModuleDef module)
    {
        var result = new List<string>();
        foreach (string dirSpec in module.Dirs)
        {
            bool recursive = !dirSpec.EndsWith("/.", StringComparison.Ordinal);
            string dir = recursive ? dirSpec : dirSpec[..^2];
            string abs = FullPath(dir);
            if (!Directory.Exists(abs))
            {
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(abs, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
            {
                string rel = Path.GetRelativePath(Root, file).Replace('\\', '/');
                if (!IsCandidate(rel))
                {
                    continue;
                }

                ReftestFile? f = Get(rel);
                if (f is not null && (f.References.Count > 0 || f.TestHarness))
                {
                    result.Add(rel);
                }
            }
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static bool IsCandidate(string rel)
    {
        foreach (string p in SupportPaths)
        {
            if (rel.StartsWith(p, StringComparison.Ordinal))
            {
                return false;
            }
        }

        string[] segs = rel.Split('/');
        for (int i = 0; i < segs.Length - 1; i++)
        {
            if (SupportDirs.Contains(segs[i]))
            {
                return false;
            }
        }

        string name = segs[^1];
        foreach (string e in Extensions)
        {
            if (name.EndsWith(e, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // WPT's reference-file name rule: the name (without extension) has a segment "ref" or "notref", optionally followed by digits, between
    // start/end or '-' and '_' separators; so does anything under a directory named "reference".
    [GeneratedRegex(@"(^|[-_])(not)?ref[0-9]*([-_]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceNameRegex();

    /// <summary>
    /// Why WPT's own manifest would not run <paramref name="rel"/> as an automated reftest although it links a reference, or null when it would:
    /// the name marks a reference (<c>x-ref.html</c>, <c>ref-1.html</c>, a <c>reference</c> directory), the type flag is <c>manual</c> or
    /// <c>visual</c>, or the test carries a CSS manual flag (<c>animated</c>, <c>font</c>, <c>history</c>, <c>interact</c>, <c>paged</c>,
    /// <c>speech</c>, <c>userstyle</c>), which makes it a manual test.
    /// </summary>
    public static string? NotAutomated(string rel, ReftestFile file, bool includeFlagged)
    {
        string[] segs = rel.Split('/');
        string name = segs[^1];
        int dot = name.LastIndexOf('.');
        string stem = dot >= 0 ? name[..dot] : name;
        if (Array.IndexOf(segs, "reference", 0, segs.Length - 1) >= 0 || ReferenceNameRegex().IsMatch(stem))
        {
            return "WPT: reference file, not a test";
        }

        int dash = stem.LastIndexOf('-');
        if (dash >= 0)
        {
            string flag = stem[(dash + 1)..];
            int d2 = flag.IndexOf('.', StringComparison.Ordinal);
            flag = d2 >= 0 ? flag[..d2] : flag;
            if (flag is "manual" or "visual")
            {
                return "WPT: " + flag + " test";
            }
        }

        if (!includeFlagged)
        {
            foreach (string f in file.Flags)
            {
                if (f is "animated" or "font" or "history" or "interact" or "paged" or "speech" or "userstyle")
                {
                    return "WPT: manual test (flag " + f + ")";
                }
            }
        }

        return null;
    }
}
