# FNI Slice: .NET MAUI notes

## Versions and packages

- .NET SDK 10.0.405, MAUI workload 10.0.110. The project references `Microsoft.Maui.Controls` (version `$(MauiVersion)`)
  and `../Shared/FniSlice.Shared.csproj`. Nothing else: no CommunityToolkit, no AndroidX or AWS package of its own.
- `Microsoft.Maui.Essentials`, which `Microsoft.Maui.Controls` depends on, pulls in `Xamarin.AndroidX.Security.SecurityCrypto`
  on Android. That is the framework's own transitive dependency, it is not referenced by this project and cannot be
  removed without dropping MAUI. `tools/audit.py` counts it under the allowed package.
- Targets `net10.0-ios` (min iOS 16), `net10.0-maccatalyst` (min 17, window 430x932) and `net10.0-android` (minSdk 30, targetSdk 36), app id `com.fnislice.maui`.
- Release Android: `AndroidLinkTool=r8`, `AndroidLinkResources=true`, trimming on (MAUI Release default).

## Build

From the worktree root, one target after the other:

```
export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:$PATH
dotnet build comparisons/fni-slice/Maui -c Release -f net10.0-ios -p:RuntimeIdentifier=iossimulator-arm64
dotnet build comparisons/fni-slice/Maui -c Release -f net10.0-android -p:RuntimeIdentifier=android-arm64
```

## Layout

- `App.xaml(.cs)`: creates `AppState` (JsonFileStore preferences and session, `AuthServiceFactory.Create()`), applies the
  theme, picks Landing or Home from the stored `token`, follows the system theme until the Dark mode switch was used.
- `Services/AppState.cs`, `Services/FniFormat.cs`: language, theme and session helpers; formatting of the card and
  detail rows. Texts come from Shared `Texts`, data and logic from Shared `SliceStore`/`SliceData`.
- `Views/*.cs`: the seven screens built in code (Landing, Login, Games/My games, Details, Chats and room, Profile), the
  Home host with the tab bar art, and `Ui.cs` (colours from FniTheme, scale factors, the shared toast).
- Assets are linked from `Shared/Assets` as `MauiAsset` (raw files that keep their `images/`, `icons/`, `flags/`, ...
  paths) and `MauiFont`; the launcher icon and splash are the real app's own files.
- `Shared/Bench/ScrollBench.cs` is linked; `FNI_BENCH=scroll` opens Home and scrolls the native UICollectionView on iOS.

## Behaviour

See `PARITY-NOTES.md` for the checklist of shared-update-3 and what was exercised on each platform.
