using RecursiveAI.OneHtml;

namespace OneRender.Painting;

/// <summary>An image the host can supply: its handle in the display list and its natural size.</summary>
/// <param name="Handle">The name the display list uses for the image; the host maps it to pixels when it draws.</param>
/// <param name="Width">Natural width in CSS px; 0 or less when the image has no intrinsic width.</param>
/// <param name="Height">Natural height in CSS px; 0 or less when the image has no intrinsic height.</param>
public readonly record struct ImageInfo(ImageHandle Handle, double Width, double Height);

/// <summary>
/// Tells the painter about the images a document refers to (<c>url()</c> in styles, <c>src</c> of <c>img</c>). The engine never
/// loads, decodes or fetches anything: the host answers from what it has. Lookups happen on every paint, so an implementation should
/// answer from a table without allocating.
/// </summary>
/// <remarks>
/// Layout of very deeply nested content may continue on a further thread while the calling thread waits, so this may be called on
/// another thread than the one that called the engine (see docs/untrusted-input.md).
/// </remarks>
public interface IImageSource
{
    /// <summary>Looks up an image.</summary>
    /// <param name="address">The address exactly as written in the document (<c>url(...)</c> contents or the <c>src</c> attribute); relative references are the host's to resolve.</param>
    /// <param name="image">The handle and natural size.</param>
    /// <returns>False when the host has no such image; the painter then draws nothing for it and records a diagnostic.</returns>
    bool TryGetImage(string address, out ImageInfo image);

    /// <summary>Looks up an image, optionally with the pixel layout stored in the file (CSS Images 3 §5.2, <c>image-orientation: none</c>).</summary>
    /// <param name="address">The address as in <see cref="TryGetImage(string, out ImageInfo)"/>.</param>
    /// <param name="storedOrientation">True to ignore the EXIF orientation of the file; false to rotate and flip the pixels upright (<c>from-image</c>).</param>
    /// <param name="image">The handle and natural size.</param>
    /// <returns>False when the host has no such image. The default implementation ignores <paramref name="storedOrientation"/>.</returns>
    bool TryGetImage(string address, bool storedOrientation, out ImageInfo image) => TryGetImage(address, out image);

    /// <summary>
    /// Asks whether an image has an intrinsic aspect ratio but no intrinsic size (CSS Images 3 §5.1: an SVG image with a <c>viewBox</c> and no
    /// <c>width</c> or <c>height</c>). The size <see cref="TryGetImage(string, out ImageInfo)"/> reports for such an image is then only a stand-in for the ratio.
    /// </summary>
    /// <param name="address">The address as in <see cref="TryGetImage(string, out ImageInfo)"/>.</param>
    /// <param name="ratio">Width divided by height; 0 when the image has a size of its own.</param>
    /// <returns>True for an image that has only a ratio. The default implementation returns false: every image then has the size it reports.</returns>
    bool TryGetImageRatio(string address, out double ratio)
    {
        ratio = 0;
        return false;
    }

    /// <summary>
    /// Names the image an <c>img</c> element shows now, when the host has chosen one (HTML §4.8.4.3, "update the image data": the current
    /// request after <c>srcset</c>, <c>sizes</c> and <c>&lt;picture&gt;</c> selection). Asked when the page is built for each <c>img</c>.
    /// </summary>
    /// <param name="element">The <c>img</c> element of the document.</param>
    /// <param name="address">The address to look up through <see cref="TryGetImage(string, out ImageInfo)"/> instead of the <c>src</c> attribute. The <see cref="ImageInfo.Width"/> and <see cref="ImageInfo.Height"/> that lookup returns are the natural size, so a host that chose a <c>2x</c> candidate returns the density-corrected size (HTML §4.8.4.3, "density-corrected natural width").</param>
    /// <returns>False (the default) to read the <c>src</c> attribute. True with an empty <paramref name="address"/> says the element shows no image yet, such as a lazy image not fetched or one still loading: it has no natural size (0 by 0, or what its style and size attributes say) and paints nothing. A size of 0 by 0 from <see cref="TryGetImage(string, out ImageInfo)"/> or the resource resolver instead means a loaded image with no size of its own, which is 300 by 150. Answer this way while an image is on its way (HTML rendering §15.4.2): when it arrives, an element whose size is given is only painted again, whereas one first shown as missing, with its alt text, has to be laid out.</returns>
    bool TryGetElementSource(Node element, out string address)
    {
        address = string.Empty;
        return false;
    }

