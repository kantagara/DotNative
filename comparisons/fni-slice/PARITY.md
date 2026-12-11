# FNI slice: parity checklist

**DotNative side:** measured with `DotNativeSlice/`, which compiles the real
`Samples/FaliNamIgrac` screens and demo services (not a rewrite) without any
plugin package or native SDK: no Firebase, AdMob, Cognito/AWS, Hive, PDF,
pickers, storage, share, maps or toast plugins. `DotNativeSlice/Shims` holds
inert managed stand-ins for the plugin types the app code names; preferences
and secure storage are app-private files. Three pure-managed libraries stay
because the screens draw with them: Composition (state notifiers), Localization
(generated strings) and Svg (tab bar and sport icons). The Android APK is the
Gradle release variant, debug-signed and without R8. Lines of code count only
the slice screens (see `FNI_SLICE_FILES` in `measure.py`). The full app with
its plugins can still be measured with `--only dotnative-full`; it is not part
of the comparison.

The first slices were too shallow to compare. Every implementation (DotNative,
MAUI, Avalonia, Uno) must now match the **real FaliNamIgrac app** screen by
screen. The reference is the real app running in demo mode; screenshots are in
`reference/` (iPhone 17 Pro, 402x874 pt, dark theme). The real source is in
`Samples/FaliNamIgrac/Features/**/Ui/`. Read both before you write a screen.

"Done" means: a person comparing your screenshot with the reference screenshot
sees the same layout, the same texts, the same images and icons, the same
colours, and every control listed below works.

## Shared rules

- Data comes only from `Shared` (`Fixtures`, `SliceData`, `FakeAuthService`,
  `Strings`). `SliceData` has the organizer, player names, missing count,
  total/per-player price, duration, chat histories, nickname and phone.
  Do not invent other data. Sign-in: `demo@fni.app` / `demo1234`.
- Assets come only from `Shared/Assets` (fonts, flags, images, thumbnails,
  sports). Link them into your app; do not copy them into your folder.
- Font: `M PLUS Rounded 1c` (Regular/Medium/Bold) for all text. Icons:
  `MaterialIcons-Regular.otf` glyphs (the real app uses the same codepoints;
  read them from the FNI source, e.g. `""`). No emoji, no other icon set.
- Dark theme colours (from `Samples/FaliNamIgrac/Core/Ui/FniTheme.cs`):
  background `#0D0D0D`, secondary background `#161616`, surface `#252525`,
  text `#D9D9D9`, muted text `#A0A0A0`, primary `#3C5EF5`, on-primary white,
  error `#EE6D6D`. Price pill: background `#D4F5D0`, text `#2EAA3A`.
- Corner radius 24 for big cards/buttons, 16 for inner cards, full circle for
  avatars. Horizontal page padding 16.
- Lists must be virtualized (native recycling list). The games list holds all
  2,000 fixture games; chats hold all 60 rooms.
- Startup probe: call `StartupProbe` once, after the first screen is drawn.

## Screens

### 1. Language picker (first launch only) — `reference/01-language.png`
Source: `Features/Landing/Ui/LandingScreen.cs`.
- Landing screen dimmed behind a rounded dark card (radius 32).
- `images/languages.png` (flags speech bubble), title "Choose language".
- Three round flag buttons with labels: Srpski (`flags/serbia.png`),
  English (`flags/uk.png`), Русский (`flags/ru.png`). The selected one has a
  primary-colour ring.
- Full-width primary "Apply" button: stores the choice (key-value store) and
  closes the card. Not shown again on next launch.

### 2. Landing — `reference/02-landing.png`
Source: `LandingScreen.cs`, `OrbitMotion.cs`.
- Two dashed concentric circles (primary colour, ~30% alpha) with six round
  images orbiting slowly (`images/landing_circle_1..6.png`), `images/logo.png`
  in the centre.
- Title "Missing a player?" (bold, ~34pt), subtitle "Find a team or a player
  for your favorite sports!" (muted).
- Full-width primary button "Sign in" with a right-arrow icon → Login.
- "Don't have a profile? **Register**" (Register in primary, bold) → shows a
  toast "Registration is not part of this demo".

