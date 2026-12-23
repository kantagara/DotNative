# Virtual lists

`ListView<T>` is virtualized by default. It mounts only a viewport plus cache and overscan window inside a native
collection on iOS (UICollectionView) and Android (RecyclerView), and a native
scroll view with pooled native row containers on macOS and Linux, and WinUI 3 scrolling on Windows.

Existing `ListView` calls now realize a bounded window instead of every row.
`Height` keeps its previous default of 200. Prefer an explicit height or
`FillAvailableHeight` for new code. Keep the list instance in a field and call
`SetItems` when its data changes; the constructor takes a snapshot.

```csharp
private readonly ListView<Game> games = new(
    initialGames,
    game => new VStack(
        new Text(game.Title).FontSize(20),
        new Text(game.Description)),
    game => game.Id.ToString())
{
    Height = 400,
    Overscan = 4,
};
```

`CacheExtent` is the prepared distance in logical pixels on **each** side of the
viewport. The default (`null`) uses one viewport; `0` retains row-only overscan.
`Overscan` adds extra rows beyond that distance. Increase the cache for fast
scrolling or more expensive rows; memory and initial measurement work grow with
this window, not with the entire item source. The WidgetSamples demo uses 1,200
pixels plus eight rows on each side.

The first screen does not wait for that window. Until the native list has reported
its size, only the visible rows and at most a quarter of a viewport on each side are
built. The rest of the window follows right after the first frame.

`FillAvailableHeight = true` lets the list grow/shrink into its parent's remaining
height. Give the parent a bounded height; `Height` remains the initial viewport
estimate until native scroll metrics arrive. The default is a fixed `Height`.

The three-argument constructor automatically measures row heights using committed
native layout geometry. Unseen rows initially estimate 56 logical pixels; measured
heights replace those estimates. Text wrapping, row expansion, state updates and
other changes that trigger native layout update heights again. Width changes
invalidate cached measurements. Each row must have finite intrinsic height; do
not use viewport-relative or flex-fill height to size a row in unbounded content.
The minimum accounted row height is one logical pixel.

Keep the list instance in your screen/component. Call `SetItems(snapshot)` on the
UI thread to replace its data. Keys must be unique and nonempty. Unchanged keys
retain native identity while visible; rows outside the window and their reactive
subscriptions are released. Keep durable row state in your data/store, not in a
component that may leave the window. Supply immutable item snapshots so updates
can be distinguished from unchanged data.

Inserts, reorders and height changes preserve the first visible item's key and
its offset where possible. `KeepEndVisible = true` follows appended data only
when already at the end. Height corrections at the end preserve the bottom.

A chat combines this with `EndTolerance`, the distance from the end in logical
pixels that still counts as being at the end (default 1):

```csharp
private readonly ListView<Message> messages = new(
    initialMessages,
    message => new MessageRow(message),
    message => message.Id)
{
    FillAvailableHeight = true,
    KeepEndVisible = true,
    EndTolerance = 40,
};
```

On iOS and Android the native list applies this rule itself, so messages can
arrive many times per second while the user scrolls. A user at the end keeps
seeing the newest message, also when the keyboard makes the list shorter. A user
who drags away stays with the same message while rows are added below or above
it, and a fling continues. Dragging away stops following immediately, inside
`EndTolerance` too. Returning to the end resumes it. macOS, Linux and Windows
still correct the position from C#; there, very frequent updates can pull a
scrolling user back, and a shorter window does not keep the end visible.

`ScrollToIndex(index)` and `ScrollToEnd()` work with estimates and settle as the
new visible window is measured. The scrollbar's total extent therefore changes
as previously unseen rows are measured.

For known heights, the fourth constructor argument can be a fixed `float` or a
`Func<T, float>`. These modes skip measurement and constrain each row to the
supplied extent. Include row padding/spacing inside that extent.

`Controller.Offset` and `Controller.ViewportExtent` expose logical-pixel scroll
metrics. `Controller.JumpTo(offset)` requests a nonanimated scroll; stale native
notifications cannot undo newer requests. A controller can attach to only one
mounted scroll view. Ordinary `ScrollView` also accepts `Controller` and
`OnScrolled` for custom scrolling behavior.

