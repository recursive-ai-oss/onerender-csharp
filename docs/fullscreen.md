# Full screen

The host runs full screen: it decides what may enter, keeps the list of the Fullscreen Standard, sizes the window and fires
`fullscreenchange`. The page shows what the host says, through one flag per element.

```csharp
// Entering: set the state, then give the page the larger viewport.
document.SetFormState(video, FormStateKind.Fullscreen, true);
page.Flush();
page.Resize(screenWidth, screenHeight);

// Leaving: give the page its viewport back, then clear the state.
page.Resize(windowWidth, windowHeight);
document.SetFormState(video, FormStateKind.Fullscreen, null);
page.Flush();
```

`InteractivePage.SetFullscreen(element, on)` does the same as setting the state and flushing. Set it on every element of the full screen
list, ancestors first. For an element inside a frame, set it on the element in the frame's document and on the `iframe` in the outer one.
A full screen `video` asked for through `IMediaHost.SetFullscreen` also needs `MediaSink.FullscreenChanged`, which the controls read.

## What the page does

- The element matches `:fullscreen` and `:-webkit-full-screen`, gets the standard's user agent styles and a black `::backdrop`, and paints
  and is hit above the whole page, whatever clips, transforms, filters or stacking contexts its ancestors have.
- The elements are stacked in the order they entered, also when several entered between two flushes. So are modal dialogs and showing
  popovers, and one closed and opened again moves to the top.
- A dialog or popover shown afterwards is above them. Inside the full screen element it works as usual. Outside it, a popover is
  painted on top but is inert.
- Everything outside the topmost full screen element is inert: not hit, not focusable, and focus that was there is dropped. While a
  modal dialog is open the dialog decides instead, also over an element that entered after it opened.
- The root element matches `:fullscreen` but stays where it is and blocks nothing.
- The viewport's scroll position is remembered when the first element enters and restored when the last one leaves, also when it leaves
  by being removed. Scrolling done in between is not kept, where Chrome applies its scroll anchoring to it.
- Removing an element, or moving it with `AppendChild` or `InsertBefore`, ends its full screen state; `MoveBefore` keeps it. The host
  takes it off its list.

The answers on inertness, order, focus and scroll are those of Chrome for Testing 156.
