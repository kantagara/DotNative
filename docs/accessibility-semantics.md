# Accessibility semantics

DotNative maps every control to its platform's native accessibility element.
The modifiers below describe what a screen reader should say and do when the
defaults are not enough. They are in the `DotNative` namespace.

On WinUI, a button's semantic label belongs to the native button that exposes
the UI Automation Invoke pattern. Use a label that describes the action, such as
`new Button("Save", SaveDocument).Semantics(label: "Save document")`.
This gives assistive technology and desktop automation the same named target.

```csharp
var status = new AccessibilityFocusTarget();

new VStack(
    new Text("Inbox").AccessibilityHeading(1),
    new VStack(new Text("Ana"), new Text("3 unread"))
        .AccessibilityGroup()                       // read as "Ana, 3 unread"
        .Semantics(role: AccessibilityRole.Button, hint: "Opens the thread")
        .OnAccessibilityActivate(OpenThread)
        .AccessibilityAction("Archive", Archive),
    new Text($"{volume.Value}%")
        .Semantics(role: AccessibilityRole.Slider, label: "Volume", value: $"{volume.Value} percent")
        .AccessibilityAdjustable(() => volume.Value += 5, () => volume.Value -= 5),
    new Text(message).AccessibilityLiveRegion().AccessibilityFocusTarget(status),
    new Image(decoration).AccessibilityHidden()
);
```

## Modifiers

| Modifier | Effect |
| --- | --- |
| `Semantics(role:, label:, hint:, value:, headingLevel:, selected:, isChecked:, expanded:, disabled:, busy:, liveRegion:, sortKey:)` | Sets only the named fields. `Semantics(AccessibilitySemantics)` replaces the whole record. |
| `AccessibilityHeading(level)` | Header role with level 1–6. |
| `AccessibilityHidden()` | Removes the node and its subtree from assistive technology. |
| `AccessibilityGroup()` | Merges a container's children into one element. Its label is the children's text unless you give one. |
| `AccessibilitySortKey(key)` | Children of the same parent are read in ascending key order. Unkeyed children count as 0. |
| `AccessibilityLiveRegion(politeness)` | Changes to the node's text are announced. |
| `OnAccessibilityActivate(handler)` | Screen-reader activation (double tap / VO-Space). Without it, activation calls the control's click handler. |
| `AccessibilityAdjustable(increment, decrement)` | Swipe up/down (iOS), VO-arrow (macOS) and scroll actions (Android). |
| `AccessibilityAction(name, handler)` | Adds a named custom action, up to 32 per node. |
| `OnAccessibilityFocusChanged(handler)` | Called with `true`/`false` when the screen-reader cursor enters or leaves the node. |
| `AccessibilityFocusTarget(target)` | Tags the node so `IAccessibilityService.MoveFocus(target)` can find it. |

Disabled nodes (`disabled: true`) do not run activation, adjustment or custom
action handlers.

## Announcements and focus

Inject `IAccessibilityService`:

```csharp
accessibility.Announce("Message sent");
accessibility.Announce("Connection lost", AccessibilityLiveRegion.Assertive);
accessibility.MoveFocus(status);
```

Both are sent with the next commit and run after the native views are updated,
so a newly mounted target can be focused. A focus target that is not mounted
at commit time is ignored. The queue keeps the latest 32 announcements.
Repeated focus requests for one target are coalesced within a pending batch.
If a host callback requests focus again while the current batch is being
sent, the new request is delivered with the following commit.

## Limits

Labels, hints and values are limited to 4096 UTF-8 bytes; action names to 256.
Text must not contain NUL characters. Invalid values throw before anything is
sent to the native layer.

## Platform support

- **macOS (AppKit)**: everything except focus-changed events. Live regions are
  announced by DotNative when their text changes.
- **iOS (UIKit)**: everything. Roles map to traits; containers with an element
  role become one accessibility element. Live regions are announced by DotNative.
- **Android**: everything, through an `AccessibilityDelegateCompat` installed by
  `NativeHost.semantics`. Live regions use Android's native polite/assertive
  modes. Sort order uses `accessibilityTraversalAfter`.
- **Linux (GTK 4.8)**: label, description, value text, heading level, hidden,
  merge, checked/expanded/selected/disabled/busy states, and AT-SPI role set
  at widget construction (`accessible-role` is construct-only). Announcements,
  accessibility focus, traversal order and custom actions need GTK 4.10+/4.14
  and stay no-ops.
- **Windows (WinUI)**: name, help text, value/item status, heading level, live
  setting, hidden (`AccessibilityView.Raw`) and localized control type. Custom
  actions, announcements and accessibility-focus moves are not wired yet.
  When `Build` returns a different screen, UI Automation reads the new screen in
  full, both from a client that was already attached and from one that starts
  later. Virtual lists are read in item order, also after scrolling back, and a
  recycled row keeps no group from the item it showed before. Except on buttons,
  semantics are exposed through a group around the element, and that group
  appears only when the element has a label. Without a label, a role, hint, value
  or heading level is not exposed.
- **Skia renderer**: hidden nodes and semantic values are reflected in the Skia
  accessibility tree. Roles, actions, announcements and focus are not.
