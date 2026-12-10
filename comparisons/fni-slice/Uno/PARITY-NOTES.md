# Uno: differences from the reference (PARITY.md)

Status: code rewritten for all seven screens. Not yet verified on the simulator (see the build section at the end). Each line is one difference and its reason.

## Screens

1. Language card (`Controls/LanguageCard`): flags, selection ring and Apply are in place. Russian stores "ru" but the Shared `Strings` table only has English and Serbian, so the UI text stays English.
2. Landing (`Pages/LandingPage`): orbit (two dashed rings, six images, logo), title, subtitle, Sign in with arrow, Register toast. The orbit runs on a 16 ms DispatcherTimer. The exact ring radii are estimates from the screenshot.
3. Login (`Pages/LoginPage`): avatar strip, fields, eye toggle, errors, disabled button, Forgot toast, social buttons. Google and Apple logos are text ("G" and "Apple") because brand glyphs are not in Shared/Assets.
4. Home games (`Pages/HomePage`): sport flyout, sort and filter panels, game cards, Sign up, tab bar. The sort and filter panels push the list down instead of overlaying it. The tab bar has no concave notch; the "+" button floats above its centre. The "All sports" icon is blank; the reference uses a mixed-ball image that is not in Shared/Assets. Distance is measured from central Belgrade (a constant in code, not in Shared data). The reference's "4 (-1 missing)" on details is a real-app quirk. Details show "(0 missing)" because the count is clamped.
5. Game details (`Pages/GameDetailsPage`): map image, summary chip, details rows, Sign up, See on map (Launcher), Share (DataTransferManager). The top bar is drawn over the map image. The "Field type" row has no value, as in the reference. The overlapping player avatars use initials from `SliceData`.
6. Chats (`HomePage` chats tab) and chat room (`Pages/ChatRoomPage`): search filter, virtualized list, bubbles, composer. The "+" button and the room's back arrow use the MaterialIcons glyphs.
7. Profile (`HomePage` profile tab): photo picker (FileOpenPicker), dark mode switch (changes RequestedTheme and persists), language row (reopens the card), Terms and Privacy (Launcher), Ad privacy (toast), Sign out.

## Assumptions to check

- Terms and Privacy URLs (`https://fni.app/terms`, `https://fni.app/privacy`) are not in Shared. They are placeholders chosen in code, so the real URLs must be set before relying on those rows.
- The Light theme colours in `App.xaml` are not in FniSlice's spec; they are chosen to match the dark palette.
- Icon codepoints come from the FNI sources where they appear there (back arrow `E092`, send `E571`, search `E567`, edit `E3C9`, visibility `E6BD`/`E6BE`, check `E83A`). Others are standard MaterialIcons values (for example `E5C8` arrow, `E5C4` back, `E8B5` schedule, `E7FB` people, `E0C8` place, `E80B` public, `E8D5` swap_vert, `E429` tune, `E878` event, `E7EF` groups, `E0CB` chat_bubble, `E80D` share, `E8F4`/`E8F5` visibility). They were NOT checked against the font file (no font tooling was run), so each icon needs a look on the simulator.

## Not done

- The shared `Native.ios.cs` and `Native.android.cs` still contain `ShareText`. It is no longer called, since share now uses DataTransferManager.
- Android: not built in this pass (see below).

## Verification so far

- iOS Release build (iossimulator-arm64): 0 errors, 2433 warnings (trimming and Uno-generated, not reviewed one by one).
- Installed and launched on 599E7E9A-B5F7-4D0A-98D0-AFCEE5732A92. Landing screenshot with the language card: `screens/02-landing.png`. The card matches the reference: flags, ring on English, Apply.
- Simulator tap access was NOT granted to this session (the iOS Simulator control tool returned "not granted"). So the walk-through (login, home, sort, filter, details, chats, profile) and the screenshots 03 to 11 were NOT taken. Nothing after the language card has been checked on screen.
- Known defect: the arrow glyph `&#xE5C8;` renders as an unrelated icon on the Landing "Sign in" button. The codepoints in this file were not checked against the font file, so the other glyphs need checking too (or replace the arrows with a Path).
- Scroll benchmark (`FNI_BENCH=scroll`, launched with `xcrun simctl launch --console-pty`): `FNI_SCROLL frames=600 expected_ms=16.67 p50_ms=16.67 p95_ms=16.67 p99_ms=16.67 max_ms=16.67 hitches=0 hitch_ms_per_s=0.0`. The bench skips the language card and login and opens Home on the games tab.
