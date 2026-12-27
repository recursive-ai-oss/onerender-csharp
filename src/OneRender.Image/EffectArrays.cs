namespace OneRender.Image;

// Working arrays of the effects (filters, masks, shadows, projections), kept between drawings. New ones for every drawn region land on the
// large object heap, and the full collections that empty it stop a viewer. They are kept by exact length, because the code over them reads
// Length and a scrolled strip asks for the same sizes again. What is kept is bounded, the longest unused going first, so that the buffers of
// one large page do not stay for ever. Shared by all drawing threads; ImageMemory empties it and lowers the bound.
internal static class EffectArrays<T>
    where T : unmanaged
{
    // Bytes of an element: a byte, or a float or a pixel of four bytes.
    private static readonly int s_size = typeof(T) == typeof(byte) ? 1 : 4;
    private const int MaxArrays = 48;

    private static readonly Lock s_gate = new();
    private static readonly List<T[]> s_free = new(MaxArrays + 1);
    private static long s_bytes;

    // A zeroed array of exactly this length.
    public static T[] Take(int length)
    {
        T[]? found = null;
        lock (s_gate)
        {
            for (int i = s_free.Count - 1; i >= 0; i--)
            {
                if (s_free[i].Length == length)
                {
                    found = s_free[i];
                    s_free.RemoveAt(i);
                    s_bytes -= Bytes(found);
                    break;
                }
            }
        }

        if (found is null)
        {
            return new T[length];
        }

        Array.Clear(found);
        return found;
    }

    // The caller holds no other reference to the array afterwards.
    public static void Give(T[] array)
    {
        long bytes = Bytes(array);
        lock (s_gate)
        {
            // Read under the lock: whoever lowers the limit empties the list afterwards.
            long limit = ImageMemory.EffectArrayLimit;
            if (bytes > limit / 2)
            {
                return;
            }

            s_free.Add(array);
            s_bytes += bytes;
            while (s_bytes > limit || s_free.Count > MaxArrays)
            {
                s_bytes -= Bytes(s_free[0]);
                s_free.RemoveAt(0);
            }
        }
    }

    // The bytes now kept.
    internal static long HeldBytes
    {
        get
        {
            lock (s_gate)
            {
                return s_bytes;
            }
        }
    }

    // Drops every kept array. An array that is taken stays with its taker.
    public static void Clear()
    {
        lock (s_gate)
        {
            s_free.Clear();
            s_bytes = 0;
        }
    }

    private static long Bytes(T[] array) => (long)array.Length * s_size;
}
