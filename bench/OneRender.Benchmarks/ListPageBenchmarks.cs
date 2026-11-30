using System;
using System.Text;
using BenchmarkDotNet.Attributes;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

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
    private MutableDocument _md = null!;
    private InteractivePage _mutablePage = null!;
    private MutableNode _listNode;
    private MutableNode _added;
    private string _htmlWithRow = null!;
    private MutableDocument _md2 = null!;
    private DocumentStyles _styles2 = null!;
    private WorkingSnapshot _snap2 = null!;
    private MutableNode _list2;
    private MutableNode _added2;
    private static readonly string[] Classes = ["name", "qty", "note"];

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
        _md = MutableDocument.Parse(_html);
        _mutablePage = InteractivePage.Create(_md, _wide);
        _listNode = _md.DocumentElement.LastChild.FirstChild;
        _md2 = MutableDocument.Parse(_html);
        _snap2 = _md2.Snapshot();
        _styles2 = DocumentStyles.Create(_snap2.Document);
        _list2 = _md2.DocumentElement.LastChild.FirstChild;
        _htmlWithRow = _html.Replace("<div class=row id=r500>", "<div class=row id=new><span class=name>New row</span><span class=qty>1</span><span class=note>Added</span></div><div class=row id=r500>", StringComparison.Ordinal);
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

    /// <summary>
    /// One row goes into the middle of the list in the document and the page shows it: restyle of what the change reaches, the new row's
    /// styled nodes, boxes and layout of what moved. Alternates with removing the row again, so the list stays a thousand rows; the figure
    /// is the mean of an insert and a remove.
    /// </summary>
    [Benchmark]
    public InputOutcome InsertOrRemoveOneRowInPlace()
    {
        if (_added.IsNull)
        {
            MutableNode row = _md.CreateElement("div");
            row.SetAttribute("class", "row");
            MutableNode a = _md.CreateElement("span");
            a.SetAttribute("class", "name");
            a.AppendChild(_md.CreateTextNode("New row"));
            row.AppendChild(a);
            MutableNode b = _md.CreateElement("span");
            b.SetAttribute("class", "qty");
            b.AppendChild(_md.CreateTextNode("1"));
            row.AppendChild(b);
            MutableNode c = _md.CreateElement("span");
            c.SetAttribute("class", "note");
            c.AppendChild(_md.CreateTextNode("Added"));
            row.AppendChild(c);
            MutableNode at = _listNode.FirstChild;
            for (int i = 0; i < 500; i++)
            {
                at = at.NextSibling;
            }

            _listNode.InsertBefore(row, at);
            _added = row;
        }
        else
        {
            _listNode.RemoveChild(_added);
            _md.Release(_added);
            _added = default;
        }

        return _mutablePage.Flush();
    }

    /// <summary>The same insert by creating the page again from markup that has the row.</summary>
    [Benchmark]
    public InteractivePage RecreateWithOneMoreRow() => InteractivePage.Create(_htmlWithRow, _wide);

    /// <summary>Only OneHtml's share of the insert above: the edit, the commit, the snapshot, the change set and the seeded restyle (no page).</summary>
    [Benchmark]
    public int InsertOrRemoveOneRowInOneHtmlOnly()
    {
        if (_added2.IsNull)
        {
            MutableNode row = _md2.CreateElement("div");
            row.SetAttribute("class", "row");
            foreach (string cls in Classes)
            {
                MutableNode span = _md2.CreateElement("span");
                span.SetAttribute("class", cls);
                span.AppendChild(_md2.CreateTextNode("x"));
                row.AppendChild(span);
            }

            MutableNode at = _list2.FirstChild;
            for (int i = 0; i < 500; i++)
            {
                at = at.NextSibling;
            }

            _list2.InsertBefore(row, at);
            _added2 = row;
        }
        else
        {
            _list2.RemoveChild(_added2);
            _md2.Release(_added2);
            _added2 = default;
        }

        _md2.Commit();
        WorkingSnapshot to = _md2.Snapshot();
        DocumentChanges changes = _md2.ChangesSince(_snap2);
        RestyleResult rs = _styles2.Restyle(changes, _snap2, to);
        _styles2 = rs.Styles;
        _snap2 = to;
        return rs.RestyledElements.Count;
    }
}
