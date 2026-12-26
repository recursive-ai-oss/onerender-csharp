using System.Globalization;
using System.Text;
using OneRender.Interaction;
using OneRender.Image;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Entries of the hit-test index that live in another space than their list (positioned boxes in scroll containers, transformed, sticky and
/// fixed boxes) are bounded there, and every answer equals the one of the walk without bounds, after changes and scrolling too.
/// </summary>
public class HitTestBoundsTests
{
    private static readonly string[] Styles =
    [
        "", "", "position:relative", "position:relative;left:30px;top:-12px", "position:absolute;left:40px;top:25px", "position:absolute;right:-60px;bottom:-30px",
        "overflow:auto;height:90px", "overflow:scroll;width:150px;height:70px", "overflow:hidden;height:40px", "overflow:clip;overflow-clip-margin:12px;height:30px",
        "position:relative;overflow:auto;height:80px;border-radius:14px", "display:flex;overflow-x:auto;width:170px", "opacity:.9;overflow:hidden;height:35px",
        "transform:translate(25px,-8px)", "transform:rotate(17deg) scale(1.2)", "transform:perspective(200px) rotateY(35deg)", "transform:scale(0)",
        "transform:translateX(9px);overflow:auto;height:60px", "will-change:transform", "position:sticky;top:5px", "position:sticky;bottom:0",
        "position:fixed;right:10px;top:40px", "position:fixed", "clip-path:circle(45%)", "clip-path:inset(5px)", "float:left", "display:inline-block",
        "display:inline", "z-index:-1;position:relative", "animation:slide 2s infinite alternate", "animation:slide 3s infinite;position:absolute",
        "visibility:hidden", "pointer-events:none", "filter:blur(1px)",
    ];

    private const string Sheet = "<style>@keyframes slide{from{transform:none}to{transform:translate(80px,30px)}}div{min-width:20px;min-height:12px}</style>";

    private static string Box(Random rng, ref int id, int depth)
    {
        var sb = new StringBuilder();
        sb.Append("<div id=e").Append(id++).Append(" style='").Append(Styles[rng.Next(Styles.Length)]).Append(';').Append(Styles[rng.Next(Styles.Length)]).Append("'>");
        int kind = rng.Next(14);
        if (kind == 0 && depth < 3)
        {
            sb.Append("<template shadowrootmode=open><div style='").Append(Styles[rng.Next(Styles.Length)]).Append("'>shadow<div style='position:relative'>in</div></div><slot></slot></template>");
        }
        else if (kind == 1)
        {
            sb.Append("<iframe srcdoc=\"<div style='height:60px;overflow:auto'><p style='position:relative'>a<p>b<p>c</div>\" style='width:90px;height:50px'></iframe>");
        }

        sb.Append("text ").Append(id);
        if (depth < 4)
        {
            for (int i = rng.Next(depth == 0 ? 2 : 0, 5); i > 0; i--)
            {
                sb.Append(Box(rng, ref id, depth + 1));
            }
        }

        return sb.Append("</div>").ToString();
    }

    private static void Compare(InteractivePage p, Random rng, string what)
    {
        // Brings pending changes into the page first.
        p.ElementFromPoint(1, 1);
        HitTester hits = p.Hits;
        var indexed = new HitResult[64];
        var walked = new HitResult[64];
        for (int i = 0; i < 80; i++)
        {
            double x = rng.NextDouble() * 400, y = rng.NextDouble() * 300;
            int n = hits.HitTestAll(x, y, indexed);
            hits.DisableIndex = true;
            int m = hits.HitTestAll(x, y, walked);
            hits.DisableIndex = false;
            bool same = n == m;
            for (int k = 0; same && k < n; k++)
            {
                same = indexed[k].Fragment.Equals(walked[k].Fragment) && indexed[k].Element.Equals(walked[k].Element) && indexed[k].LocalX == walked[k].LocalX && indexed[k].LocalY == walked[k].LocalY;
            }

            Assert.True(same, string.Create(CultureInfo.InvariantCulture, $"{what} at ({x}, {y}): {n} results against {m}"));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RandomPagesAnswerAsTheWalkWithoutBounds(int group)
    {
        // A few pages a group in every run; all 30 when ONERENDER_EDIT_SEEDS is set.
        int pages = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ONERENDER_EDIT_SEEDS")) ? 5 : 30;
        for (int seed = group * 30; seed < (group * 30) + pages; seed++)
        {
            var rng = new Random(seed);
            int id = 0;
            var body = new StringBuilder(Sheet);
            int roots = rng.Next(2, 9);
            for (int i = 0; i < roots; i++)
            {
                body.Append(Box(rng, ref id, 0));
            }

            MutableDocument md = MutableDocument.Parse(Ix.Head + body);
            InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
            Compare(p, rng, "seed " + seed);
            for (int step = 0; step < 14; step++)
            {
                Node target = p.Page.Document.GetElementById("e" + rng.Next(id).ToString(CultureInfo.InvariantCulture));
                MutableNode edit = md.GetElementById("e" + rng.Next(id).ToString(CultureInfo.InvariantCulture));
                int op = rng.Next(7);
                if (op <= 1 && !target.IsNull)
                {
                    p.ScrollElementTo(target, rng.Next(120), rng.Next(200));
                }
                else if (op == 2)
                {
                    p.ScrollViewportTo(rng.Next(40), rng.Next(300));
                }
                else if (op == 3)
                {
                    p.Advance(step * 370);
                }
                else if (op == 4 && !edit.IsNull)
                {
                    edit.SetAttribute("style", Styles[rng.Next(Styles.Length)] + ";" + Styles[rng.Next(Styles.Length)]);
                }
                else if (op == 5 && !edit.IsNull)
                {
                    edit.SetInnerHtml("changed text that is somewhat longer than before " + step.ToString(CultureInfo.InvariantCulture));
                }
                else if (!edit.IsNull)
                {
                    edit.Remove();
                }

                Compare(p, rng, $"seed {seed} step {step} op {op}");
            }
        }
    }

    [Fact]
    public void APositionedBoxOutsideAClippingStackingContextIsStillHit()
    {
        InteractivePage p = Ix.Page("<div style='opacity:.9;overflow:hidden;width:50px;height:50px'><div id=a style='position:absolute;left:200px;top:100px;width:20px;height:20px'></div></div>");
        Assert.Equal("a", Ix.At(p, 205, 105));
    }

    [Fact]
    public void PositionedAndTransformedBoxesOutOfReachAreNotExamined()
    {
        var sb = new StringBuilder();
        for (int row = 0; row < 100; row++)
        {
            sb.Append("<div style='display:flex;overflow-x:auto;height:40px'>");
            for (int i = 0; i < 20; i++)
            {
                sb.Append("<div style='position:relative;flex:none;width:90px'>card<span style='position:absolute;right:0;top:0'>x</span></div>");
            }

            sb.Append("</div><div style='transform:translateX(").Append(row).Append("px);height:20px'>moved</div><div style='position:sticky;top:0;height:10px'></div>");
        }

        InteractivePage p = Ix.Page(sb.ToString());
        var buffer = new HitResult[64];
        p.ElementFromPoint(10, 10);
        p.Hits.TestedFragments = 0;
        const int Queries = 40;
        for (int i = 0; i < Queries; i++)
        {
            p.Hits.HitTestAll(10 + (i * 37 % 380), 5 + (i * 53 % 290), buffer);
        }

        // The page has 6,000 positioned or transformed boxes; the walk without bounds examines all of them for each query.
        Assert.True(p.Hits.TestedFragments < Queries * 2 * 60, p.Hits.TestedFragments.ToString(CultureInfo.InvariantCulture));

        // Mapping the point into the other spaces allocates nothing once the arrays exist.
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Queries; i++)
        {
            p.Hits.HitTestAll(10 + (i * 37 % 380), 5 + (i * 53 % 290), buffer);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
