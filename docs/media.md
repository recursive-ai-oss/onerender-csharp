# Media elements

`video` and `audio` in an `InteractivePage` (HTML Standard §4.8.9–§4.8.11, rendering §15.4.1, §15.5). The page owns the element: layout, the built-in controls, the events and the paint. The host owns loading, decoding and the clock, as with `IFormHost` for forms. The host interface is in `src/OneRender/Interaction/MediaHost.cs`; every member is called on the page's thread.

## The host seam

```csharp
page.MediaHost = host;                  // IMediaHost
HtmlMediaElement? m = page.GetMedia(node);
```

- `IMediaHost.CanPlayType(type)` answers `canPlayType` and the `<source type>` test (default `No`).
- `IMediaHost.Open(MediaPlayerRequest)` receives the chosen resource (`src`, or the first `<source>` that passes `type` and `media`), already resolved against the document address. Return an `IMediaPlayer`, or `null` to decline: the element then fails with `error` (`SrcNotSupported`), network state `NoSource`. Do not call the sink from inside `Open`.
- `IMediaPlayer` receives `Play`, `Pause`, `Seek` (already clamped), `SetVolume` (0..1, not multiplied by mute), `SetMuted`, `SetPlaybackRate`; `Dispose` means the element dropped the resource (new `src`, removed from the document, page disposed).
- `MediaSink` carries the host's reports: `Metadata(duration, width, height)`, `Ready(state)`, `Time(seconds)`, `Seeked()`, `Buffered(ranges)`, `Frame(ImageHandle)`, `Ended()`, `Failed(code, message)`, `FullscreenChanged(bool)`. The same `ImageHandle` with new pixels is a new frame; only the video's box is damaged.
- `IMediaHost.SetFullscreen(element, enter)` handles the fullscreen button and `requestFullscreen`. Showing the element full screen on the page is [fullscreen.md](fullscreen.md).
- `IMediaHost.FeaturesFor(element)` states what the host can do for one element (default: `Features` plus `Fullscreen`). Without `Fullscreen` the button is disabled. Call `HtmlMediaElement.FeaturesChanged()` when an answer changes.
- `IMediaHost.OwnsMediaElements` is for a host with its own media element behind the player, which fires the media events itself: the page then fires none of them, and neither autoplays nor loops on its own. The host keeps the state current through the sink and the `HtmlMediaElement` members; these call the player back, so the player must accept being told what it already does.

Without a host, elements stay in network state `Empty`: the poster or the empty box, controls disabled, nothing fails. Setting a host loads them. Removing an element disposes its player; state is not parked.

## Script-free element API

`HtmlMediaElement`: `Play`, `Pause`, `Load`, `CanPlayType`, `CurrentTime`, `Duration`, `Paused`, `Ended`, `Seeking`, `ReadyState`, `NetworkState`, `Error`, `CurrentSrc`, `Volume`, `Muted`, `PlaybackRate`, `Loop`, `Autoplay`, `Controls`, `Buffered`, `VideoWidth`, `VideoHeight`, `Fullscreen`. Attributes honoured: `src`, `<source>`, `autoplay`, `loop`, `muted`, `preload`, `poster`, `controls`, `playsinline`; `crossorigin` is ignored.

## Events

Fired on the element, not bubbling, in the order of the specification: `loadstart`, `durationchange`, `loadedmetadata`, `loadeddata`, `progress`, `canplay`, `canplaythrough`, `play`, `playing`, `pause`, `waiting`, `seeking`, `timeupdate`, `seeked`, `volumechange`, `ratechange`, `ended`, `error`, `emptied`, `abort`, `stalled`. `error` for a `<source>` fires on that `<source>`. `timeupdate` while playing is throttled to one per 250 ms. A seek fires `seeking`, then `timeupdate`, then `seeked` (§4.8.11.9) and runs synchronously.

## Painting and damage

`video` is as large as its poster until the host reports a frame, then as large as the frame; 300×150 without either; `audio` without `controls` has no box, with them 300×54. The poster shows until the first frame, then the frame, both with `object-fit` and `object-position`. An empty video with controls is `#333`. A frame, a time tick or a hover repaints into the retained list and the list diff leaves the media box as the damage (`MediaPaintNeeded` is raised once until the next `Repaint`).

## Built-in controls

Painted by the engine from the element's state, measured on Chrome's controls; the geometry is shared by the painter and the hit tests (`MediaControlLayout`).

