using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>Damage between two lists under replaced transforms is the damage of copies patched with the same matrices.</summary>
public class DisplayListOverrideDamageTests
{
    private static readonly ImageHandle Picture = new(7);

    // Nested transforms, clips, groups, filters, a projection, a backdrop and images; `seed` decides the content, `edit` changes a few items.
    private static DisplayList Build(int seed, int edit, List<ItemId> transforms)
    {
        var random = new Random(seed);
        var changes = new Random(edit);
        var list = new DisplayList();
        ulong next = 1;
        transforms.Clear();
        void Scope(int depth)
        {
            int n = random.Next(2, 6);
            for (int i = 0; i < n; i++)
            {
                var id = new ItemId(next++);
                var rect = new RectF(random.Next(0, 300), random.Next(0, 300), random.Next(5, 80), random.Next(5, 80));
                int what = depth < 4 ? random.Next(0, 10) : random.Next(7, 10);
                switch (what)
                {
                    case 0 or 1 or 2:
                        transforms.Add(id);
                        list.PushTransform(id, Matrix3x2.CreateTranslation(random.Next(-20, 20), random.Next(-20, 20)));
                        Scope(depth + 1);
                        list.PopTransform();
                        break;
                    case 3:
                        list.PushClipRect(id, new RectF(0, 0, 250, 200));
                        Scope(depth + 1);
                        list.PopClip();
                        break;
                    case 4:
                        list.PushGroup(id, 0.5f);
                        Scope(depth + 1);
                        list.PopGroup();
                        break;
                    case 5:
                        list.PushFilter(id, [new FilterOp(FilterOpKind.Blur, 3)]);
                        Scope(depth + 1);
                        list.PopFilter();
                        break;
                    case 6:
                        list.PushTransform3D(id, Matrix4x4.CreateRotationY(0.3f));
                        Scope(depth + 1);
                        list.PopTransform();
                        break;
                    case 7:
                        list.DrawImage(id, Picture, new RectF(0, 0, 8, 8), rect);
                        break;
                    default:
                        bool other = changes.Next(12) == 0;
                        if (changes.Next(20) != 0)
                        {
                            list.FillRect(id, rect, new PaintColor(other ? 1 : 0, 0.5f, 0, 1));
                        }

                        break;
                }
            }
        }

        Scope(0);
        return list;
    }

    private static TransformOverride[] Some(Random random, List<ItemId> ids)
    {
        var chosen = new List<TransformOverride>();
        foreach (ItemId id in ids)
        {
            if (random.Next(3) == 0)
            {
                chosen.Add(new TransformOverride(id, Matrix3x2.CreateTranslation(random.Next(-200, 200), random.Next(-200, 200))));
            }
        }

        return [.. chosen];
    }

    private static RectF[] Rects(DamageRegion damage) => [.. Enumerable.Range(0, damage.Count).Select(i => damage[i])];

    [Fact]
    public void TheDamageIsThatOfPatchedCopiesAndTheListsStayAsTheyWere()
    {
        var ids = new List<ItemId>();
        var otherIds = new List<ItemId>();
        int compared = 0;
        for (int seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed * 31);
            DisplayList a = Build(seed, 1, ids), b = Build(seed, seed + 2, otherIds);
            DisplayList patchedA = Build(seed, 1, ids), patchedB = Build(seed, seed + 2, otherIds);
            TransformOverride[] forA = Some(random, ids), forB = seed % 3 == 0 ? [] : Some(random, otherIds);
            foreach (TransformOverride t in forA)
            {
                patchedA.PatchTransform(t.Id, t.Matrix);
            }

            foreach (TransformOverride t in forB)
            {
                patchedB.PatchTransform(t.Id, t.Matrix);
            }

            var expected = new DamageRegion();
            var actual = new DamageRegion();
            DisplayList.ComputeDamage(patchedA, patchedB, expected);
            DisplayList.ComputeDamage(a, forA, b, forB, actual);
            Assert.Equal(Rects(expected), Rects(actual));
            compared += actual.Count;

            expected.Clear();
            actual.Clear();
            Assert.Equal(patchedA.InvalidateImage(Picture, expected), a.InvalidateImage(Picture, forA, actual));
            Assert.Equal(Rects(expected), Rects(actual));

            // Nothing was written: without overrides the lists still differ only by the edit.
            var plain = new DamageRegion();
            var fresh = new DamageRegion();
            DisplayList.ComputeDamage(a, b, plain);
            DisplayList.ComputeDamage(Build(seed, 1, ids), Build(seed, seed + 2, otherIds), fresh);
            Assert.Equal(Rects(fresh), Rects(plain));
        }

        Assert.True(compared > 300);
    }

    [Fact]
    public async Task ThreadsCompareTheSameListsAndAWarmComparisonAllocatesNothing()
    {
        var ids = new List<ItemId>();
        DisplayList a = Build(5, 1, ids), b = Build(5, 9, []);
        TransformOverride[] moved = Some(new Random(4), ids);
        var expected = new DamageRegion();
        DisplayList.ComputeDamage(a, moved, b, moved, expected);
        RectF[] rects = Rects(expected);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            var damage = new DamageRegion();
            for (int i = 0; i < 200; i++)
            {
                damage.Clear();
                DisplayList.ComputeDamage(a, moved, b, moved, damage);
                Assert.Equal(rects, Rects(damage));
            }
        }, TestContext.Current.CancellationToken)));

        var warm = new DamageRegion();
        long least = long.MaxValue;
        for (int i = 0; i < 20; i++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            DisplayList.ComputeDamage(a, moved, b, moved, warm);
            b.InvalidateImage(Picture, moved, warm);
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - start);
        }

        Assert.Equal(0, least);
    }

    [Fact]
    public void AnOverrideThatNamesNoTransformIsRefused()
    {
        var list = Build(1, 1, []);
        TransformOverride[] wrong = [new(new ItemId(999999), Matrix3x2.Identity)];
        Assert.Throws<ArgumentException>(() => DisplayList.ComputeDamage(list, wrong, list, [], new DamageRegion()));
        Assert.Throws<ArgumentException>(() => list.InvalidateImage(Picture, wrong, null));
    }
}
