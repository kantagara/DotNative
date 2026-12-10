# FNI slice: one app, four frameworks

The same small app, a vertical slice of `Samples/FaliNamIgrac` (FNI), is built
in DotNative, .NET MAUI, Avalonia and Uno Platform. It is used to compare code
size, plugin availability, app size, startup, memory, scroll performance and
build time. Every framework implements **exactly** the screens and behaviour
below. Do not add features. Do not skip features silently: if something cannot
be done, write why in that framework's `NOTES.md`.

## Layout

```
comparisons/fni-slice/
  SPEC.md                 this file
  Shared/                 plain net10.0 class library, no UI, used by all four
  DotNative/              DotNative app
  Maui/                   .NET MAUI app
  Avalonia/               Avalonia app (Android + iOS heads)
  Uno/                    Uno Platform app (Uno.Sdk single project)
  results/                measurements (filled in later, not by app agents)
```

Each app folder contains: the project, `NOTES.md` (what was hard, what was
stubbed, versions used) and `PLUGINS.md` (see "Plugins").

## Identity

| | Value |
|---|---|
| App name | FNI Slice |
| Bundle / package id | `com.fnislice.<framework>` lowercase: `dotnative`, `maui`, `avalonia`, `uno` |
| Target framework | net10.0-ios and net10.0-android (plus whatever the framework needs) |
| Min versions | iOS 16, Android API 30 |
| Release builds | Release, trimmed; NativeAOT where the framework supports it on that platform, otherwise its default AOT mode. Write the mode in NOTES.md. |

## Shared library (`Shared/`, namespace `FniSlice.Shared`)

Already written. Do **not** change it from an app folder. It contains:

- `Models.cs`: `Sport`, `Game`, `Chat`, `ChatMessage`, `UserProfile` records.
- `Fixtures.cs`: `Fixtures.Games` (2,000 deterministic games), `Fixtures.Chats`
  (60), `Fixtures.Sports` (12). Deterministic: same data every run.
- `IAuthService` with `FakeAuthService` (accepts `demo@fni.app` / `demo1234`,
  250 ms delay) and `CognitoAuthService` (AWS Cognito SRP via
  `Amazon.Extensions.CognitoAuthentication`). `AuthServiceFactory.Create()`
  returns Cognito when env `FNI_POOL_ID` and `FNI_CLIENT_ID` are set, otherwise
  the fake.
- `Strings.cs`: `Strings.Get(key, lang)` for `en` and `sr`; all UI text comes
  from here (no framework-specific localization).
- `IKeyValueStore` / `ISecureStore` interfaces that each app implements with
  its platform plugin (see Plugins).
- `StartupProbe.MarkFirstFrame()` — each app calls this exactly once when the
  first screen is visible; it logs `FNI_FIRST_FRAME unix_ms=<wall clock> since_start_ms=<ms or unavailable>`.

Sport icons: `Shared/Assets/sports/*.png` (copied from FNI, MIT per
`Samples/FaliNamIgrac/Resources/ASSET_PROVENANCE.md`). Include them in the app
the framework's normal way.

## Screens

Reference implementation for look and behaviour: the FNI files listed. Copy the
look (colours, spacing, order of elements) approximately; pixel matching is not
needed. Colours: primary `#1E6BFF`, background `#FFFFFF`, text `#111111`,
secondary text `#6B7280`, card `#F3F4F6`, corner radius 12, base spacing 16.

1. **Landing** (`Features/Landing/Ui/LandingScreen.cs`): app name, one sport
   image, buttons "Log in" and "Language: EN/SR" (toggles language for the whole
   app and saves it with `IKeyValueStore` key `lang`). Call
   `StartupProbe.MarkFirstFrame()` when this screen is first shown.
2. **Login** (`Features/Auth/Ui/LoginScreen.cs`): email + password fields
   (password masked, email keyboard), "Log in" button with a busy state, error
   text on failure. On success store the token with `ISecureStore` key `token`
   and go to Home. If a token exists at startup, open Home directly.
