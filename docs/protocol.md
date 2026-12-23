# DotNative command protocol v4

This specifies the shared contract implemented by the C# writer and Rust engine
in `native/core`. iOS presentation and intrinsic OS measurement are implemented in `platform/ios.rs`;
Android and macOS presentation are implemented in their corresponding platform modules. All integers and IEEE-754 binary32 floats are
little-endian. Fields are packed with no padding. Dimensions are logical points
on iOS and density-independent units on Android, never physical pixels.

Each flush contains a 16-byte header: ASCII `DNTV`, u16 protocol version (4),
u16 header size (16), u32 total byte length including header, u32 command count. Each command
is u8 opcode, u32 payload byte length, then exactly that many payload bytes.
Maximum batch size is 16 MiB. IDs are nonzero u32, monotonically allocated for
the lifetime of an engine session and never reused. ID 0 represents no root.

## Versioning and compatibility

One integer, the protocol version, covers the whole managed/native contract: the
batch header and every opcode payload, the event and plugin encodings, and the C
ABI in `native/core/include/dotnative_core.h`. It is defined once per side:
`PROTOCOL_VERSION` in `native/core/src/protocol.rs` and
`CommandBuffer.ProtocolVersion` in C#. The current version is **4**.

- Bump the version for any contract change. Additive changes (a new opcode, a new
  node kind, a new export) only bump the current version; changing or removing an
  existing payload, encoding or export also raises the native minimum
  (`MIN_PROTOCOL_VERSION`).
- The native core accepts batches whose header version `v` satisfies
  `MIN_PROTOCOL_VERSION <= v <= PROTOCOL_VERSION` (today `1..=4`). Anything else
  is rejected (status 1, state unchanged) with a message that names the accepted
  range and which package to update, instead of a later "unknown opcode".
- v1 batches are still accepted: v1 and v2 share the identical layout and opcode
  numbering. Version 2 adds the startup handshake. Version 3 adds commands for accessibility, modals, gestures, native controls and layout direction.
  Version 4 (0.1.0-rc.7) adds `SetScrollAnchor` and `dotnative_release_memory`. Native-generated smoke
  batches (dev host, Objective-C smoke tests) still write v1.
- Startup handshake: before the first native flush, plugin request or event poll,
  `NativeTransport.EnsureCompatibleNativeCore()` calls
  `uint32_t dotnative_protocol_version(void)` and
  `uint32_t dotnative_min_protocol_version(void)` once per process. If
  `CommandBuffer.ProtocolVersion` is outside the native range it throws
  `NativeProtocolMismatchException` naming both versions and telling the user to
  align the managed DotNative package and the native core library to one
  release. A core without these exports predates v2 and is reported as v1.
- The managed-host callback table (`dotnative_register_managed_host`) has its own
  layout version, `DOTNATIVE_MANAGED_HOST_VERSION` (3), checked together with
  `sizeof(dotnative_managed_callbacks)`. Version 3 appends the frame-less `pump`
  callback; a version 2 table with its own size is still accepted.
- The dev-host TCP hello may carry `PROTOCOL_VERSION` (it is `pub(crate)`), so a
  preview client can reject a mismatched host the same way.

Packages are still expected to ship together; versioning makes a mismatch fail
early and clearly, it is not capability negotiation.

Payloads, in order:

- `1 CREATE`: u32 node ID, u8 kind (1 VStack, 2 Text, 3 Button).
- `2 SET_TEXT`: u32 node ID, u32 UTF-8 byte count, UTF-8 bytes (no terminator).
  Empty strings and embedded NUL are valid; native conversion must use lengths.
- `3 SET_STYLE`: u32 node ID, f32 uniform padding, u8 R/G/B/A background,
  f32 corner radius, u8 R/G/B/A foreground, f32 font size. Exactly 24 bytes.
  Values replace the entire style, including defaults, so removed styles reset.
- `4 SET_CHILDREN`: u32 parent ID, u32 count, count × u32 ordered child IDs.
  Replaces the complete child list. Container kinds accept children.
- `5 SET_ROOT`: u32 node ID; zero detaches the root.
- `6 DELETE`: u32 node ID. Deletes a single detached leaf; the writer emits
  detached obsolete subtrees in postorder. Deleting a leaf also unlinks it from
  its obsolete parent. Must release native controls, layout state and events.
- `7 SET_VIEWPORT`: f32 width, f32 height. Root content bounds after host safe-area
  handling. Both must be finite and nonnegative.

All style distances must be finite/nonnegative; font size must be finite/positive.
Colors are straight-alpha sRGB bytes. VStack means flex-column; Text and Button
are measured native leaves (iOS Text wraps, Button titles use a single line). The engine must measure text and buttons with their
font/padding constraints, including multiline text. Padding applies uniformly
to containers and leaves; map it exactly once. Corner radius clips the native view.
Text/Button labels have foreground color and font size in logical units.

The writer creates nodes and sets properties before installing their ordered
children, attaches the root, then deletes obsolete subtrees. IDs may be temporarily
unattached within a batch. The engine computes layout and updates presentation
once after the complete batch. `SET_FRAME` is deliberately absent: Taffy owns all
frames, including on rotation via `SET_VIEWPORT`.

