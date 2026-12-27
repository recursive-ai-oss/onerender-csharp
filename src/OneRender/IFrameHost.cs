using OneRender.Interaction;
using RecursiveAI.OneHtml;

namespace OneRender;

/// <summary>
/// Supplies the pages shown in <c>iframe</c>, <c>object</c> and <c>embed</c> elements when the host loads and runs their documents itself
/// (<see cref="HtmlPageOptions.FrameHost"/>). The page paints such a frame, hit tests it and sends input into it like a frame of its own,
/// but the host owns it: the engine never disposes it, reloads it or advances its clock.
/// </summary>
/// <remarks>
/// Layout of very deeply nested content may continue on a further thread while the calling thread waits, so this may be called on
/// another thread than the one that called the engine (see docs/untrusted-input.md).
/// </remarks>
public interface IFrameHost
{
    /// <summary>
    /// Gives the page shown in an element. Called while the embedding page paints, hit tests, routes input or moves focus, so it must
    /// return a page that is ready: it must not run script and must not change the embedding document or its page. When the size differs
    /// from the page's viewport, resize the page here (<see cref="InteractivePage.Resize"/>) and fire its <c>resize</c> event later, in
    /// a task of the frame's own; keep listeners that run script from running during the call. Return the same page for an element until
    /// its document is replaced. After a change the host made (the page's content, another page, a page where there was none) call
    /// <see cref="InteractivePage.InvalidateFrame(Node)"/> on the embedding page.
    /// </summary>
    /// <param name="element">The <c>iframe</c>, <c>object</c> or <c>embed</c> element, a node of the embedding page's <see cref="HtmlPage.Document"/>
    /// (<see cref="InteractivePage.MutableNodeOf"/> gives its mutable node).</param>
    /// <param name="width">The width of the element's content box in CSS px, above 0.</param>
    /// <param name="height">The height of the element's content box in CSS px, above 0.</param>
    /// <param name="page">The frame's page. It is painted into the embedding page's display list, so its fonts and image handles must be
    /// ones the embedding page's renderer resolves.</param>
    /// <returns>False to leave the element to <c>srcdoc</c> and <c>IResourceResolver.TryGetDocument</c>.</returns>
    bool TryGetFrame(Node element, double width, double height, out InteractivePage page);
}