### 3. Login — `reference/03-login.png`
Source: `Features/Auth/Ui/LoginScreen.cs`.
- Back chevron (top-left) → Landing.
- Horizontal strip of overlapping round avatars with the logo in the middle.
- Title "Sign in", subtitle "Welcome back! Sign in to your account."
- Email field and password field: surface background, radius 24, height 56,
  1px primary border when focused. Password field has an eye icon that toggles
  visibility.
- "Forgot your password?" link (primary) → toast "Not part of this demo".
- Primary "Sign in →" button, dimmed (`#1B2140`) and disabled until both
  fields are non-empty. Wrong credentials → error text under the fields.
- "or sign in with" and two square buttons (Google, Apple glyphs) → toast.
- Success → Home (tab 1), and the session is remembered (secure store), so the
  next launch opens Home directly.

### 4. Home: games — `reference/04-home.png`, `10-sort.png`, `11-filter.png`
Source: `Features/Catalog/Ui/HomeScreen.cs`, `HomeGameCard.cs`,
`HomeFilters.cs`, `HomeTabBar.cs`.
- Title "Available games" (bold, centred).
- Toolbar: sport dropdown (sport icon + "All sports" + chevron) that opens a
  list of all sports with icons and filters the list; sort icon button that
  opens an inline panel with 5 options (Closest location, Price ascending,
  Price descending, Earliest in time, Latest in time; selected in primary);
  filter icon button that opens an inline panel (min/max price per player
  fields, distance 0–200 default 100, Apply / Reset / Cancel). Sorting and
  filtering really change the list.
- Game card (see reference): outer card `#0D0D0D` on `#161616`, radius 24.
  Left column: clock icon, weekday in capitals, date `d.MM.`, time `HH:mm`,
  thumbnail (`thumbnails/…`, mapping in `HomeGameCard.cs` `Thumbnail()`),
  radius 16. Right inner card: sport icon + name, globe icon + place,
  people icon + "N (M missing)", clock icon + duration "1hr", green price pill
  (group icon + total "1000 RSD", person icon + per-player "250 RSD").
  Below: full-width "Sign up →" button (surface colour).
- Tap a card → Game details. "Sign up" → toast "Signed up" and the missing
  count goes down by one.
- Bottom tab bar (`HomeTabBar.cs`): rounded top corners, notch with a
  floating round primary "+" button in the centre, four icons (Games,
  My games, Chats, Profile avatar with initials). Selected icon is white,
  others muted. "+" → toast "Creating games is not part of this demo".
  My games tab: same card list filtered to games the user signed up for.

### 5. Game details — `reference/05-details.png`, `06-details-bottom.png`
Source: `Features/Catalog/Ui/GameDetailsScreen.cs`.
- Back chevron and share icon in the top bar. Share opens the native share
  sheet with the game text.
- Top image area: `images/map.jpg` (static), full width, ~45% of height.
- Summary chip over the image bottom-left: sport (bold), long date
  "11. December 2026", time range "20:00 - 21:00", organizer initials avatar +
  name.
- "Details" card (radius 24, `#161616`): "Who are the players?" with
  overlapping initials avatars (primary 50% fill) and "Players overview" link
  (toast); "Sport?"; "Where?" + "See on map" link that opens the native maps
  app at the game's coordinates; "Field type"; "Total game price" with
  "250 RSD per player"; "Number of players" "N (M missing)".
- Full-width primary "Sign up →" at the bottom of the card.

### 6. Chats — `reference/07-chats.png`, `08-chat-room.png`
Source: `Features/Catalog/Ui/HomeChats.cs`.
- Title "Chats" (bold, left) and "+" icon (toast).
- Search field (surface, radius 24, search icon on the right) that filters
  rooms by name as you type.
- Row: 56pt light-grey initials avatar, name (bold), last message (muted),
  time `dd.MM HH:mm` on the right. Tap → chat room.
- Chat room: back arrow, avatar + name header, messages in a virtualized list
  scrolled to the newest; incoming bubbles `#252525` on the left with the
  sender avatar, outgoing bubbles primary on the right, radius 24. Composer at
  the bottom ("Write a message…", send icon); sending appends the message.