## FFI lifetime, ownership and failure

`native/core/include/dotnative_core.h` is the complete public C ABI: every
`#[no_mangle] extern "C"` function in `native/core/src` is declared and documented
there, grouped by area with threading and ownership notes. The Rust test
`public_header_declares_every_c_export` fails when an export is missing, so
runners should include the header rather than hand-declare prototypes. Apple
static links must also keep new exports alive in `tools/DotNative.Cli/ManagedProject.cs`.

`int32_t dotnative_flush(const uint8_t *buffer, size_t len)` runs synchronously on the
OS main thread and returns 0 (ok), 1 (rejected, state unchanged) or 2 (fatal); the
message is read with `dotnative_last_error`. The legacy `void flush_commands` remains
for old runners and aborts on any failure. The bytes are borrowed, pinned managed memory, valid only until
the call returns. The engine must not retain pointers/slices into this memory or
queue deferred reads. Text and retained properties require engine-owned storage.
The handoff avoids copying the full buffer, but serialization, UTF-8 encoding,
diffing, allocations, native updates and FFI transitions still have costs.

The parser must validate the entire batch before mutation: header, version,
lengths, counts, unknown opcodes, UTF-8, numeric values, unique IDs, valid kinds,
references, parent uniqueness, cycles, legal removals and final reachability.
Use checked arithmetic and bounded reads; never cast an unaligned pointer into
a Rust struct. Unknown opcodes/versions are errors rather than silently skipped.

The legacy void ABI (`flush_commands`) cannot report recoverable rejection: returning
means successful commit. A native error must be fail-stop (log and terminate),
never silently reject and return; no panic may unwind across C. Before supporting
recoverable native errors, revise both sides together to return a status and
define atomic commit/rollback semantics. A thrown managed transport exception
faults the render host; it must not retry against an uncertain native tree.

The Rust validator also limits live nodes to 100,000 and tree depth to 256.
The FFI instance is process-lifetime in this checkpoint; dispose detaches/releases
its tree but does not reset the ID high-water mark. A new host requires a new
process until a session reset API is added with runner lifecycle support.

There is one render host per engine session. The runner owns session startup and
shutdown. A new host requires a reset/new engine session; v1 has no context handle.
NativeTransport does not load or initialize an engine. Static linking and runner
lifecycle belong to the later platform/build stages.

## Events

Button actions stay in C#, indexed by native node ID. The later native event
adapter must deliver a click ID on the main thread, outside an active flush, to
the render host's `DispatchClick`. It must catch all managed exceptions at any
unmanaged entry boundary. No delegate pointer or managed object reference is
serialized. Removed IDs are ignored and never reused. The reverse event adapter
is intentionally not implemented in Steps 1–2.

## Layout and scroll extensions

- `8 SET_LAYOUT`: u32 ID, f32 width, height, gap, grow; u8 direction,
  main alignment, cross alignment, reserved zero. Exactly 24 bytes. Width and
  height use -1 for automatic sizing; other distances are finite/nonnegative.
  Direction: 0 column, 1 row. This command preserves the separate shrink factor.
- `14 SET_FLEX_SHRINK`: u32 ID, f32 finite/nonnegative shrink factor. Exactly 8
  bytes. Default 0 preserves intrinsic/fixed sizes. Positive factors permit
  shrinking below the automatic minimum content size. The C# SetLayout writer
  emits this after opcode 8, including zero when a previous shrink is reset.
- `15 SET_SCROLL_AXIS`: u32 scroll node ID, u8 axis (0 vertical, 1 horizontal).
  Exactly 5 bytes. Only ScrollView accepts it; its default is vertical. Axis is
  independent of the child container's layout direction and of opcode 12's
  Android nested scroll policy.

The new writer and native runtime must ship together. Existing v1 payloads remain
readable by the new engine; older engines reject these new opcodes.

Navigation hosts use relative positioning. A host may be the root or the sole
child of a root DesktopNavigation shell; its pages use the shell content viewport. NavigationPage children
are absolute and overlap in that coordinate system during transitions.

## Transaction storage

The candidate model uses a persistent map with copy-on-write node payloads.
Unchanged nodes and map branches are shared. Two Taffy trees and ID maps alternate
between committed state and staging; each staging tree is reconciled against its
own model generation, not the latest active model. This retains two layout caches
instead of cloning the full tree and ID map on every successful flush.

A failed candidate is discarded without changing the active state. The next
layout attempt seeds a new staging tree from the active one. Validation and
reconciliation still scan nodes; this is not a constant-time flush or list
virtualization. Native measurement remains outside presentation mutations.

## Extended styling records

All offsets below are payload offsets (including the u32 node id). Existing v1
records retain their original sizes. New managed/native packages must ship
together: old runtimes reject new opcodes; there is no capability negotiation.
All record lengths and enum/flag values are checked. Invalid input leaves the
previous committed model and frames unchanged.

