using System.Diagnostics;
using System.IO;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Indicative timings of one typed character, a deletion and a paste next to pages of different sizes, with and without the layout of a contained subtree.
/// Runs only when ONERENDER_TIMING is set and appends its rows to timing.txt.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class EditLayoutCostTimingTests
{
    private static string Html(string field, int rows, bool scroller)
    {
        var sb = new StringBuilder("<!DOCTYPE html><body style='margin:0'>").Append(field);
        if (scroller)
        {
            sb.Append("<div style='height:300px;overflow:auto'>");
        }

        for (int i = 0; i < rows; i++)
        {
            sb.Append("<div style='height:20px'>Row ").Append(i).Append("</div>");
        }

        return sb.Append(scroller ? "</div></body>" : "</body>").ToString();
    }

    [Theory]
    [InlineData(1000, false, true)]
    [InlineData(1000, false, false)]
    [InlineData(20000, false, true)]
    [InlineData(20000, false, false)]
    [InlineData(100000, false, true)]
    [InlineData(100000, false, false)]
    [InlineData(20000, true, true)]
    [InlineData(20000, true, false)]
    [InlineData(100000, true, true)]
    [InlineData(100000, true, false)]
    public void Cost(int rows, bool scroller, bool contained)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is null)
        {
            return;
        }

        HitTester.CrossCheck = false;
        BlockLayoutEngine.ContainedLayoutEnabled = contained;
        try
        {
            Measure(rows, scroller, contained);
        }
        finally
        {
            BlockLayoutEngine.ContainedLayoutEnabled = true;
        }
    }

    private static void Measure(int rows, bool scroller, bool contained)
    {
        var fonts = FontProviders.CreateDefault();
        var page = InteractivePage.Create(MutableDocument.Parse(Html("<input id=f value='hello world' style='width:90px'>", rows, scroller)), new HtmlPageOptions(fonts) { ViewportWidth = 600, ViewportHeight = 400 });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(600, 400) { Fonts = fonts, Scroll = page.Page.Scroll, Images = new ImageStore(_ => null) };
        page.Repaint(painter, list, in options);
        Node f = Ix.Id(page, "f");
        var clip = new Clip { Text = "pasted" };
        page.Clipboard = clip;
        page.Focus(f);
        page.SetSelection(f, 3, 3);
        double t = 1000;
        for (int i = 0; i < 3; i++)
        {
            page.InsertText("x", t += 16);
            page.Advance(t);
            page.Repaint(painter, list, in options);
        }

        int before = page.Page.Updater!.ContainedLayouts;
        (double typeEdit, double typePaint) = Best(page, painter, list, options, () => page.InsertText("a", t += 16), ref t);
        (double delEdit, double delPaint) = Best(page, painter, list, options, () => page.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 }), ref t);
        (double pasteEdit, double pastePaint) = Best(page, painter, list, options, () => page.Paste(), ref t);
        int used = page.Page.Updater.ContainedLayouts - before;
        File.AppendAllText("timing.txt", $"rows={rows} scroller={scroller} contained={contained} (used {used}/15)  edit ms: type={typeEdit:F3} backspace={delEdit:F3} paste={pasteEdit:F3}  edit+repaint ms: type={typePaint:F3} backspace={delPaint:F3} paste={pastePaint:F3}\n");
    }

    private sealed class Clip : ITextClipboard
    {
        public string? Text;

        public string? GetText() => Text;

        public void SetText(string text) => Text = text;
    }

    private static (double Edit, double Total) Best(InteractivePage page, Painter painter, RetainedDisplayList list, PaintOptions options, Action edit, ref double t)
    {
        double bestEdit = double.MaxValue, bestTotal = double.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            long s = Stopwatch.GetTimestamp();
            edit();
            double e = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            page.Advance(t += 16);
            page.Repaint(painter, list, in options);
            double all = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            bestEdit = Math.Min(bestEdit, e);
            bestTotal = Math.Min(bestTotal, all);
        }

        return (bestEdit, bestTotal);
    }
}
