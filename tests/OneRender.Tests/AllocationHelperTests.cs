using System;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

public sealed class AllocationHelperTests
{
    private static object? s_sink;

    [Fact]
    public void AnActionThatAllocatesNothingPasses()
    {
        int[] data = new int[64];
        int total = 0;
        Allocation.AssertZero(() =>
        {
            for (int i = 0; i < data.Length; i++)
            {
                total += data[i]++;
            }
        }, "summing");
        Assert.True(total >= 0);
    }

    [Fact]
    public void AnActionThatAllocatesOnEveryRunFails()
    {
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() =>
            Allocation.AssertZero(() => s_sink = new object(), "a fresh object per run"));
        Assert.Contains("a fresh object per run", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASingleOneOffAllocationIsForgivenButARepeatedOneIsNot()
    {
        int calls = 0;
        Allocation.AssertZero(() =>
        {
            if (++calls == 8)
            {
                s_sink = new byte[4096];
            }
        }, "one-off growth", warmup: 3, iterations: 10);

        int every = 0;
        Assert.Throws<InvalidOperationException>(() =>
            Allocation.AssertZero(() =>
            {
                if (++every % 5 == 0)
                {
                    s_sink = new byte[64];
                }
            }, "periodic allocation", warmup: 3, iterations: 10));
    }

    [Fact]
    public void RuntimeNoiseInSeveralWindowsIsForgivenWhileACodeAllocationIsNot()
    {
        // Runtime work (tier-up, type loads) lands in a few windows and then stops.
        int calls = 0;
        Allocation.AssertZero(() =>
        {
            if (calls++ < 40)
            {
                s_sink = new byte[1048];
            }
        }, "noise that ends", warmup: 0, iterations: 10);

        // An allocation in the measured code is in every window, however many attempts are made.
        var bytes = new System.Collections.Generic.List<long>();
        Assert.NotEqual(0, Allocation.MeasureLeast(() => s_sink = new byte[24], warmup: 3, iterations: 10, bytes));
        Assert.Equal(Allocation.Attempts, bytes.Count);
    }
}
