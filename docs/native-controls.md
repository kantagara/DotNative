# Pickers, date pickers, dialogs and web views

These controls are drawn by the operating system. DotNative only sends their
state and receives the user's choices.

| Control | macOS | iOS | Android | GTK (Linux) | WinUI | Skia |
| --- | --- | --- | --- | --- | --- | --- |
| `Picker` | NSPopUpButton | UIButton menu / UIPickerView (wheel) | Spinner (dropdown / dialog) | empty placeholder | empty placeholder | basic field |
| `DatePicker` | NSDatePicker | UIDatePicker compact / inline / wheels | field button + DatePickerDialog / TimePickerDialog | empty placeholder | empty placeholder | basic field |
| `Dialogs` | NSAlert sheet | UIAlertController (popover on iPad) | AlertDialog | not presented | not presented | not presented |
| `WebView` | WKWebView | WKWebView | android.webkit.WebView | empty placeholder | empty placeholder | unsupported |

"empty placeholder" means the node takes part in layout but shows nothing and
reports no events. The engine accepts every command on every platform, so the
same app runs everywhere.
On platforms that cannot show dialogs, the dialog functions resolve as cancelled once
`Dialogs.PresentationTimeout` passes (default 5 seconds).

## Picker

```csharp
new Picker(["Small", "Medium", "Large"], size, i => SetState(() => size = i))
{
    Placeholder = "Choose a size",       // shown while SelectedIndex is -1
    Presentation = PickerStyle.Menu,     // or PickerStyle.Wheel
}
```

The picker is controlled. The native control always shows `SelectedIndex`. A
user choice calls `OnChanged` with the chosen index. If the app ignores the
choice, the next render puts the previous selection back. `Wheel` uses
UIPickerView on iOS and a dialog-mode Spinner on Android. Other platforms use
their menu style for `Wheel`.

## DatePicker

```csharp
DatePicker.ForDate(day, d => SetState(() => day = d), minimum: today)
DatePicker.ForTime(alarm, t => SetState(() => alarm = t))
DatePicker.ForDateTime(meeting, m => SetState(() => meeting = m)) with { Presentation = DatePickerStyle.Inline }
```

- `ForDate` uses `DateOnly`. The native picker shows the calendar date in UTC,
  so no time-zone shift can move the day.
- `ForTime` uses `TimeOnly` with minute precision.
- `ForDateTime` uses `DateTimeOffset`. The user picks in the device's local time
  zone. The callback always receives a UTC offset (`+00:00`).

`Presentation` can be `Automatic`, `Inline` or `Wheels`:
- iOS: `Automatic` is the compact UIDatePicker, `Inline` the calendar, `Wheels` the wheels.
- macOS: `Inline` is the graphical calendar or clock; the other two use the text-field stepper.
- Android: always a field-like button that opens `DatePickerDialog` or
  `TimePickerDialog`. In `DateTime` mode the date dialog is followed by the time dialog.

## Dialogs

```csharp
await Dialogs.Alert("Saved", "Your profile was updated.");
bool delete = await Dialogs.Confirm("Delete file?", "This cannot be undone.", accept: "Delete", destructive: true);
string? name = await Dialogs.Prompt("Rename", initialText: current, placeholder: "Name");
DialogButton? choice = await Dialogs.ActionSheet("Share", null,
    [new("Copy link"), new("Delete", DialogButtonRole.Destructive), new("Cancel", DialogButtonRole.Cancel)],
    anchorKey: "share-button");
```

Call these on the UI thread while a `RenderHost` is running. Each call returns
when the user picks a button.

Cancelling:
- The cancel button, Escape, or tapping outside an action sheet counts as cancel.
  `Confirm` returns `false`, `Prompt` returns `null`, `ActionSheet` returns
  `null`, and `Show` returns a result with `IsCancelled = true`.
- If the `CancellationToken` fires, the native dialog is closed and the task is
  cancelled.

Timeout recovery: this uses the same approach as
`Navigator.NativeConfirmationTimeout`. The platform must confirm that it
presented the dialog within `Dialogs.PresentationTimeout`. If it does not, the
call resolves as cancelled and a dismiss request is sent, so a lost platform
callback cannot block the app. After the dialog is shown, the wait for the user
has no time limit.

On iPad, action sheets need an anchor. `anchorKey` names a node by its `Key`. If
there is no anchor, the sheet is centered on the root view.

## WebView

