using OneRender.Painting;

namespace OneRender.Interaction;

// Animated images (GIF, animated WebP). The image source owns the frames and their timing and shows each frame under a handle of its own; the
// page gives it the animation clock on every Advance and repaints when a frame changed (no layout: the image keeps its size). After each
// paint, and after a scroll patch, the painter tells the source which images are on screen so the ones nobody can see wait. Browsers do the
// same for images and do not tie it to prefers-reduced-motion, so neither does the page: a host that wants stillness sets AnimationsPaused.
public sealed partial class InteractivePage
{
    private bool _imagePaint;

    /// <summary>
    /// Set by a host that shows nothing (a hidden or minimized window) to hold every animated image where it is. The images carry on from
    /// that frame when it is cleared again; the time in between is not played.
    /// </summary>
    public bool AnimationsPaused { get; set; }

    /// <summary>
    /// The <see cref="AnimationTime"/> at which an animated image that is on screen shows its next frame; infinity when none does (no
    /// animated image, all finished, or all out of view). A host that sleeps between frames can wake at this time instead of every refresh.
    /// </summary>
    public double NextImageFrameTime
    {
        get
        {
            if (_page.Options.Images is not { } source)
            {
                return double.PositiveInfinity;
            }

            // No time passes: this only reports when the next frame is due given what is in view now.
            source.AdvanceAnimatedImages(_motionNow, AnimationsPaused, out double next);
            return next;
        }
    }

    private bool ImagesAnimating => NextImageFrameTime < double.PositiveInfinity;

    private InputOutcome AdvanceImages(double nowMs)
    {
        if (_page.Options.Images is not { } source || !source.AdvanceAnimatedImages(nowMs, AnimationsPaused, out _))
        {
            return InputOutcome.None;
        }

        _imagePaint = true;
        _visualEvents++;
        return InputOutcome.Animated | InputOutcome.Relaid;
    }

    private void ReportImageVisibility(Painter painter, RetainedDisplayList list) =>
        painter.ReportImages(list.Current, _page.Options.Images, _options.ViewportWidth, _options.ViewportHeight);
}
