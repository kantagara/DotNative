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