### 7. Profile — `reference/09-profile.png`
Source: `Features/Catalog/Ui/HomeProfile.cs`.
- Large rounded-square primary avatar with initials and a small light edit
  badge (pencil). Tap → native photo picker; the chosen photo replaces the
  initials.
- "Hello, Demo", nickname, phone.
- "Choose" heading and rows separated by thin lines, each with a right arrow:
  Add or change a sport, Edit your information, Dark mode (switch, toggles
  light/dark theme for the whole app), Language (reopens the language card),
  Terms of service and Privacy policy (open the URL in the browser),
  Ad privacy settings (toast), Sign out (clears the session → Landing).

## Not in the slice

Registration, onboarding, recovery, game editor, reporting, notifications,
ads, PDF. Do not build them; the toasts above stand in for them.

## Results (2026-12-11)

Everything below states what was actually run. A tick means the row was exercised at runtime with the Release build on
that platform; a dash means it was not, with the reason in the notes. Per-app detail (including the iOS walks done on
the four simulators) is in each app's `PARITY-NOTES.md`.

Test setup: iOS = one iPhone 17 Pro simulator per app (iOS 26.5), Release, simulator AOT. Android = emulator-5554
(Pixel-class 1080x2400, API 36 image, dark system theme), Release APK. The emulator ran with 4096 MB RAM, not 2 GB:
at 2 GB it starved (system services crashed, installs hung). Several walk sessions on it were lost to ANR dialogs and
frozen frames while the host (load average 20 to 470, other workers building) was busy; see "Honest remaining
differences".

### Packages (output of `python3 comparisons/fni-slice/tools/audit.py`, verdict PASS)

```
FniSlice.Shared: packages none; sdk ['Microsoft.NET.ILLink.Tasks']

dotnative
  DotNativeSlice: referenced none
    added by the SDK: none
    transitive: 2
  DotNative: referenced ['Microsoft.Extensions.DependencyInjection']
    added by the SDK: Microsoft.NET.ILLink.Tasks
    transitive: 1
  dotnative all targets: links 82/82 shared images and fonts (21,660,181 bytes); 0 of its own
  dotnative iOS .app: 50.1 MB; 82/82 shared files found as identical bytes
  dotnative Android .apk: 41.1 MB; 82/82 shared files found as identical bytes

maui
  Maui: referenced ['Microsoft.Maui.Controls']
    added by the SDK: Microsoft.NET.ILLink.Tasks
    transitive: 111
  maui net10.0-ios: links 82/82 shared images and fonts (21,660,181 bytes); 0 of its own
  maui net10.0-android: links 82/82 shared images and fonts (21,660,181 bytes); 0 of its own
  maui iOS .app: 118.6 MB; 82/82 shared files found as identical bytes
  maui Android .apk: 29.3 MB; 82/82 shared files found as identical bytes

avalonia
  FniSlice.Avalonia: referenced ['Avalonia', 'Avalonia.Themes.Fluent']
    added by the SDK: none
    transitive: 3
  FniSlice.Avalonia.iOS: referenced ['Avalonia.iOS']
    added by the SDK: Microsoft.NET.ILLink.Tasks
    transitive: 14
  FniSlice.Avalonia.Android: referenced ['Avalonia.Android']
    added by the SDK: Microsoft.NET.ILLink.Tasks
    transitive: 58
  avalonia all targets: links 82/82 shared images and fonts (21,660,181 bytes); 0 of its own
  avalonia iOS .app: 116.4 MB; 82/82 shared files found as identical bytes
  avalonia Android .apk: 26.5 MB; 0/82 shared files found as identical bytes

uno
  Uno: referenced none
    added by the SDK: HarfBuzzSharp.NativeAssets.Android, HarfBuzzSharp.NativeAssets.iOS, Microsoft.NET.ILLink.Tasks, SkiaSharp.NativeAssets.Android, SkiaSharp.NativeAssets.iOS, Uno.Resizetizer, Uno.Sdk.Extras, Uno.WinUI, Uno.WinUI.Composition.Skia, Uno.WinUI.Runtime.Android, Uno.WinUI.Runtime.AppleUIKit, Xamarin.AndroidX.AppCompat, Xamarin.AndroidX.Core.SplashScreen
    transitive: 81
  uno net10.0-ios: links 82/82 shared images and fonts (21,660,181 bytes); 0 of its own
  uno net10.0-android: links 82/82 shared images and fonts (21,660,181 bytes); 0 of its own
  uno iOS .app: 216.5 MB; 82/82 shared files found as identical bytes
  uno Android .apk: 33.2 MB; 23/82 shared files found as identical bytes

PASS: every app references only its framework and the shared project, and links every shared image and font.
```