- **16 SetExtendedLayout**, 58 bytes: id; four signed finite f32 margins at 4,
  8, 12, 16 (left/top/right/bottom); min width, min height, max width, max height,
  flex basis at 20..36 (f32, -1 means auto); wrap u8 at 40 (0 none, 1 wrap,
  2 reverse); align-self u8 at 41 (0 auto, 1 stretch, 2 start, 3 center, 4 end);
  four padding f32 values at 42, 46, 50, 54. Padding is either all -1 (use the
  uniform SetStyle padding) or all nonnegative. Min/max pairs must be ordered.
- **17 SetVisualStyle**, 53 bytes: id; opacity f32 at 4, border width at 8;
  border RGBA at 12, shadow RGBA at 16; shadow blur/x/y at 20/24/28;
  translation x/y at 32/36; scale x/y at 40/44; rotation degrees at 48;
  clip bool at 52. Opacity is 0..1; widths/blur are nonnegative; other floats
  must be finite. Default opacity and scale are 1, clipping is true. Visual
  changes do not trigger layout but still undergo platform style validation.
- **18 SetTypography**, 26 + N bytes: id; weight u16 at 4 (100..900 by 100);
  italic bool at 6; alignment at 7 (left/center/right/justify/start/end); signed max-lines
  i32 at 8 (-1 default, 0 unlimited, positive limit); overflow u8 at 12
  (default/wrap/clip/start-ellipsis/middle-ellipsis/end-ellipsis); letter spacing
  f32 at 13; line height f32 at 17 (0 default, otherwise positive); decoration
  bits at 21 (1 underline, 2 strikethrough); UTF-8 font-family byte count u32 at
  22 and bytes at 26. Families reject embedded NUL and more than 4096 UTF-8 bytes.
  Typography invalidates native measurement caches.
- **19 SetLayoutBehavior**, 36 bytes: id; width-percent, height-percent and
  aspect ratio f32 at 4/8/12 (-1 unspecified; ratio must otherwise be positive);
  position at 16 (relative/absolute); visibility at 17 (visible/hidden/collapsed);
  inset presence mask at 18 (left/top/right/bottom bits); reserved zero at 19;
  four signed finite inset values at 20/24/28/32. Percent values use 100 for
  the containing block's full dimension. Unset inset values are ignored.

SetLayout preserves the separate extended/behavior records. The managed setter
writes SetLayout, SetFlexShrink, SetExtendedLayout and SetLayoutBehavior together,
including defaults on reset, and checks their combined capacity before writing.

- **20 SetAdvancedLayout**, 56 + 5 × tracks bytes: id; flow/align-content/reverse/grid
  at 4–7; row/column gap f32 at 8/12 (-1 uses uniform spacing); six signed finite
  logical edges at 16–39 (margin start/end, padding start/end, inset start/end);
  presence bits at 40, reserved zero at 41; column/span/row/span u16 at 42/44/46/48;
  column/row track counts u16 at 50/52, reserved zero u16 at 54. Each track is a
  unit byte (auto/points/percent/fraction) plus nonnegative f32. Auto requires zero;
  fractions require positive values. Counts and spans are bounded to 128; a
  placement plus span may not exceed 129. Zero placement means automatic.
- **21 SetGradient**, 22 + 8 × stops bytes: id; kind at 4 (none/linear/radial/conic),
  stop count at 5; start X/Y and end X/Y f32 at 6/10/14/18, normalized 0–1.
  Each stop is an offset f32 followed by RGBA bytes. Active gradients require
  2–64 increasing stops beginning at 0 and ending at 1. Linear endpoints differ;
  radial end X is a positive radius fraction. None requires zero stops.
  Gradients require a container. They are presentation-only and do not invalidate geometry.

- **22 SetZIndex**, 8 bytes: id followed by signed i32 sibling paint priority.
  All signed values are valid. Ties preserve child order. Does not reflow layout.
- **23 SetImageFit**, 5 bytes: id and fit byte (contain/cover/fill/none/scale-down).
  Requires an Image node; defaults to contain. Presentation-only.
- **24 SetImageTint**, 9 bytes: id, enabled byte (0/1), RGBA bytes. Enabled zero
  restores original image colors. Requires an Image node. Presentation-only.
- **25 SetBackgroundImage**, 9 + N bytes: id, fit byte (same as opcode 23), encoded
  byte length u32 at offset 5 and bytes at offset 9. Zero length removes the
  background; otherwise the image decoder must accept it before commit. Maximum
  encoded length is 8 MiB. Requires a container and never contributes to layout.

### Box decoration (opcode 26)

**26 SetBoxDecoration**, exactly 57 bytes: node id u32, presence mask u8,
four f32 corner radii (TL, TR, BR, BL), then four 9-byte side entries (L, T, R, B).
Each side is width f32, color RGBA u8×4, line style u8 (0 solid, 1 dashed, 2 dotted).
Mask bit 0 enables corner overrides, bits 1–4 enable individual side overrides;
other bits are rejected. All radii/widths must be finite and nonnegative, and all
style bytes valid, even for absent overrides. Absent values fall back to uniform
style/visual properties. Mask zero resets all overrides. Changes are transactional
and presentation-only, with no layout/measurement pass.

### Interaction and rich text

**27 SetEnabled**, 5 bytes: id u32, enabled u8 (0/1). Only Button, TextField,
Switch, Slider and RadioButton accept it. Default true; presentation-only.

