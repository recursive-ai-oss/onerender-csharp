using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using OneRender.Interaction;
using OneRender.Image;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Runs the focus-navigation test files of the web-platform-tests <c>shadow-dom/focus-navigation</c> directories through the page: every
/// <c>.test-case</c> element lists the elements in the order Tab must visit them (<c>data-expect</c>; <c>host/id</c> names an element in the
/// shadow root of <c>host</c>) and the files' script presses the keys. Here the page is made from the markup without the scripts and focus is
/// moved the same way. Runs only when <c>ONERENDER_FOCUS_SWEEP</c> names a directory with such files; <c>ONERENDER_FOCUS_SWEEP_OUT</c>
/// names the result file.
/// </summary>
public partial class ReadingFlowSweepTests
{
    [GeneratedRegex(@"<script[\s\S]*?</script>|<link[^>]*>|<meta[^>]*>|<title>[\s\S]*?</title>", RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    [GeneratedRegex(@"<(?:div|span|section)\b[^>]*class=""[^""]*\btest-case\b[^""]*""[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex TestCaseStart();

    [GeneratedRegex(@"data-expect=""([^""]*)""")]
    private static partial Regex Expect();

    [GeneratedRegex(@"data-description=""([^""]*)""")]
    private static partial Regex Description();

    private static Node Resolve(Node document, string path)
    {
        Node scope = document;
        Node found = default;
        foreach (string part in path.Split('/'))
        {
            found = default;
            foreach (Node d in scope.Descendants)
            {
                if (d.IsElement && d.GetAttribute("id") == part)
                {
                    found = d;
                    break;
                }
            }

            if (found.IsNull)
            {
                return default;
            }

            scope = found.ShadowRoot.IsNull ? found : found.ShadowRoot;
        }

        return found;
    }

    [Fact]
    public void SweepTheFocusNavigationFiles()
    {
        string? root = Environment.GetEnvironmentVariable("ONERENDER_FOCUS_SWEEP");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "set ONERENDER_FOCUS_SWEEP to a directory of web-platform-tests focus-navigation files");
        string outPath = Environment.GetEnvironmentVariable("ONERENDER_FOCUS_SWEEP_OUT") ?? Path.Combine(Path.GetTempPath(), "focus-sweep.tsv");
        string[] files = Directory.GetFiles(root!, "*.html", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (string file in files)
        {
            string html = Noise().Replace(File.ReadAllText(file), string.Empty);
            if (!html.Contains("test-case", StringComparison.Ordinal))
            {
                continue;
            }

            string name = Path.GetRelativePath(root!, file).Replace('\\', '/');
            try
            {
                InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
                int n = 0;
                foreach (Match m in TestCaseStart().Matches(html))
                {
                    n++;
                    string tag = m.Value;
                    Match e = Expect().Match(tag);
                    if (!e.Success)
                    {
                        continue;
                    }

                    string description = Description().Match(tag) is { Success: true } dm ? dm.Groups[1].Value : "case " + n;
                    string[] expected = e.Groups[1].Value.Split(',');
                    string failure = Check(p, expected);
                    sb.Append(failure.Length == 0 ? "PASS" : "FAIL").Append('\t').Append(name).Append('\t').Append(description).Append('\t').Append(failure).Append('\n');
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                sb.Append("ERROR\t").Append(name).Append('\t').Append(ex.GetType().Name).Append(": ").Append(ex.Message.Replace('\n', ' ')).Append('\n');
            }
        }

        File.WriteAllText(outPath, sb.ToString());
    }

    private static string Check(InteractivePage p, string[] expected)
    {
        Node document = p.Page.Document.Root;
        var nodes = new Node[expected.Length];
        for (int i = 0; i < expected.Length; i++)
        {
            nodes[i] = Resolve(document, expected[i]);
            if (nodes[i].IsNull)
            {
                return "no element " + expected[i];
            }
        }

        for (int i = 0; i + 1 < nodes.Length; i++)
        {
            p.Focus(nodes[i]);
            if (!p.FocusedElement.Equals(nodes[i]))
            {
                return "cannot focus " + expected[i];
            }

            p.MoveFocus(forward: true);
            if (!p.FocusedElement.Equals(nodes[i + 1]))
            {
                return "after " + expected[i] + " Tab reached " + Ix.IdOf(p.FocusedElement) + ", expected " + expected[i + 1];
            }
        }

        for (int i = nodes.Length - 1; i > 0; i--)
        {
            p.Focus(nodes[i]);
            p.MoveFocus(forward: false);
            if (!p.FocusedElement.Equals(nodes[i - 1]))
            {
                return "after " + expected[i] + " Shift+Tab reached " + Ix.IdOf(p.FocusedElement) + ", expected " + expected[i - 1];
            }
        }

        return string.Empty;
    }
}
