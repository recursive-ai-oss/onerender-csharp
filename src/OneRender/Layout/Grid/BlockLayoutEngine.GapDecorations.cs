using OneRender.Style;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // CSS Gaps 1 §3: gap decorations are resolved while a container is laid out (the geometry depends on where items span) and recorded
    // on its fragment; the painter draws them.
    private const long GapWorkBudget = 40_000_000;

    private readonly GapJoiner _gaps = new();

    private static byte[] EnsureBytes(ref byte[] a, long n)
    {
        if (a.Length < n)
        {
            a = new byte[Math.Max(n, (long)a.Length * 2)];
        }

        Array.Clear(a, 0, (int)n);
        return a;
    }
}