```csharp
var web = new WebViewController();
new WebView(new Uri("https://example.com/docs"))
{
    Controller = web,
    AllowedHosts = ["example.com", "*.example.com"],
    OnNavigationBlocked = uri => uri.Host == "partner.test",    // true = load it once
    OnMessage = message => Console.WriteLine(message),          // window.dotnative.postMessage("hi")
    OnNavigationFinished = uri => title = uri.ToString(),
}.Layout(new(Grow: 1))

string json = await web.EvaluateJavaScriptAsync("document.title"); // "\"Docs\""
```

- Sources: `new WebView(Uri)` for `http`/`https` URLs. `WebView.FromHtml(html, baseUrl)`
  for an HTML string. The page loads again only when the URL or HTML changes.
- Navigation policy: with `AllowedHosts` set, main-frame navigation is allowed
  only to:
  - hosts that exactly match an entry;
  - subdomains of an entry written as `*.domain` (the bare domain does not match);
  - `about:` and `data:` documents;
  - the app's own source.

  Other navigations are cancelled in native code first. Then
  `OnNavigationBlocked` runs. If it returns `true`, the URL is loaded once. A
  redirect from that URL is checked again. Without `AllowedHosts`, every
  navigation is allowed.
- Events: `OnNavigationStarted`, `OnNavigationFinished`, `OnNavigationFailed` and
  `OnUrlChanged`. `OnUrlChanged` also reports history API changes on WebKit and Android.
- Scripts: `EvaluateJavaScriptAsync` returns the JSON form of the result. An
  `undefined` result becomes `null`. Promises are not awaited. On WebKit, script
  exceptions fault the task. Android cannot report script exceptions, so it
  returns `null`. The request fails if the view is removed, or after
  `WebViewController.ScriptTimeout` (default 30 s).
- Messages from JavaScript to C#: when `OnMessage` is set, pages get
  `window.<BridgeName>.postMessage(string)`. `BridgeName` defaults to `dotnative`.
  The bridge exposes only this one function:
  - Apple: a `WKScriptMessageHandler`. Messages are accepted only from the main frame.
  - Android: `addJavascriptInterface` with a dedicated object whose only
    `@JavascriptInterface` method is `postMessage(String)`.

  Messages are delivered only while the current page has an `http`/`https` URL
  with a well-formed host (no backslash, control character, whitespace or
  userinfo) that `AllowedHosts` allows; without `AllowedHosts`, any such page
  qualifies. `about:` and `data:` documents never get the bridge, restricted
  or not. A page from `WebView.FromHtml(html)` without a base URL has the URL
  `about:blank`, so its messages would be dropped. DotNative therefore rejects
  that combination: building or mounting a `WebView` made by `FromHtml` without
  a base URL that has `OnMessage` set throws `ArgumentException` ("WebView.FromHtml
  with OnMessage requires an http(s) base URL ..."), whatever order the
  properties were set in. Pass an `http`/`https` base URL
  (`FromHtml(html, new Uri("https://app.local/"))`). URL web views and `FromHtml`
  without `OnMessage` are not affected. If `AllowedHosts` is set, the base URL's
  host must also be allowed; this is not checked in C#, and the native side
  silently denies the bridge otherwise. Never put secrets on a page that loads
  untrusted scripts.
- `JavaScriptEnabled = false` turns scripting off.
- Android web views never get file or content access.
- WebKit apps must link `WebKit.framework`. The CLI adds it to Apple link lists.
- The Skia renderer does not support `WebView`. It lays out an empty box.
  GTK and WinUI also show an empty box. A WebKitGTK/WebView2 backend can later
  plug in through `PlatformView`.

## Platform notes and limits

- The navigation policy checks main-frame navigations only. Subframes load
  normally.
- Android:
  - A picker with no selection shows the placeholder as a dimmed row that is
    hidden from the option list.
  - A bridge name change reaches a page only after its next load.
  - `loadUrl` skips the navigation check, so the app's own source loads are
    never blocked.
- iOS: if the app ignores a change and keeps the old value, wheel pickers and
  date pickers keep showing the user's value until the next state change. Menu
  pickers revert immediately.
- macOS: the wheel picker style uses the popup. Dialog anchors are ignored.
- Web views inside recycled virtual-list rows keep their original node ID for
  policy checks.

## Wire protocol

Opcodes 65–73, node kinds 18–20 and event kinds 47–55 are specified in
[protocol.md](protocol.md#pickers-date-pickers-dialogs-and-web-views).
