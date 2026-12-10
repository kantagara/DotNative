# FNI slice MAUI: parity notes

Status: iOS and Android Release builds succeed. Only the first two screens were checked on the simulator
(language card and landing). Screens 3 to 11 were built but not compared with the reference, because the iOS
simulator tap tool was not granted in this session, so no taps could be sent.

- Language card (01): matches the reference layout (flags, ring on the selected flag, Apply). The dim behind the
  card is lighter than the reference, and the card is taller because the padding is larger.
- Landing (02): orbit, title, sign-in and register rows are built; the orbit radii are estimates from the reference.
- Login (03), Home (04, 10, 11), Details (05, 06), Chats (07, 08), Profile (09): built, not compared.
- Images are bundled with BundleResource at the app root (images/, flags/, sports/, thumbnails/) so the paths match
  Shared. MauiImage would rename and downscale the files.
- Icons are MaterialIcons codepoints checked against the font. The real app uses SVG icons (svg/home.svg,
  games.svg, chat.svg, all_sports.svg) that are not in Shared/Assets, so the tab bar and some icons differ.
- Google and Apple buttons: a "G" text and the Material apple glyph, not the brand logos (no brand assets in Shared).
- Terms of service and Privacy policy: no URL exists in Shared or Samples, so they show the "Not available" toast.
- Sort "Closest location" measures distance from a fixed point in Belgrade (the fixtures are around it).
- Language "Russian": stored as the choice, but Strings has no Russian text, so the UI stays English.
- Strings not in Shared (titles, labels) are English literals copied from the reference screenshots.
- Dark mode: resource colours are swapped at runtime (App.ApplyTheme) because MAUI theme dictionaries did not
  parse in this XAML setup.
- LanguageCard is built in code: XAML needs a parameterless constructor and the card takes AppState.
- Map image (05): shown as in the spec; the reference screenshot shows an empty area.
- Scroll benchmark: ScrollBench is linked into the project and the app opens Home signed in, on the games tab, when
  FNI_BENCH=scroll. The benchmark print was NOT observed: the console launch was cut off by my 60 s timeout before
  the 10 s run finished, and the app then exited. Re-run without the timeout to get the FNI_SCROLL line.
