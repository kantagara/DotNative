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

## Verification (each implementation)

1. Build Release for the iOS simulator and run it on your assigned simulator.
2. Walk the reference path: language → landing → login (type the password
   fast) → home → sort → filter → details → back → chats → room → send →
   back → profile → dark mode off/on → sign out.
3. Save your screenshots as `<Framework>/screens/NN-name.png` with the same
   numbers as `reference/`, and compare each pair yourself.
4. Build Android Release (do not start an emulator).
5. Update `<Framework>/PLUGINS.md` and `<Framework>/PARITY-NOTES.md` (what
   differs from the reference and why, one line each).
