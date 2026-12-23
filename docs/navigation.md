# Routes, results, deep links, modals and back guards

`Navigator` keeps the page stack and modal stack. Register it with routes:

```csharp
services.AddDotNativeNavigation(options =>
{
    options.Routes
        .Map<HomeScreen>("/", "Home")
        .Map<ProductScreen>("/product/{id:int}", "Product", m => new ProductArgs(m.Get<int>("id")))
        .Map<FilesScreen>("/files/{*path}");
    options.Routes.Schemes.Add("myapp");          // myapp://product/42
    options.Routes.Hosts.Add("example.com");      // https://example.com/product/42
    options.HandleDeepLinks = true;               // consume OpenUri activations
});
```

## Typed arguments and results

```csharp
Color? picked = await navigator.PushAsync<ColorPicker, Color>(new PickerArgs(current));
// inside ColorPicker
await navigator.PopAsync(Color.Red);
```

Arguments go to a constructor parameter of a compatible type and are available
through the scoped `RouteContext` (`GetArguments<T>()`, `Match`, `Location`).
The task completes with `default` when the screen leaves another way (back
gesture, reset, disposal). `PushRouteAsync<TResult>("/product/42")` does the same
for a route. Managed hot reload keeps live screens and local state when their type stays the same. A route remapped to another type creates a new screen. A process restart resets in-memory state.

Pattern segments: literals, `{name}`, `{name:int|long|double|bool|guid|alpha}` and
a final catch-all `{*rest}` (at least one segment). The most specific route wins.

## Deep links and restoration

`OpenUriAsync(uri)` resolves every mapped prefix of the path into a stack
(`/product/42` becomes `/` then `/product/42`) and replaces the current stack.
Unknown schemes, hosts and unmatched paths are ignored. With
`HandleDeepLinks`, `OpenUri` activations (iOS `openURL` / universal links,
macOS `application:openURLs:`, Android intent data) are routed automatically and
are deferred while a navigation is in progress. Custom URL schemes still need
`CFBundleURLTypes` (Apple) or an intent filter (Android) in the app manifest.

`SaveState()` returns the route locations of the stack; `RestoreAsync(locations)`
rebuilds it. Screens pushed without a route are not restorable.

### Resume after process termination

Implement `INavigationStateStore` in your app and inject it alongside `Navigator`.
Keep a separate record per authenticated account. `ReadAsync(accountId, token)`
returns a `NavigationSnapshot` or null. `WriteAsync(accountId, snapshot, token)`
atomically replaces that record and deletes it when the snapshot is null.
Choose the storage plugin, serialization format and retention policy in the app.

Call this on the UI thread with the navigation host mounted, after resolving the
account and before pushing the default route. Enable `HandleDeepLinks` as above
so a matching cold activation has priority over a checkpoint.

```csharp
static async Task StartNavigationAsync(
    Navigator navigator,
    INavigationStateStore store,
    string accountId,
    CancellationToken session)
{
    var result = await navigator.RestoreOnLaunchAsync(store, accountId, session);
    if (result is NavigationRestoreResult.Missing or NavigationRestoreResult.Invalid)
        await navigator.PushRouteAsync("/");
}
```

A matching link already queued or received during the read takes precedence.
On a cold mobile launch, the OS may deliver the URL after the first render.
For a foreground-only app that must avoid constructing the saved room even
briefly, mount the host, wait for `IApplicationLifecycle.Activity` to become
`Active` and yield to the dispatcher before starting restoration. Check the
current state as well as subscribing to `Changed`. Remove the handler on
activation or cancellation. Keep background-only startup independent of this
wait. A later incoming URL can still change the route after restoration.

`Superseded` also covers an existing stack, a newer launch attempt or disposal
while reading. Leave navigation to the winner. A mismatched account, unknown
schema version, empty array or unmapped location returns `Invalid` before any
screen is created. Store exceptions and cancellation propagate to the caller.
A store can discard malformed records and report them as missing.

For automatic saves, keep one observer for the authenticated session. Start it
on the UI thread after launch routing. This example assumes account access is
already verified and the account owns this navigator.

```csharp
// App builds a NavigationHost for the same navigator.
app.Run<App>();
await Task.Yield();
await StartNavigationAsync(navigator, store, accountId, session);
var observer = navigator.ObserveCheckpoints(
    lifecycle, store, accountId, error => ReportSaveFailure(error));

// At logout on the UI thread, before switching accounts
await observer.DisposeAsync();
await store.WriteAsync(accountId, null, CancellationToken.None);
```

Inject `IApplicationLifecycle` as `lifecycle`. Observation writes the current
route prefix and subsequent settled changes. It skips an uninitialized host.
A type-only root clears the record. A slow write finishes before the newest
pending prefix is written. Activity changes retry failed writes, including
when Android pauses or iOS resigns active. A successful unchanged prefix is
skipped. The error callback runs on the UI thread and must not throw.
Use nonblocking storage with bounded I/O. Disposal drains pending writes,
including when the navigator itself is disposed. Cancel outstanding launch
reads on logout and discard the old navigator before starting another account.

For manual control, await `navigator.SaveCheckpointAsync(store, accountId, session)`
on the UI thread after navigation settles. Serialize manual saves and avoid mixing
them with an observer. Either approach needs an app-provided store. A suspended
app may never receive `Stopping` or finish a pending write. Keep the last complete
record readable if a replacement is interrupted.

