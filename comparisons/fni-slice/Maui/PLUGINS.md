# Plugins (.NET MAUI)

"Works on" is only marked yes where the feature was exercised at runtime. This run
only launched the app to Landing on both platforms, so every capability below is
either "untested" (it compiles and is wired up) or "stub".

| Capability | Package (id + version) or "own code" / "stub" | Works on iOS | Works on Android | Lines of own code | Notes |
|---|---|---|---|---|---|
| Auth (Cognito) | Shared: `Amazon.Extensions.CognitoAuthentication` 3.1.5 via `FniSlice.Shared` (same in all frameworks) | untested | untested | 78 (`ViewModels/LoginViewModel.cs`, includes the UI state) | Fake auth used (no `FNI_POOL_ID` set). The Cognito call itself lives in Shared. |
| Secure storage | MAUI Essentials `SecureStorage` (in `Microsoft.Maui.Controls` 10.0.110) | untested | untested | 10 (`Services/PlatformStores.cs`, `MauiSecureStore`) | Token key `token`. |
| Preferences | MAUI Essentials `Preferences` (in `Microsoft.Maui.Controls` 10.0.110) | untested | untested | 7 (`Services/PlatformStores.cs`, `MauiKeyValueStore`) | Keys `lang` and `notifications`. |
| Photo picker | MAUI Essentials `MediaPicker.PickPhotosAsync` (in `Microsoft.Maui.Controls` 10.0.110) | untested | untested | 10 (`ViewModels/ProfileViewModel.cs`) | Picked photo is kept in memory only, not persisted. |
| Share sheet | MAUI Essentials `Share.Default.RequestAsync` (in `Microsoft.Maui.Controls` 10.0.110) | untested | untested | 12 (`ViewModels/GameDetailsViewModel.cs`) | Text is `"<title> — <place>"`. |
| Open maps | MAUI Essentials `Map.Default.OpenAsync` (in `Microsoft.Maui.Controls` 10.0.110) | untested | untested | 10 (`ViewModels/GameDetailsViewModel.cs`) | Opens the platform maps app at lat/lon. |
| Toast | `CommunityToolkit.Maui` 16.0.0 (`Toast.Make`), registered with `UseMauiCommunityToolkit()` | untested | untested | 3 (`GameDetailsViewModel.cs` plus one line in `MauiProgram.cs`) | 17.0.0 needs net11 and does not restore for net10, so 16.0.0 is used. |
| SVG icons | stub: not used, slice uses PNG | n/a | n/a | 0 | MAUI has no built-in in-app SVG image control. Candidate found on NuGet but not used: `SkiaSharp.Extended.UI.Maui` 3.1.0-preview.3 (prerelease). |
| Firebase (messaging/analytics) | report only: `Plugin.Firebase` 4.2.1 (messaging), `Plugin.Firebase.Analytics` 4.0.0 (analytics). Not added. | n/a | n/a | 0 | Found on NuGet; not evaluated. |
| Google Mobile Ads | report only: `Plugin.MauiMTAdmob` 3.1.1 (community). Not added. | n/a | n/a | 0 | Found on NuGet; not evaluated. `Xamarin.GooglePlayServices.Ads` 125.5.0 is an Android-only binding. |
| PDF view | report only: `Syncfusion.Maui.PdfViewer` 35.2.17 (commercial license). Not added. | n/a | n/a | 0 | Found on NuGet; not evaluated. |
| Hive (local DB) | report only: none found. No `Hive` or `Hive.NET` package on NuGet. Nearest: `sqlite-net-pcl` 1.11.285. | n/a | n/a | 0 | Not added. |
| Wheel date/time pickers | report only: `Syncfusion.Maui.Inputs` 35.2.17 (commercial; has date/time pickers). Wheel style not verified. Not added. | n/a | n/a | 0 | Not added. |
| File picker | MAUI Essentials `FilePicker` (built in, no package) | n/a | n/a | 0 | Not used by the slice. |
| Localization generator | none needed: all UI text comes from `Shared/Strings.cs` | n/a | n/a | 0 | No generator package evaluated. |

NuGet search API was unreachable from this machine, so candidates were checked by exact id
on the flat-container index. Versions are the latest listed there, not verified for
compatibility beyond what restore reported.

## Rework (parity pass)

- Share: `Share.Default.RequestAsync` (MAUI Essentials). Untested on device.
- Open maps: `Map.Default.OpenAsync` from the "See on map" link. Untested on device.
- Photo picker: `MediaPicker.Default.PickPhotoAsync` on the profile avatar. Untested on device.
- Secure storage: `SecureStorage` for the session token. Untested on device.
- Preferences: `Preferences` for language and dark mode. Untested on device.
- Toast: CommunityToolkit.Maui 16.0.0, used for the demo messages.
- Browser (Terms and Privacy): not used, no URL exists in the shared data.
