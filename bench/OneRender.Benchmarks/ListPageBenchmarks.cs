using System.Text;
using BenchmarkDotNet.Attributes;
using OneRender.Image;
using OneRender.Interaction;

namespace OneRender.Benchmarks;

/// <summary>
/// A page of a thousand list rows kept alive for the life of a window, and what a change to it costs done in place against building the
/// page again. Today's cases: the window's viewport size changes (laid out in place) against creating the page again at the new size.
/// Further cases on the same page (an edit to one row, in place against re-creating) go beside them, sharing the page and the options.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(BenchmarkDotNet.Engines.RunStrategy.Throughput, launchCount: 1, warmupCount: 3, iterationCount: 10)]
public class ListPageBenchmarks
{
    /// <summary>The number of rows in the list.</summary>
    [Params(1000)]
    public int Rows { get; set; }

    private string _html = null!;
    private InteractivePage _page = null!;
    private HtmlPageOptions _wide = null!;
    private HtmlPageOptions _narrow = null!;
    private bool _toggle;

    /// <summary>The list page: rows of three cells with viewport units, percentages, a media query and a hover rule.</summary>
    public static string BuildHtml(int rows)
    {
        var sb = new StringBuilder(
            "<!DOCTYPE html><html><head><style>html,body{margin:0}*{box-sizing:border-box}body{font:13px Liberation Sans}" +
            "#list{width:90vw;margin:0 auto}.row{display:flex;gap:6px;height:24px;padding:2px 4px;border-bottom:1px solid #ddd}" +
            ".row .name{flex:1 1 40%}.row .qty{width:12%;text-align:right}.row .note{flex:2 1 0;color:#666}" +
            ".row:hover{background:#eef}@media (max-width:700px){.row .note{color:#a00}.row{height:22px}}" +
            "</style></head><body><div id=list>");
        for (int i = 0; i < rows; i++)
        {
            sb.Append("<div class=row id=r").Append(i).Append("><span class=name>Item number ").Append(i)
                .Append("</span><span class=qty>").Append(i % 97).Append("</span><span class=note>Note for row ").Append(i).Append("</span></div>");
        }

        return sb.Append("</div></body></html>").ToString();
    }

    private static HtmlPageOptions Options(double w, double h) => new(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h };

    /// <summary>Builds the page and its two sizes.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _html = BuildHtml(Rows);
        _wide = Options(1000, 700);
        _narrow = Options(800, 600);
        _page = InteractivePage.Create(_html, _wide);
        _page.Resize(800, 600);
    }

    /// <summary>The viewport changes size: the page lays out again in place, alternating between two sizes.</summary>
    [Benchmark]
    public InputOutcome ResizeInPlace()
    {
        _toggle = !_toggle;
        return _toggle ? _page.Resize(1000, 700) : _page.Resize(800, 600);
    }

    /// <summary>The viewport crosses the page's <c>max-width: 700px</c> query, so the rule set changes and the cascade is made again.</summary>
    [Benchmark]
    public InputOutcome ResizeAcrossMediaQuery()
    {
        _toggle = !_toggle;
        return _toggle ? _page.Resize(800, 600) : _page.Resize(600, 600);
    }

    /// <summary>The viewport changes ratio: styles are computed again, nothing needs a new layout.</summary>
    [Benchmark]
    public InputOutcome DevicePixelRatioInPlace()
    {
        _toggle = !_toggle;
        return _page.SetDevicePixelRatio(_toggle ? 2 : 1);
    }

    /// <summary>The same size change by creating the page again: parse, cascade, boxes, layout.</summary>
    [Benchmark(Baseline = true)]
    public InteractivePage RecreateAtNewSize()
    {
        _toggle = !_toggle;
        return InteractivePage.Create(_html, _toggle ? _wide : _narrow);
    }
}
