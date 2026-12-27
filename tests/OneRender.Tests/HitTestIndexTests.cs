using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The hit-test index must answer as the walk over every listed entry does, and must not examine the whole page to do it. Every hit test
/// the test run makes is also compared with that full walk (<see cref="HitTester.CrossCheck"/>), so the existing hit suites check the index too.
/// </summary>
public class HitTestIndexTests
{
    [ModuleInitializer]
    internal static void CompareEveryQueryWithTheFullWalk() => HitTester.CrossCheck = true;

    private static string Table(int rows)
    {
        var sb = new StringBuilder("<table style='border-collapse:collapse;width:380px'>");
        for (int i = 0; i < rows; i++)
        {
            sb.Append("<tr><td>row ").Append(i).Append("</td><td><span>cell</span> text</td><td><button>go</button></td></tr>");
        }

        return sb.Append("</table>").ToString();
    }

    private static string Paragraphs(int rows)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < rows; i++)
        {
            sb.Append("<p style='margin:0;height:20px'>row ").Append(i).Append("</p>");
        }

        return sb.ToString();
    }

    private static string Cards(int n)
    {
        var sb = new StringBuilder("<div style='display:flex;flex-direction:column'>");
        for (int i = 0; i < n; i++)
        {
            sb.Append("<div style='height:24px;overflow:hidden;border-radius:6px;position:relative'>card ").Append(i)
                .Append("<span style='position:absolute;right:0;top:0;width:30px;height:12px;z-index:").Append(i % 3).Append("'>x</span></div>");
        }

        return sb.Append("</div>").ToString();
    }

    public static IEnumerable<object[]> Pages()
    {
        yield return ["table", Table(400)];
        yield return ["paragraphs", Paragraphs(600)];
        yield return ["scroller", "<div id=s style='height:200px;width:300px;overflow:auto;border:3px solid #333'>" + Table(300) + "</div>" + Paragraphs(40)];
        yield return ["cards", Cards(300)];
        yield return ["nested scrollers", "<div style='height:250px;overflow:scroll'><div style='height:400px;overflow:hidden;transform:translate(7px,5px)'>" + Paragraphs(200) + "</div></div>"];
        yield return ["transforms", "<div style='position:relative;height:300px'>" + string.Concat(Enumerable.Range(0, 120).Select(i =>
            $"<div style='position:absolute;left:{i * 3}px;top:{i * 2}px;width:60px;height:30px;transform:rotate({i * 7}deg);background:#ccc'>t{i}</div>")) + "</div>" + Paragraphs(80)];
        yield return ["floats and inline", string.Concat(Enumerable.Range(0, 150).Select(i =>
            $"<div style='float:{(i % 2 == 0 ? "left" : "right")};width:40px;height:30px'>f{i}</div>")) + "<p>" + string.Concat(Enumerable.Range(0, 200).Select(i => $"<a href=# style='position:relative'>word{i}</a> ")) + "</p>"];
        yield return ["hidden and inert", string.Concat(Enumerable.Range(0, 200).Select(i =>
            $"<div style='height:12px;{(i % 5 == 0 ? "visibility:hidden" : i % 7 == 0 ? "pointer-events:none" : "")}'>r{i}<span style='pointer-events:auto'>!</span></div>"))];
        yield return ["sticky and fixed", "<div style='height:260px;overflow:auto'><div style='position:sticky;top:0;background:#eee;height:20px'>head</div>" + Paragraphs(120) + "<div style='position:fixed;right:5px;bottom:5px;width:50px;height:20px'>fx</div></div>"];
        yield return ["svg and clip-path", "<svg width=200 height=100><circle cx=50 cy=50 r=40 /><rect x=100 y=10 width=80 height=60 /></svg><div style='width:100px;height:100px;clip-path:circle(40%)'>clipped</div>" + Paragraphs(60)];
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void AnyPointGivesTheFullWalksAnswer(string name, string body)
    {
        InteractivePage p = Ix.Page(body, 400, 300);
        var rng = new Random(name.Length * 7919);
        var buffer = new HitResult[8];
        int hits = 0;
        // Each query is compared with the full walk inside the hit tester; here the points are chosen, including after scrolling.
        for (int pass = 0; pass < 3; pass++)
        {
            if (pass > 0 && Ix.Id(p, "s") is { IsNull: false } s)
            {
                p.ScrollElementTo(s, 0, pass * 130);
            }

            if (pass == 2)
            {
                p.ScrollViewportTo(0, 40);
            }

            for (int i = 0; i < 400; i++)
            {
                double x = rng.NextDouble() * 410 - 5, y = rng.NextDouble() * 310 - 5;
                hits += p.Hits.HitTestAll(x, y, buffer);
                p.GetCursor(x, y);
            }
        }

        Assert.True(hits > 0);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(20000)]
    public void PointerQueriesDoNotVisitThePage(int rows)
    {
        var worst = new List<string>();
        foreach ((string label, string body) in new[] { ("table", Table(rows / 4)), ("paragraphs", Paragraphs(rows)), ("scroller", "<div style='height:280px;overflow:auto'>" + Table(rows / 4) + "</div>"), ("cards", Cards(rows / 4)) })
        {
            InteractivePage p = Ix.Page(body, 400, 300);
            HitTester hits = p.Hits;
            p.ElementFromPoint(10, 10);
            hits.TestedFragments = 0;
            const int Queries = 60;
            for (int i = 0; i < Queries; i++)
            {
                p.ElementFromPoint(10 + (i * 5 % 380), 5 + (i * 37 % 290));
                p.GetCursor(10 + (i * 5 % 380), 5 + (i * 37 % 290));
            }

            // A query examines what lies under the point and a few neighbours, never a count that grows with the page.
            if (hits.TestedFragments >= Queries * 2 * 60)
            {
                worst.Add($"{label}: {hits.TestedFragments} fragments examined for {Queries * 2} queries on {rows} rows (unbounded entries: {hits.UnboundedEntries})");
            }
        }

        Assert.True(worst.Count == 0, string.Join("; ", worst));
    }
}