Mobile cell containers are reused by the native collection adapters. Android
uses stable IDs and DiffUtil updates; iOS dequeues UICollectionViewCells with a
layout driven by committed row geometry. Recycling removes the previous content
before a cell binds another row. Managed components outside the window are disposed. Compatible native row
subtrees are rebound to new logical IDs in the same commit. On Android and iOS a row
without an equally shaped predecessor takes over the most similar one if at least half
of the native views match, such as a message with a reaction after one without. The
views that do not match are created or removed as usual.
On Android a text that was just measured is shown in the view that measured it, so it is laid
out once. The accessibility description moves along. A text that has accessibility focus, a
place in an explicit reading order or a live region keeps its own view.
Native cells cover the managed viewport/overscan window plus extent spacers; the
managed side continues to choose which data items are realized. This is not yet
full native ownership of the entire item source.

AppKit and GTK use reusable NSView and GtkFixed row containers. A bounded pool
retains at most 32 idle containers per list in addition to the active window.
Windows now uses WinUI 3 ScrollViewer/Canvas for the bounded row window; its old
HWND pool is no longer used. These are not full native item-source adapters.
Measurement uses separate reusable native prototypes. AppKit and GTK retain at
most one prototype per supported text/form control kind; UIKit also separates
single-line and multiline input and reuses its tab-bar prototype. Android keeps
one prototype per measured control kind. Additional prototypes are created on
first use, remain detached from visible content, and are released with their
renderer/activity. Images are not added to these pools. Windows reuses its text,
button and radio measurement controls separately from its visible leaf pool.
This bounds prototype count, not retained text byte size. These changes reduce
control creation; per-platform RAM and frame-time improvements require measurement.

Native scroll metrics and programmatic jumps work through the shared controller.
Height metadata is O(item count). A Fenwick index updates a measured height and
finds the visible item in O(log n), without allocating arrays per measurement.
`SetItems` compares the new snapshot with the current rows and updates only the
range between the unchanged rows at the start and at the end. Appending or
prepending rows allocates only for those rows, whatever the length of the list,
and unchanged rows are not measured again. The comparison visits every item, so
pass the same item objects where nothing changed; it then costs one reference
check per row. Edits in two distant places rebuild the range between them.
Invalidating measurements after a width change remains O(n). Pixel scrolling inside the same realization window retains the window description.
Overlapping rows retain their wrapper and subscriptions; departed rows release
their subscriptions and captured models. Unchanged keyed item values reuse their mounted row components; changed
content updates the existing native row and its callbacks.

All five renderers recycle complete compatible row subtrees composed of layout
containers, text and buttons. Matching stays within one surviving list and requires
identical ordered control structure; trees over 256 nodes, trees with surviving
descendants, active focus/press/hover, background images, or stateful controls use
the normal create/delete path. WinUI also excludes decorated wrappers and SVG
borders; it retains the row Canvas and descendants but replaces the outer Border
to avoid WinUI reparenting failures. This is structural reuse of native views,
not retention of the previous managed component or its item model.

Logical node IDs remain unique. Native callbacks are rebound at enqueue time on
UIKit, AppKit, Android and GTK; already queued events keep their old logical ID.
WinUI callbacks read the updated node identity. Layout reports also keep their
logical identity, so old measurements cannot update a different item. Rebinding
reapplies presentation and geometry. Unmatched trees are released, and no idle
row-subtree cache remains after clearing the list. Native container and WinUI leaf
pools retain their existing bounded limits.

On Windows, a text or button control leaves the WinUI leaf pool once a UI
Automation client, such as a screen reader, has read it. The renderer creates a
new control instead of reusing it for another screen or position. Rows that stay
in the same list are still recycled. Without a client the pool works as before.

Stateful form rows and native item sources have separate lifecycle constraints.

## Verification

Managed tests cover 10,000 rows, bounded windows, stable identity, callback and
subscription cleanup, changing heights, width invalidation, stale measurements,
anchor preservation, empty data and scrolling to the end. Rust tests check
transactional observation updates, real layout changes and event coalescing.

Native interaction tests verify mobile cell-container identity reuse across distant
windows, correct row callbacks, growing/shrinking content, anchors and empty data:

```sh
python3 tests/native/run-mobile-interactions.py android --virtual-list --device emulator-5554
python3 tests/native/run-mobile-interactions.py ios --virtual-list --device <simulator-uuid>
```

Desktop native smoke tests check container identity across distant windows,
keyed reorder, grow/shrink, native scroll events with request revisions, and
empty cleanup. Run AppKit locally:

```sh
cargo run --manifest-path native/core/Cargo.toml --features dev-host --example desktop_virtual_list_smoke
```

Linux and Windows include the same scenario in `dotnative-desktop --smoke`.
Linux additionally supports the 10,000-row system-input fixture:

```sh
bash tests/native/run-linux-interactions.sh <native-runner> <managed-fixture-dir> <output-dir> --virtual-list
```

The WidgetSamples home screen includes a 10,000-row demo with expandable content.

