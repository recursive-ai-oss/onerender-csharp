using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Flush and repaint of one row added to, removed from, or one cell edited in a long table, for the automatic and the fixed table layout.
/// Runs only when ONERENDER_TIMING is set; the figures are appended to ONERENDER_TIMING_OUT.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class TableEditTimingTests
{
    [Theory]
    [InlineData("rowadd", "auto", 1000)]
    [InlineData("rowdel", "auto", 1000)]
    [InlineData("cell", "auto", 1000)]
    [InlineData("rowadd", "fixed", 1000)]
    [InlineData("rowdel", "fixed", 1000)]
    [InlineData("cell", "fixed", 1000)]
    
    
    
    
    
    
    
    
    
    
    
    
    [InlineData("rowadd", "auto", 20000)]
    [InlineData("rowdel", "auto", 20000)]
    [InlineData("cell", "auto", 20000)]
    [InlineData("rowadd", "fixed", 20000)]
    [InlineData("rowdel", "fixed", 20000)]
    [InlineData("cell", "fixed", 20000)]
    [InlineData("rowadd", "auto", 100000)]
    [InlineData("rowdel", "auto", 100000)]
    [InlineData("cell", "auto", 100000)]
    [InlineData("rowadd", "fixed", 100000)]
    [InlineData("rowdel", "fixed", 100000)]
    [InlineData("cell", "fixed", 100000)]
    public void TimeATableEdit(string edit, string layout, int rows)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is null)
        {
            return;
        }

        var fonts = FontProviders.CreateDefault();
        var html = new StringBuilder("<!DOCTYPE html><style>body{margin:0;font:14px/20px sans-serif}table{width:100%;table-layout:" + layout + "}td,th{padding:4px 8px;text-align:left}</style><body><table><thead><tr><th>Name<th>Qty</tr></thead><tbody id=b>");
        for (int i = 0; i < rows; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<tr><td>Item {i}</td><td>{i % 97}</td></tr>");
        }

        MutableDocument md = MutableDocument.Parse(html.Append("</tbody></table></body>").ToString());
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = 960, ViewportHeight = 700, Scrollbars = OneRender.Layout.ScrollbarMode.Classic }, null);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(960, 700) { Fonts = fonts, Scroll = page.Page.Scroll, DevicePixelRatio = 1 };
        page.Repaint(painter, list, in options);
        list.ClearDamage();
        MutableNode body = md.Root.QuerySelector("#b");
        MutableNode mid = body.FirstChild;
        for (int i = 0; i < rows / 2 && !mid.IsNull; i++)
        {
            mid = mid.NextSibling;
        }

        var added = new List<MutableNode>();
        if (edit == "rowdel")
        {
            for (int i = 0; i < 30; i++)
            {
                MutableNode tr = NewRow(md, "new " + i);
                body.InsertBefore(tr, mid);
                added.Add(tr);
            }

            page.Flush();
            page.Repaint(painter, list, in options);
            list.ClearDamage();
        }

        var flush = new List<double>();
        var paint = new List<double>();
        string why = "";
        for (int i = 0; i < 12; i++)
        {
            switch (edit)
            {
                case "rowadd":
                    body.InsertBefore(NewRow(md, "new " + i), mid);
                    break;
                case "cell":
                    mid.FirstChild.SetTextContent("Item edited " + i);
                    break;
                default:
                    added[^1].Remove();
                    added.RemoveAt(added.Count - 1);
                    break;
            }

            md.Commit();
            _ = md.Snapshot();
            long s0 = Stopwatch.GetTimestamp();
            page.Flush();
            long s1 = Stopwatch.GetTimestamp();
            page.Repaint(painter, list, in options);
            long s2 = Stopwatch.GetTimestamp();
            if (i >= 3)
            {
                flush.Add(Stopwatch.GetElapsedTime(s0, s1).TotalMilliseconds);
                paint.Add(Stopwatch.GetElapsedTime(s1, s2).TotalMilliseconds);
            }

            why = page.Page.Updater!.ContainedRefusal + " | " + page.Page.Updater.ContainedRefusalDetail;
            list.ClearDamage();
        }

        flush.Sort();
        paint.Sort();
        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-table.txt",
            $"{edit} {layout} rows={rows}: flush median {flush[flush.Count / 2]:F2} ms, repaint median {paint[paint.Count / 2]:F2} ms; table row layouts {page.Page.Updater!.TableRowLayouts}; patched {painter.PatchedPaints} mapped {painter.MappedPaints} patch '{painter.LastPatchDecline}'; window {page.Page.Updater.WindowDecline}; table: {page.Page.Updater.TableRefusal} (memo: {page.Page.Updater.TableMemoWhy}); last refusal {why}\n");
    }

    private static MutableNode NewRow(MutableDocument md, string text)
    {
        MutableNode tr = md.CreateElement("tr");
        MutableNode a = md.CreateElement("td");
        a.AppendChild(md.CreateTextNode(text));
        MutableNode b = md.CreateElement("td");
        b.AppendChild(md.CreateTextNode("7"));
        tr.AppendChild(a);
        tr.AppendChild(b);
        return tr;
    }
}
