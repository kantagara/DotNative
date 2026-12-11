# Plugins: Avalonia (FNI Slice)

The slice uses no plugin and no platform integration. Packages: `Avalonia`, `Avalonia.Themes.Fluent`,
`Avalonia.iOS`, `Avalonia.Android` (all 11.3.23) and the Shared project.

| Capability | How it is done here |
|---|---|
| Auth | Shared `FakeAuthService` (offline) |
| Session and preferences | Shared `JsonFileStore` (JSON files in the app's private folder) |
| Toast | An overlay `Border` in `ShellView.axaml` |
| Icons | Shared PNGs and the MaterialIcons font; no SVG |
| Share, maps, photo picker, browser | Not in the slice: these controls show the "Not part of this demo" toast |
