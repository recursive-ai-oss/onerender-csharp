using RecursiveAI.OneHtml;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender;

// The host's lookups seen from a document with an address of its own (a base element, or a nested document): relative addresses are made
// absolute against it before the host sees them, which would otherwise resolve them against the page address. Every member of both
// interfaces is passed on, so none falls back to its default and changes what the document shows.
internal sealed class DocumentHostLookups(string? baseUrl, IImageSource? images, IResourceResolver? resolver, bool nested) : IImageSource, IResourceResolver
{
    // Addresses the host chose for img elements. They are the host's own names, not references written in the document, so they go back as
    // they are.
    private HashSet<string>? _chosen;

    // A key the host makes is its own name, so it goes back as it is.
    public string AddressWithModifiers(string address, in UrlRequestModifiers modifiers)
    {
        string asked = Resolve(address);
        string key = images?.AddressWithModifiers(asked, modifiers) ?? asked;
        if (string.Equals(key, asked, StringComparison.Ordinal) && resolver is not null)
        {
            key = resolver.AddressWithModifiers(asked, modifiers);
        }

        (_chosen ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
        return key;
    }

    public bool TryGetImage(string address, out ImageInfo image)
    {
        image = default;
        return images is not null && images.TryGetImage(Resolve(address), out image);
    }

    public bool TryGetImage(string address, bool storedOrientation, out ImageInfo image)
    {
        image = default;
        return images is not null && images.TryGetImage(Resolve(address), storedOrientation, out image);
    }

    public bool TryGetImageRatio(string address, out double ratio)
    {
        ratio = 0;
        return images is not null && images.TryGetImageRatio(Resolve(address), out ratio);
    }

    // A nested document has no elements or screen of the host's own: its element lookups and the animation clock stay with the page.
    public bool TryGetElementSource(Node element, out string address)
    {
        address = string.Empty;
        if (nested || images is null || !images.TryGetElementSource(element, out address))
        {
            return false;
        }

        (_chosen ??= new HashSet<string>(StringComparer.Ordinal)).Add(address);
        return true;
    }

    public bool AllowsEmbeddedResource(Node element, string address)
    {
        string absolute = Resolve(address);
        return (images is null || images.AllowsEmbeddedResource(element, absolute))
            && (resolver is null || ReferenceEquals(resolver, images) || resolver.AllowsEmbeddedResource(element, absolute));
    }

    public bool TryGetCanvas(Node element, out ImageInfo image)
    {
        image = default;
        return !nested && images is not null && images.TryGetCanvas(element, out image);
    }

    public bool TryGetPaintImage(in PaintImageRequest request, out ImageInfo image)
    {
        image = default;
        return !nested && images is not null && images.TryGetPaintImage(in request, out image);
    }

    public bool AdvanceAnimatedImages(double nowMs, bool paused, out double nextMs)
    {
        nextMs = double.PositiveInfinity;
        return !nested && images is not null && images.AdvanceAnimatedImages(nowMs, paused, out nextMs);
    }

    public void NoteImageVisibility(ReadOnlySpan<int> drawn, ReadOnlySpan<int> inView)
    {
        if (!nested)
        {
            images?.NoteImageVisibility(drawn, inView);
        }
    }

    public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
    {
        width = height = 0;
        return resolver is not null && resolver.TryGetNaturalSize(kind, Resolve(source), out width, out height);
    }

    public bool TryGetNaturalRatio(ReplacedKind kind, ReadOnlySpan<char> source, out double ratio)
    {
        ratio = 0;
        return resolver is not null && resolver.TryGetNaturalRatio(kind, Resolve(source), out ratio);
    }

    public bool TryGetImageAlpha(ReadOnlySpan<char> address, out int width, out int height, out ReadOnlyMemory<byte> alpha)
    {
        width = height = 0;
        alpha = default;
        return resolver is not null && resolver.TryGetImageAlpha(Resolve(address), out width, out height, out alpha);
    }

    public bool TryGetSvg(string address, out string? svg)
    {
        svg = null;
        return resolver is not null && resolver.TryGetSvg(Resolve(address), out svg);
    }

    public bool TryGetDocument(string address, out string? html)
    {
        html = null;
        return resolver is not null && resolver.TryGetDocument(Resolve(address), out html);
    }

    private string Resolve(string address) => _chosen?.Contains(address) == true ? address : ResourceAddress.Resolve(baseUrl, address);

    // A data: address is its own absolute form: it goes to the host as it came, without a copy of the whole picture.
    private ReadOnlySpan<char> Resolve(ReadOnlySpan<char> address) =>
        address.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? address : Resolve(address.ToString());
}
