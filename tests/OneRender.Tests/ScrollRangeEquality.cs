using System.Globalization;
using OneRender.Layout;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What a page can be scrolled to, compared between a page that followed edits and a page built from the same document: the viewport's range and
/// bars, and the range and scrollable overflow of every scroll container, in tree order. A wrong range shows in no picture until somebody scrolls,
/// so the random-edit classes compare it by name.
/// </summary>
internal static class ScrollRangeEquality
{
    /// <summary>One line for the viewport and one per scroll container, in tree order (<see cref="ScrollRanges.Describe"/>).</summary>
    internal static string Describe(FragmentTree tree, double viewportWidth, double viewportHeight) => ScrollRanges.Describe(tree, viewportWidth, viewportHeight);

    internal static void AssertSame(HtmlPage edited, HtmlPage fresh, double viewportWidth, double viewportHeight, string where)
    {
        string a = Describe(edited.Fragments, viewportWidth, viewportHeight), b = Describe(fresh.Fragments, viewportWidth, viewportHeight);
        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return;
        }

        string[] x = a.Split('\n'), y = b.Split('\n');
        int n = 0;
        while (n < x.Length && n < y.Length && x[n] == y[n])
        {
            n++;
        }

        Assert.Fail($"{where}: scroll ranges differ at line {n}\n incremental: {(n < x.Length ? x[n] : "(end)")}\n fresh:       {(n < y.Length ? y[n] : "(end)")}");
    }
}

/// <summary>
/// The seeds of the random-edit theories: the listed ones, and as many more as ONERENDER_EDIT_SEEDS says (from 1001 on). A list with commas
/// ("1106,1116") runs exactly those seeds instead.
/// </summary>
public static class EditSeeds
{
    private static int[]? Only => Environment.GetEnvironmentVariable("ONERENDER_EDIT_SEEDS") is { } v && v.Contains(',', StringComparison.Ordinal)
        ? Array.ConvertAll(v.Split(',', StringSplitOptions.RemoveEmptyEntries), static s => int.Parse(s, CultureInfo.InvariantCulture))
        : null;

    private static int Extra => int.TryParse(Environment.GetEnvironmentVariable("ONERENDER_EDIT_SEEDS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : 0;

    /// <summary>Seeds 1 to <paramref name="listed"/>, then the extra ones.</summary>
    public static TheoryData<int> With(int listed)
    {
        if (Only is { } only)
        {
            return [.. only];
        }

        var data = new TheoryData<int>();
        for (int seed = 1; seed <= listed; seed++)
        {
            data.Add(seed);
        }

        for (int i = 0, n = Extra; i < n; i++)
        {
            data.Add(1001 + i);
        }

        return data;
    }

    /// <summary>The extra seeds only, for a class that lists its own; one seed when none are asked for, so that the theory always has a row.</summary>
    public static TheoryData<int> More()
    {
        if (Only is { } only)
        {
            return [.. only];
        }

        var data = new TheoryData<int>();
        for (int i = 0, n = Math.Max(1, Extra); i < n; i++)
        {
            data.Add(1001 + i);
        }

        return data;
    }
}
