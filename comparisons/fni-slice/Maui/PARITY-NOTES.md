# FNI slice MAUI: parity notes

Checklist = the rows of shared-update-3. A tick means the row was exercised at runtime on that platform with the Release
build (iOS simulator iPhone 17 Pro class device, dark system theme; Android emulator 1080x2400 with the R8 Release APK,
dark system theme). "(-)" means not exercised on that platform.

| Row | iOS | Android |
|---|---|---|
| Toast "Not part of this demo" (pill, 2 s): Landing Register | x | x |
| Toast: Login Forgot password / Google / Apple | x | (-) |
| Toast: Home round "+" | x | x |
| Toast: Details share, organizer chip, Players overview, See on map | x | x (share, chip, Players overview), (-) See on map |
| Toast: Chats "+", group room header icon | x | x |
| Toast: Profile pencil badge, Add or change a sport, Edit your information, Terms, Privacy, Ad privacy | x | x (pencil only) |
| First launch language card, flag tap switches and stores `selected_local`, Apply only closes it | x | x (card, English + Apply; flag switching seen on Profile), (-) switching on the card |
| Card shown again while no language is stored | x | x |
| Theme follows system until Dark mode switch, choice stored, both themes look right | x | x |
| Landing: orbit animation, Sign in | x | x |
| Login: back, wrong password -> `requestFailed` toast, right password -> Home, session stored | x | x |
| Login: eye toggle, Sign in disabled until both fields filled | x (eye; disabled state seen as dimmed button) | (-) eye; dimmed button seen |
| Login: form stays visible above the keyboard | x | x |
| Home list (virtualized), sport dropdown, sort panel, filter panel | x | x |
| Card body or its "Sign up" button opens Details (button never signs up) | x | x (button), (-) body |
| Card rows (sport, place, "N (M missing)", 1hr, terrain - venue, total and per player) | x | x |
| My games: Upcoming / Finished, empty texts, card button "Details" | x | x |
| Details: summary chip, avatars, rows, comment, Sign up; Sign up drops missing, adds "DP", game under My games, button gone | x | x |
| Chats: search filters by name, row opens room | x | (-) search, x row |
| Room: newest at the bottom, send adds message, field clears, send disabled while empty | x | x |
| Profile: header, rows in order, Language expands inline flags, flag switches and stores | x | x |
| Sign out clears session, returns to Landing | x | x |
| Relaunch: language, theme and session persist; sign-ups and messages do not | x | x (language, theme, session) |

## What is not 1:1 or not verified

- Android: the emulator is shared and was overloaded (host load average above 20, Pixel Launcher and the app both showed ANR dialogs, system services restarted twice and wiped the app data), so the last Android checks (See on map, Login Forgot/Google/Apple toasts, eye, Chats search, card body tap, flag switching on the card) could not be run. They share code with the rows that passed on Android and with iOS.
- Android emulator: a few runs hit "FNI Slice isn't responding" or an unresponsive first second while the host was
  running other builds (load average above 20); the app was responsive in every run once started, first frame
  after about 5 s on the loaded emulator. Not reproducible as an app fault, not proven either way.
- Google and Apple buttons use the Shared `icons/google.png` and `icons/apple.png`; Terms of service and Privacy policy
  show the toast as in the checklist.
- The iOS password-save sheet of the simulator appears after a successful sign in (system UI, not the app).
- Android resource shrinking: `AndroidLinkResources=true` is set; the APK size did not change with it
  (29.29 MB before and after), so the SDK seems to apply it already or to ignore it for this app.

## Implementation notes

- Images are `MauiAsset` files with their Shared paths (`images/`, `icons/`, `flags/`, `sports/`, `thumbnails/`, `icon/`).
  On Android they are read from `file:///android_asset/...`, on iOS from the bundle; every image (orbit avatars, flags,
  sport icons, thumbnails, tab bar art, tab icons, map) was seen rendering on both platforms.
- Colours are read from `Theme` (FniTheme dark and light) when a screen is built; a theme switch or a system theme
  change replaces the root page.
- Game card detail rows are created by `GameCard.Detail`, which returns the row itself. An earlier version fetched the
  row through the label's `Parent`; after the list was reloaded (sport filter) some recycled cards then lost their
  "1hr" row on iOS.
- The login form scrolls the focused field into view after the keyboard has opened (page resize on Android,
  safe-area keyboard inset on iOS).
- Chats list refreshes on `SliceStore.Changed`.
- Scroll benchmark: `ScrollBench` is linked and the iOS `FNI_SCROLL` run is wired to the UICollectionView; Android prints
  `FNI_FIRST_FRAME` (seen in logcat). `measure.py` runs both.

## iOS walk (2026-12-11)

Fresh Release build for `iossimulator-arm64`, uninstalled and reinstalled on simulator FNI-Maui (iPhone 17 Pro class,
system dark), driven with the iOS Simulator tool (inspect + screenshots, compared with `reference/*.png`). No deviations
found, no code changes needed.

| Row | iOS | Note |
|---|---|---|
| Toast Landing "Register" | ✓ | pill shown (Serbian text while sr was stored) |
| Toast Login Forgot / Google / Apple | ✓ | all three |
| Toast Home "+" | ✓ | |
| Toast Details share, organizer chip, Players overview, See on map | ✓ | all four |
| Toast Chats "+", group room header icon | ✓ | |
| Toast Profile pencil, Add/change sport, Edit info, Terms, Privacy, Ad privacy | ✓ | Ad privacy sits under the tab bar until scrolled |
| First launch language card (visual match with 01-language.png) | ✓ | |
| Flag tap switches at once and stores `selected_local`; Apply only closes | ✓ | Srpski tapped, relaunch opened sr landing |
| Card returns while no language stored | ✓ | Apply without flag, relaunch: card again |
| Theme follows system, switch stores choice, both themes | ✓ | followed dark system; switch to light and back to dark, both stored across relaunch. Fresh install with light system appearance: language card and landing came up light (follow-up check); simulator set back to dark |
| Landing orbit, Sign in | ✓ | |
| Login back chevron | ✓ | |
| Login wrong password -> `requestFailed` toast | ✓ | with the keyboard up the pill (120 pt above the bottom) sits behind the keyboard; visible after dismissing it |
| Login right password -> Home, session stored | ✓ | relaunch opened Home |
| Eye toggle, Sign in disabled until both fields | ✓ | eye seen; screenshots: empty (tap does nothing), email only (button dimmed), email + password (button enabled) |
| Keyboard does not cover the form, Sign in reachable | ✓ | form scrolls, Sign in above keyboard |
| Home list scroll (virtualized), sport dropdown | ✓ | Tennis picked |
| Sort: Closest, Price asc, Price desc, Earliest, Latest | ✓ | each option reordered |
| Filter Apply / Reset / Cancel | ✓ | max price 500 filtered; buttons not clipped; matches 11-filter.png |
| Card body and card "Sign up" button open Details (button does not sign up) | ✓ | |
| Card rows | ✓ | |
| My games Upcoming/Finished, empty texts, "Details" button | ✓ | |
| Details content; Sign up: missing drops (also in list), game in My games, button gone | ✓ | avatar row shows first four plus "+ 9" |
| Chats search filters, row opens room | ✓ | |
| Room: newest at bottom, send, field clears, room moves to top with new last message | ✓ | |
| Profile rows in order, Language inline flags, flag switches and stores | ✓ | sr, ru, en all switched |
| Sign out -> Landing; relaunch shows Landing | ✓ | |
| Relaunch: session, language, theme persist; sign-ups and sent messages do not | ✓ | My games empty after relaunch |
