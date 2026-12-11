# Uno: parity notes

Checked against `shared-update-3` at runtime. iOS: Release simulator build (AOT), simulator
599E7E9A. Android: Release APK (R8, JIT), emulator-5554, dark system theme.
x = exercised at runtime on that platform, - = not exercised.

Every Android dash in this first table was closed by the full Android walk (2026-12-11) at the end of this file, where all rows are exercised.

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

## iOS walk (2026-12-11)

Release AOT simulator build, FNI-Uno (599E7E9A), every row exercised on device. Fixes: the My games
Upcoming/Finished switch drew as an ellipse (`CornerRadius="100"` is not clamped on a non-square
border in Uno); radii set to 26/24 and re-checked after a rebuild.
Second pass for 1:1: Chats "+" translated down 6 pt; filter sheet fields 14 pt text, Apply/Reset/Cancel 15.5 pt
in 30 pt buttons, sheet bottom margin -20, so Apply row and first card line up with 11-filter (within 1 pt).

| Item | Result | Note |
|---|---|---|
| Language select (first launch, flag switches UI, Apply, stored on relaunch) | ✓ | matches 01-language |
| Apply without a flag: card returns on relaunch | ✓ | fresh install |
| Landing; Register toast | ✓ | |
| Login: wrong password toast, right password to Home, eye toggle, Sign in disabled when empty | ✓ | |
| Login: Forgot, Google, Apple toasts | ✓ | |
| Login: Sign in reachable with keyboard up | ✓ | form scrolls above the keyboard |
| Home list scroll | ✓ | |
| Sort: Closest, Price asc/desc, Earliest, Latest | ✓ | list keeps its scroll offset after sorting, as FaliNamIgrac does |
| Sport dropdown | ✓ | |
| Filter Apply / Reset / Cancel | ✓ | Reset clears the draft, Apply then applies (as Avalonia); positions and text sizes re-measured against 11-filter after fix |
| Card tap to details; details actions (share, organizer, Players overview, See on map toasts) | ✓ | |
| Sign up in details (missing -1, button disappears, avatar chip +1) | ✓ | list card button keeps "Sign up" (FaliNamIgrac: label depends on the tab, not on joined state; missing count updates) |
| My games Upcoming / Finished | ✓ | pill shape fixed |
| Home + and Chats + toasts | ✓ | |
| Chats list, search, open room at newest | ✓ | "+" moved down 6 pt to match 07-chats |
| Group-room header icon toast | ✓ | matches FaliNamIgrac HomeChats: group rooms have no avatar and an edit icon at the right |
| Send message: appears, field clears, room moves to top of Chats | ✓ | |
| Profile rows and out-of-scope toasts (pencil, sport, info, Terms, Privacy, Ad privacy) | ✓ | |
| Theme light/dark via switch; stored on relaunch | ✓ | |
| Theme follows system when never set (light system, fresh install) | ✓ | |
| Language inline flags, stored on relaunch | ✓ | |
| Sign out to Landing; relaunch after sign out shows Landing | ✓ | |
| Relaunch keeps session when signed in | ✓ | opens Home |
| Dark system theme look | ✓ | |

## Deviations

- (Resolved) A sent message now moves its room to the top of Chats; verified in the iOS walk.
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

## Android walk (2026-12-11)

Emulator `FNI_Walk` (Pixel-class 1080x2400, API 36.1, 4 GB RAM), only this app installed, Release build. A tick means the
row was exercised.

| Row | Result | Notes |
|---|---|---|
| Language card on first launch (light and dark system theme), flag switches the card at once | ✓ |  |
| Apply without a flag: card returns on relaunch | ✓ |  |
| Landing, Register toast, Sign in opens Login | ✓ |  |
| Login: wrong password toast, right password opens Home | ✓ | demo@fni.app / demo1234 |
| Login: eye toggle, Sign in dimmed while empty | ✓ |  |
| Login: Forgot, Google, Apple toasts | ✓ |  |
| Login: form and Sign in reachable with the soft keyboard up | ✓ |  |
| Home: list scroll, sport dropdown, five sorts (asc 800/200, desc 7200/900, earliest 4 Jan 08:00, latest 2 Feb 20:00) | ✓ |  |
| Home: filter Apply (closes, filters on per-player price), Reset (clears fields, panel stays), Cancel (closes) | ✓ |  |
| Home: card tap and Sign up button open Details; share, organizer chip, Players overview, See on map toasts | ✓ |  |
| Details: Sign up (missing minus 1, DP chip, button gone, game on My games) | ✓ |  |
| Home, My games and Chats "+" toasts | ✓ |  |
| My games: Upcoming and Finished | ✓ |  |
| Chats: list, search, open room at newest, group header icon toast | ✓ |  |
| Chats: send (field clears, bubble at the bottom, room moves to top) | ✓ |  |
| Profile: pencil badge and Add sport, Edit info, Terms, Privacy, Ad privacy toasts | ✓ |  |
| Theme: follows the system on first launch (light and dark), Dark mode switch, kept on relaunch | ✓ |  |
| Language: inline flags on Profile switch and are stored on relaunch | ✓ |  |
| Sign out then relaunch shows Landing; relaunch while signed in opens Home | ✓ |  |
| System bars follow the theme | ✓ |  |

Notes
- Release APK (R8, JIT); cold start about 12 s on the emulator.
- Fixed in this pass: toast hosted outside the scaled root (14 and 120 dp, matches DotNative, re-checked after the
  rebuild); weekday wraps ("PONEDELJA K") instead of being clipped.
- Hardware Tab and select-all key events do not move focus or select in the text boxes (typing and taps are fine).
