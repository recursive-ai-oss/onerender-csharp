# Memory kept between drawings

`RecursiveAI.OneRender.Image` keeps some things for the whole process so that later drawings are faster. A host that is short of memory
can let them go or keep less of them.

## Letting it go

```csharp
ImageMemory.Trim();
```

Call it when the system reports memory pressure (on Android, `onTrimMemory`) or when the application goes to the background. It is safe
from any thread, also while other threads draw: a drawing under way keeps what it is using, pictures are the same, and the first ones
afterwards take longer. The call collects no garbage; the memory is free after the next collection. A host that wants it back at once can
follow it with `GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true)`.

| What goes | How much it can be |
|---|---|
| Working arrays of filters, masks, shadows and projections | up to 48 MiB for each of three element types |
| Built glyph outlines | up to 24 MiB |
| The provider each thread shares through `FontProviders.ForCurrentThread()`, used by `HtmlRender` and `HtmlPdf` when no fonts are given | a copy of every packaged font file per thread, more with opt-in font packages |
| Fonts parsed for the text of SVG pictures | the same files again |
| Hyphenation patterns of the languages used | a few MiB at most |

A shared provider that the host has changed (fonts added, a generic family, system fonts, a resolver, aliases, line metrics or a
hyphenator set) is kept, because a new one would draw differently.

## Keeping less

```csharp
ImageMemory.EffectArrayLimit = 16 << 20;   // bytes per element type; default and largest value 48 MiB
ImageMemory.GlyphOutlineLimit = 8 << 20;   // bytes in all; default and largest value 24 MiB
```

0 keeps none. Setting a limit drops what that store holds.

## What the call does not touch

What an object of yours keeps goes when you drop the object:

- a page (`InteractivePage`, `HtmlPage`, `PagedDocument`) and its display lists: drop the page;
- decoded pictures: drop the `ImageStore`, or lower its `MaxDecodedBytes`;
- fonts: drop the `TextFontProvider` you created, and pages that use it.

Large arrays rented from `ArrayPool<T>.Shared` belong to the .NET runtime, which gives them up itself when memory is short. The imaging,
font and HTML libraries underneath keep stores of their own that this call cannot reach; the largest one seen is the imaging library's
pool of tile buffers, about 25 MiB after large drawings.
