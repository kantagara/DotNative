# Parity notes: Avalonia (FNI slice)

Status (iOS simulator, iOS 26.5, UDID 1B61135C): language card (screen 1) renders and matches the reference layout. Screens 2 to 11 were written and build, but were NOT verified on the simulator: the simulator tool had no access grant, so taps could not be sent and the walk-through was not run.

Build: iOS Release (iossimulator-arm64) succeeded; Android Release (android-arm64) succeeded.

Scroll benchmark: `FNI_BENCH=scroll` launch printed `FNI_SCROLL frames=600 expected_ms=16.67 p50_ms=16.67 p95_ms=16.67 p99_ms=16.67 max_ms=16.67 hitches=0 hitch_ms_per_s=0.0`. Android was not run (it only prints a line).

## Known differences from the reference

- Language card: the Srpski and English flags work and change the sport names (Shared has Serbian for them). Русский is stored but Shared has no Russian text, so UI stays English.
- Icons: the real app uses PNG icons. Here the MaterialIcons glyphs were looked up by name in `Shared/Assets/fonts/MaterialIcons-Regular.otf` (the font's glyph names, e.g. `schedule_baseline` = `&#xe556;`). Visual weight differs slightly from the PNG icons.
- Google and Apple sign-in buttons: a text "G" and the Apple logo U+F8FF. Whether the Apple glyph renders depends on the system font fallback.
- Bottom tab bar: the round "+" floats over a flat bar. The notch cut-out of the real bar is not drawn.
- All-sports icon uses the football PNG (the reference shows a mixed ball).
- Distance for "Closest location" and the 0–200 km filter is measured from central Belgrade (44.8125, 20.4612); the Shared games are all within a few km of it.
- Game details "Field type" shows the label only (the reference shows no value either).
- Missing players: the reference shows "4 (-1 missing)"; this build clamps missing at 0.
- Sign-ups are kept in memory for the session (`CatalogState`), so they reset on relaunch.
- Profile rows "Add or change a sport", "Edit your information" and "Ad privacy settings" show a toast; the spec only names the Ad privacy toast.
- Terms and Privacy open the real FNI PDF URLs in the system browser (`TopLevel.Launcher`).
- Share sends "<sport> - <place>" text through the platform share sheet.
- Map image: `images/map.jpg` is shown as a static image. The reference shows a blank area there, so this differs from the reference screenshot.

## Fixed during bring-up

- M PLUS Rounded 1c loads by its real family name, "Rounded Mplus 1c" (the file's name table), not "M PLUS Rounded 1c".
- Named XAML controls are looked up with FindControl in code-behind (fields are not generated).

## Platform notes

- Scroll benchmark: `Shared/Bench/ScrollBench.cs` is linked into both heads. `FNI_BENCH=scroll` (iOS) or the marker file (Android) skips the language card and login, opens Home on the games tab, and runs `ScrollBench.Run` on the games list once it has content.
