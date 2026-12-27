# `paint()` images

CSS Painting API 1 lets a script draw an image for an area. The engine runs no script: it parses `paint()`, asks the host for a bitmap when it paints
the area, and draws that bitmap. Running the worklet, registering names and the drawing context are the host's.

## The boundary

- `IImageSource.TryGetPaintImage(in PaintImageRequest, out ImageInfo)` returns the bitmap. The default returns false, and nothing is drawn.
- The request gives the function's name and arguments, the size in CSS px without `zoom`, the `zoom` and device pixel ratio, the box's node, the
  computed value of any property of the box (`GetPropertyValue`) and the pictures the page's source supplies (`TryGetImage`). It is valid only
  during the call, and the host must not flush, lay out or edit the page from inside it.
- The bitmap may have any resolution; it is scaled to the area. The display list holds it as any other image, so no backend needs to know
  about `paint()`, and a PDF holds it as a raster.

## When it is asked again

The painter remembers the properties and pictures a call read. The page is painted again when one of those values changes, also for a property
no layout or paint of the engine's own depends on. A host calls `InvalidatePaintImages()` on the page when a worklet registers a name or changes
what it draws for the same input.

## Values and limits

- `paint(name)` or `paint(name, argument, …)`. Arguments are split at top-level commas and given as their trimmed CSS text, without type checking
  against a worklet's `inputArguments`. An empty argument, more than 64 arguments or an argument over 4,096 characters makes the value invalid.
- The painter remembers at most 8192 read values; past that every paint is a full one.

## Not done

`paint()` inside `cross-fade()` and as `list-style-image` draws nothing.
