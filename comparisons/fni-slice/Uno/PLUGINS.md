# Plugins: Uno

"Works on" means verified by a real run. "untested" means it compiles and is wired in, but the feature was not exercised on the simulator or emulator. Only the startup read of the saved language and the Landing screen were exercised.

| Capability | Package (id + version) or approach | Works on iOS | Works on Android | Lines of own code | Notes |
|---|---|---|---|---|---|
| Auth (Cognito) | Shared `IAuthService` (`Amazon.Extensions.CognitoAuthentication` 3.1.5 via Shared). Fake service used when `FNI_POOL_ID` is unset | untested | untested | 0 | Compiles. The fake login path needs a tap on the Login screen, which was not exercised. |
| Secure storage | Own code. iOS: Keychain via `Security` bindings in `Platforms/iOS/Native.ios.cs`. Android: `Xamarin.AndroidX.Security.SecurityCrypto` 1.1.0.3 (`EncryptedSharedPreferences`) in `Platforms/Android/Native.android.cs` | untested | untested | about 25 (iOS), about 15 (Android) | Android: 20 CS0618 deprecation warnings from AndroidX (still functional). Uno's `PasswordVault` was not used. |
| Preferences | `Windows.Storage.ApplicationData.LocalSettings` (Uno WinRT API, no extra package) | read at startup: yes. write: untested | read at startup: yes. write: untested | 14 (`Services/SettingsStore.cs`) | Startup reads `lang` through this path on both platforms without error. |
| Photo picker | `Windows.Storage.Pickers.FileOpenPicker` (Uno WinRT API, no extra package) | untested | untested | 0 (inside HomePage) | Uno documents mobile support. Not exercised. |
| Share sheet | Own code. iOS: `UIActivityViewController`. Android: `ACTION_SEND` chooser. `DataTransferManager` was not used | untested | untested | about 20 (iOS), about 10 (Android) | Uno's `DataTransferManager` was not checked at runtime, so own code was used. |
| Open maps | `Windows.System.Launcher.LaunchUriAsync` (Uno WinRT API). iOS: `http://maps.apple.com/?ll=`. Android: `geo:` URI | untested | untested | 0 (inside `Services/Launchers.cs`) | Fallback if no app handles the URI is whatever the OS does. |
| Toast | Own XAML: a `Border` with a `DispatcherTimer` (2 s) on the details page. No plugin | untested | untested | about 10 (inside GameDetailsPage) | Snackbar, not a native toast. |
| SVG icons | Not used. Slice uses PNG. Uno's `Svg` UnoFeature (Uno.WinUI.Svg) exists | n/a | n/a | 0 | Not measured. |
| Firebase (messaging/analytics) | Not in slice. Plugin.Firebase is MAUI-only. Native bindings exist: `Xamarin.Firebase.Messaging` (Android). iOS binding not checked | none usable as a Uno plugin | Android binding only, not used | 0 | Report only. |
| Google Mobile Ads | Not in slice. Native bindings exist: `Xamarin.GooglePlayServices.Ads` (Android), `Xamarin.Google.iOS.MobileAds` (iOS). No Uno wrapper found | n/a | n/a | 0 | Report only. |
| PDF view | Not in slice. `Syncfusion.Maui.PdfViewer` is MAUI-only. No Uno package found under the IDs checked | none found | none found | 0 | Report only. |
| Hive (local DB) | Not in slice. Hive is a Dart/Flutter package. .NET equivalents: `sqlite-net-pcl`, `LiteDB` (both on NuGet) | n/a | n/a | 0 | Report only. |
| Wheel date/time pickers | Not in slice. No Uno package found | none found | none found | 0 | Report only. |
| File picker | `FileOpenPicker` (same as the photo picker row) | untested | untested | 0 | Report only. |
| Localization generator | `Uno.Extensions.Localization` (UnoFeature `Localization`, NuGet exists) | n/a | n/a | 0 | Not used. Slice uses the shared `Strings` table. |

## Notes

- NuGet search (`azuresearch`) was unreachable from this environment. Package existence was checked against the NuGet flat-container index. Report-only rows name candidates found that way. Nothing was added to the project for them.
- "Lines of own code" counts whole platform files where a file contains only one capability. Services and pages are counted as the capability's own code.