- DotNative: the slice references no package of its own; the `DotNative` runtime project references
  `Microsoft.Extensions.DependencyInjection` (and the SDK's ILLink tasks). No plugin, no native SDK.
- MAUI: `Microsoft.Maui.Controls` only; 111 transitive packages (including Microsoft.Maui.Essentials and its
  SecurityCrypto transitive). Nothing added by us.
- Avalonia: `Avalonia`, `Avalonia.Themes.Fluent`, `Avalonia.iOS`, `Avalonia.Android`; no Skia/Fonts extras beyond what
  those pull in transitively.
- Uno: no `PackageReference`; the Uno.Sdk adds Uno.WinUI(+Composition.Skia, Runtime.Android, Runtime.AppleUIKit),
  Uno.Resizetizer, Uno.Sdk.Extras, SkiaSharp/HarfBuzzSharp native assets, AndroidX AppCompat and Core.SplashScreen.
  These come with the SDK and cannot be removed.

### Assets and size

All four link the same `Shared/Assets`: 82 files, 21,660,181 bytes (images, flags, sports, thumbnails, fonts).

| App | iOS .app | Android APK (Release) | Assets in the package |
|---|---|---|---|
| DotNative | 50.1 MB | 41.1 MB (49.5 MB before the assets moved out of the native library) | identical bytes (82/82) |
| MAUI | 118.6 MB | 29.3 MB | identical bytes (82/82) |
| Avalonia | 116.4 MB | 26.5 MB | embedded in the assembly (0/82 as separate files) |
| Uno | 216.5 MB | 33.2 MB | 23/82 as separate files, rest embedded |

### R8 and resource shrinking

| App | R8 (code shrinking) | Resource shrinking |
|---|---|---|
| DotNative | not applicable: the app is a NativeAOT library, the Gradle release variant has minify off | off |
| MAUI | on (`AndroidLinkTool=r8`) | `AndroidLinkResources=true`, APK size unchanged (29.29 MB), the SDK seems to apply it already |
| Avalonia | on (`AndroidLinkTool=r8`, `proguard.cfg` keeps the view classes AppCompat inflates) | on (`AndroidEnableResourceShrinking=true`) |
| Uno | on (`r8`) | not available: the property does not exist in Microsoft.Android.Sdk; not shrunk |

### Checklist: iOS and Android per app

D = DotNative, M = MAUI, A = Avalonia, U = Uno. Each cell is iOS / Android.
Android cells for DotNative come from the pre-asset-move APK; DotNative Android has to be re-walked on the new build.

| Row | D | M | A | U |
|---|---|---|---|---|
| Language card on first launch, flag switches, Apply stores | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Card returns when only Apply was pressed | ✓ / – | ✓ / ✓ | ✓ / ✓ | ✓ / – |
| Landing, orbit, Sign in | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Register toast | ✓ / – | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Login: back, eye, Sign in disabled while empty | ✓ / – | ✓ / ✓ (dimmed) | ✓ / ✓ | ✓ / ✓ |
| Login: wrong password toast, right password to Home | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Login: Forgot, Google, Apple toasts | ✓ / – | ✓ / – | ✓ / ✓ | ✓ / ✓ |
| Login: form and Sign in reachable with keyboard up | ✓ / ✓ | ✓ / see notes | ✓ / ✓ | ✓ / ✓ |
| Home list scroll (virtualized) | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Sport dropdown | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Sort, five options | ✓ / panel only | ✓ / ✓ | ✓ / panel only | ✓ / ✓ |
| Filter Apply / Reset / Cancel | ✓ / panel only | ✓ / ✓ | ✓ / panel only | ✓ / panel only |
| Card tap and card "Sign up" open Details | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Details: Sign up (missing -1, DP chip, button gone) | ✓ / – | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Details: share, chip, Players overview, See on map toasts | ✓ / – | ✓ / ✓ | ✓ / See on map only | ✓ / ✓ |
| Home and Chats "+" toasts | ✓ / – | ✓ / ✓ | ✓ / – | ✓ / ✓ |
| My games Upcoming / Finished | ✓ / – | ✓ / ✓ | ✓ / ✓ (Upcoming) | ✓ / ✓ |
| Chats: list, search, open room | ✓ / – | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Group room header icon toast | ✓ / – | ✓ / ✓ | ✓ / – | ✓ / ✓ |
| Send message, room moves to top | ✓ / – | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Profile rows, pencil/sport/info/Terms/Privacy/Ad toasts | ✓ / – | ✓ / ✓ | ✓ / ✓ (Ad privacy, Terms, Edit, Add) | ✓ / ✓ |
| Theme follows system, then Dark mode switch (light and dark) | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Language switch inline on Profile | ✓ / – | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Sign out, relaunch shows Landing | ✓ / – | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ |
| Relaunch while signed in opens Home, language and theme kept | ✓ / – | ✓ / ✓ | ✓ / ✓ | ✓ / – |
| System bars follow the theme (Android) | n/a / ✓ | n/a / ✓ | n/a / ✓ | n/a / ✓ |

Android cells with a dash for DotNative and a few others were not run: the shared emulator froze repeatedly under
host load during this pass (ANR dialogs "System UI isn't responding", empty screenshots, 40 s cold starts), and the
DotNative Android APK changed afterwards (assets moved into the APK), so its Android walk must be repeated on the new
build in a calm environment.

### Fixes made in this pass

- DotNative Android: system bars stayed black. Cause: the window is created from the launch theme with
  `windowDrawsSystemBarBackgrounds` off, so the system painted opaque black behind the transparent bars. The runner now
  sets `FLAG_DRAWS_SYSTEM_BAR_BACKGROUNDS` (template and all NativeHost.java copies). Bars now follow the theme.
- DotNative login (real FaliNamIgrac `LoginScreen`): with the keyboard up the form scrolls to its end so Sign in stays
  reachable.
- Avalonia: login scrolls Sign in into view above the keyboard; Russian "Ad privacy settings" wraps; filter panel
  grows to its content (Apply/Reset/Cancel were clipped).
- MAUI: login scrolls to its end when the keyboard comes up or after it already has focus.
- Uno: filter panel grows to its content (Apply/Reset/Cancel were clipped on iOS).
- "Filter panel isn't responding" on DotNative Android: not reproduced on a healthy idle emulator (panel opened, typed
  into the price field, no ANR). The earlier dialogs appeared while the host load was above 20 and the emulator had
  2 GB; the same dialogs appeared for MAUI, Uno and the System UI under such load, so it is not specific to DotNative.

## Honest remaining differences

- Package counts are not equal by nature: MAUI brings 111 transitive packages (Essentials, SecurityCrypto and others),
  Avalonia 3 to 58 per head, Uno's SDK adds the Uno.WinUI family, SkiaSharp, HarfBuzzSharp, AppCompat and
  SplashScreen. DotNative has none besides Microsoft.Extensions.DependencyInjection.
- R8 and resource shrinking are not the same everywhere (table above); DotNative has no R8 because it ships native code.
- DotNative Android: the Forgot password link is left aligned and bold (the real app's `Button` has no centre option),
  the other three copy `reference/03-login.png` (centred, regular). Not changed to keep the real app untouched.
- MAUI on iOS shows the simulator's "Save Password?" sheet after sign in (system UI).
- Uno: Android runs JIT, cold start is several seconds slower than the others; the profile screen scrolls under the
  status bar.
- Avalonia: the language card does not emphasise the selected flag as DotNative does (ring/bold).
- MAUI Android: login with the soft keyboard: the final fix (scroll again when the form shrinks) was built but its Android
  check was lost to the emulator freezing; iOS was verified.
- Emulator RAM was 4 GB, not 2 GB (see above).
- Real-app files touched for the comparison: `Samples/FaliNamIgrac/Features/Auth/Ui/LoginScreen.cs` (keyboard scroll) and
  `templates/DotNative.App` plus the sample copies of `NativeHost.java` (system bar flag). No native/core Rust change
  from this pass.