| | video | audio |
|---|---|---|
| bar | 111 px eased black scrim at the bottom; shows while paused, on hover, on keyboard focus, hides after 3 s of no pointer movement while playing | pill, radius 27, `#f1f3f4` |
| buttons | 48 px boxes, 20 px icons, 36 px hover circle; play, mute, fullscreen, overflow | 32 px boxes, 32 px hover circle; play, mute, overflow |
| time | 14 px sans, `0:03 / 0:10` | same, dark |
| timeline | 4 px track, 12 px thumb on hover/focus/drag, 16 px side insets | 4 px track |
| volume | opens beside the mute button on hover or focus: pill 111×36, track 52 px; the buttons shift 19 px | pill 100×32, track 50 px; the timeline stops 16 px before it |
| narrow boxes | parts drop out: below 290 px the duration, 240 time, 200 fullscreen, 170 mute, 130 play | below 180 duration, 150 time, 130 mute, 100 timeline, 50 play |

Focus: Tab visits the element, play, timeline, volume, mute, fullscreen, overflow (Chrome's order, captured for audio). A focused audio part has Chrome's ring (2 px dark, 1 px white outside it) around a box 28 by 30 px (play: its button; timeline: track plus 15 px each side by 30; volume: the track less 1 px each side by 30); the element's own ring lies under the pill, so the pill's rounded ends cover its inner row at the top and bottom. An audio element with a width and no height is 54 px tall (no intrinsic ratio). Probes `tools/interaction/probes`, captures `testdata/media/chrome-audio-*.png`; video parts are not captured. A focused part draws the hover circle and the ring. The mute button draws no hover circle while the audio volume pill is open (it would be the pill's own shade). Keys: Space/Enter activate; on the timeline arrows seek 5 s, PageUp/PageDown a tenth, Home/End; on the volume slider arrows change by 0.1; `k`, `m`, `f`, `j`, `l` as the player shortcuts.

## Overflow menu

The overflow button opens Chrome's menu: a 200 px panel above the bar (4 px in from the right edge of a video, 14 px for audio), rows of 46 px, a 24 px icon and 12 px text; white with a grey hover row under the light scheme, `rgb(59 59 59)` and `rgb(84 84 84)` under the dark one. What it offers is what the host says it can do (`IMediaHost.Features`):

- `MediaHostFeatures.PlaybackRate` (the default): *Playback speed* opens a list of 0.25 to 2 with *Normal* for 1 and a check beside the current rate; a pick sets `HtmlMediaElement.PlaybackRate`.
- `MediaHostFeatures.PictureInPicture`: *Picture in picture* (video only) calls `IMediaHost.SetPictureInPicture`.

An entry the host cannot do is not shown. The `controlslist` attribute narrows each element further: `noplaybackrate` removes the speed entry and `nofullscreen` disables the full-screen button (`nodownload` counts as an entry taken away; there is no download entry here). When the attribute, or a `FeaturesFor` answer that differs from `Features`, leaves no entry, the overflow button is not shown and the buttons beside it close up (positions not measured against a browser); a host that offers nothing page-wide keeps a button that does nothing. Keys: Enter or Space on the button opens it, arrows move the row, Enter picks, Left leaves the speed list, Escape closes. A press outside closes it and is otherwise an ordinary press: a control takes it, or the page hears it, and a click on the picture plays or pauses.

## Style state

The element's state reaches style rules through OneHtml's host form state: `:playing`, `:paused`, `:seeking`, `:buffering`, `:stalled`, `:muted` and `:volume-locked` match from `HtmlMediaElement` (`IsPlaying`, `Paused`, `Seeking`, `IsBuffering`, `IsStalled`, `Muted`, `VolumeLocked`). The host reports a stall with `MediaSink.Stalled()` (cleared by new data or a seek) and sets `HtmlMediaElement.VolumeLocked` when it cannot change the volume. A state no rule reads costs no relayout.

## Accessibility

`page.GetMediaControls(node)` lists each control with role (`button` or `slider`), name (`play`, `pause`, `mute`, `unmute`, `enter full screen`, `show more media controls`, `video time scrubber`, `volume`), value text, bounds, focus and disabled state. `page.PerformMediaControl(node, kind, value)` performs an action. The overflow button opens the overflow menu (below) and needs no data. While the menu is open its rows are listed after the bar's controls, with role `menuitem`: `PlaybackSpeed` and `PictureInPicture`, or one `PlaybackRate` per speed with the rate as `Value` and `Checked` on the current one. Their bounds are the part of the row inside the panel, empty for a row scrolled out. `PerformMediaControl` takes these kinds whether or not the menu is open.

## Limits

- `:playing`, `:paused` and `:muted` do not match yet: OneHtml parses them as never matching.
- The controls are painted, not DOM: they cannot be styled or reached by selectors.
- The element's own focus outline is still drawn when a part has focus.
- The overflow menu has no download entry (the engine does not save files), and a video's speed list is cut at the top of the element and scrolls, where Chrome lets it run past the element. An audio element's panel ends 15 px above its pill and is at most 250 px tall; the speed list opens with the current rate in the middle, and the wheel and the arrow keys scroll it.
