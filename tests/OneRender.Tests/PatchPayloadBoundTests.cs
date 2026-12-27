using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

// Tests that count a thread's allocations over thousands of calls: nothing else allocates, or collects, while they count.
[CollectionDefinition("AllocationCounts", DisableParallelization = true)]
public sealed class AllocationCountsGroup;

/// <summary>
/// A patch that paints more or fewer items than before leaves the old ones' payload behind. The list is painted in full once that
/// is over twice what it needs, so patching for as long as a page lives keeps it bounded.
/// </summary>
[Collection("AllocationCounts")]
public class PatchPayloadBoundTests
{
    [Fact]
    public void ThousandsOfHoversThatAddAndDropItemsKeepTheListBoundedAndEqualToAFullPaint()
    {
        var html = new StringBuilder("<style>body{margin:0;font:14px Liberation Sans}.r{height:18px}.r:hover{background:#ff0;border-radius:4px;box-shadow:0 0 3px #000}</style>");
        for (int i = 0; i < 200; i++)
        {
            html.Append("<div class=r>row ").Append(i).Append("</div>");
        }

        InteractivePage p = InteractivePage.Create(html.ToString(), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300);
        p.Repaint(painter, retained, in options);
        long bound = (2 * retained.Current.PayloadSize) + 4096 + 1024;
        // The runtime's count for a thread is now and then a few kilobytes too high (less than one 8 KB allocation block) while other threads
        // allocate a lot, also around code that allocates nothing. So the class runs beside no other test, and the last 3000 repaints are
        // counted in ten rounds: what a repaint really allocates comes back in every round, the runtime's error in few.
        var rounds = new long[10];
        for (int i = 0; i < 6000; i++)
        {
            p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 30, Y = 9 + (18 * (i % 12)), Time = i });
            long start = GC.GetAllocatedBytesForCurrentThread();
            p.Repaint(painter, retained, in options);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            if (i >= 3000)
            {
                rounds[(i - 3000) / 300] += bytes;
            }

            retained.ClearDamage();
            Assert.True(retained.Current.PayloadSize <= bound, $"hover {i}: {retained.Current.PayloadSize} over {bound}");
            if (i % 250 == 249)
            {
                var fresh = new RetainedDisplayList();
                new Painter().Paint(p.Page.Fragments, fresh, options with { Form = p.Page.Form });
                DisplayList a = retained.Current, b = fresh.Current;
                Assert.Equal(b.Count, a.Count);
                for (int k = 0; k < a.Count; k++)
                {
                    Assert.True(a[k].Kind == b[k].Kind && a[k].ContentHash == b[k].ContentHash && a[k].ContextHash == b[k].ContextHash && a[k].RootBounds == b[k].RootBounds, $"hover {i}: item {k}");
                }
            }
        }

        Assert.True(rounds.Count(b => b == 0) >= 7, $"bytes allocated per 300 repaints: {string.Join(", ", rounds)}");
        // A full paint now and then, not every few hovers.
        Assert.True(painter.PatchedPaints > 5900, $"patched {painter.PatchedPaints} of 6000");
    }
}
