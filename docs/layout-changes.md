# Which boxes changed

A host that reports layout shifts or first paints needs to know, after an update, which boxes stand elsewhere and what has come into sight.
`InteractivePage.TrackLayoutChanges()` returns a `LayoutChangeLog`; each `Read(moved, painted)` compares the page with what it was at the
previous read and empties and fills the two lists with `MutableNode`s.

```csharp
InteractivePage.LayoutChangeLog log = page.TrackLayoutChanges();   // the page as it is now is the starting point
var moved = new List<MutableNode>();
var painted = new List<MutableNode>();

// after each rendering update
if (log.Read(moved, painted))
{
    // ask for the boxes of these nodes only
}
```

`Read` first shows the document's pending edits, as a layout query does. It answers for any number of updates since the previous read,
forced ones and whole rebuilds included; a node that changed and changed back is not named. It returns false only for a disposed page.

**`moved`** holds elements whose border box changed position or size, and elements that gained or lost a box, removed ones included. Each
element is named itself; no entry stands for its descendants or later siblings. Positions are layout positions in document coordinates, so
scrolling and transforms do not move a box. Under a sticky box they are the shown positions, so scrolling can name those boxes.

**`painted`** holds elements and text nodes that may be visible now and were not: new or newly boxed; newly `visibility: visible`, or no
longer under `opacity: 0`; with other text or another picture; every element with a picture after `ImageAvailable`; moved in from outside
the viewport or a clipping box; or under a changed transform, filter, clip path or mask. What `::before`, `::after` and `::marker` show
counts for their element. A box in front going away is not told.

Both lists may name more than changed, never less, in document order (nodes that lost their box come last in `moved`). Documents in frames
are pages of their own. An inline `svg` is one element.

## With the boxes

`Read` also takes two lists of `InteractivePage.LayoutChange`. They name the same nodes in the same order, each with its border box at the
previous read and now (`Before`, `After`, in the same coordinates), whether it had a box at either time, whether it is visible now and whether only an
`opacity: 0` hides it (`HiddenByOpacity`).
`MayShowElsewhere` marks boxes whose place on the screen those rectangles do not tell (fixed, sticky, or inside a transformed or scrolling
box): ask `GetBoundingClientRect` for these. A host that reports layout shifts then needs no query for the other boxes. Both forms of `Read`
share one starting point.

## Cost

A page that was never asked keeps nothing and does nothing. A read after no change costs next to nothing. A read after a change is one pass
over the page's fragments and nodes, without styling or layout, and once warm it allocates nothing unless the page gains nodes. A log holds
one record for each element and visible text node.
