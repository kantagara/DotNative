# Uno: parity notes

Checked against `shared-update-3` at runtime. iOS: Release simulator build (AOT), simulator
599E7E9A. Android: Release APK (R8, JIT), emulator-5554, dark system theme.
x = exercised at runtime on that platform, - = not exercised.

| Item | iOS | Android |
|---|---|---|
| Language card on first launch; flag tap stores language and switches UI at once | x | x |
| Apply without a flag: card returns on next launch | x | - |
| Wrong password: requestFailed toast; right password: Home | x | x |
| Session in session.json; relaunch opens Home; sign out returns to Landing | x | x |
| Out-of-scope controls show the "Not part of this demo" toast (login: Forgot, Google, Apple; Landing Register; Home +; Chats +; details share, organizer, Players overview, See on map; Profile pencil, sport, info, Terms, Privacy, Ad privacy; group room header icon) | x (not: Google, Apple, group header icon) | x |
| Home card button opens details | x | x |
| Sign up only in details; button then disappears; DP avatar, missing -1, list card updates | x | x |
| My games Upcoming (shows the game, button "Details") / Finished (empty text) | x | x |
| Sport dropdown, sort panel, filter panel apply | x | x |
| Chats search, room opens at newest, send clears field | x | x |
| Theme follows system until the Dark mode switch is used (relaunch with light system gives light) | x | - |
| Dark mode switch stored; light and dark both look right | x | x |
| Inline language flags on Profile | x | x |
| Login form stays above the keyboard | - | x |
| R8 on, all screens run | n/a | x |

## Deviations

- A sent message does not move its room to the top of Chats. Shared fixtures use a fixed "now" of
  2027-01-03 and `SliceStore.Send` stamps `DateTime.Now`, so the sent message sorts below the
  fixtures. This needs a Shared change (use max(now, newest fixture time)); not changed here.
- Sign-ups are in memory (Shared store), so Upcoming is empty after a relaunch.
- Android Release uses JIT (no AOT); cold start is a few seconds on an idle host and much longer
  when the host is overloaded.
- iOS system-bar style is set through `OverrideUserInterfaceStyle`; Android through
  `InsetsController`, and the saved theme is applied in the `App` constructor.
- The theme is read at launch; a system theme change while the app runs is not followed.

## SDK-added packages

Uno.Sdk adds a fixed list (`_UnoProjectSystemPackageReference`); no `UnoFeatures` value or
property removes most of them. Tried and used:

- `UnoDefaultFont=none` removes Uno.Fonts.OpenSans.
- Target `FniDropUnneededImplicitPackages` (BeforeTargets `UnoImplicitPackages`) removes these items from
  the list: Uno.Settings.DevServer, Uno.UI.Adapter.Microsoft.Extensions.Logging,
  Microsoft.Extensions.Logging.Console, Uno.Extensions.Logging.OSLog, Xamarin.AndroidX.Browser,
  SwipeRefreshLayout, RecyclerView, Activity, Xamarin.Google.Android.Material, Uno.WinUI.Graphics2DSK.
- `UnoDisableMEDITrimmingWorkaround=true`: without the logging packages the iOS linker failed
  (IL1032, root assembly Microsoft.Extensions.DependencyInjection not found).
- `UnoDisableHotDesign` / `UnoDisableMCPSupport` only affect Debug packages.

Unavoidable (the runtime or build needs them): Uno.WinUI, Uno.WinUI.Composition.Skia (renderer),
Uno.WinUI.Runtime.AppleUIKit / .Android, SkiaSharp and HarfBuzzSharp native assets, Uno.Resizetizer and
Uno.Sdk.Extras (build time: icon and splash), Microsoft.NET.ILLink.Tasks (.NET SDK),
Xamarin.AndroidX.AppCompat (dependency of the Android runtime), Xamarin.AndroidX.Core.SplashScreen
(MainActivity and the starting theme).

## Android shrinking

`AndroidLinkTool=r8` is set for Release. `AndroidEnableResourceShrinking` does not exist in
Microsoft.Android.Sdk, so resources are not shrunk. Release APK: see the audit line in the report.