Native events 7 (PressedChanged) and 8 (HoverChanged) carry boolean 0/1 values;
FocusChanged remains event 4 and, like events 7/8, requires a boolean value (0 or 1).
RadioButton, Switch and Slider now emit focus changes as well as Button/TextField. The managed host resolves state style rules and
sends ordinary style commands. State events for removed nodes are ignored.

**28 SetTextRuns**: id u32, count u32 (0–256), followed by runs. Each run contains
UTF-8 byte count u32 and text bytes, presence mask u8, font size f32, RGBA u8×4,
weight u16, italic u8, decoration u8, UTF-8 family byte count u32 and family bytes.
Mask bits 0–5 override size/color/weight/italic/family/decoration respectively.
Size must be positive finite, weight 100–900 in steps of 100, italic 0/1,
decoration 0–3, family at most 4096 bytes without NUL. Reserved bits are rejected.
All fields are validated even when absent. Only Text accepts runs. Concatenated
run text must equal the node's text at batch end. Count zero clears runs.
Run changes invalidate intrinsic measurement and are transactional.

### Font assets and variations

**29 SetFontVariations**: id u32, axis count u8 (0–16), followed by 8-byte entries:
four ASCII alphanumeric tag bytes and finite f32 coordinate. Duplicate tags are
rejected; order is canonicalized. Count zero resets axes. Textual controls only;
changes invalidate measurement. Unsupported axes use native font behavior;
Win32 rejects nonempty variation settings before commit.

**30 SetFontSource**: id u32, family UTF-8 byte count u32 (0–4096), family bytes,
font byte count u32 (0–8 MiB), font bytes. Empty family plus zero bytes clears the
selection. Nonempty data requires a single SFNT TrueType/OpenType font with valid
table ranges and a matching Unicode name-table family (name ID 1 or 16).
Font identity also requires a Unicode PostScript name (name ID 6) and OS/2 weight/slant
metadata. Distinct faces of one family can be registered; face-data conflicts,
family aliases and duplicate family/weight/slant combinations are rejected.
At batch end the node's typography family must match. Textual controls only.
Registration is validated before measurement/commit and bounded by a 64-face,
32 MiB UI-thread cache. Native registrations can outlive rejected batches.
Any source load invalidates existing nodes' font metrics to replace prior fallback.

**39 RegisterFont**: session font key u32 (nonzero), followed by the same family
and font-byte encoding as opcode 30. Registration is independent of a mounted node.
Keys cannot be reused; the session registry is bounded to 64 entries and 32 MiB.
A rejected batch does not retain its session keys.

**40 SetFontReference**: textual node id u32, previously registered session font
key u32. Selects the cached asset, retaining its exact face and weight/slant metadata
without resending font bytes. Deleting the registering control does not invalidate
references. Use opcode 30 with empty family/data to clear selection.
Managed rendering deduplicates by family and content hash, commits keys only after
successful transport submission, and creates a fresh registry for each RenderHost.
Both commands require the matching native runtime shipped with this framework.

### Host accessibility bridge

`dotnative_app_accessibility(i32 reduced_motion, f32 font_scale, i32 high_contrast)`
accepts boolean flags and a finite 0.5–5 scale. Runners publish before startup and
on changes. Remote preview hello bodies now contain 32 bytes: the existing first
20 bytes, then these three fields. Managed preview also accepts the legacy
20-byte hello with default preferences. Native-to-managed message kind **8** has
the same 12-byte preference body; kind 7 remains plugin replies. Preferences are
applied in managed rendering, so no extra node opcode is required for scaling or
reduced motion. High contrast is exposed reactively to application code.

### Preview frame clock

Native-to-managed kind **9**, empty body, requests one animation frame. Managed
preview calls `AdvanceAnimationFrame` and replies with kind **102**, empty body,
even when startup has not mounted a host yet. Only one pulse can be outstanding;
slow hosts do not accumulate animation requests. Input and plugin messages remain
independent. Windows IPC wakeups drain commands without emitting a new pulse;
only compositor-clock notifications or fallback timer ticks emit pulses, avoiding
an acknowledgement feedback loop.
Legacy native previews without pulses keep the managed fallback timer.

Collection sources are normalized to a standalone selected TTF/OTF by the managed
loader before opcode 30 is emitted. TTC/OTC bytes and face indexes do not cross
the wire; source-level collection limits are 32 MiB/256 faces, while the existing
8 MiB per-face wire/registration limit is unchanged.

### Desktop navigation

Kind **15** is a desktop navigation container with exactly one content child.
**33 SetDesktopNavigation** carries id u32, selected i32 (-1 or an item index),
open u32 (0/1), pane width f32 (180–1000), item count u32 (0–256), theme u32 (0 system, 1 light, 2 dark), title string,
then label/icon string pairs. Each string is a u32 byte length and strict UTF-8.
On AppKit, `sf:` prefixes a system symbol name; other icon strings are text.
Windows interprets icons as Segoe Fluent Icons glyphs. Event kind 3 reports an
item index or -1 for an open-state toggle. Kind 15 is rejected by mobile/GTK
renderers; managed `SideDock` chooses the composed GTK presentation instead.

## Mobile text input options

