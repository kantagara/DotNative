# Plugins: Avalonia (FNI Slice)

Only the Landing screen was launched on both platforms. Every other capability below was written and compiles, but was **not exercised** on a device or simulator, so "works on" is "untested" unless stated otherwise.

"Lines of own code" counts the platform-specific capability code in the heads (`IosPlatformServices.cs`, `AndroidPlatformServices.cs`). Head bootstrap files (`Program.cs`, `AppDelegate.cs`, `MainActivity.cs`) are excluded. Per-capability numbers are approximate.

| Capability | Package (id + version) or "own code" or "stub" | Works on iOS | Works on Android | Lines of own code | Notes |
|---|---|---|---|---|---|
| Auth (Cognito) | Shared library: `Amazon.Extensions.CognitoAuthentication` 3.1.5 (via `Shared/`, not per app). Offline `FakeAuthService` is the default. | untested | untested | 0 | Fake path (`demo@fni.app` / `demo1234`) is what runs without `FNI_POOL_ID`/`FNI_CLIENT_ID`. Cognito path compiles through Shared but was not exercised. |
| Secure storage | iOS: own code (Keychain via `Security` binding, `SecKeyChain`). Android: `Xamarin.AndroidX.Security.SecurityCrypto` 1.1.0.3 (`EncryptedSharedPreferences`). | untested | untested | iOS about 35, Android about 25 | Android's library is a community binding of AndroidX. Its `EncryptedSharedPreferences` is deprecated upstream, so the build shows CS0618 warnings. |
| Preferences | own code: `NSUserDefaults` (iOS), `SharedPreferences` (Android) | untested | untested | iOS about 10, Android about 15 | Keys: `lang`, `notifications`. |
| Photo picker | Avalonia built-in `IStorageProvider.OpenFilePickerAsync` (ships in Avalonia.iOS and Avalonia.Android 11.3.23) | untested | untested | 0 | Not a plugin. Picked image is shown via `Bitmap` in `ProfileTabView.axaml.cs`. |
| Share sheet | own code: `UIActivityViewController` (iOS), `ACTION_SEND` chooser (Android) | untested | untested | iOS about 9, Android about 7 | Text is `"<title> — <place>"`. |
| Open maps | own code: `https://maps.apple.com/?ll=...` via `UIApplication.OpenUrl` (iOS), `geo:` intent (Android) | untested | untested | iOS about 8, Android about 12 | Returns false when no app handles it, which shows the "Not available" toast. |
| Toast | own code, in Avalonia: overlay `Border` in `ShellView.axaml` | untested | untested | 0 | In-app snackbar, not a native toast. The same code runs on both platforms. |
| SVG icons | report only: `Avalonia.Svg.Skia` 11.3.0 (found on NuGet, not added) | n/a | n/a | 0 | Slice uses PNG. Not wired in. |
| Firebase (messaging, analytics) | none found | n/a | n/a | 0 | NuGet search for Avalonia returned no Firebase package. |
| Google Mobile Ads | none found | n/a | n/a | 0 | NuGet search for Avalonia returned no matching package. |
| PDF view | not added. Candidates on NuGet: `Avalonia.Controls.PdfViewer` 12.0.1, `AvaloniaDotPdfiumViewer` 4.1.0.7 | n/a | n/a | 0 | Not verified against Avalonia 11.3. |
| Hive (local DB) | not researched in this slice | n/a | n/a | 0 | Hive is a Dart package. No Avalonia equivalent was checked. |
| Wheel date/time pickers | none found | n/a | n/a | 0 | Avalonia has built-in `DatePicker` and `TimePicker`, but not the wheel style. |
| File picker | Avalonia built-in `IStorageProvider` (same as the photo picker) | untested | untested | 0 | Not a plugin. |
| Localization generator | not researched | n/a | n/a | 0 | Strings come from `Shared/Strings.cs` instead. |