3. **Home** (`Features/Catalog/Ui/HomeScreen.cs`, `HomeGameCard.cs`,
   `HomeFilters.cs`): bottom tabs **Games / Chats / Profile**.
   - Games tab: horizontal row of sport filter chips (All + 12 sports, single
     select) above a **virtualized vertical list of all 2,000 games** (filtered
     by sport). Card: sport icon 48x48, title, place, date/time, "x/y players"
     and a price badge. Tap opens Game details.
4. **Game details** (`Features/Catalog/Ui/GameDetailsScreen.cs`): title, sport
   icon, description, place, time, players, price. Buttons: "Open in Maps"
   (open the platform maps app at the game's lat/lon), "Share" (system share
   sheet with text `"<title> — <place>"`), "Join" (shows a toast/snackbar
   "Joined" and increments the player count on screen only).
5. **Chats tab** (`Features/Catalog/Ui/HomeChats.cs`): search field that
   filters `Fixtures.Chats` by name (case-insensitive, as you type), list rows
   with avatar initials circle, name, last message, time.
6. **Profile tab** (`Features/Catalog/Ui/HomeProfile.cs`): avatar (initials or
   the picked photo), "Change photo" (system photo picker, show the picked image),
   name, email, a "Notifications" switch saved with `IKeyValueStore` key
   `notifications`, "Log out" (deletes `token`, returns to Landing).

Navigation: Landing → Login → Home (replace, no back to Login); Home → Game
details uses push with system/back navigation.

## Plugins

Use the framework's own or community plugins first. Order of preference:
1. Official framework package (e.g. MAUI Essentials).
2. Well-known community package (state the NuGet id + version).
3. Your own platform code, only if under ~60 lines per platform.
4. Otherwise stub it (button shows "Not available") and say so.

| Capability | DotNative plugin used by FNI |
|---|---|
| Auth (Cognito) | `DotNative.Cognito` — in this slice all frameworks use the AWS SDK via Shared |
| Secure storage | `DotNative.SecureStorage` |
| Preferences | `DotNative.Preferences` |
| Photo picker | `DotNative.ImagePicker` |
| Share sheet | `DotNative.Share` |
| Open maps | `DotNative.MapLauncher` |
| Toast | `DotNative.Toast` |
| SVG icons | `DotNative.Svg` (slice uses PNG; just report SVG support) |
| Not in slice, report only | Firebase (messaging/analytics), Google Mobile Ads, PDF view, Hive (local DB), wheel date/time pickers, file picker, localization generator |

`PLUGINS.md` in each app folder: one table row per capability above with
columns: capability, package (id + version) or "own code" or "stub", works on
iOS (yes/no/untested), works on Android, lines of own code, notes. For the
"report only" rows, research whether a package exists for that framework and
write its NuGet id, or "none found".

## Rules for app agents

- Work only inside your framework folder. Never edit `Shared/`, other
  frameworks, or anything else in the repository.
- Use `~/.dotnet/dotnet` (SDK 10.0.405). Set `export DOTNET_ROOT=~/.dotnet
  PATH=~/.dotnet:$PATH`. Installing workloads into `~/.dotnet` is allowed (`dotnet workload install <id>`). Never use sudo.
- The project must build in Release for `net10.0-ios` (iossimulator-arm64) and
  `net10.0-android` (android-arm64). Write the exact build commands in NOTES.md.
- Launch it once on the iOS simulator and once on the Android emulator if one
  is running, confirm Landing shows, then stop. Do not leave apps running.
- Do not measure performance; that is done later in one pass for all four.
- No secrets, no `.env` files, no real backend. The fake auth must work offline.
- Keep code idiomatic for the framework (MVVM is fine for MAUI/Avalonia/Uno;
  components for DotNative). Do not over-engineer.
- When done, reply with: build status per platform, launch result, the list of
  stubs, and anything you could not finish.
