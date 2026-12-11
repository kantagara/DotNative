# Parity notes: Avalonia (FNI slice)

Behaviour list: `shared-update-3` (one toast for everything outside the seven screens, real behaviour list).
Ticks mean "exercised at runtime with the Release build": iOS = simulator 1B61135C (iOS 26.5), Android =
emulator-5554, Release APK with R8 (`AndroidLinkTool=r8`; `r8.json` is produced, classes.dex is minified).

| Row | iOS | Android |
|---|---|---|
| First launch: language card (English selected), flag tap switches and stores `selected_local`, Apply only closes | x | x |
| Stored language skips the card on the next launch (card without a stored language comes back: first-launch state seen, Apply-without-flag not tried) | x | x |
| Theme follows the system until the Dark mode switch is used; choice stored; light and dark both look right | x | x |
| Landing: orbit animation, Sign in to Login | x | x |
| Landing "Register" toast | x | x |
| Login: back, eye toggle, Sign in disabled until both fields filled | x | x |
| Login: wrong password toast `requestFailed`, no inline text | x | x |
| Login: right password to Home, session stored | x | x |
| Login form stays visible above the keyboard (both fields; the Sign in button is reached by scrolling) | x | x |
| Login "Forgot your password?", Google, Apple toast | - | x |
| Home list (virtualized), card opens details, card "Sign up" opens details and does not sign up | x | x |
| Home sport dropdown | - | - |
| Home sort panel (5 options, Closest default) | x | - |
| Home filter panel | - | - |
| Home "+" toast | x | - |
| My games: Upcoming / Finished, Finished empty text, button reads "Details" | x | - |
| Game details content, Sign up: DP avatar, missing down by one (also on the card), game in My games, button gone | x | x |
| Details: "See on map" toast | - | x |
| Details: share icon, organizer chip, Players overview toast | - | - |
| Chats: search filters by name | x | - |
| Chats "+" toast | x | - |
| Chat room: opened at newest, send enabled/clears field, message appears at the bottom, composer above keyboard | x | x |
| Group room header icon toast | x | - |
| Room moves to top of list after send | not 1:1, see below | - |
| Profile rows in order, Terms toast | x | x |
| Dark mode switch | x | x |
| Language row expands inline flags, flag switches and stores | x | x |
| Sign out returns to Landing, clears session | x | x |
| Relaunch: language, theme, session persist | x | x |
| Pencil badge, Add or change a sport, Edit your information, Privacy policy, Ad privacy settings toast | - | - |

Rows marked `-` use the same `ShowNotInDemo` command as a row that was exercised, but were not tapped on that platform.

## Not 1:1 / open

- **Room moves to the top after send**: `SliceStore.Chats` sorts by `LastMessage.SentAt`, and `SliceStore.Send` stamps
  `DateTime.Now`. The fixtures are dated January 2027, newer than the device clock (Dec 2026 here), so a sent message
  does not outrank them and the room stays where it was. This is in Shared (needs a send timestamp later than every
  fixture or fixtures in the past); the Avalonia app only displays what `SliceStore.Chats` returns.
- Russian group label "Настройки конфиденциальности рекламы" is clipped on one line (no wrap), like a one-line label.
- Language card: the real app only shows the English ring on the selected flag; same here.
- The password field has a light border at rest (`#F6F6F6`), copied from the real login form.

## Fixed in this pass

- Keyboard: `InputPane.OccludedRect` kept its value after the keyboard closed on iOS and the page stayed shrunk;
  now the inset is taken only while `InputPane.State == Open`.
- Android back: `OnBackPressed` is not called with targetSdk 36, so Back left the app from Details; now handled
  through `TopLevel.BackRequested` in `ShellView`.
- Android R8: AppCompat layout classes (`FitWindowsLinearLayout`) were removed and the app crashed on start;
  `proguard.cfg` keeps view classes with the (Context, AttributeSet) constructor.
- Send button takes no focus (`Focusable=False`), so one tap sends while the keyboard is open.
- No platform integrations remain (share, maps, photo picker, browser, secure storage); everything outside the seven
  screens shows `SliceData.NotInDemo`.

## Platform notes

- Scroll benchmark: `Shared/Bench/ScrollBench.cs` is linked into both heads. `FNI_BENCH=scroll` (iOS) or the marker
  file (Android) skips the language card and login, opens Home on the games tab and runs `ScrollBench.Run`.
- Cold start on iOS Release takes a few seconds before the first screen; `FNI_FIRST_FRAME unix_ms=` is printed.
- M PLUS Rounded 1c loads by its real family name, "Rounded Mplus 1c".
- Icons are the shared PNGs; MaterialIcons glyphs (font linked from Shared) are used for a few chevrons and the
  send/pencil icons.
