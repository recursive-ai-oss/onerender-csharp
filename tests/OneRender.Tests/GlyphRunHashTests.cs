using OneRender.Painting;

namespace OneRender.Tests;

public class GlyphRunHashTests
{
    private static readonly PaintColor Ink = PaintColor.FromBytes(10, 20, 30);

    private static ulong Hash(int[] ids, float[] xs, float[] ys, int[] clusters, string text, float ox = 5f)
    {
        DisplayList l = new();
        l.DrawGlyphRun(ItemId.Of(1), Scenes.Sans, 12, ox, 20, Ink, ids, xs, ys, clusters, text);
        return l[0].ContentHash;
    }

    [Fact]
    public void ARunHashesTheSameWhenDrawnAgainAndDiffersWhenAnyFieldDoes()
    {
        int[] ids = [10, 11, 12, 13, 14];
        float[] xs = [0, 7, 14, 21, 28], ys = [0, 0, 0, 0, 0];
        int[] cl = [0, 1, 2, 3, 4];
        ulong h = Hash(ids, xs, ys, cl, "abcde");
        Assert.Equal(h, Hash(ids, xs, ys, cl, "abcde"));
        Assert.Equal(h, Hash(ids, xs, [], cl, "abcde"));
        Assert.NotEqual(h, Hash([10, 11, 12, 13, 15], xs, ys, cl, "abcde"));
        Assert.NotEqual(h, Hash(ids, [0, 7, 14, 21, 28.5f], ys, cl, "abcde"));
        Assert.NotEqual(h, Hash(ids, xs, [0, 0, 0, 0, 0.5f], cl, "abcde"));
        Assert.NotEqual(h, Hash(ids, xs, ys, [0, 1, 2, 4, 3], "abcde"));
        Assert.NotEqual(h, Hash(ids, xs, ys, cl, "abcdf"));
        Assert.NotEqual(h, Hash(ids, xs, ys, cl, "abcdefghi"));
        Assert.NotEqual(h, Hash(ids, xs, ys, cl, "abcde", 6f));
        // Swapping two glyphs' ids is a different run.
        Assert.NotEqual(h, Hash([11, 10, 12, 13, 14], xs, ys, cl, "abcde"));
    }

    [Fact]
    public void ARunWithNonFiniteOrOutOfRangeValuesIsRefused()
    {
        DisplayList l = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => l.DrawGlyphRun(ItemId.Of(1), Scenes.Sans, 12, 0, 0, Ink, [1], [float.NaN], [0f], [0], "a"));
        Assert.Throws<ArgumentOutOfRangeException>(() => l.DrawGlyphRun(ItemId.Of(2), Scenes.Sans, 12, 0, 0, Ink, [1], [0f], [2e9f], [0], "a"));
        Assert.Throws<ArgumentOutOfRangeException>(() => l.DrawGlyphRun(ItemId.Of(3), Scenes.Sans, 12, 0, 0, Ink, [1], [0f], [0f], [2], "a"));
        Assert.Throws<ArgumentOutOfRangeException>(() => l.DrawGlyphRun(ItemId.Of(4), Scenes.Sans, 12, 0, 0, Ink, [-1], [0f], [0f], [0], "a"));
    }
}
