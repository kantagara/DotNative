# DotNativeSlice parity notes

DotNativeSlice is the reference implementation: FaliNamIgrac's own screens and demo services,
built without plugins. The Samples/FaliNamIgrac sources and the DotNative framework were not
changed for the comparison.

## iOS walk (2026-12-11)

Release build for `iossimulator-arm64` (`dotnative run ios --bindings --build-only`), installed
fresh on an iPhone 17 Pro simulator (bundle `com.fnislice.dotnative`) and driven through the
simulator tool. Dark and light system appearance both used. Every row below was exercised
unless marked otherwise.

| Row | iOS | Note |
|---|---|---|
| First launch: language card (Srpski / English / Русский) | ✓ | Matches `01-language.png`; shown in dark and light system appearance. |
| Flag tap switches UI language at once and stores it | ✓ | Srpski switched the card at once; next launch had no card and was Serbian. |
| Apply only closes the card; card returns next launch if no flag was tapped | ✓ | Fresh install, Apply, relaunch: card shown again. |
| Landing: orbit animation, "Sign in" opens Login | ✓ | Orbit moving between screenshots. |
| Landing: "Register" toast | ✓ | "Not part of this demo" pill (Serbian text when sr). |
| Login: layout vs `03-login.png` | ✓ | Same in dark and light. |
| Login: back chevron to Landing | ✓ | |
| Login: Forgot password, Google, Apple toasts | ✓ | |
| Login: Sign in disabled until both fields have text | ✓ | Disabled style with empty fields, enabled once both filled. |
| Login: eye toggles password visibility | ✓ | |
| Login: wrong password toast "The request failed." (no inline text) | ✓ | Served in Serbian ("Zahtev nije uspeo.") while language was sr. |
| Login: right password opens Home, session stored | ✓ | demo@fni.app / demo1234. |
| Login: form stays visible above the keyboard | ✓ | Software keyboard up (hardware keyboard disconnected: `ConnectHardwareKeyboard` false, and `AutomaticMinimizationEnabled` false in the device's `com.apple.keyboard.preferences`, then device rebooted). The form scrolls to its end: email, password and Sign in (y 355-415) sit above the keyboard (top y 583); Sign in reachable and works with a single tap. |
| Home: list scrolls (virtualized) | ✓ | |
| Home: sport dropdown | ✓ | Opens, scrolls with touch drags to the last sport (Board games, 14th); choosing it filters the list to the Board games game. Fixed in the framework (see below). |
| Home: sort, five options | ✓ | Closest (default), price ascending (800/200 first), price descending (7200/900 first), earliest (4 Jan 08:00 first), latest (2 Feb 20:00 first). Panel matches `10-sort.png`. |
| Home: filter Apply / Reset / Cancel | ✓ | Panel matches `11-filter.png`. Apply 500-600 filtered to the 550 RSD games; Cancel closed and kept the filter; Reset cleared the fields. |
| Home: card tap and "Sign up" button open Details (button does not sign up) | ✓ | |
| Home: round "+" toast | ✓ | |
| Card rows (sport, place, N (M missing), 1hr, Terrain - Venue, total and per-player price) | ✓ | Layout matches `04-home.png`. Serbian weekday "PONEDELJAK" wraps to two lines in the date column (real-app layout, not changed). |
| Details: layout vs `05-details.png` / `06-details-bottom.png` | ✓ | |
| Details: share, organizer chip, Players overview, See on map toasts | ✓ | |
| Details: Sign up | ✓ | Missing dropped 4 to 3, button gone, game on My games, "+1" avatar chip appears (the "DP" avatar is the fifth, first four are shown), card in the list shows 3 missing. |
| My games: Upcoming / Finished | ✓ | Upcoming shows the signed-up game with a "Details" button; Finished shows "no finished games" text. Sign-ups gone after relaunch, Upcoming shows "There are currently no upcoming games." |
| Chats: list vs `07-chats.png` | ✓ | |
| Chats: "+" toast | ✓ | |
| Chats: search filters by room name | ✓ | "ana" filtered to the rooms with "ana" in the name. |
| Chats: open room, opens at newest | ✓ | Matches `08-chat-room.png` layout. |
| Group room: header icon toast | ✓ after fix | Group rooms had no header icon (the demo store did not set the room admin, so the app treated them as direct rooms). Fixed in `Demo/SliceDemoStore.cs`. After the fix the icon shows and taps give the toast. |
| Send message: field clears, bubble at bottom, room moves to top with the new last message | ✓ | Empty send does nothing. |
| Profile: layout vs `09-profile.png`, row order, nothing below Sign out | ✓ | |
| Profile: pencil badge, Add/change sport, Edit information, Terms, Privacy, Ad privacy toasts | ✓ | |
| Theme: follows the system until the switch is flipped | ✓ | First launch followed dark and light system appearance. |
| Theme: Dark mode switch, stored on relaunch | ✓ | Switched to light, relaunch stayed light (system was dark at that time). |
| Language: row expands inline with three flags, tap switches and stores at once | ✓ | |
| Language stored on relaunch | ✓ | English kept after relaunch. |
| Sign out returns to Landing | ✓ | |
| Relaunch after sign out opens Landing | ✓ | |
| Relaunch while signed in opens Home | ✓ | |

## iOS framework fixes found while walking (2026-12-11)

- Sport dropdown did not scroll: `UIScrollView` never cancels a touch held by a `UIControl`,
  and every dropdown row is covered by a `UIButton` while DotNative turns `delaysContentTouches`
  off, so a drag never began scrolling. `NativeScroll` (`native/core/src/platform/ios/scroll.rs`)
  now overrides `touchesShouldCancelInContentView:` for buttons, as `NativeCollection` already
  did. Applies to any ScrollView with button content. The macOS adapter uses NSScrollView, which
  has no such rule, so it was not changed for this.
- First tap on Sign in lost after typing: typing into the email field flipped the inline
  validation message (a sibling swap in the form's child list), and the iOS reconcile
  (`native/core/src/platform/ios.rs`, child list sync) removed and re-added every child view,
  including the focused text field. Removing a view from its window resigns first responder, so
  the keyboard dropped mid-typing and the layout jumped under the next tap. Only dropped
  children are detached now; the same change was applied to `macos.rs`.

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
- Release APK built with `--bindings --release` after the framework fix below; fresh install on a cold-booted emulator.
- "Forgot your password?" is centred and regular now (was left aligned and bold). Cause: Android honoured the requested
  weight within the multi-face "Rounded Mplus 1c" family and left-aligned Button text, iOS draws the node's font asset
  face and UIButton centres. Fixed in `native/core/src/platform/android.rs` (`face_weight`) and `NativeHost.java`
  (Button text centred; the six tracked copies are identical). "Apply", the selected language label and the filter
  links are regular as on iOS.
- A toast shown while the soft keyboard is up (wrong password) is hidden behind the keyboard; it shows after the
  keyboard is dismissed.
- The area above the organizer chip on Details is empty (the real app draws a native map there).

## Details top card (2026-12-11)

The Game details top card used to be empty: the real app puts an AdMob banner there
(`Host.Details.Advertisement = () => mobileAds.Banner(6)`) and the slice has no ad SDK. Now
`Samples/FaliNamIgrac/Routes.Integrations.cs` wires `Details.Advertisement` under `#if FNI_SLICE` to
`new Image(FniAssets.Image("images/map.jpg"))` with cover fit, 100% width and height, so the card shows the
same static map image as the other three apps (width = screen - 32, height = width / 1.2, radius 16, info chip on
top). The only change outside the slice folder; the non-slice build is unchanged. Verified by screenshot on the
iOS simulator and the Android emulator (Release builds).
