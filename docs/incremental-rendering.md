# Incremental rendering

State reads belong to a mounted element occurrence. When a component reads
`State<T>` (including state in a DI service), a change invalidates that component
and marks the path to the root for resolution. Multiple changes still schedule
one UI-thread render. Ancestors reuse their previous Build result unless their
own dependencies changed.

Keep reusable components in fields:

```csharp
public sealed class Screen : Component
{
    private readonly Counter _counter = new();
    private readonly ExpensiveContent _content = new();

    public override Element Build(BuildContext context) =>
        new VStack(_counter, _content);
}
```

A clean retained instance reuses its resolved subtree. Diff stops at that same
node reference. Callback and input registries update only for changed snapshots;
callbacks in skipped subtrees remain registered. Creating a new `Counter()` in
Build still creates a new description and executes its Build. Keys preserve
native node identity; they do not transfer component state between new instances.
Component inputs must be immutable or reactive. Mutating ordinary fields on a
retained child does not notify the renderer; explicit `RequestRebuild()` and
`RenderNow()` force a full rebuild, as does the Hot Reload hook.

Context lookups track the requested type and resolved value, including missing
providers. A changed provider rebuilds components that read that value. Inherited
text styling is resolved again when its context changes, even if the enclosing
component did not explicitly read Theme. Context values should be immutable or
expose reactive state. Escaped BuildContext instances remain invalid outside Build.
Context changes conservatively revisit descendant descriptions; equal contexts
and clean branches are skipped. Dirty containers still reconcile their immediate
sibling lists. This is not a guarantee of O(1) updates for arbitrary flat trees.

Candidate resolution does not change live subscriptions. Build/diff failure keeps
the previous subscriptions and native snapshot; transport failure faults the host
as before. Unmounted occurrences unsubscribe, including multiple occurrences of a
shared component instance.

## When Build creates a stateful child

Suppose a child counter has reached 3. If the parent returns `new Counter()` on
its next build, the new instance starts at 0. Return the same field instead,
as in the example above. A native key cannot preserve a discarded C# object.

The candidate DotNative NuGet package includes warning **DNUI001** for a child
constructed directly in either override of `Component.Build` when its source
declares an instance field or property initialized with a new `State<T>`.
The warning points to the construction site. It also recognizes inherited
initializers in the same compilation. If the child is intentionally replaced,
keep the value in the parent and pass it down.

The check skips deferred lambdas, local functions and `??=` caches. It also
skips a field, property or indexer assigned behind a condition, such as
`if (!rows.TryGetValue(id, out var row)) rows[id] = row = new Row(id);`.
An unconditional assignment in `Build` still warns. A cache filled through a
method such as `Dictionary.Add` also warns, so assign through the indexer. It
cannot see state initialized inside constructors, through factories or in another
assembly. It leaves runtime identity unchanged. The warning is available
from 0.1.0-rc.6.

## Native presentation

The iOS, Android, macOS, Linux and Windows registries remember the last applied
logical frame. Unchanged frames do not call UIKit/AppKit setFrame, Android JNI
frame, GTK child transforms, or Win32 SetWindowPos. Removal also removes the
cached frame. UIKit continues to own NavigationPage frames for native
transitions. macOS inner control frames also account for padding changes;
scroll document extents remain independent from the viewport frame.

On iOS and macOS, hidden, enabled, visual, gradient, background-image and box
decoration layers are applied only when those properties change or the frame
moved. setFrame resets CATransform3D, so a geometry change still re-applies
visual. Android, GTK and Win32 already gated equivalent setters on applied
snapshots.

Applied node snapshots share the engine's persistent map and Arc payloads instead
of deep-copying every node after each sync. Native sync still scans active nodes
for hierarchy and paint order; this change removes redundant setters and payload
copies, not every O(n) scan.

## Layout batches

Validated presentation-only batches commit their model without cloning/reconciling
a Taffy tree, calling compute_layout, or scanning frames for finiteness:

- Switch, slider, radio and navigation control values; text-field focus changes.
- Nested scrolling policy changes.
- Header opacity changes that do not alter the page inset policy.

Text-field placeholder changes require layout. NavigationPage opacity crossing
exactly 1.0 also requires layout: the current layout policy changes reserved bar
space at that boundary. Header options remain conservatively layout-affecting,
as do text, style, image, hierarchy, viewport, flex and scroll-axis commands.
Malformed commands still fail before commit. Structural model validation remains
in place even when layout is skipped. Cached layout generations retain their own
baseline models so a later geometry batch can catch up correctly.