`SetTextInput` (opcode 34) accepts a nine-byte payload, or thirteen bytes when an explicit mobile placeholder color is supplied. The optional last four bytes are RGBA; omitting them restores the platform default. A truncated optional color is rejected atomically. The first nine bytes are: node ID (`u32`), keyboard
(`u8`, 0–5), action (`u8`, 0–5), capitalization (`u8`, 0–3), autofill (`u8`, 0–5),
and flags (`u8`: password=1, multiline=2, autocorrect=4). Enum values follow
`TextInputOptions.cs`; the default suffix is `00 00 00 00 04`. Only TextField
nodes accept this operation. Unknown values/bits, password+multiline, and
multiline with a non-text keyboard are rejected transactionally.

Changing multiline mode on an already committed node is rejected: the managed
diff creates a new editor ID because UIKit changes native editor class. Other
options update in place and support resetting to defaults. Old native runtimes
reject the unknown opcode; rebuild the native runner with the managed framework.

Native event kind 9 (`TextSubmitted`) carries current UTF-8 text using the existing
event envelope. Disabled, deleted and replaced input nodes cannot invoke stale
submit callbacks. Native keyboard hints and multiline rendering are currently
implemented on iOS and Android; desktop adapters reject non-default options.

## Scroll metrics and measured layout

Opcode **35 SetScrollPosition**: node ID u32, request revision u32, requested
logical offset f32 (finite, nonnegative), observe u8 (0/1). Only ScrollView nodes
accept it. Native adapters apply a request once per revision, clamp it to the
content range, and report event **10 ScrollChanged**: value=offset,
text=`revision:viewportExtent` using invariant decimal formatting. Native scroll
events are coalesced per node while retaining their order relative to other input.
Managed controllers ignore events from superseded requests. Implemented on iOS,
Android, macOS, Windows and Linux.

Opcode **42 SetScrollAnchor**: node ID u32, jump u32, shift f32, tolerance f32,
end u8 (0/1). Exactly 17 bytes; both distances are finite. Only virtual lists
accept it. It tells a native list how to hold its position when rows change, so
a change in flight cannot move a user who is scrolling. The offset of opcode 35
applies when `jump` changes; with `end` set the list goes to its real end, since
that offset is an estimate. Otherwise the list stays at its end if it was within
`tolerance` of it (negative: never), or keeps the first visible row that still
exists in place. `shift` is the distance the managed anchor row moved since the
jump, used when no visible row survives. Lists that received it append
`:jump:shift:following` to the text of event 10. The managed controller rejects a
report only for another jump, and moves a report from before a row change by the
difference in `shift`. iOS and Android implement it; desktop renderers ignore it
and keep the rules of opcode 35.

Opcode **36 ObserveLayout**: node ID u32, observation revision u32 (zero disables).
Event **11 LayoutMeasured**: value=committed height, text=`revision:width`.
Geometry comes from the layout engine using native intrinsic measurements and is
reported only when the observation revision or size changes. It is queued before
presentation scroll events and delivered after the flush returns; no managed
callback can reenter a layout commit. Reports are coalesced per node. ListView
uses revisions to reject measurements from obsolete item snapshots. Observation
changes alone do not run layout. Rebuild native runners with the managed library.

Opcode **37 SetVirtualList**: node ID u32. Marks a newly created vertical
ScrollView with one VStack document as a virtual collection. Changing an already
mounted ordinary ScrollView to this backend is rejected; the managed diff
replaces the node instead. The existing children/frame commands define the
realized row window and extent spacers. UIKit presents these through
UICollectionView cells and Android through RecyclerView holders with stable node
IDs. Their content binds existing native row subtrees; recycling detaches the
old content. Neither adapter calls managed builders during native layout.
Desktop uses the existing native scroll views with reusable row containers
(NSView on macOS, HWND on Windows, GtkFixed on Linux). All three unbind retired
content before reusing a container; at most 32 idle containers are retained per
list. The managed window still owns row realization.

## Accessibility semantics

Opcodes 50–53 and events 30–34. None of these commands runs layout. A malformed
payload rejects the whole flush (status 1) and leaves the tree unchanged.
Strings are a u32 byte length followed by UTF-8, with no NUL bytes.

Opcode **50 SetAccessibilitySemantics**: node ID u32, role u8, heading u8,
checked u8, expanded u8, flags u8, live u8, sort key f32, label, hint, value
(26 bytes minimum). Each command replaces the node's previous semantics; all
zero and empty values restore the native defaults.

- role (0–15): 0 auto, 1 button, 2 header, 3 link, 4 image, 5 text, 6 checkbox,
  7 switch, 8 radio, 9 slider, 10 tab, 11 list, 12 group, 13 progress, 14 alert,
  15 none (not exposed to assistive technology).
- heading: 0, or 1–6 when role is header.
- checked: 0 not checkable, 1 unchecked, 2 checked, 3 mixed.
- expanded: 0 not expandable, 1 collapsed, 2 expanded.
- flags: 1 selected, 2 disabled, 4 busy, 8 hidden (removes the subtree),
  16 merge descendants, 32 sort key present. Other bits are rejected.
