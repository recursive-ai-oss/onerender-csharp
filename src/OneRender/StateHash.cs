namespace OneRender;

// The mixing for hashes that decide that nothing changed, so that work may be skipped.
internal static class StateHash
{
    internal const ulong Seed = 0xCBF29CE484222325UL;

    // One word folded in by the splitmix64 finalizer. Every input bit reaches every output bit: with a plain multiply a difference in
    // the top bit of a word (the sign of a double) stays there, and the same difference in the next word takes it away again.
    internal static ulong Mix(ulong h, ulong v)
    {
        ulong x = h ^ v;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    // A text, four code units to a word, with its length.
    internal static ulong Mix(ulong h, ReadOnlySpan<char> text)
    {
        h = Mix(h, (ulong)text.Length);
        int i = 0;
        for (; i + 4 <= text.Length; i += 4)
        {
            h = Mix(h, text[i] | ((ulong)text[i + 1] << 16) | ((ulong)text[i + 2] << 32) | ((ulong)text[i + 3] << 48));
        }

        for (; i < text.Length; i++)
        {
            h = Mix(h, text[i]);
        }

        return h;
    }
}
