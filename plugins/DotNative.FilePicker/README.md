# DotNative.FilePicker

A source-based channel plugin for Android, iOS, macOS, Windows, and Linux. It uses `ACTION_OPEN_DOCUMENT` on Android, `UIDocumentPickerViewController` on iOS, AppKit `NSOpenPanel` on macOS, Windows `IFileOpenDialog`, and GTK4 `GtkFileChooserNative` on Linux. Files are exposed as scoped, read-only streams; the core renderer has no file-picker-specific code.

```csharp
using DotNative.FilePicker;

builder.Services.AddFilePicker();
```

Inject `IFilePicker` into a screen or service after referencing this package:

```csharp
await using var file = await picker.PickAsync(cancellationToken);
if (file is null)
    return; // The user dismissed the picker.

await using var input = await file.OpenReadAsync(cancellationToken);
var buffer = new byte[4096];
var count = await input.ReadAsync(buffer, cancellationToken);
```

`PickedFile` exposes `Name` and nullable `Length`. It does not expose a device path: Android document providers return URIs, and a path on a phone is not a path on the remote development host. Dispose files and streams with `await using`. Reads are asynchronous, sequential and limited to 64 KiB per channel request. An in-flight read completes before cancellation is observed on a subsequent operation, so returned bytes are never silently discarded.

The system picker grants access to the selected document. This plugin does not request broad filesystem permission or persist access across sessions. iOS security-scoped access and native streams are released explicitly or when the session ends. Native file I/O runs on a worker queue; presentation and replies use the platform main thread.

User dismissal returns `null`. Cancellation via the supplied token throws `OperationCanceledException`. Missing plugins, inaccessible documents and unavailable presenters produce `PluginException` with a stable `Code`. The application should display those errors; an access denial does not abort the Rust engine.

## Building

The package includes native sources, a `dotnative/plugin.json` manifest and `buildTransitive` targets. The CLI discovers package plugins from restored `project.assets.json` and selects platform sources for the target. DotNative.App compiles/stages transitive inputs during publish. Repository previews also discover source `ProjectReference`s. No per-app source edits are needed for implementation selection.

## Typed contract

The wire protocol is declared once in `FilePickerContract.cs` (`IFilePickerApi`, channel `dotnative.file-picker` v1) and the managed client and every native protocol are generated from it. The method names and argument/result shapes are the original protocol (`pick`, `cancelPick`, `openRead`, `read`, `closeStream`, `releaseFile`), so native and managed code of different releases stay compatible; a native without the generated `dotnative.file-picker#contract` meta channel is treated as a legacy implementation. Every method is asynchronous, and none takes a `CancellationToken`: `PickAsync` keeps waiting for its result after cancellation (a file chosen while `cancelPick` is in flight is released), and reads are never abandoned in flight.

The platform implementations (`Platform/*/FilePickerPlugin.*`) implement the generated `FilePickerApi` and register it with `FilePickerApiChannel.register` / `RegisterFilePickerApi`. After changing the contract, regenerate `Platform/*/<Plugin>.Contracts.g.*` and `dotnative/contracts.lock`:

```sh
dotnet run --project tools/DotNative.Cli -- plugin generate --project plugins/DotNative.FilePicker
```

The build fails with `DNCH100` while they are stale (`plugin generate --check` verifies without writing). Native errors surface as `NativeChannelException` (a `PluginException`) with the native code.

Use `await picker.PickManyAsync(cancellationToken)` for one multi-select dialog. Dismissal returns an empty list. A cancelled token throws. Dispose each returned file independently, including files you skip.

```csharp
var files = await picker.PickManyAsync(cancellationToken);
try
{
    foreach (var file in files)
    {
        await using var stream = await file.OpenReadAsync(cancellationToken);
        Console.WriteLine(file.Name);
    }
}
finally
{
    await Task.WhenAll(files.Select(file => file.DisposeAsync().AsTask()));
}
```

The typed contract hash changed. Rebuild native hosts and managed code together. The original `PickAsync` call and single-selection message are unchanged. Scoped reads do not filter by type or persist grants. Desktop path filters are described below. Windows uses a modal native dialog; cancellation cannot dismiss that dialog until it returns. Linux requires an active GTK4 window and local filesystem selection. An unavailable presenter, non-local document provider, or native access failure is returned as a `PluginException`, never as an empty successful selection. Native source edits require restarting `dotnative run`; C# UI edits use the existing hot reload session.

| Platform | Picker | File access | Verification |
| --- | --- | --- | --- |
| Android | System document provider | Provider URI, scoped for the operation | Existing Android plugin fixture; device/OEM behavior may vary |
| iOS | Document picker | Security-scoped URL and coordinated reads | Existing iOS source/build path; physical-device behavior needs separate validation |
| macOS | AppKit `NSOpenPanel` and `NSSavePanel` sheets | Security-scoped URL and coordinated reads | Apple Silicon app preview selected a fixture and read its bytes through the managed stream |
| Windows | Modal `IFileOpenDialog` and `IFileSaveDialog` | Local path, scoped stream | Windows 11 ARM64 native harness selected a fixture, read it through the plugin handlers, and released the stream; Rust renderer and WinUI NativeAOT renderer built and started, but the VM did not expose the modal dialog to UI automation |
| Linux | GTK4 `GtkFileChooserNative` | Local path, scoped stream | Debian 12 ARM64 GTK4 4.8.3 Xvfb app preview selected a fixture and read its bytes through the NativeAOT DevHost; NuGet manifest discovery and native archive build passed |

## Experimental browser adapter

The browser-wasm package target copies the ES module into wwwroot.
Register it before starting the app so the file dialog opens synchronously
inside the user's click or key event.

```js
import * as picker from "./dotnative.file-picker.js";
runtime.setModuleImports("dotnative.file-picker", picker);
```

Use the same AddFilePicker registration, PickAsync and OpenReadAsync as
on desktop. The browser supplies a File without its local path. Reads use
Blob.slice in chunks of at most 64 KiB. Dispose both the file and its streams.
Only one selection can be active. Cancelling a token releases the pending
request and ignores late results. Browsers control dismissal of their own
dialog. Use a browser supporting the file input cancel event.

### Local paths on desktop

On macOS, Windows and Linux, use `await picker.PickFilePathAsync(token)` for an existing local file or `await picker.PickFolderAsync(token)` for an existing directory. Dismissing either dialog returns null. These methods do not create a stream handle or persist access grants. Providers without local path support throw `NotSupportedException`. Use `PickAsync` or `PickManyAsync` for portable, scoped reads.

For filtered Open and Save As on the three desktops, pass extensions without
dots or wildcards. The suggested name is a single file name.

```csharp
var source = await picker.PickFilteredFilePathAsync(["cs", "csproj"], token);
var destination = await picker.PickSaveFilePathAsync("Notes.txt", ["txt"], token);
```

Both methods return a local path or null on dismissal. Save As displays the
system dialog without creating or overwriting the destination. Show any
write error to the user and preserve the draft. Do not append an extension
after the overwrite prompt. Filters guide the native dialog. Validate the
selected format before writing. A provider without desktop support can throw
`NotSupportedException`. Cancellation on Windows may wait for the modal dialog
to close. Upgrade the managed package and rebuild its native plugin together.