- live: 0 off, 1 polite, 2 assertive.
- sort key: finite; must be 0 unless flag 32 is set.
- label, hint, value: at most 4096 bytes each. An empty label falls back to the
  control's own text.

A container is a *merged* element when it is not hidden, its role is not none,
and it has the merge flag, any standard action, or an element role (button,
header, link, image, text, checkbox, switch, radio, slider, tab, progress). Its
children are hidden from assistive technology. If it has no explicit label, its
label is its visible descendants' text joined with ", ". Children with sort keys
are traversed in ascending key order; unkeyed children count as 0 and ties keep
tree order.

Opcode **51 SetAccessibilityActions**: node ID u32, standard u8 (1 activate,
2 increment, 4 decrement; at most 7), count u8 (at most 32), then count names.
Names are 1–256 bytes, not blank and unique. Index order is the event index.

Opcode **52 Announce**: node ID u32 (0 = window), priority u8 (0 polite,
1 assertive), text (1–4096 bytes, not blank).

Opcode **53 AccessibilityFocus**: node ID u32 (nonzero). Moves the screen
reader cursor to the node.

Announce and focus target nodes must exist after the batch is applied. Hosts
queue them and run them once, after presentation. At most 32 are kept; older
ones are dropped first.

Events: **30 AccessibilityActivate**, **31 AccessibilityIncrement**,
**32 AccessibilityDecrement** (value 0), **33 AccessibilityCustomAction**
(value = action index, text = action name) and **34 AccessibilityFocusChanged**
(value 1 gained, 0 lost). Managed code checks a custom action's index and name
against the current set and ignores actions on disabled nodes. Activate falls
back to the node's click handler.

| Feature | macOS | iOS | Android | GTK4 | Windows |
| --- | --- | --- | --- | --- | --- |
| Role, label, hint, value | yes | yes (traits) | yes (class name) | construct-time role + label/description/value | name, help, value, control type |
| Heading level | yes | header trait | heading flag | yes | yes |
| Checked, expanded, selected, disabled | yes | traits/value | yes | yes | selected via item status |
| Busy | no | no | no | yes | no-op |
| Hidden, merge | yes | yes | yes | yes | hidden (`Raw` view) |
| Sort order | yes | yes | traversal-after | no | no-op |
| Live regions | synthesized | synthesized | native | no | `LiveSetting` |
| Standard and custom actions | yes | yes | yes | no | no-op |
| Announce, focus | yes | yes | yes | no (needs GTK 4.14) | no-op |
| Focus changed event | no | yes | yes | no | no-op |

## Modal hosts and back interception

Kind **17 ModalHost** is a container with exactly one child. It may only appear
as an additional child of a NavigationPage (managed code attaches modal hosts to
the root page, after the screen) and is never the tree root. Layout ignores its
style: the engine positions it absolutely at the page origin with the window
viewport size. Native adapters do not mount it inside the page; they present it.

Opcode **55 SetModal**: id u32, style u8 (0 full screen, 1 sheet), flags u8,
selected u8, detent count u8 (0–8), then per detent kind u8 + value f32. Flags:
1 grabber, 2 dismiss on drag (Escape on macOS, Back/drag on Android), 4 confirm
dismissal (user dismissal reports 36 instead of dismissing), 8 animated,
16 presented; other bits are rejected. Detent kinds: 0 medium and 1 large (value
must be 0), 2 fixed height in logical units (0, 100000]. Full screen requires no
detents and selected 0; a sheet requires at least one detent and a selected index
inside the list. Only ModalHost nodes accept it. A sheet host without detents is
rejected at commit. Malformed payloads reject the whole batch.

Opcode **56 SetBackInterception**: Navigation id u32, intercept u8 (0/1). While
set, platform back gestures and the system back button report event 35 on the
Navigation node (value = current depth) instead of popping natively: iOS disables
the UIKit interactive pop recognizers, routes the edge pan to event 35 and
replaces the header back button; Android skips the predictive back animation and
reports 35 from the back callback. macOS, Windows and GTK have no native back
gesture; their header Back button is already managed, so the command is accepted
and has no native effect.

Events (value f32): **35 BackRequested** (Navigation id, depth),
**36 ModalDismissRequested** (host id; a confirm-flagged user dismissal was
blocked), **37 ModalDismissed** (host id; the presentation ended, after a user
dismissal or after flag 16 was cleared), **38 ModalPresented** (host id),
**39 ModalDetentChanged** (host id, selected detent index; coalesced per node).
Events 35–38 are not shed when the queue is full. After a user dismissal an
adapter does not present the host again until a flush clears flag 16, and
deleting a presented host dismisses it without event 37.

| Platform | Presentation |
| --- | --- |
| iOS | `UIViewController` presented over the topmost controller; sheets use `UISheetPresentationController` (medium, large, custom-height detents on iOS 16+, grabber, `isModalInPresentation` for guarded or non-draggable sheets). |
| macOS | Document sheet window (`beginSheet:`) sized by the selected detent; Escape dismisses or reports 36; no detent drag (39 never reported). |
| Android | Overlay above the mount: bottom sheet with scrim, rounded corners, grabber, drag between detents from the top 56dp grip, scrim tap and Back dismissal; or a full-screen cover. |
| Windows, GTK, Skia | Managed in-window overlay; no native confirmation. |

