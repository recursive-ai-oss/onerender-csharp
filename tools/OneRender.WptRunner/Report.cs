using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OneRender.WptRunner;

/// <summary>
/// <c>report</c>: reads the module files of one or two renderers (<c>chrome</c> and <c>onerender</c> by default) under
/// <c>&lt;results&gt;/&lt;commit&gt;/&lt;renderer&gt;/</c> and writes the rate table, the skip buckets and the failure lists.
/// </summary>
/// <remarks>
/// A <c>blank</c> verdict (the comparison held but nothing was painted) counts as a pass for a test that is blank in the first renderer
/// listed too: WPT passes a test whose correct rendering is empty ("passes if nothing red is visible"), and a renderer that draws nothing
/// at all still cannot pass a test the reference renderer paints.
/// </remarks>
internal static class Report
{
    private sealed class ModuleFile
    {
        public string Module = string.Empty;
        public int Total;
        public HashSet<string> Pass = new(StringComparer.Ordinal);
        public HashSet<string> Blank = new(StringComparer.Ordinal);
        public SortedDictionary<string, string> Fail = new(StringComparer.Ordinal);
        public SortedDictionary<string, string> Skipped = new(StringComparer.Ordinal);
    }

    public static int Run(string dir, string[] renderers, string outDir, string? setName, string? modulesFile, string? exclusionsFile = null)
    {
        Dictionary<string, (string Clause, string Reason)> exclusions = LoadExclusions(exclusionsFile);
        var order = new List<string>();
        if (modulesFile is not null)
        {
            foreach (ModuleDef m in ReftestStore.LoadModules(modulesFile))
            {
                if (setName is null || m.Set == setName)
                {
                    order.Add(m.Id);
                }
            }
        }

        var data = new Dictionary<string, Dictionary<string, ModuleFile>>(StringComparer.Ordinal);
        foreach (string r in renderers)
        {
            data[r] = Load(Path.Combine(dir, r));
        }

        // An excluded test leaves the denominator for every renderer; it is listed in excluded.tsv instead.
        var excludedRows = new StringBuilder("module\ttest\tspec\treason\n");
        foreach (var byModule in data.Values)
        {
            foreach (ModuleFile mf in byModule.Values)
            {
                foreach (var (path, why) in exclusions)
                {
                    bool skippedHere = mf.Skipped.Remove(path);
                    bool known = mf.Pass.Remove(path) | mf.Blank.Remove(path) | mf.Fail.Remove(path) | skippedHere;
                    if (known)
                    {
                        mf.Total--;
                        if (ReferenceEquals(byModule, data[renderers[0]]))
                        {
                            excludedRows.Append(mf.Module).Append('\t').Append(path).Append('\t').Append(why.Clause).Append('\t').Append(why.Reason).Append('\n');
                        }
                    }
                }
            }
        }

        foreach (string id in data.Values.SelectMany(d => d.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!order.Contains(id) && modulesFile is null)
            {
                order.Add(id);
            }
        }

        order = order.Where(id => data.Values.Any(d => d.ContainsKey(id))).ToList();
        Directory.CreateDirectory(outDir);
        string reference = renderers[0];
        var sb = new StringBuilder();
        var tsv = new StringBuilder("module\tdiscovered\tskipped\trunnable");
        foreach (string r in renderers)
        {
            tsv.Append('\t').Append(r).Append("_pass\t").Append(r).Append("_rate");
        }

        tsv.Append('\n');
        sb.Append("| Module | Tests | Skipped | Runnable |");
        foreach (string r in renderers)
        {
            sb.Append(' ').Append(r).Append(" pass | ").Append(r).Append(" rate |");
        }

        sb.Append("\n|---|---:|---:|---:|").Append(string.Concat(renderers.Select(_ => "---:|---:|"))).Append('\n');

        var buckets = new SortedDictionary<string, int>(StringComparer.Ordinal);
        long tTotal = 0, tSkip = 0;
        var tPass = new long[renderers.Length];
        var failLists = renderers.Select(_ => new StringBuilder("module\ttest\treason\n")).ToArray();
        foreach (string id in order)
        {
            ModuleFile first = data[reference].GetValueOrDefault(id) ?? data.Values.First(d => d.ContainsKey(id))[id];
            int total = first.Total, skipped = first.Skipped.Count;
            sb.Append("| ").Append(id).Append(" | ").Append(total).Append(" | ").Append(skipped).Append(" | ").Append(total - skipped).Append(" |");
            tsv.Append(id).Append('\t').Append(total).Append('\t').Append(skipped).Append('\t').Append(total - skipped);
            tTotal += total;
            tSkip += skipped;
            foreach ((string reason, int n) in Buckets(first.Skipped))
            {
                buckets[reason] = buckets.GetValueOrDefault(reason) + n;
            }

            for (int i = 0; i < renderers.Length; i++)
            {
                ModuleFile? m = data[renderers[i]].GetValueOrDefault(id);
                if (m is null)
                {
                    sb.Append(" - | - |");
                    tsv.Append("\t\t");
                    continue;
                }

                ModuleFile? refFile = data[reference].GetValueOrDefault(id);
                int pass = m.Pass.Count;
                foreach (string b in m.Blank)
                {
                    if (i > 0 && refFile is not null && refFile.Blank.Contains(b))
                    {
                        pass++;
                    }
                    else if (i == 0)
                    {
                        pass++;
                    }
                    else
                    {
                        failLists[i].Append(id).Append('\t').Append(b).Append("\tblank: the test rendered nothing\n");
                    }
                }

                // The reference renderer's own blanks are expected blanks, so they pass for it too.
                int runnable = m.Total - m.Skipped.Count;
                double rate = runnable == 0 ? 0 : (double)pass / runnable;
                tPass[i] += pass;
                string rs = rate.ToString("0.0000", CultureInfo.InvariantCulture);
                sb.Append(' ').Append(pass).Append(" | ").Append(rs).Append(" |");
                tsv.Append('\t').Append(pass).Append('\t').Append(rs);
                foreach (var kv in m.Fail)
                {
                    failLists[i].Append(id).Append('\t').Append(kv.Key).Append('\t').Append(kv.Value).Append('\n');
                }
            }

            sb.Append('\n');
            tsv.Append('\n');
        }

        sb.Append("| **all** | ").Append(tTotal).Append(" | ").Append(tSkip).Append(" | ").Append(tTotal - tSkip).Append(" |");
        for (int i = 0; i < renderers.Length; i++)
        {
            double rate = tTotal - tSkip == 0 ? 0 : (double)tPass[i] / (tTotal - tSkip);
            sb.Append(' ').Append(tPass[i]).Append(" | ").Append(rate.ToString("0.0000", CultureInfo.InvariantCulture)).Append(" |");
        }

        sb.Append("\n\n## Skipped tests by reason (").Append(reference).Append(")\n\n| Reason | Tests |\n|---|---:|\n");
        foreach (var kv in buckets.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal))
        {
            sb.Append("| ").Append(kv.Key).Append(" | ").Append(kv.Value).Append(" |\n");
        }

