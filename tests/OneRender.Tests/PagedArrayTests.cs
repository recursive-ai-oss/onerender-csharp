using System.Collections;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using OneRender.Layout;
using OneRender.Tests.Text;
using OneRender.Painting;
using OneRender.Image;
using OneRender.Tests.Support;
using OneRender.Style;
using OneRender.Text;
using Xunit;

namespace OneRender.Tests;

public class PagedArrayTests
{
    [Fact]
    public void GrowingKeepsWhatItHolds()
    {
        var a = new PagedArray<int, Blocks128>(0);
        for (int i = 0; i < 1000; i++)
        {
            a.Grow(i + 1);
            a[i] = i;
        }

        Assert.Equal(1000, a.Length);
        for (int i = 0; i < 1000; i++)
        {
            Assert.Equal(i, a[i]);
        }

        a.Clear();
        Assert.Equal(0, a[999]);
        a.Release();
        Assert.Equal(0, a.Length);
        a.Grow(3);
        Assert.Equal(0, a[2]);
        Assert.Throws<IndexOutOfRangeException>(() => a[8]);
    }

    [Fact]
    public void CopyingWithinAndBetweenMatchesAnArray()
    {
        var random = new Random(7);
        var paged = new PagedArray<int, Blocks128>(400);
        var other = new PagedArray<int, Blocks256>(400);
        var plain = new int[200];
        var second = new int[200];
        for (int i = 0; i < 200; i++)
        {
            paged[i] = plain[i] = i;
        }

        for (int step = 0; step < 2000; step++)
        {
            int from = random.Next(200), to = random.Next(200);
            int count = random.Next(200 - Math.Max(from, to) + 1);
            switch (step % 3)
            {
                case 0:
                    paged.CopyTo(from, in paged, to, count);
                    Array.Copy(plain, from, plain, to, count);
                    break;
                case 1:
                    paged.CopyTo(from, in other, to, count);
                    Array.Copy(plain, from, second, to, count);
                    break;
                default:
                    other.CopyTo(from, in paged, to, count);
                    Array.Copy(second, from, plain, to, count);
                    break;
            }

            for (int i = 0; i < 200; i++)
            {
                Assert.Equal(plain[i], paged[i]);
                Assert.Equal(second[i], other[i]);
            }
        }
    }

    // A block of 85,000 bytes or more goes to the large object heap, which is what the blocks are there to avoid.
    [Fact]
    public void NoBlockOfAnyUseIsLarge()
    {
        using var live = InteractivePage.Create(MutableDocument.Parse("<p>one two three</p>"), new HtmlPageOptions(FontProviders.CreateDefault()));
        int checkedArrays = 0;
        foreach (object owner in new object[]
        {
            new DisplayList(), new TextShaper(TestFonts.Defaults()), new BlockLayoutEngine(), new InlineWorker(), live.TrackLayoutChanges(),
        })
        {
            foreach (FieldInfo field in owner.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (!field.FieldType.IsGenericType || field.FieldType.GetGenericTypeDefinition() != typeof(PagedArray<,>))
                {
                    continue;
                }

                object array = field.GetValue(owner)!;
                field.FieldType.GetMethod("Grow")!.Invoke(array, [20_000]);
                var blocks = (Array)field.FieldType.GetField("_blocks", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(array)!;
                Type element = field.FieldType.GetGenericArguments()[0];
                int size = (int)typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!.MakeGenericMethod(element).Invoke(null, null)!;
                long largest = blocks.Cast<Array?>().Max(b => (long)(b?.Length ?? 0));
                Assert.True((largest * size) + 32 < 85_000, string.Create(CultureInfo.InvariantCulture, $"{owner.GetType().Name}.{field.Name}: {largest} x {size} bytes"));
                checkedArrays++;
            }
        }

        Assert.Equal(7, checkedArrays);
    }

    [Fact]
    public void AGrownShapeCacheStillKnowsItsRuns()
    {
        var shaper = new TextShaper(TestFonts.Defaults());
        FontRequest request = TestFonts.Request("serif");
        var runs = new ShapedText[1000];
        for (int i = 0; i < runs.Length; i++)
        {
            runs[i] = shaper.Shape(i.ToString(CultureInfo.InvariantCulture), request);
        }

        Assert.Equal(1000, shaper.CachedRuns);
        for (int i = 0; i < runs.Length; i++)
        {
            Assert.Same(runs[i], shaper.Shape(i.ToString(CultureInfo.InvariantCulture), request));
        }

        Assert.Equal(4096, shaper.CacheCapacity);
    }
}
