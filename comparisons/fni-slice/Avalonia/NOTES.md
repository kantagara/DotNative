# Notes: Avalonia (FNI Slice)

## Layout

```
Avalonia/
  FniSlice.Avalonia/          shared UI library (net10.0): views, view models, services
  FniSlice.Avalonia.iOS/      iOS head (net10.0-ios): AppDelegate, Program
  FniSlice.Avalonia.Android/  Android head (net10.0-android): MainActivity
```

App id: `com.fnislice.avalonia`. Minimum versions: iOS 16.0, Android API 30.

Data, texts, auth, storage and the in-memory state come from `../Shared` (`Fixtures`, `SliceData`,
`SliceStore`, `Texts`, `FakeAuthService`, `JsonFileStore`). The app has no data logic of its own.
Images and fonts are linked from `../Shared/Assets` as `AvaloniaResource` (not copied).

## Packages

- `Avalonia` 11.3.23 and `Avalonia.Themes.Fluent` 11.3.23 (UI library)
- `Avalonia.iOS` 11.3.23 (iOS head)
- `Avalonia.Android` 11.3.23 (Android head)

Nothing else. No SVG package, no platform integrations (share, maps, photo picker, browser).

## Build (Release)

```
export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:$PATH
dotnet build comparisons/fni-slice/Avalonia/FniSlice.Avalonia.iOS -c Release -p:RuntimeIdentifier=iossimulator-arm64
dotnet build comparisons/fni-slice/Avalonia/FniSlice.Avalonia.Android -c Release -p:RuntimeIdentifier=android-arm64
```

MSBuild properties that are not template defaults:

- UI library: `AvaloniaUseCompiledBindingsByDefault=true`.
- Both heads: `ApplicationId`, `ApplicationTitle`, `ApplicationDisplayVersion`, `ApplicationVersion`,
  `SupportedOSPlatformVersion` (16.0 on iOS, 30 on Android), `IsTrimmable=true`.
- Android head: `AndroidLinkTool=r8`, `AndroidEnableResourceShrinking=true`.

Trimming and AOT are the SDK's Release defaults on both platforms.

## How the screens are built

- **Scale.** The real app multiplies sizes by w = width/375, h = max(height, 700)/812 and
  r = min(w, h). The whole UI sits in one `LayoutTransformControl` scaled by r, so a plain number in
  XAML means "times r". `{s:W n}`, `{s:H n}`, `{s:Pad ...}` give the values the real app scales by w or
  h, `{s:Px n}` the ones it does not scale (`Services/Scale.cs`).
- **Texts.** `{s:T key}` binds to `Loc.Instance[key]`, which reads Shared `Texts`. A language change
  raises one change notification and every bound text updates (`Services/Loc.cs`).
- **Icons.** PNGs from Shared drawn by `Services/Icon.cs`; a tint fills the picture's alpha with one
  colour, as the real app's `TintColor` does. Glyphs use the Shared MaterialIcons font with the real
  app's codepoints.
- **Tab bar.** The Shared `tab_bar_{dark,light}[_notch].png` stretched over the bar (98 + bottom
  inset); the notch picture shows on the two games tabs. Tab icons are the Shared
  `tab_*_{dark,light}.png`.
- **Insets and keyboard.** The app draws edge to edge. `ShellView` passes the safe area and the
  keyboard's height to the pages; Login and the chat room take the larger of bottom inset and
  keyboard as bottom margin, and the focused box is scrolled into view. A tap outside a text box
  closes the keyboard.
- **Lists.** Games, chats and messages are `ListBox`es with the default `VirtualizingStackPanel`.
  Game cards are built once for the 2,000 games; a query only reorders them.
- **Storage.** `ShellViewModel` opens `JsonFileStore.Preferences` and `JsonFileStore.Session` in
  `LocalApplicationData/FniSlice` (`selected_local`, `selected_theme`, `token`).
- **Measurement hooks.** `StartupProbe.MarkFirstFrame` runs after the first page is laid out.
  With the bench flag the app opens Home signed in and `GamesTabView` drives `ScrollBench`.
- **Android back.** `MainActivity.OnBackPressed` pops the in-app back stack first.

## Things to know

- `AvaloniaActivity` extends `AppCompatActivity`, so the activity theme must be an AppCompat theme.
- `AvaloniaResource` names come from `Link` metadata, not `LogicalName`.
- Fluent's templates for `Button`, `ListBoxItem` and `TextBox` are replaced by plain ones in
  `App.axaml`, so nothing of the Fluent look (hover, pressed, focus adorners) shows.
- On Android the launcher activity has a generated name (`crc64f85fcc0f41dbcef9.MainActivity`).
