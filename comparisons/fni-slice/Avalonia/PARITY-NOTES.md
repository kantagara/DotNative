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
| Room moves to top of list after send | x (see iOS walk) | - |
| Profile rows in order, Terms toast | x | x |
| Dark mode switch | x | x |
| Language row expands inline flags, flag switches and stores | x | x |
| Sign out returns to Landing, clears session | x | x |
| Relaunch: language, theme, session persist | x | x |
| Pencil badge, Add or change a sport, Edit your information, Privacy policy, Ad privacy settings toast | - | - |

Rows marked `-` use the same `ShowNotInDemo` command as a row that was exercised, but were not tapped on that platform.

## Not 1:1 / open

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

## iOS walk (2026-12-11)

Release build for `iossimulator-arm64`, fresh install on simulator 1B61135C (iOS 26.5, system appearance dark), driven by tap / swipe / typing and compared with `reference/*.png`.

| Row | iOS | Note |
|---|---|---|
| First launch: language card over the landing, English shown selected | ✓ | Fixed: card is centred on the full screen (not the safe area) and Apply is regular weight, as in 01-language; remaining height difference is about 4pt |
| Flag tap switches the UI language at once and stores `selected_local`; Apply only closes | ✓ | Srpski, English, Русский each switched at once; Apply closed the card |
| Card returns on the next launch when only Apply was pressed | ✓ | Fresh install, Apply without a flag, relaunch: card shown again |
| Stored language skips the card on the next launch | ✓ | |
| Theme follows the system (dark) until the switch is used; stored choice wins on relaunch | ✓ | Light chosen, relaunch stayed light; dark chosen, relaunch stayed dark. System-light fresh install (simulator appearance light) starts light, card and landing included |
| Light and dark both look right | ✓ | Home, Profile checked in light |
| Landing: orbit animation, Sign in to Login, "Register" toast | ✓ | |
| Login: back chevron, eye toggle, Sign in disabled until both fields filled | ✓ | Back chevron present, not tapped from login |
| Login: wrong password toast (`requestFailed`), no inline text | ✓ | With the keyboard up the toast sits behind it; DotNative's SliceToast is a full-window overlay with 120pt bottom padding and does not move for the keyboard either, so this is the same |
| Login: right password to Home, session stored | ✓ | Relaunch opens Home |
| Login: form visible above the keyboard, Sign in reachable | ✓ | Fixed: one tap on Sign in with the keyboard up used to only dismiss the keyboard |
| Login: Forgot password, Google, Apple toast | ✓ | |
| Home: list scrolls (virtualized), sport dropdown, filter by sport | ✓ | |
| Home: sort, each of the 5 options | ✓ | Closest default; price ascending / descending, earliest, latest checked on the first row |
| Home: filter Apply / Reset / Cancel | ✓ | Min price 400 applied; Reset clears the fields and keeps the panel open (as FaliNamIgrac `search.ResetDraft`, and Maui/Uno); Cancel closes it |
| Home: "+" toast | ✓ | |
| Card tap and card "Sign up" button open Details, no sign-up | ✓ | |
| My games: Upcoming / Finished, empty Finished text, button reads "Details" | ✓ | |
| Details content and Sign up: DP avatar, missing -1, also on the card, in My games, button gone | ✓ | |
| Details: share icon, organizer chip, Players overview, See on map toasts | ✓ | |
| Chats: list, search filters by name, "+" toast | ✓ | |
| Chat room: opens at newest, send disabled when empty, send appends and clears, composer above keyboard | ✓ | |
| Group room header icon toast | ✓ | |
| Room moves to top of the list after send | ✓ | Shared now stamps the sent message after the fixtures |
| Profile: rows in order, nothing below Sign out | ✓ | |
| Profile: pencil badge, Add or change a sport, Edit your information, Terms, Privacy policy, Ad privacy settings toast | ✓ | |
| Dark mode switch | ✓ | |
| Language row expands inline flags, flag switches and stores | ✓ | |
| Sign out returns to Landing; relaunch after sign out opens Landing | ✓ | |
| Relaunch while signed in keeps session, language, theme | ✓ | |

Fixed in this walk:

- Game card price pill: "10800 RSD / 900 RSD" ran out of the pill on the right; padding 12,4 to 6,4.
- Profile menu: rows were spaced 16 apart (the real list has no spacing) and drawn bold; the stack has no spacing now and rows use Medium, so the row pitch and weight match `09-profile.png`.
- Login: Sign in is `Focusable=False` (as the chat Send button), so a tap with the keyboard open signs in instead of only closing the keyboard.

- Language card: centred on the whole screen like `LandingScreen.cs` (it was centred inside the safe area, 15pt low); Apply label regular weight (the reference renders ExtraBold as regular).

Checked against FaliNamIgrac: filter Reset only clears the draft and the panel stays open; after a sort or sport change `ListView.SetItems` keeps the scroll offset (anchored on the first visible key, else the old offset clamped), it does not scroll to top. Avalonia keeps its offset as well. Maui and Uno also keep Reset open (read in code); their list scroll after sort/sport change was not run.