## Gestures, pull-to-refresh and swipe actions

Opcodes 60–64 and event kinds 40–46 are reserved for gestures; 63 and 64 are
unused. All three opcodes are presentation-only (no layout pass) and are
validated transactionally like every other opcode: a malformed payload rejects
the whole batch (status 1, state unchanged). User guide: `docs/gestures.md`.

Opcode **60 SetGestures** (any node kind): u32 ID, u8 mask (1 tap, 2 long press,
4 pan, 8 pinch, 16 rotation, 32 swipe, 64 desktop context request; at most 127, zero removes every
recognizer), u8 tap count (1–3), f32 long-press seconds (finite, 0.1–10), u8 pan
axis (0 free, 1 horizontal, 2 vertical), u8 swipe directions (1 right, 2 left,
4 up, 8 down; nonzero exactly when mask bit 32 is set), u8 flags (bit 0: the
pan may run simultaneously with an enclosing scroll view). Exactly 13 bytes.
The writer sends the defaults (0, 1, 0.5, 0, 0, 0) to unsubscribe. Adapters
install only subscribed recognizers.

Opcode **61 SetRefresh** (ScrollView only): u32 ID, u8 enabled, u8 refreshing
(0/1; refreshing requires enabled), u32 completion revision. Exactly 10 bytes.
A user pull starts the native indicator and queues event 46 with value -1. The
writer bumps the revision whenever its refresh task completes, so an end request
(`refreshing = 0`) always reaches native even when a fast task completed before
`refreshing = 1` was ever committed. `refreshing = 1` without a user pull starts
the indicator programmatically.

Opcode **62 SetSwipeActions** (not ScrollView, navigation or bar kinds): u32 ID,
u8 leading count (0–3), u8 trailing count (0–3), then per action, leading first:
u8 destructive (0/1), RGBA background, RGBA foreground, u32 UTF-8 length
(1–128), title (not blank, no NUL). Zero counts remove the actions.