        File.WriteAllText(Path.Combine(outDir, "excluded.tsv"), excludedRows.ToString());
        File.WriteAllText(Path.Combine(outDir, "rates.md"), sb.ToString());
        File.WriteAllText(Path.Combine(outDir, "rates.tsv"), tsv.ToString());
        for (int i = 0; i < renderers.Length; i++)
        {
            File.WriteAllText(Path.Combine(outDir, "fail-" + renderers[i] + ".tsv"), failLists[i].ToString());
        }

        Console.WriteLine(sb.ToString());
        return 0;
    }

    // path <TAB> spec and clause <TAB> reason; '#' starts a comment line. A malformed row is an error, so a typo cannot silently widen the exclusions.
    private static Dictionary<string, (string Clause, string Reason)> LoadExclusions(string? file)
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        if (file is null || !File.Exists(file))
        {
            return result;
        }

        foreach (string line in File.ReadAllLines(file))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] cols = line.Split('\t');
            if (cols.Length != 3 || cols.Any(c => c.Length == 0))
            {
                throw new ArgumentException("exclusions: a row needs a path, a spec clause and a reason: " + line);
            }

            result[cols[0]] = (cols[1], cols[2]);
        }

        return result;
    }

    private static IEnumerable<(string Reason, int Count)> Buckets(SortedDictionary<string, string> skipped)
    {
        var d = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string r in skipped.Values)
        {
            string key = r.StartsWith("reference file missing", StringComparison.Ordinal) ? "reference file missing" : r;
            d[key] = d.GetValueOrDefault(key) + 1;
        }

        return d.Select(kv => (kv.Key, kv.Value));
    }

    private static Dictionary<string, ModuleFile> Load(string dir)
    {
        var result = new Dictionary<string, ModuleFile>(StringComparer.Ordinal);
        if (!Directory.Exists(dir))
        {
            return result;
        }

        foreach (string file in Directory.GetFiles(dir, "*.json"))
        {
            if (Path.GetFileName(file) == "summary.json")
            {
                continue;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement root = doc.RootElement;
            var m = new ModuleFile { Module = root.GetProperty("module").GetString()!, Total = root.GetProperty("counts").GetProperty("total").GetInt32() };
            foreach (JsonElement e in root.GetProperty("pass").EnumerateArray())
            {
                m.Pass.Add(e.GetString()!);
            }

            foreach (JsonElement e in root.GetProperty("blank").EnumerateArray())
            {
                m.Blank.Add(e.GetString()!);
            }

            foreach (JsonProperty p in root.GetProperty("fail").EnumerateObject())
            {
                m.Fail[p.Name] = p.Value.GetString() ?? string.Empty;
            }

            foreach (JsonProperty p in root.GetProperty("skipped").EnumerateObject())
            {
                m.Skipped[p.Name] = p.Value.GetString() ?? string.Empty;
            }

            result[m.Module] = m;
        }

        return result;
    }
}
