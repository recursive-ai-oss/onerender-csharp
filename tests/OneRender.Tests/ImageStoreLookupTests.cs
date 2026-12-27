using OneRender.Image;
using OneRender.Style;
using Xunit;

namespace OneRender.Tests;

public class ImageStoreLookupTests
{
    [Fact]
    public void AKnownDataAddressIsLookedUpWithoutAllocating()
    {
        // A vector image with a ratio and no size, so that the ratio lookups answer too.
        string address = "data:image/svg+xml,<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 2 1'><!--" + new string('x', 10_000) + "--></svg>";
        var store = new ImageStore(static _ => null);

        void Ask()
        {
            Assert.True(store.TryGetNaturalSize(ReplacedKind.Image, address, out _, out _));
            Assert.True(store.TryGetNaturalRatio(ReplacedKind.Image, address, out _));
            Assert.True(store.TryGetImage(address, out _));
            Assert.True(store.TryGetImage(address, true, out _));
            store.TryGetImageAlpha(address, out _, out _, out _);
        }

        Ask();
        Ask();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Ask();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        store.Forget(address);
        Ask();
    }
}
