# FNI Slice: .NET MAUI notes

## Versions

- .NET SDK 10.0.405, MAUI workload manifest 10.0.110 (`Microsoft.Maui.Controls` 10.0.110 via `$(MauiVersion)`).
- `CommunityToolkit.Maui` 16.0.0 (17.0.0 needs net11 and does not restore for net10.0-ios/android).
- Shared library: `FniSlice.Shared` (net10.0), with `Amazon.Extensions.CognitoAuthentication` 3.1.5 from Shared.
- Targets: `net10.0-ios` (min iOS 16.0) and `net10.0-android` (min API 30). Package id `com.fnislice.maui`.

## Build

Run from the repository root (the `Shared` folder must sit at `comparisons/fni-slice/Shared`):

```
export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:$PATH
dotnet build comparisons/fni-slice/Maui -c Release -f net10.0-ios -p:RuntimeIdentifier=iossimulator-arm64
dotnet build comparisons/fni-slice/Maui -c Release -f net10.0-android -p:RuntimeIdentifier=android-arm64
```

The project reads the shared library folder from the `FniSharedDir` property (default `..\Shared`). It was
only overridden for one build run, where `Shared` was copied outside the repo tree, so the default is what
the repo uses.

Build the two targets one after the other, not in parallel.

## AOT mode

Default MAUI Release mode, not PublishAot. The `Release` build runs the MAUI iOS AOT and linker steps (the
iOS build AOT-compiles the Amazon SDK assemblies, which is slow, about 4 to 10 minutes on this machine
with other builds running). NativeAOT was not tried. Trimming is the MAUI Release default; the Shared
library is marked `IsTrimmable` and `IsAotCompatible`, but the AWS SDK emits warnings for both.

## Layout

- `App.xaml(.cs)`: bootstrap, startup check of the stored token (`token`), Landing or Home root.
- `Services/AppState.cs`: language (`lang` in Preferences, default `en`), Shared service wiring.
- `Services/PlatformStores.cs`: `IKeyValueStore` on `Preferences`, `ISecureStore` on `SecureStorage`.
- `Views/*.xaml(.cs)`: Landing, Login, Games, Chats, Profile, Game details. `Views/HomePage.cs` is the tabbed host.
- `ViewModels/*.cs`: login state, game list and filter, chat search, profile, game details actions.
- Strings come only from `Shared/Strings.cs` (no MAUI localization).

## Behaviour

- Landing shows "FNI Slice", the football icon, "Log in" and the language button. The language button toggles
  en/sr and saves `lang`. `StartupProbe.MarkFirstFrame()` is called from Landing's and Games' `OnAppearing`
  (the first call wins, and Home is the first screen when a token exists).
- Login: email and password (masked, email keyboard), busy indicator while signing in, error text from
  `login_failed`. On success the token goes to `SecureStorage` and the window is replaced by Home (no back
  to Login).
- Home: a TabbedPage with Games, Chats and Profile tabs, inside a NavigationPage so Game details can push.
- Games: sport chips (All plus 12 sports, single select) above a `CollectionView` of all 2,000 games, filtered
  by sport. Tapping a row pushes Game details.
- Game details: all fields from the spec. "Open in Maps" uses `Map.Default`, "Share" uses `Share.Default`
  with `"<title> — <place>"`, "Join" shows a toast "Joined" and increments the on-screen count only.
- Chats: `SearchBar` filters `Fixtures.Chats` by name, case-insensitive, on every keystroke.
- Profile: initials or the picked photo (`MediaPicker.PickPhotosAsync`, one photo), name, email,
  "Notifications" switch saved as `notifications` (default off), "Log out" deletes `token` and replaces
  the window with Landing.

## Stubs and gaps

- None of the spec's features are stubbed.
- The picked profile photo is kept in memory for the app session only (not persisted across launches).
- Join does not check capacity; the spec says only the on-screen count changes.
- Map, Share and Toast work through MAUI Essentials and CommunityToolkit, so they were compiled but not
  exercised at runtime in this run (only Landing was launched).
- The Shared `Auth` (Cognito) path was not exercised at runtime; the fake auth path is wired and compiles.

## Launch

- iOS simulator (iPhone 17 Pro): installed and launched; Landing renders (app name, football image, Log in, Language button). Stopped afterwards.
- Android emulator (emulator-5554): installed with `adb install -r`, but the app did not stay up. The emulator's System UI kept reporting "isn't responding", and no `com.fnislice.maui` process appeared after `adb shell monkey -p com.fnislice.maui 1`. Not verified on Android.

## Known issue in Shared

`StartupProbe.MarkFirstFrame()` calls `Process.GetCurrentProcess().StartTime`, which throws `PlatformNotSupportedException` on iOS (crash on Landing `OnAppearing`). Shared was not edited. The MAUI app catches that exception in `LandingPage.MarkFirstFrame()`, so the `FNI_FIRST_FRAME` line is not printed on iOS. Shared should guard it.
