namespace OneRender.Animation;

// An animation's target is named by a key that survives rebuilds: the source node index of an element, or -1 for none, or -2 - i for a
// node of a builder tree. A generated box (::before, ::after) is named by its originating element's index and the side, below
// PseudoBase, where no builder index can reach (a tree holds at most Limits.MaxNodes nodes).
internal static class AnimationKeys
{
    public const int PseudoBase = -(1 << 30);

    public static bool IsPseudo(int key) => key <= PseudoBase;

    public static int PseudoKey(int sourceIndex, bool after) => (uint)sourceIndex >= (1u << 28) ? -1 : PseudoBase - ((sourceIndex << 1) | (after ? 1 : 0));

    public static int ElementOf(int pseudoKey) => (PseudoBase - pseudoKey) >> 1;

    public static bool IsAfter(int pseudoKey) => ((PseudoBase - pseudoKey) & 1) != 0;

    /// <summary>The key after the document's nodes were renumbered; -1 when the element is gone.</summary>
    public static int Remap(int key, ReadOnlySpan<int> oldToNew)
    {
        if (key >= 0)
        {
            return key < oldToNew.Length ? oldToNew[key] : -1;
        }

        if (IsPseudo(key))
        {
            int s = ElementOf(key);
            int n = s < oldToNew.Length ? oldToNew[s] : -1;
            return n < 0 ? -1 : PseudoKey(n, IsAfter(key));
        }

        return key;
    }
}
