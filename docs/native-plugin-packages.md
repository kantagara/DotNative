# Native plugin packages

Each package provides a C# API and a DotNative native or managed implementation
in its own repository. Source and metadata use DotNative channels.

A package whose channel is a typed contract (the bundled `DotNative.FilePicker` is one)
ships the generated `Platform/*/<Plugin>.Contracts.g.swift|kt|hpp` files in its native sources and
`dotnative/contracts.lock` next to `dotnative/plugin.json`; the C# client is generated when
the package is built, so a consumer needs nothing extra. See
[plugin channels](plugin-channels.md) and [plugin authoring](plugin-authoring.md#write-a-typed-channel).

| Package | Current support |
| --- | --- |
| [DotNative.Hive](https://github.com/kantagara/DotNative.Hive) | Managed local boxes with optional encryption. Keep keys in SecureStorage |
| [DotNative.Paths](https://github.com/kantagara/DotNative.Paths) | Public; desktop implementation |
| [DotNative.Preferences](https://github.com/kantagara/DotNative.Preferences) | Android SharedPreferences, Apple UserDefaults, desktop file storage |
| [DotNative.Launcher](https://github.com/kantagara/DotNative.Launcher) | Public; desktop implementation |
| [DotNative.ImagePicker](https://github.com/kantagara/DotNative.ImagePicker) | Public; wraps FilePicker and validates raster extensions |
| [DotNative.SecureStorage](https://github.com/kantagara/DotNative.SecureStorage) | Android DataStore with Tink and Keystore, Apple Keychain, Windows Credential Manager, Linux Secret Service |
| [DotNative.Permissions](https://github.com/kantagara/DotNative.Permissions) | Public; Android/iOS camera, microphone, location, notifications |
| [DotNative.Connectivity](https://github.com/kantagara/DotNative.Connectivity) | Public; desktop implementation |
| [DotNative.DeviceInfo](https://github.com/kantagara/DotNative.DeviceInfo) | Public; iOS major version only |
| [DotNative.PackageInfo](https://github.com/kantagara/DotNative.PackageInfo) | Public; managed assembly metadata |
| [DotNative.WebView](https://github.com/kantagara/DotNative.WebView) | Public; Android, iOS, macOS top-level surface |
| [DotNative.InAppWebView](https://github.com/kantagara/DotNative.InAppWebView) | Public; Android, iOS, macOS top-level surface with cookies and HTML loading |
| [DotNative.Camera](https://github.com/kantagara/DotNative.Camera) | Public; Android/iOS one-shot photo capture |
| [DotNative.Geolocator](https://github.com/kantagara/DotNative.Geolocator) | Public; Android/iOS one-shot foreground location |
| [DotNative.LocalAuth](https://github.com/kantagara/DotNative.LocalAuth) | Public; Android device credential, iOS/macOS LocalAuthentication |
| [DotNative.Share](https://github.com/kantagara/DotNative.Share) | Public; Android, iOS, macOS text sharing |
| [DotNative.FilePicker](https://github.com/kantagara/DotNative.FilePicker) | Public; five-platform native picker |
| [DotNative.VideoPlayer](https://github.com/kantagara/DotNative.VideoPlayer) | Public; Android/iOS top-level playback |
| [DotNative.LocalNotifications](https://github.com/kantagara/DotNative.LocalNotifications) | Public; Android/iOS immediate text notifications |
| [DotNative.LocalDatabase](https://github.com/kantagara/DotNative.LocalDatabase) | Public; desktop SQLite |
| [DotNative.Sensors](https://github.com/kantagara/DotNative.Sensors) | Public; Android/iOS accelerometer and gyroscope streams |
| [DotNative.Cognito](https://github.com/kantagara/DotNative.Cognito) | Public; Cognito hosted UI, PKCE and token exchange. iOS authentication session, Android browser redirect |

Native view embedding remains a separate renderer milestone. Current WebView
and video packages use top-level surfaces; camera supports one-shot capture.
See each repository for platform limits, permissions and build evidence.

## Automatic application initialization

A configured plugin may register an `IApplicationInitializer` using
`TryAddEnumerable(ServiceDescriptor.Singleton<IApplicationInitializer, ...>())`.
`Build()` resolves the initializer graph. `Run<T>()` mounts the first frame and
starts each initializer once without blocking the native UI event loop. Each
receives the application's stopping token. A failed initializer is logged and
does not prevent the other initializers from starting; the aggregate completion
and error state remain available through `DotNativeApplication.Initialization`.

`DisposeAsync()` cancels startup and awaits completion before disposing the
service provider. Synchronous disposal rejects a still-running initializer, so
async work cannot use already-disposed dependencies. Configured Firebase and
AdMob registration use this lifecycle; consumers need no manual service lookup
or SDK startup block.

## FilePicker in RC6 development builds

Reference the bundled DotNative.FilePicker project, import `DotNative.FilePicker`, call `builder.Services.AddFilePicker()` before building the app and inject `IFilePicker`. On macOS, Windows and Linux, open a local project file or choose a working directory.

```csharp
async Task<string?> ChooseAsync(IFilePicker picker, bool folder, CancellationToken token)
{
    return folder
        ? await picker.PickFolderAsync(token)
        : await picker.PickFilePathAsync(token);
}
```

Dismissal returns null. A path grants no permanent permission. Windows uses a modal dialog, so cancellation may complete only after it closes. Use `PickAsync` for portable reads. `PickManyAsync` returns an empty list on dismissal. Dispose every selected handle, even if reading an earlier file fails.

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


```csharp
var files = await picker.PickManyAsync(token);
try
{
    foreach (var file in files)
    {
        await using var stream = await file.OpenReadAsync();
        await stream.CopyToAsync(Stream.Null, token);
    }
}
finally
{
    foreach (var file in files)
        await file.DisposeAsync();
}
```