## Updating one child in a wide stack

For a counter surrounded by many labels, keep the labels and counter instances
in fields. On a change inside the counter, the resolver can match an unchanged
sequence of child references by position. It can also do this for a single
replacement when the change cannot shift repeated occurrences. If a child moves,
the resolver falls back to matching retained instances in occurrence order.

A stable sequence of sibling keys also lets the native diff skip its key lookup
table. Changing a control type can still replace its native node, even under the
same key. Duplicate sibling keys still fail before the batch is committed.

Both stages still visit siblings and allocate arrays proportional to the number
of direct children. For thousands of scrollable rows, use a virtualized
`ListView<T>` to bound the number of mounted children.

## Verification and limits

The managed regression includes a 10,000-text-node clean sibling branch. A counter
update must visit fewer than 20 elements in resolution and fewer than 10 nodes in
diff, without rebuilding its parent or the clean component. It also checks theme
changes, unrelated context, callback refresh, failed Build, unmount and full reload.
Rust tests count layout passes and check geometry after presentation-only commits,
invalid batches, later text/placeholder updates and header opacity boundaries.

These tests check work counts and correctness. Actual
startup, allocations, memory overhead of retained resolution entries, scrolling,
and frame-time percentiles still need measurement on devices. `ListView` is virtualized by
default; see [virtual lists](virtual-lists.md) for its bounded realization window.

## Replacing text in a macOS stack

AppKit can keep a group of views mounted when a single commit removes a
complete group under a stack and creates another with the same structure.
For example, a rolling feed can remove five old rows and append five new
ones in the same update. Keep stable keys on the surviving rows. The
renderer can use the outgoing views for incoming rows even though their
keys and logical IDs differ. Only the native views change hands. Component
state and callbacks still belong to the logical item.

This optimization applies to passive stacks and labels with matching node
kinds and child counts. Controls, active interactions, explicit semantics,
custom accessibility actions and background images prevent that group from
being reused. Virtual list cells keep their own recycling policy. No views
are parked for a later commit by this optimization.

AppKit also opts into adaptive text measurement caching. Each generation
targets four times the number of tracked measured nodes, with a minimum of
256 and a maximum of 2,048 distinct contents. Two generations can coexist.
An older measurement may expire sooner in a small tree. A miss uses the
normal native text measurement path. Android and iOS use the same adaptive limit.
Other adapters keep the original 2,048-entry generation limit. Applications
need no new C# calls.

When a surviving stack moves without a size or node change, AppKit can
update its origin and keep the existing layer styling. This requires an
identity layer transform and excludes virtual row hosts and sidebar items.
Resizing still updates the bounds and recomputes layer geometry.

For example, consecutive labels in a live feed often have different text
but identical typography. The AppKit renderer shares up to four sets of
system label attributes between measurement and display. This small cache
holds styles only. Each label still gets its own string. Rich text, empty
labels, named font families, bundled fonts and variable font axes bypass
this cache. No update delay or batching interval is added.

## Manual state subscriptions

When code outside a component needs to observe a reactive source, create and dispose the registration on the source's UI thread.

```csharp
using var subscription = state.Listen(RefreshBadge);
```

Keep the registration for the lifetime of the observer. Each call registers independently, even if you pass the same callback twice. Disposal disconnects that registration and releases its callback target. If disposal from a worker throws, dispatch the disposal back to the owner thread. The registration is still active until that succeeds. Components that simply read state in `Build` use the automatic subscription mechanism.

## Rolling feeds on Android

Each cached text measurement keeps the measured node alive. With the adaptive
limit, a 40-row feed of unique messages holds at most 512 cached contents. The
fixed limit allowed 4,096.

Android text and button measurements depend on content and effective width,
never on available height. The renderer reuses one platform measurement for
layout questions that differ only in height. Text that needs a second width is
still measured again.

A native view keeps one background drawable for its lifetime. Style, gradient,
border and shadow changes redraw it. Views without a projection skip the
projection matrix and its canvas operations.

Removed rows of a plain `ScrollView` are destroyed. Android reuses departed row
views only inside a virtualized `ListView`. ART releases the destroyed views at
its next garbage collection, so process memory can rise and fall under steady
traffic. Use `ListView<T>` when the history itself is long.
