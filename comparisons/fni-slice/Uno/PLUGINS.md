# Plugins: Uno

The project references `Uno.Sdk` 7.0.22 and the Shared project, nothing else. No `UnoFeatures`, no toolkit, no platform storage API. What each capability uses:

| Capability | Approach | Own code |
|---|---|---|
| Sign-in | Shared `FakeAuthService` through `AuthServiceFactory` | none |
| Preferences (language, theme) | Shared `JsonFileStore.Preferences` in `LocalApplicationData/FniSlice` | none |
| Session token | Shared `JsonFileStore.Session` in the same folder | none |
| Texts (en, sr, ru) | Shared `Texts` | `Models/ViewItems.cs` (`L.Get`) |
| Images | Shared PNG and JPEG files as linked `Content`, shown with `Image` and `ImageBrush` | none |
| Recoloured icons | SkiaSharp, which Uno's Skia renderer already ships (`SKColorFilter`, `SrcIn`) | `Services/Art.cs` |
| Fonts | Shared `MPLUSRounded1c-*.ttf` and `MaterialIcons-Regular.otf` as linked `Content` | `App.xaml` |
| Toast | `Border` + `TextBlock` on the root grid, `DoubleAnimation` fade after 2 s | `Services/Toast.cs` |
| Share sheet | iOS `UIActivityViewController`, Android `ACTION_SEND` chooser | `Platforms/*/Native.*.cs` |
| Open maps, open browser | `Windows.System.Launcher.LaunchUriAsync` (Uno WinRT API) | `Services/Launchers.cs` |
| Photo picker | `Windows.Storage.Pickers.FileOpenPicker` (Uno WinRT API) | in `HomePage.xaml.cs` |
| SVG | none: the slice has no SVG assets | none |

Runtime status of each is in `PARITY-NOTES.md`.
