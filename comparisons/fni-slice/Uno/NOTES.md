# FNI Slice: Uno Platform

Uno.Sdk single project, targets `net10.0-ios` and `net10.0-android` only.

## Versions

| Item | Value |
|---|---|
| Uno.Sdk | 7.0.22 (`<Project Sdk="Uno.Sdk/7.0.22">`), which brings Uno 7.0.65 |
| .NET SDK | 10.0.405 (from the repo-root `global.json`, untouched) |
| Workloads | `ios` 27.1.10018, `android` 36.1.118, already installed, not changed |
| Android extra package | `Xamarin.AndroidX.Security.SecurityCrypto` 1.1.0.3 (secure storage) |
| iOS / Android min | iOS 16.0, Android API 30 |
| Bundle / package id | `com.fnislice.uno` |

No `global.json` or `Directory.Packages.props` was added. The repo-root `global.json` and `Directory.Build.props` were not edited.

## Build

The project references `..\Shared\FniSlice.Shared.csproj`. The Shared folder is untracked in the main checkout (`comparisons/fni-slice/Shared`) and is not in this worktree, so the commands below must run from a checkout that contains `comparisons/fni-slice/Shared` (the main checkout, or a worktree with Shared copied in). They were verified in a scratch copy with the same layout (repo-root `global.json` and `Directory.Build.props` included).

```
export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:$PATH
dotnet build comparisons/fni-slice/Uno -c Release -f net10.0-ios -p:RuntimeIdentifier=iossimulator-arm64
dotnet build comparisons/fni-slice/Uno -c Release -f net10.0-android -p:RuntimeIdentifier=android-arm64
```

Results:
- iOS: `Build succeeded`, 0 warnings from our code (after fixing one CS8602). About 14 to 16 minutes on this machine while other agents' builds were running.
- Android: `Build succeeded`, 20 CS0618 warnings (EncryptedSharedPreferences and MasterKey are marked obsolete by AndroidX; they still work).

## AOT and trim mode

- iOS Release: full ahead-of-time compilation with the Mono LLVM toolchain (`mono-aot-cross`, `llc`, `opt -O2` steps in the build log) plus IL trimming. NativeAOT is not used, since Uno on iOS does not offer it.
- Android Release: no AOT step in the build log (no `mono-aot`). Mono runtime with default Release settings. NativeAOT is not used.
- Trim analysis: about 4,800 `IL2121` / `IL2104` lines, mostly from Uno-generated code (unused `UnconditionalSuppressMessage`) and Uno.UI itself. None are from our code.

## Observed sizes (not a measurement run)

- iOS simulator `.app` folder: about 208 MB. It contains SkiaSharp and Silk.NET WebGPU. Uno.Sdk 7 adds `skia` to Uno heads when no renderer feature is listed, so this is the default, not a choice made here.
- Android APK (`com.fnislice.uno-Signed.apk`): about 31 MB.

## Launch

- iOS: `xcrun simctl install booted FniSlice.Uno.app`, then `launch`. The Landing screen rendered: "FNI Slice", tagline, football image, "Log in" and "Language: EN". `FNI_FIRST_FRAME` logged. App stopped.
- Android: installed with `adb install -r`. The first launch crashed with `You need to use a Theme.AppCompat theme`, because Uno's `ApplicationActivity` extends `AppCompatActivity`. The theme was changed to `Theme.AppCompat.Light.NoActionBar`, rebuilt and relaunched. The app process ran, logged `FNI_FIRST_FRAME 1745`, and the Landing screen was visible underneath an emulator "System UI isn't responding" dialog. That dialog belongs to the emulator, which was under heavy load from other agents' builds. The app was force-stopped afterwards.
- Neither run exercised login, games, share, maps, the photo picker or Keychain beyond startup. Those are listed as untested in PLUGINS.md.

## Structure

```
App.xaml(.cs)                  Window, root Frame, startup routing (token -> Home, else Landing)
Pages/LandingPage              name, tagline, sport image, Log in, Language toggle (saved as "lang")
Pages/LoginPage                email + password, busy state, error text, token -> SecureStore "token"
Pages/HomePage                 bottom tabs. Games: sport chips + ListView of 2,000 games.
                               Chats: search box + ListView. Profile: avatar, photo picker,
                               notifications switch ("notifications"), Log out
Pages/GameDetailsPage          details, Open in Maps, Share, Join (count + "Joined" snackbar, on screen only)
Models/ViewItems               GameItem, ChatRow, Initials, Theme.Brush (#RRGGBB)
Services/                      SettingsStore (IKeyValueStore), SecureStore (ISecureStore),
                               MapsLauncher, SportIcon
Platforms/iOS                  Main.iOS.cs (entry point), SceneDelegate, Info.plist, Entitlements,
                               Native.ios.cs (Keychain, UIActivityViewController)
Platforms/Android              Main.Android.cs, MainActivity, AndroidManifest, resources,
                               Native.android.cs (EncryptedSharedPreferences, ACTION_SEND chooser)
Assets/Icons, Assets/Splash    Uno's default icon and splash SVGs (copied from the Uno template)
```

Sport PNGs come from `../Shared/Assets/sports/*.png` as `Content` items with `Link="Assets\sports\..."`. They appear in the iOS bundle at `Assets/sports/`.

## Choices and stubs

- Nothing is stubbed. Every screen and action in SPEC.md is implemented. Runtime status is listed in PLUGINS.md.
- MVVM: not used. Each page is a code-behind with the data kept in simple lists and view items, which is enough for this slice.
- Virtualization: `ListView` with the default `ItemsStackPanel`. The 2,000 `GameItem`s are built once. Each row's icon is created when its row is realized, not when the list is built.
- Filtering: sport chips replace the list's `ItemsSource`. Chats filter with `Contains(..., OrdinalIgnoreCase)` as you type.
- Language: stored in `ApplicationData.LocalSettings` (`lang`), read at startup. Only Landing has the toggle, as the spec describes.
- Navigation: Landing to Login to Home uses `Frame.Navigate` and then `BackStack.Clear()`. Log out clears the stack again. Game details uses a normal push with a `‹` button, since iOS has no hardware back.
- Join: increments the count shown on the details page only, as the spec says. It does not write back to the list.
- Login: the fake service is used unless `FNI_POOL_ID` and `FNI_CLIENT_ID` are set. Any failure shows the localized `login_failed` text.

## Known gaps

- `EncryptedSharedPreferences` / `MasterKey` are deprecated by AndroidX (20 CS0618 warnings). Still functional. A replacement would need a different Keystore or Tink implementation.
- Android Launcher: the Uno `Launcher.LaunchUriAsync` path for `geo:` was not exercised.
- `ms-appx:///Assets/sports/*.png` images render on iOS (verified). On Android they were not verified beyond the Landing image.
- Uno.Sdk 7 applies the Skia renderer to the iOS and Android heads by default. No setting to opt out was found in the SDK's feature logic, so it is left as the SDK default.
