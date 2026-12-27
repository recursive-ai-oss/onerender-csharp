namespace OneRender.Tree;

internal static class ColumnCapacity
{
    // Below this many nodes, boxes or boxes to lay out, the columns grow by doubling: there is little to save, and a count that
    // overstates what is shown (a page mostly hidden) costs nothing.
    internal const int Large = 4096;
}