Events (value / text, text is comma-separated invariant decimals, locations in
logical units in the node's coordinate space):

| Kind | Name | value | text |
| ---- | ---- | ----- | ---- |
| 40 | Tap | tap count | `x,y` |
| 41 | LongPress | phase | `x,y` |
| 42 | Pan | phase | `tx,ty,vx,vy,x,y` (cumulative translation, units/s velocity) |
| 43 | Pinch | phase | `scale,velocity,x,y` (cumulative scale, scale/s) |
| 44 | Rotation | phase | `radians,velocity,x,y` (clockwise positive) |
| 45 | Swipe | direction bit | `x,y` |
| 46 | GestureAction | -2 desktop context request, -1 refresh; 0–2 leading, 16–18 trailing action | empty |

Phases: 1 began, 2 changed, 3 ended, 4 cancelled. The event queue coalesces a
"changed" report (kinds 42–44, value 2) into the newest queued report of the same
node and kind unless a later phase was queued after it. Taps, long presses,
swipes, actions and every began/ended/cancelled phase are never shed when the
queue is full. Managed dispatch ignores malformed text, out-of-range phases and
events for unmounted or disabled nodes; a refresh request for a node without a
handler still ends the native indicator.

Support: iOS (UIKit recognizers, UIRefreshControl, custom row swipe actions),
Android (touch-stream recognizers in `NativeHost`, built-in pull indicator,
row swipe actions), macOS (NSClick/NSPress/NSPan/NSMagnification/NSRotation
recognizers; swipes from drag release velocity; pull-to-refresh via overscroll
and NSProgressIndicator; custom row swipe actions). GTK, WinUI and the Skia
renderer accept the commands and present nothing.

## Pickers, date pickers, dialogs and web views

Node kinds **18 Picker**, **19 DatePicker** and **20 WebView** are leaf nodes.
Strings are a u32 byte length followed by strict UTF-8. All payloads must be
consumed exactly. A violation rejects the whole batch (status 1, state unchanged).
User documentation: [native-controls.md](native-controls.md).

- **65 SetPicker**: id u32, selected i32 (-1 means none, otherwise less than count),
  style u8 (0 menu, 1 wheel), count u32 (0–10000), placeholder string, then
  count option strings. Only Picker nodes accept it. The user's selection is
  reported as event **3 ValueChanged** with value = the option index.
- **66 SetDatePicker**: id u32, mode u8 (0 date, 1 time, 2 dateTime),
  style u8 (0 automatic, 1 inline, 2 wheels), flags u8 (bit 0 has minimum,
  bit 1 has maximum), then value, minimum and maximum, each i64. Exactly 31 bytes.
  - Date and dateTime values are UTC .NET ticks (0–`DateTime.MaxValue.Ticks`).
    Date values must be whole UTC days.
  - Time values are minutes after midnight (0–1439).
  - A minimum or maximum that is not present must be zero.
  - minimum ≤ value ≤ maximum.

  Event **47 DateChanged**: text = the new value as decimal i64, in the same
  units. Native code normalizes and clamps it.
- **67 SetWebSource**: id u32, revision u32, source u8 (0 none, 1 URL, 2 HTML),
  content string, base URL string.
  - A URL must be `http(s)://host…` or `about:blank`, at most 8 KiB.
  - Base URLs are empty or `http(s)`, and only valid with HTML.

  Native code loads the source when the revision changes. The source URL is
  always allowed through the navigation policy.
- **68 SetWebPolicy**: id u32, flags u8 (bit 0 restrict navigation to the hosts,
  bit 1 disable JavaScript), count u32 (0–256), then host patterns. A pattern is
  a lowercase DNS name, `*.` followed by one, or `*`.
- **69 EvaluateScript**: id u32 (an existing WebView), request u32 (not zero),
  script string (at most 1 MiB). Does not modify the node.
- **70 SetWebBridge**: id u32, name string. The name is empty (bridge disabled)
  or a JavaScript identifier of at most 64 ASCII characters.
- **71 ShowDialog**: request u32 (not zero), style u8 (0 alert, 1 action sheet),
  flags u8 (bit 0 text input, bit 1 secure input), anchor u32 (0 or an existing
  node), then title, message, placeholder and initial-text strings, button
  count u32, and for each button: role u8 (0 default, 1 cancel, 2 destructive)
  and a non-blank label string.
  - Secure input requires text input.
  - Action sheets have no input.
  - Alerts allow 1–8 buttons, action sheets 1–16.
  - At most one button can have the cancel role.
- **72 DismissDialog**: request u32 (not zero). Closes the dialog if it is still shown.
- **73 WebCommand**: id u32 (an existing WebView), command u8 (0 back, 1 forward,
  2 reload, 3 stop, 4 load approved URL), argument string. The argument is
  empty, except for command 4, where it is an `http(s)` URL that may be loaded
  once despite the allow-list.
- 74 is reserved.

Opcodes 69, 71, 72 and 73 are imperative. The engine validates them with the
batch. After the commit they become actions, which the platform adapter takes
with `Engine::take_actions` once it has synchronized its views. If a batch is
rejected, none of its actions run. They never trigger layout.

Events (id, value, text):

| Kind | Name | id | value | text |
| --- | --- | --- | --- | --- |
| 47 | DateChanged | node | 0 | decimal i64 |
| 48 | WebNavigationStarted | node | 0 | URL |
| 49 | WebNavigationFinished | node | 0 | URL |
| 50 | WebNavigationFailed | node | platform error code | `URL\nmessage` |
| 51 | WebUrlChanged | node | 0 | URL |
| 52 | WebNavigationBlocked | node | 0 | URL denied by the allow-list |
| 53 | WebScriptResult | node | 0 ok / 1 error | `request:JSON` or `request:message` |
| 54 | WebMessage | node | 0 | message posted by the page |
| 55 | DialogResult | request | -2 presented, -1 dismissed, ≥0 button index | text input |

Native code never rebinds DialogResult IDs to recycled rows. When the queue is
full, DialogResult and WebScriptResult events are kept and other events are
dropped first. DateChanged events are merged like other controlled-value events.
## Localization and layout direction

| Opcode | Payload | Meaning |
|---|---|---|
| 75 `SetLayoutDirection` | `u32 target, u8 direction` | `direction` 0 inherit, 1 LTR, 2 RTL. Target 0 sets the application base direction (0 resets to LTR) that root nodes inherit; a node ID sets that node's flow exactly like `AdvancedLayout.flow`. |
| 76 `SetMirrorInRtl` | `u32 id, u8 mirror` | `mirror` 0/1. Only Image and Icon nodes; the content flips horizontally while its resolved direction is RTL. |

Both are transactional: a short/long payload, a direction above 2, a mirror
value above 1, an unknown node or a non-Image/Icon mirror target rejects the
whole batch (flush status 1, state unchanged). RTL mirrors flex rows,
`start`/`end` justification and alignment, start/end padding, margin and insets
(Taffy `Direction::Rtl`), text start/end alignment and navigation push/back
transitions (including the iOS back edge-pan).

Event 56 `LocaleChanged` (node ID 0): `value` 1 LTR or 2 RTL (the OS layout
direction for the UI language), `text` newline-separated BCP-47 tags, the
regional formatting locale first, then the preferred UI languages in order.
Platforms publish it at startup and whenever the system locale changes; an
identical report is not queued twice.

C exports:

- `int32_t dotnative_report_locale(const uint8_t *text, size_t length, int32_t direction)`:
  hosts without a built-in observer report a locale (same text format; direction
  0 derives it from the first preferred language). Returns 0, or -1 on invalid input.
- `size_t dotnative_current_locale(uint8_t *buffer, size_t capacity)`: the last
  report as `[u8 direction][UTF-8 tags]`; returns the required length (0 before
  any report). The managed host reads it before the first render to avoid an
  LTR/default-language first frame.

Platform sources: Apple `NSLocale` + `kCFLocaleCurrentLocaleDidChangeNotification`;
Android `Configuration.getLocales()` and layout direction (startup and
`onConfigurationChanged`, manifest `configChanges` includes `locale|layoutDirection`);
GTK `LC_ALL`/`LC_MESSAGES`/`LANG`/`LANGUAGE` at startup; Windows has no native
observer and the managed side falls back to `CultureInfo`.