    /// <summary>
    /// Asks whether an <c>iframe</c>, <c>object</c> or <c>embed</c> element may use the resource it names, so that a host can apply its own
    /// rules (a content security policy, a sandbox). Asked when the element's box is made with a non-empty <c>src</c> (<c>data</c> for an
    /// <c>object</c>), and again when the address changes or the box is made again, not at every paint; an <c>iframe</c>'s <c>srcdoc</c>
    /// has no address and is not asked about. The same member of <see cref="Tree.IResourceResolver"/> is asked too, and either can refuse.
    /// When refused, the engine makes no image or document lookup with that address for the element and shows nothing of it; an
    /// <c>object</c> shows its fallback content. A host's frame host (<see cref="HtmlPageOptions.FrameHost"/>) is still asked for the
    /// element. With a frame host set, the address of an <c>iframe</c> is never looked up as a picture, whatever the answer.
    /// </summary>
    /// <remarks>
    /// Called while the page is built or restyled: it must answer at once and must not run script or change the document. A class that
    /// wraps another image source must forward this member; the default would answer true in its place.
    /// </remarks>
    /// <param name="element">The element, of the page's document or of a document nested in it.</param>
    /// <param name="address">The attribute's value; made absolute in a nested document or one with a <c>base</c> element.</param>
    /// <returns>True (the default) to let the element use the address.</returns>
    bool AllowsEmbeddedResource(Node element, string address) => true;

    /// <summary>
    /// Supplies the bitmap of a <c>canvas</c> element (HTML §4.12.5) or the current frame of a <c>video</c> element (HTML §4.8.9). Asked when the
    /// page is built; for a canvas only while scripting is enabled. A video's frame is drawn instead of its poster, with the element's
    /// <c>object-fit</c> (<c>contain</c> by default) and <c>object-position</c>, and the <see cref="ImageInfo.Width"/> and
    /// <see cref="ImageInfo.Height"/> given here are the element's natural size; a frame of its media player (<c>HtmlMediaElement</c>) comes first.
    /// After a video's first frame or a change of its size call <c>ImageAvailable</c> on the page. A canvas's bitmap is drawn in
    /// the content box with <c>object-fit</c> and <c>object-position</c> like an <c>img</c> (CSS Images 3 §5.5, §5.6); its size is the
    /// element's natural size, from the <c>width</c> and <c>height</c> attributes (300 by 150 by default), whatever <see cref="ImageInfo"/> says.
    /// </summary>
    /// <param name="element">The <c>canvas</c> or <c>video</c> element of the document.</param>
    /// <param name="image">The handle the display list draws. The host changes the pixels behind it and calls <c>InvalidateImage</c> on the page; no layout or paint runs.</param>
    /// <returns>False (the default) when the host has no bitmap: a canvas is an empty box of its natural size, a video shows its poster.</returns>
    bool TryGetCanvas(Node element, out ImageInfo image)
    {
        image = default;
        return false;
    }

    /// <summary>
    /// Draws a <c>paint()</c> image (CSS Painting API 1). The host runs the paint worklet's <c>paint()</c> for the size, draws into a bitmap of its
    /// own and returns it as any other image. Called while the page is painted: the host must not flush, lay out or edit the page from here.
    /// </summary>
    /// <param name="request">The function, the size to draw and the styles of the box being painted.</param>
    /// <param name="image">The bitmap: its handle, and its size in its own pixels, which may be any resolution; it is scaled to the area.</param>
    /// <returns>False when there is nothing to draw, as for a name no worklet registered or arguments it does not take; the default returns false.</returns>
    bool TryGetPaintImage(in PaintImageRequest request, out ImageInfo image)
    {
        image = default;
        return false;
    }

    /// <summary>
    /// Moves animated images (GIF, animated WebP) to the time of the frame the host is about to draw. Each frame an animated image shows
    /// has a handle of its own, so a changed frame is an ordinary change of the display list: the page paints again and the new handle is
    /// drawn, nothing is laid out. Called by the page's <c>Advance</c>.
    /// </summary>
    /// <param name="nowMs">The page's animation clock in milliseconds.</param>
    /// <param name="paused">True while the host shows nothing (a hidden or minimized window): the clock moves on but no animation does.</param>
    /// <param name="nextMs">The clock time of the next frame change of an image that is on screen; infinity when nothing animates any more.</param>
    /// <returns>True when an image now shows another frame. The default implementation has no animated images.</returns>
    bool AdvanceAnimatedImages(double nowMs, bool paused, out double nextMs)
    {
        nextMs = double.PositiveInfinity;
        return false;
    }

    /// <summary>
    /// Tells the source which image handles the last paint drew and which of them lie inside the viewport, so animations that nobody can
    /// see wait where they are and an idle page draws nothing.
    /// </summary>
    /// <param name="drawn">The handles of every image item in the display list.</param>
    /// <param name="inView">The handles of the image items that intersect the viewport.</param>
    void NoteImageVisibility(ReadOnlySpan<int> drawn, ReadOnlySpan<int> inView)
    {
    }

    /// <summary>
    /// The key to ask for a file by when its <c>url()</c> carries request modifiers. The engine calls this only then, and passes what comes back
    /// to the other members unchanged: it is the host's own key for the address as modified. The default is the address itself, which loads
    /// the file as if there were no modifiers.
    /// </summary>
    /// <param name="address">The address the other members would be asked for without modifiers, its fragment included.</param>
    /// <param name="modifiers">What the modifiers ask of the request.</param>
    /// <returns>The host's key. Keep a fragment the address has at its end.</returns>
    string AddressWithModifiers(string address, in UrlRequestModifiers modifiers) => address;
}
