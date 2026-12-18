# Gestures, pull-to-refresh and swipe actions

DotNative attaches native gesture recognizers to any node. Only the recognizers
a node subscribes to are installed, and handlers run on the UI thread like every
other callback. The wire contract is in `docs/protocol.md` (opcodes 60–62,
events 40–46).

## Recognizers

```csharp
new VStack(new Text("Card"))
    .OnTap(() => Open())                                   // single tap
    .OnTap(e => Zoom(e.Location), count: 2)                // latest OnTap wins
    .OnLongPress(() => ShowMenu(), TimeSpan.FromSeconds(0.6))
    .OnPan(e =>
    {
        if (e.State == GestureState.Changed) offset.Value = e.Translation.X;
        if (e.State is GestureState.Ended or GestureState.Cancelled) Settle(e.Velocity.X);
    }, PanAxis.Horizontal)
    .OnPinch(e => scale.Value = e.Scale)
    .OnRotate(e => angle.Value = e.Radians)
    .OnSwipe(SwipeDirection.Left, () => Next())
    .OnSwipe(SwipeDirection.Right, () => Previous());      // swipe handlers add up
```

- **Tap** (`count` 1–3) and **swipe** are discrete. Long press, pan, pinch and
  rotation report `Began`, `Changed`, `Ended` or `Cancelled`.
- Locations are logical units relative to the node. Pan translation and pinch
  scale/rotation are cumulative since `Began`. Velocities are per second.
- "Changed" reports are coalesced in the native event queue when the UI thread
  falls behind, so handlers always see the latest cumulative value; began/ended
  phases and discrete gestures are never dropped.
- `ClearGestures()` removes every recognizer. Rebuilding with fresh lambdas and
  the same configuration does not reinstall native recognizers.

### Gestures inside scroll views

A pan with `PanAxis.Horizontal` begins only when the drag is mostly horizontal
(and vice versa), so a horizontal pan inside a vertical `ScrollView`/`ListView`
does not break scrolling. A `PanAxis.Free` pan inside a scroll view competes
with it: whichever recognizes first wins. Pass `simultaneousWithScroll: true` to
let both run (iOS/macOS recognize simultaneously; on Android the pan then does
not claim the touch stream, so the scroll view takes over once it scrolls).
Child buttons keep their own taps; a long press, pan or pinch that wins cancels
touches in children.

## Pull-to-refresh

```csharp
new ListView<Message>(messages, Row, m => m.Id)
{
    OnRefresh = async () => await inbox.SyncAsync(),
};
new ScrollView(content).WithRefresh(ReloadAsync);
```

The native control appears when the user pulls past the top and stays visible
until the returned task completes (also when it faults or is cancelled; a
faulted task's exception is rethrown on the UI dispatcher after the indicator
ends). A pull while a refresh is running does not start a second task. Vertical
scroll views only.

## Swipe actions

```csharp
Node Row(Message m) =>
    new VStack(new Text(m.Subject)).Padding(16)
        .SwipeActions(
            leading: [new SwipeAction("Pin", () => Pin(m)) { Background = Color.Blue }],
            trailing:
            [
                SwipeAction.Delete(() => Delete(m)),
                new SwipeAction("Archive", () => Archive(m)),
            ]);
```

Swiping a row reveals up to three buttons per edge. Tapping one invokes it and
closes the row; tapping the row elsewhere closes it. A full swipe invokes the
first action of that edge when it is destructive (`SwipeAction.Delete`). Rows
are plain views (not table cells), so this works for `ListView` rows and any
other node; recycled list rows are reset when they are rebound to a new item.

## Platform support

| Feature | iOS | Android | macOS | GTK / WinUI / Skia |
| ------- | --- | ------- | ----- | ------------------ |
| Tap, long press, pan | UIKit recognizers | touch stream in `NativeHost` | NSClick/NSPress/NSPan | GTK and WinUI pan only |
| Pinch, rotation | UIPinch/UIRotation | two-pointer tracking | trackpad magnify/rotate | accepted, ignored |
| Swipe | UISwipeGestureRecognizer | release velocity | drag release velocity | accepted, ignored |
| Pull-to-refresh | UIRefreshControl | built-in spinner indicator (no androidx dependency) | overscroll + NSProgressIndicator | accepted, ignored |
| Swipe actions | custom (bounds shift + action strip) | custom (translation + action strip) | custom (bounds shift + NSButton strip) | accepted, ignored |

On GTK and WinUI, focus a pan target such as a Studio divider and press an
arrow key along its axis to move it by eight logical pixels. Drag with the
pointer or press Escape during a drag to cancel. These adapters report zero
velocity. Skia does not emit pan events.

Unsupported platforms accept every command and never crash; handlers simply do
not fire. macOS reports trackpad rotation clockwise-positive like the other
platforms and computes pinch/rotation velocity from successive reports.
