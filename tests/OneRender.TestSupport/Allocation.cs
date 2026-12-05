using System;
using System.Threading;

namespace OneRender.TestSupport;

/// <summary>Measures managed allocation on the calling thread, for tests that hold a code path to zero bytes.</summary>
/// <remarks>
/// The counter is per thread, so other tests running in parallel cannot add to it, but the runtime itself can: a method that crosses the
/// tiered-compilation threshold, a call-counting stub or a type load on the measuring thread allocates a few hundred bytes once, whatever
/// the code under test does. Under load (a whole suite, several suites on one machine) such work lands in a window more often. So a
/// measurement is a series of attempts: each attempt warms the code again and measures a fresh window, and the result is the least of
/// them. One-off runtime work shows up in some attempts only; code that allocates on a run allocates in every window, so it never reaches 0.
/// </remarks>
public static class Allocation
{
    /// <summary>Most attempts <see cref="MeasureLeast"/> and <see cref="AssertZero"/> make.</summary>
    public const int Attempts = 10;

    // Between attempts the thread sleeps this long, so the tiering background worker (which batches methods that reached their call
    // count, with a delay of 100 ms by default) has installed what it was going to before the next window is measured.
    private const int SettleMilliseconds = 120;

    /// <summary>
    /// Runs <paramref name="action"/> <paramref name="warmup"/> times so one-time costs (JIT, caches, pool growth) are paid,
    /// then returns the bytes allocated by the calling thread across <paramref name="iterations"/> further runs.
    /// </summary>
    /// <param name="action">The work to measure. Create the delegate before calling so its own allocation is not counted.</param>
    /// <param name="warmup">Unmeasured runs first; at least 0.</param>
    /// <param name="iterations">Measured runs; at least 1.</param>
    /// <returns>Total bytes allocated by this thread during the measured runs.</returns>
    public static long Measure(Action action, int warmup = 3, int iterations = 1)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentOutOfRangeException.ThrowIfNegative(warmup);
        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 1);
        for (int i = 0; i < warmup; i++)
        {
            action();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            action();
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    /// <summary>
    /// The least bytes allocated by the calling thread over <paramref name="iterations"/> runs, across up to <see cref="Attempts"/> attempts
    /// that each measure a fresh window (the first after <paramref name="warmup"/> runs, later ones after a short wait and a few runs).
    /// Stops at the first attempt that allocates nothing.
    /// </summary>
    /// <param name="action">The work to measure.</param>
    /// <param name="warmup">Unmeasured runs before the first attempt.</param>
    /// <param name="iterations">Measured runs per attempt.</param>
    /// <param name="attemptBytes">Receives the bytes of each attempt made, for the failure message; may be null.</param>
    /// <returns>The smallest total over the attempts made.</returns>
    public static long MeasureLeast(Action action, int warmup = 3, int iterations = 10, System.Collections.Generic.List<long>? attemptBytes = null)
    {
        long least = long.MaxValue;
        for (int attempt = 0; attempt < Attempts && least != 0; attempt++)
        {
            if (attempt > 0)
            {
                Thread.Sleep(SettleMilliseconds);
            }

            long bytes = Measure(action, attempt == 0 ? warmup : Math.Min(warmup, 8), iterations);
            attemptBytes?.Add(bytes);
            least = Math.Min(least, bytes);
        }

        return least;
    }

    /// <summary>Throws <see cref="InvalidOperationException"/> naming the byte counts unless <paramref name="action"/> allocates nothing once warmed.</summary>
    /// <param name="action">The work to measure.</param>
    /// <param name="what">A label for the failure message.</param>
    /// <param name="warmup">Unmeasured runs first.</param>
    /// <param name="iterations">Measured runs per attempt.</param>
    public static void AssertZero(Action action, string what, int warmup = 3, int iterations = 10)
    {
        var attempts = new System.Collections.Generic.List<long>(Attempts);
        long bytes = MeasureLeast(action, warmup, iterations, attempts);
        if (bytes != 0)
        {
            throw new InvalidOperationException($"{what} allocated bytes over {iterations} runs in every one of {attempts.Count} attempts ({string.Join(", ", attempts)}); expected 0 in at least one.");
        }
    }
}