Only the route prefix is saved, including query strings. Exclude secrets and
sensitive locations in your store. Recheck authorization for each destination.
Persist drafts, scroll positions and modal state separately if needed.

## Memory pressure and background work

Inject `IApplicationResources` alongside `IApplicationLifecycle` in a session
service. A pressure notification runs on the UI thread, can repeat, and leaves
visibility unchanged. Release disposable caches promptly. Use a short
background window for optional maintenance, for example pruning expired
thumbnails from a thread-safe disk cache.

```csharp
resources.MemoryPressure += Trim;
lifecycle.Changed += OnActivity;

void Trim(MemoryPressureLevel level)
{
    thumbnails.Clear();
    if (level == MemoryPressureLevel.Critical)
        previews.Clear();
}

async void OnActivity(ApplicationActivity state)
{
    if (state != ApplicationActivity.Background) return;
    try
    {
        await resources.RunWhileBackgroundedAsync(
            token => diskCache.PruneAsync(token), TimeSpan.FromSeconds(2));
    }
    catch (OperationCanceledException) { }
    catch (Exception error) { Log(error); }
}

// When the service detaches, remove both subscriptions.
// resources.MemoryPressure -= Trim;
// lifecycle.Changed -= OnActivity;
```

Call `RunWhileBackgroundedAsync` on the UI thread during `Background`.
It runs the delegate on the thread pool. Pass an optional third
`CancellationToken` to cancel early. Leaving background, stopping, reaching
the positive timeout or receiving critical pressure requests cancellation.
Critical pressure closes the window until the next background transition.
Calls outside an open window fail with `InvalidOperationException`. Work must
honor the token and avoid UI access. Keep cancellation handlers short and
nonthrowing. Observe the returned task, which completes when the delegate
exits. Shutdown does not await outstanding work.

When a background window closes, a throwing cancellation callback no longer
prevents delivery of the activity or memory pressure event. Synchronous
`Changed` and `MemoryPressure` subscribers run in subscription order even if
another subscriber throws. The host receives the error after notification.
Multiple failures are reported together as an `AggregateException`. Handle
errors in asynchronous callbacks within the callback itself.

The mobile runners forward UIKit memory warnings and Android low memory or
critical trim signals as `Critical`. Android also forwards lighter trim
signals as `Warning` and clears the runner's decoded image cache on either
level. UI hidden alone does not signal pressure. Delivery varies by OS
version. Update existing mobile runners together with the framework and
app package. Desktop runners do not emit these memory events.

This is cooperative, in-process work. There is no reserved OS execution
time, durable job scheduling or wakeup after termination. Suspension can
delay timers and UI continuations. Save important state before backgrounding.

### Memory the framework returns by itself

On Android and iOS the framework gives unused memory back to the system, so an
application does not need to call `GC.Collect`:

- Two seconds after the last UI update of a burst, such as a message feed that
  allocated at least 4 MB, garbage is collected on a background thread and freed
  allocator pages are returned. Most of it runs alongside the UI. The last step
  compacts the .NET heap and pauses managed code briefly (12 to 31 ms on a Pixel 7
  with 10,000 messages). It is skipped when updates have started again.
- Decoded images that no view shows any more are dropped. The encoded bytes stay with
  the application, so an image that scrolls back in is decoded again.
- The same happens after a `Critical` pressure notification, once every
  `MemoryPressure` handler has run and dropped its caches.

This lowers what the application holds while idle. It does not lower the peak during
the burst. Desktop platforms are unchanged.

## Modals and sheets

```csharp
var result = await navigator.PresentAsync<EditScreen, string>(new ModalOptions
{
    Style = ModalPresentationStyle.Sheet,
    Detents = [SheetDetent.Medium, SheetDetent.Large, SheetDetent.Fixed(240)],
    ShowGrabber = true,
    DismissOnDrag = true,
    CanDismiss = async () => await ConfirmDiscardAsync(),
});
await navigator.DismissAsync("saved"); // from the modal
```

A user dismissal completes the task with `default`. When `CanDismiss` is set, a
drag/Escape/Back dismissal asks it first and the modal stays up when it returns
false. `MaybeDismissAsync()` applies the same check from code. Presentation and
dismissal wait for native confirmation and recover after
`NativeConfirmationTimeout`, like push and pop.

Native presentation: iOS uses `UISheetPresentationController` (fixed heights need
iOS 16; earlier systems use the large detent), macOS a sheet window sized by the
selected detent (no drag between detents), Android a bottom sheet overlay (drag
from the top grip area). Windows, GTK and Skia show an in-window overlay. Sheet
content is laid out at the window size and the sheet shows its top part, so put
primary actions near the top.

## Back guards

```csharp
public ScreenOptions BuildOptions(BuildContext context) => new()
{
    PopGuard = async () => !_dirty.Value || await ConfirmDiscardAsync(),
};
```

A screen may instead implement `IPopGuard`. While the top screen has a guard, the
iOS swipe-back and Android system/predictive back no longer pop natively; they
ask the guard and pop only when it returns true. The header Back button behaves
the same on every platform. `PopAsync` from code is not guarded; use
`MaybePopAsync` to apply the guard.
