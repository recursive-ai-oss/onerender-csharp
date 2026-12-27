# Animated images

GIF (GIF89a: frame disposal and blending, per-frame delays, the NETSCAPE2.0 loop count) and animated WebP (the WebP container's ANIM and ANMF chunks) play on an `InteractivePage` whose `HtmlPageOptions.Images` is an `ImageStore`. oneimage composites every frame to the full canvas (disposal and blending are applied there), so the engine only keeps time.

## How a frame change reaches the screen

- Each frame has a handle of its own. The first frame keeps the handle the image always had; the others are decoded the first time they are drawn.
- `InteractivePage.Advance(now)` gives the image source the page clock (`IImageSource.AdvanceAnimatedImages`). When an image now shows another frame the outcome has `Animated | Relaid`: call `Repaint`, which paints the page again (nothing is laid out, the image keeps its size) and puts the new handle in the display list. The list diff damages only the image's box. A host that draws by handle needs nothing else.
- When no frame changed the outcome is empty and nothing is painted.
- `IsAnimating` is true while an animated image that is on screen has frames left to show. `NextImageFrameTime` is the page-clock time of the next change (infinity when none), for a host that sleeps between frames instead of ticking every refresh. A finished or invisible animation is neither.

## Timing, as Chrome does it

- A frame that asks for 20 ms or less shows for 100 ms (measured in Chrome: 0, 10 and 20 ms files all change every 100 ms; 50 ms plays as written).
- GIF: the NETSCAPE2.0 value counts repeats after the first play, so 0 is forever and N plays N + 1 times; a file without the block plays once. WebP: the ANIM loop count is the number of plays, 0 forever.
- A finished animation rests on its last frame.
- Time passes only while the image is on screen: an image outside the viewport, or one nothing draws, waits where it was and resumes from that frame, without catching up. The painter reports which image handles each paint and each `PatchScroll` drew and which of them meet the viewport (`IImageSource.NoteImageVisibility`). An image an ancestor's clip hides counts as out of view.
- `InteractivePage.AnimationsPaused` holds every animation while the host shows nothing (a hidden or minimized window).
- `prefers-reduced-motion` does not stop images: browsers leave image animation alone for that setting, so the engine does too. A host that wants stillness sets `AnimationsPaused`.

## Not covered

Images inside iframe, object and embed documents show their first frame. A frame that cannot be decoded shows the first frame.
