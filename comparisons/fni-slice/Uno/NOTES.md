# FNI Slice: Uno Platform

Uno.Sdk single project, targets `net10.0-ios` and `net10.0-android`.

## Versions

| Item | Value |
|---|---|
| Uno.Sdk | 7.0.22 (`<Project Sdk="Uno.Sdk/7.0.22">`), which brings Uno 7.0.65 and its Skia renderer |
| .NET SDK | 10.0.405 (repo-root `global.json`) |
| Packages | none referenced; the SDK adds its own (see PARITY-NOTES.md); `ProjectReference` to `../Shared` |
| iOS / Android min | iOS 16.0, Android API 30 (target SDK 36) |
| Bundle / package id | `com.fnislice.uno` |

## Build

```
export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:$PATH
dotnet build comparisons/fni-slice/Uno -c Release -f net10.0-ios -p:RuntimeIdentifier=iossimulator-arm64
dotnet build comparisons/fni-slice/Uno -c Release -f net10.0-android -p:RuntimeIdentifier=android-arm64
```

Non-default MSBuild properties: `AndroidLinkTool=r8` (Android Release), `UnoDefaultFont=none`, `UnoDisableMEDITrimmingWorkaround=true`, target `FniDropUnneededImplicitPackages`, `SupportedOSPlatformVersion` (16.0 / 30.0), `UnoSingleProject`, `ApplicationTitle`, `ApplicationId`, `ApplicationDisplayVersion`, `ApplicationVersion`, `Nullable`, `ImplicitUsings`, `RootNamespace`. `AndroidEnableResourceShrinking` does not exist in the .NET Android SDK, so it is not set. Trimming and AOT are the SDK defaults.

## Structure

```
App.xaml(.cs)            theme brushes, fonts, control templates; stores, language, theme, scale,
                         insets, keyboard, system back, startup routing (token or bench -> Home)
Controls/LanguageCard    first-launch language panel
Pages/LandingPage        orbit animation, Sign in, Register
Pages/LoginPage          header animation, fields, validation, sign-in
Pages/HomePage           Games, My games, Chats, Profile and the tab bar
Pages/GameDetailsPage    details (share, map toast), sign up
Pages/ChatRoomPage       messages and composer
Models/ViewItems         L (texts, culture, images), GameItem, ChatRow, MessageItem, SportChoice
Services/                Art (recoloured PNG icons), Toast, Lengths ({ui:V}, {ui:Px})
Platforms/*/Native.*.cs  image bytes for Art, system bar style
```

## How it is built

- Layout: the real screens size everything from the screen (`w = width / 375`, `h = max(height, 700) / 812`). The root grid is laid out 375 units wide and drawn with a `ScaleTransform` of `w`, so the XAML carries the real screens' numbers. `{ui:V H=..}` is a length the real screens scale by `h`; `{ui:Px P=..}` is a length in device points.
- Data: lists, filtering, order, sign-ups and sent messages come from Shared `SliceStore`; texts from Shared `Texts`; values are formatted as in the real card and details code.
- Stores: Shared `JsonFileStore` for preferences (`selected_local`, `selected_theme`) and the session (`token`), in `LocalApplicationData/FniSlice`.
- Lists: `ListView` with the default virtualizing `ItemsStackPanel` for the 2,000 games, the chats and the messages.
- Images: Shared files are linked as `Content`. On Android Uno packages them as drawables (`assets_icons_edit_png`), which is where `Native.ReadAsset` reads the bytes that `Art.Tint` recolours.
- Launcher icon and splash: Shared `icon/icon.png` and `splash.png` through `UnoIcon` and `UnoSplashScreen`.
- Scroll benchmark: `ScrollBench` drives the games list's `ScrollViewer`; offsets are divided by the layout scale so the speed stays 2400 device points per second.
