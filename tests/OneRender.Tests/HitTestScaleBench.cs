using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Timing of pointer queries on tall pages. Runs only when ONERENDER_HIT_BENCH names a file to append the numbers to; the figures are indicative.
/// </summary>
public class HitTestScaleBench
{
    private static string Rows(int n, bool table)
    {
        var sb = new StringBuilder();
        if (table)
        {
            sb.Append("<table style='border-collapse:collapse;width:380px'>");
            for (int i = 0; i < n; i++)
            {
                sb.Append("<tr><td>row ").Append(i).Append("</td><td>cell</td><td><button>go</button></td></tr>");
            }

            sb.Append("</table>");
        }
        else
        {
            for (int i = 0; i < n; i++)
            {
                sb.Append("<p style='margin:0;height:20px'>row ").Append(i).Append("</p>");
            }
        }

        return sb.ToString();
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(20000)]
    [InlineData(100000)]
    public void PointerQueriesBySize(int rows)
    {
        string? file = Environment.GetEnvironmentVariable("ONERENDER_HIT_BENCH");
        if (string.IsNullOrEmpty(file))
        {
            return;
        }

        // The whole run compares every hit test with the full walk; timing needs it off.
        HitTester.CrossCheck = false;
        var report = new StringBuilder();
        foreach ((string name, string body) in new[]
        {
            ("table", Rows(rows, true)),
            ("paragraphs", Rows(rows, false)),
            ("scroller", "<div style='height:280px;overflow:auto'>" + Rows(rows, true) + "</div>"),
        })
        {
            InteractivePage p = Ix.Page(body, 400, 300);
            // Several points, so a result found early in the paint order and one found late both count.
            double[] ys = [5, 50, 140, 255, 290];
            p.ElementFromPoint(10, 10);
            const int Reps = 200;
            var sw = Stopwatch.StartNew();
            for (int r = 0; r < Reps; r++)
            {
                foreach (double y in ys)
                {
                    p.ElementFromPoint(20 + (r % 50), y);
                }
            }

            double efp = sw.Elapsed.TotalMilliseconds / (Reps * ys.Length);
            sw.Restart();
            for (int r = 0; r < Reps; r++)
            {
                foreach (double y in ys)
                {
                    p.GetCursor(20 + (r % 50), y);
                }
            }

            double cur = sw.Elapsed.TotalMilliseconds / (Reps * ys.Length);
            sw.Restart();
            for (int r = 0; r < Reps; r++)
            {
                foreach (double y in ys)
                {
                    p.HandlePointer(Ix.Move(20 + (r % 50), y, r));
                }
            }

            double mv = sw.Elapsed.TotalMilliseconds / (Reps * ys.Length);
            sw.Restart();
            for (int r = 0; r < 5; r++)
            {
                p.Hits.Rebuild();
            }

            double rb = sw.Elapsed.TotalMilliseconds / 5;
            report.Append(CultureInfo.InvariantCulture, $"{name} rows={rows} elementFromPoint={efp:F4}ms getCursor={cur:F4}ms pointerMove={mv:F4}ms rebuildIndex={rb:F2}ms\n");
        }

        File.AppendAllText(file, report.ToString());
    }
}
