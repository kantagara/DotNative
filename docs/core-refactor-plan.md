# DotNative native core: refactoring and security plan

Analysed: worktree `/Users/keka/Documents/ChatGPT/dotNative/.claude/worktrees/agent-af1ee24342ff60a70`, branch `fni-parity` at `3c925ca`. Analysis only; no code was changed.

All paths below are relative to `native/core/` unless they start with `src/DotNative`, `templates/`, `Samples/`, `scripts/` or `deny.toml` (repo root).

## 0. Baseline (measured on this macOS machine)

| Check | Result |
|---|---|
| `cargo fmt --check` | clean |
| `cargo test --locked --lib` | 117 passed, 3 ignored |
| `cargo clippy --locked --all-targets -- -D warnings` (host = macOS/AppKit) | clean |
| same with `--features dev-host --all-targets`, `--features managed-host` | clean |
| `cargo clippy --locked --target aarch64-linux-android -- -D warnings` (also `--features managed-host`) | clean (check-only, no NDK needed) |
| `cargo clippy --locked --target aarch64-apple-ios-sim -- -D warnings` (also `--features dev-host`) | clean |
| `cargo clippy --locked --target x86_64-pc-windows-msvc --features desktop,dev-host -- -D warnings` | clean (check-only works from macOS) |
| `cargo clippy --target x86_64-unknown-linux-gnu --features desktop,dev-host` | cannot run on macOS (gtk4-sys needs pkg-config sysroot): Linux runner only |
| `cargo clippy --all-targets -- -W clippy::pedantic` | 648 warnings. Top groups: 136 infallible-cast (`as` where `From` works), about 130 truncating/wrapping/sign-losing `as` casts, 117 float `==`, 68 doc backticks, 31 missing `#[must_use]`. Worst files: `platform/macos.rs` 146, `tests.rs` 112, `engine.rs` 60, `native_controls.rs` 48 |
| `cargo audit`, `cargo deny` | not installed locally. CI runs `cargo deny` (`scripts/ci/jobs/deny.sh`, `deny.toml`). Advisory status below is read from `deny.toml`, not re-checked against the database |
| clippy in CI | not run anywhere (`scripts/`, `.github/` contain no clippy step); `Cargo.toml` has no `[lints]` table |

Size: 33.8k lines. God files: `tests.rs` 2562, `platform/macos.rs` 2410, `platform/desktop/linux.rs` 2206, `engine.rs` 2161, `platform/android.rs` 1830, `platform/ios.rs` 1696, `native_controls.rs` 1559, `protocol.rs` 1530.

`unsafe`: 557 sites, 23 `// SAFETY:` comments. No `static mut`. `transmute`: 4 in `platform/ios/text_input.rs`, 6 in `platform/desktop/windows/winui.rs`, 1 in `windows/frame_clock.rs`. `catch_unwind`: only `lib.rs:112` and `platform/ios.rs:1678`.

## 1. Findings

Severity: High = memory-unsafety or policy bypass reachable in a shipped configuration; Medium = needs an unusual precondition, or availability only; Low = hardening / hygiene.

### 1.1 Security

**S1 (High) Known-unsound `im::OrdSet` path is used; the advisory ignore is justified by a false statement.**
`deny.toml` ignores `RUSTSEC-2023-0126` with the reason "native/core only uses im::HashMap; the unsound path is OrdSet insertion, which is not used". `src/engine.rs:192` and `:194` declare `special: im::OrdSet<u32>` and `observers: im::OrdSet<u32>`, with inserts/removes at `engine.rs:314, 416, 418, 895, 896`. Three more ignores (`RUSTSEC-2026-0247`, `-0248`, `-0251`) cover `im`, `bitmaps`, `sized-chunks` being unmaintained. Fix: replace `im` with the maintained fork `imbl` (crates.io has 7.0.2) and delete the four ignores.

**S2 (High) Android WebView message bridge is reachable from every frame.**
`templates/DotNative.App/Platform/Android/.../NativeHost.java:1476` uses `addJavascriptInterface`, which Android exposes to all frames including cross-origin iframes. `WebMessageBridge.postMessage` (`NativeHost.java:1427-1434`) authorises with `web.getUrl()`, the main-frame URL, so a third-party iframe on an allowed page can post app messages (event 54). The Apple adapters reject non-main frames (`platform/macos/controls.rs:165`, `platform/ios/controls.rs:343-346`). Six tracked copies of `NativeHost.java` exist (template, `Samples/Counter`, `Samples/DatePickerDemo`, `Samples/FaliNamIgrac`, `Samples/WidgetSamples`, `comparisons/fni-slice/DotNativeSlice`); Counter and FaliNamIgrac are byte-identical to the template.

**S3 (Medium) Web allow-list uses a hand-rolled URL parser and gives `data:`/`about:` documents bridge access.**
`native_controls.rs:706-716` (`host`) splits on `/ ? #` and takes the text after the last `@`. A URL such as `https://evil.example\@allowed.example/` yields `allowed.example`, while WHATWG parsers treat `\` as a path separator (host `evil.example`). The platform web views usually hand back canonical URLs, so this is defence in depth, but `approve_once`/source loads take app-supplied strings. `policy_allows` (`native_controls.rs:724-743`) always allows `about` and `data` in restricted views, and `bridge_allows` (`:793-800`) reuses it, so a `data:` document in a restricted view may use the bridge. `decide_navigation` does not re-apply the control-character check that `valid_web_url` (`:451-460`) applies to source URLs.

**S4 (Medium) No decoded-size limit on images (decompression bomb).**
The wire caps encoded images at 8 MiB (`protocol.rs` opcodes 10 and 25) but nothing caps pixel dimensions. Decoders: `NativeHost.java:791` (`BitmapFactory.decodeByteArray`, full size; bounds are read at `:1576` but not enforced), `platform/ios.rs:179-203` (`UIImage::imageWithData`), `platform/macos.rs:541-545` (`NSImage::initWithData`), `platform/desktop/linux.rs:366`. Apps commonly pass downloaded bytes, so this is untrusted input; an 8 MiB PNG can decode to gigabytes and kill the process.

**S5 (Medium) Android: cached `jmethodID` used with `call_method_unchecked` on an unverified class.**
`platform/android.rs:183-184` declare `DetachPlatformView`/`MountPlatformView` with `Owner::Target`; `Bridge::resolve` (`:281-306`) caches the ID from the first target's runtime class and `Bridge::call` (`:337-344`) invokes it unchecked on every later view (`:707`, `:1245`). Soundness depends on `NativeHost.create` always returning `NodeView`, but `create` is `public` and overridable (`NativeHost.java:274-275`). A subclass returning another `View` class gives undefined behaviour in the JVM.

**S6 (Medium) A panic anywhere aborts the app; the "status 2 on panic" contract is only true in debug builds.**
`Cargo.toml` sets `panic = "abort"` for release, so `catch_unwind` at `lib.rs:112` and `platform/ios.rs:1678` is inert in shipped builds, and `include/dotnative_core.h:19` ("No Rust panic unwinds across this boundary") plus the `FLUSH_FATAL` panic path (`lib.rs:156-161`) describe behaviour that never happens there. The other 30 `extern "C"`/JNI exports have no guard at all (not UB since Rust 1.81: they abort). Panic sources reachable after commit: about 60 non-test `unwrap`/`expect` in `platform/macos.rs` and `platform/ios*.rs`; `RefCell::borrow_mut` in native callbacks, for example `platform/ios/navigation.rs:333` (borrow held across UIKit calls that fire delegate callbacks), `platform/android.rs:1688-1689` (`stop` while a flush is on the stack), `platform/macos.rs:2287`; nine `state().lock().unwrap()` in `plugins.rs`. This is an availability issue, not memory corruption.

**S7 (Medium) FFI contract gaps (pointer, length, thread, ownership).**
- `app_assets.rs:23` and `:43`: `name_len` has no upper bound before `slice::from_raw_parts`. `dotnative_asset_close` (`:51`) double-close is undefined behaviour guarded only by the caller (`src/DotNative/AppAssets.cs:104-108` does guard it with `Interlocked.Exchange`).
- `events.rs:333` `dotnative_open_activation` and `locale.rs:117,148` do not call `bind_thread`; an off-thread call writes to that thread's thread-local queue and the event is silently lost. `platform/android.rs:1726` (`NativeHost.locale`) has no `on_main_thread` check, unlike its siblings.
- `lib.rs:83-86`: `OWNER` is claimed by the first thread that calls `bind_thread` on non-Apple targets. A background-thread call to `dotnative_register_channel` before start makes that thread the owner and every later UI-thread call fails.
- `platform_view.rs:3` says `create` returns one owning reference; the header (`include/dotnative_core.h:107-118`) does not. `platform/ios.rs:953` (`Retained::from_raw`) and the macOS `Entry` adopt the pointer on that assumption. `Drop for NativeRegistry` (`platform/ios.rs:1436`) and `Drop for Registry` (`platform/macos.rs:2081`) never call `platform_view::detach` for hosted views.
- Header drift: `include/dotnative_core.h:36` says "currently 2" beside `#define DOTNATIVE_PROTOCOL_VERSION 3u`; `plugins.rs:105-107` returns `1` for an unknown reply ID, which the header (`:99-101`) does not list.
- Four exports repeat the same "copy out or return required length" logic by hand: `lib.rs:187`, `events.rs:169`, `plugins.rs:171`, `locale.rs:148`; five repeat null/length checks before `from_raw_parts`.

**S8 (Medium) `unsafe` invariants are undocumented and unlinted.**
557 sites, 23 `SAFETY` comments. Zero `SAFETY` comments in `platform/ios/{controls,gestures,navigation,collection,modal,text_input,accessibility,scroll}.rs`, all of `platform/macos/*.rs`, `platform/desktop/windows*.rs`, `platform/apple_*.rs`. `platform/macos.rs`: 153 `unsafe`, 1 `SAFETY`. No `unsafe_op_in_unsafe_fn`, no `clippy::undocumented_unsafe_blocks`. Specific items: `platform/ios/text_input.rs:15-33` transmutes `objc_msgSend` to four hand-written signatures instead of `msg_send!` (which checks encodings in debug); `platform/desktop/windows/winui.rs:38-59` transmutes six `GetProcAddress` results with no signature check; `app_assets.rs:97-98` `unsafe impl Send/Sync for Store` (documented, sound). Most of the rest are objc2 binding calls whose only invariant is "main thread", already carried by `MainThreadMarker`.

**S9 (Low) Android font bytes are lent to Java through a direct `ByteBuffer` with an undocumented lifetime invariant.**
`platform/android.rs:399-414` passes `Arc<[u8]>` memory to `NativeHost.registerFont` (`NativeHost.java:459-471`). It is kept alive only because `font_assets.rs:140` (`FONTS` thread-local) is never cleared. If `registerFont` throws after `Font.Builder(bytes).build()`, Rust drops its clone while a Java `Font` may still reference the buffer until GC. Nothing at `FONTS` says "never evict".

**S10 (Low) Dev-host accepts an unauthenticated loopback peer when `DOTNATIVE_PREVIEW_TOKEN` is unset** (`dev_host.rs:~320`, legacy mobile previews). Loopback only, feature `dev-host` only, already logged. The authenticated path (HMAC-SHA-256 challenge-response, constant-time compare, RFC 4231 test vectors in `dev_host_support.rs`) is sound. No change proposed beyond keeping `dev-host` out of release builds, which `Cargo.toml` already states.

**S11 (Low) iOS image cache key is a 64-bit `DefaultHasher` digest plus length** (`platform/ios.rs:186-188`): a collision shows the wrong image. Compare bytes on hit.

**S12 (Low) Build hygiene.** No clippy in CI, no `[lints]`, 648 pedantic warnings of which the lossy `as` casts are the security-relevant group (most are `f32`/`CGFloat`/`i32` JNI conversions of already-validated values).

**Reviewed, no finding:**
- Binary parser (`protocol.rs:583-1220`, `gestures.rs:145-227`, `native_controls.rs:491-703`): every read goes through a checked `take`; counts are bounded by the payload or by a constant before allocation; batch capped at 16 MiB (`protocol.rs:3`), nodes at 100 000 and depth at 256 (`engine.rs:12-13`), tree walks are iterative; trailing bytes rejected per record and per batch. No fuzz/mutation test exists, so one is added as the regression net (P3).
- Font validator (`font_assets.rs:13-133`): table and name ranges are checked before use, including on 32-bit.
- `AAssetManager` use (`app_assets.rs:136-176`): names go through `CString` (NUL rejected), application-context manager pinned by a `GlobalRef`, buffer valid until close.
- JNI local references: every loop uses `with_local_frame` (15 sites); exceptions are described, cleared and converted in `take_exception` (`platform/android.rs:82-107`).
- Managed side (`src/DotNative/NativeTransport.cs:93-201`, `AppAssets.cs`): all buffers are `fixed` for the duration of the call, sizes probed first, nothing retained.
- Concurrency: engine, events, registries and locale are thread-local and UI-thread-bound; the only cross-thread state is `plugins.rs` (one `Mutex`, callbacks invoked outside the lock) and `OnceLock`s.
- Linux font temp file (`platform/desktop/font_assets_linux.rs`): `create_new` + mode `0600`.
- Windows DLL load (`winui.rs:25-35`): absolute path beside the executable.

### 1.2 Architecture

**A1 (High) `engine.rs` (2161 lines) holds five jobs.** `Node` with 60 public fields (`:15-73`), `Model::apply`, one 600-line `match` (`:233-837`), tree validation (`:837-1130`), the `Measure` seam (`:1133-1171`), `Engine::commit`, 430 lines (`:1439-1866`), and Taffy style mapping (`:1928-2157`).

**A2 (High) Adapter god files and god functions.** `platform/android.rs` `Registry::sync` `:662-1500` (840 lines); `platform/macos.rs` `Registry::sync` `:1410-2080` (670); `platform/ios.rs` `NativeRegistry::sync` `:970-1435` (465); `platform/desktop/linux.rs` `Registry::sync` `:1146-1514` and `run_preview` `:1567-2203` (637 lines of smoke scenarios inside the adapter). Each adapter root file also holds Objective-C class definitions, text styling, image decoding, the measurer, initialisation and the FFI/JNI exports.

**A3 (Medium) Dependency cycles between core modules.**
- `protocol` -> `font_assets` (`protocol.rs:~1240`, parsing calls `FontAsset::new`) -> `engine::Node` (`font_assets.rs:2`, `ensure(node: &Node, ..)`) -> `protocol`.
- `events` <-> `gestures` (`events.rs:133,144` call `gestures::coalesces/retained`; `gestures.rs:258` calls `events::emit`).
- `events` <-> `native_controls` (`events.rs:76` uses `EVENT_DIALOG`; `native_controls.rs:802-836` call `events::emit`).
- `engine` -> crate root (`engine.rs:1569,1860` call `crate::mark_committed`, a thread-local in `lib.rs:88-93`).
- `protocol` -> `platform_view` (`protocol.rs:1358` `valid_type`).

**A4 (Medium) `lib.rs` mixes crate root, error type, session state and FFI.** `Error` (`:33-51`), thread-locals `ENGINE/OWNER/COMMITTED/LAST_ERROR` (`:52-53, 88-91`), `initialize/bind_thread` (`:57-87`), a `cfg` ladder that dispatches to five adapters (`:120-146`), three exports (`:177-208`).

**A5 (Medium) `native_controls.rs` (1559 lines)** holds wire parsing (`:491-703`), model state (`Widget`, specs), the web policy registry (`:745-800`), event emission (`:802-836`), date arithmetic and JavaScript escaping (`:874-910`). `gestures.rs` likewise mixes wire parsing, model types, event encoding and swipe physics.

**A6 (Low) Stringly-typed control flow.** `platform/android.rs:1625` matches `Err(Error::Tree("session already initialized"))`; `platform/android.rs:65-80` leaks interned strings because `Error` only carries `&'static str`; event kinds are bare numbers (`events.rs:67, 78-81, 104, 109, 114, 122, 139`).

**A7 (Low) Cross-adapter include.** `platform/macos.rs:13-14` uses `#[path = "ios/sf_symbols.rs"] mod sf_symbols;`.

**A8 (Low) `dead_code` allowances stand in for a seam.** `events.rs:22,32,36,45`, `platform_view.rs:32-54`, `font_assets.rs:135,141`, `locale.rs:106,165`.

### 1.3 Duplication

**D1 (High) The flush pipeline is written five times.** `platform/ios.rs:1642-1668`, `platform/macos.rs:2303-2325`, `platform/android.rs:1503-1530`, `platform/desktop/linux.rs:1515-1541`, `platform/desktop/windows.rs:85-117`: borrow registry, borrow engine, `engine.flush`, `report_layouts`, accessibility plan, `sync`, accessibility apply, run actions. Only the last three steps differ.

**D2 (High) iOS and macOS text and gradient code is copy-paste.** `attributed_text`, `styled_font`, `line_break`, `text_alignment`, `max_lines`: `platform/ios.rs:419-570` against `platform/macos.rs:887-1034`; the diff is the `UI*`/`NS*` type names and four `unsafe` markers. `apply_gradient`: `platform/ios.rs:572-642` against `platform/macos.rs:1036-1102`, 8 differing lines of 71 (pure `CALayer` code). Also `color()` (`ios.rs:698`, `macos.rs:1212`, `macos/gestures.rs:325`), `NoLayerAnimations`/`NoAnimations` (`ios.rs:1443`, `macos.rs:1385`), the swipe-action panel (`ios/gestures.rs:329-430`, `macos/gestures.rs:415-505`).

**D3 (Medium) Three wire readers.** `protocol.rs:515-582`, `gestures.rs:99-143`, `native_controls.rs:~400-449`. Inside `protocol.rs`, opcodes 8 and 9 re-declare `dimension`/`finite` closures that duplicate `Reader::dimension`/`Reader::finite`.

**D4 (Medium) Every batch is parsed twice on three platforms.** `platform/android.rs:551` (`check_view_budget` parses), `platform/desktop/mod.rs:93` (`validate`) called from `linux.rs:1519` and `windows.rs:87`, then `Engine::flush` parses again, including font validation of up to 8 MiB.

**D5 (Low) At least nine hand-written batch builders** for tests and smokes: `tests.rs:10-80`, `native_controls.rs:926-1045`, `gestures.rs:361`, `accessibility/tests.rs:7`, `engine/perf.rs:12`, `platform/virtual_list_smoke.rs:5`, `platform/desktop/mod.rs:126-190`, `platform/desktop/linux/radio_smoke.rs:32`, `examples/ios_smoke.rs:30`, `examples/ios_controls_smoke.rs:37`.

## 2. Target structure

No rewrite and no behaviour change outside the listed security fixes. Module roots keep their current file name (`engine.rs` + `engine/`, the style the crate already uses), so `crate::engine::X` paths and `git blame` on the root survive. Every path that other modules use today stays valid through re-exports until the final wave.

```
src/
  lib.rs                 crate root only: mod declarations, re-exports, crate docs
  error.rs               Error, Result
  session.rs             ENGINE/OWNER thread-locals, initialize, bind_thread, commit marker,
                         trait Presenter, flush_with()
  ffi.rs                 shared helpers (borrow_bytes, write_out) + dotnative_flush,
                         dotnative_last_error, flush_commands
  protocol.rs            versions, header, Command, parse loop
  protocol/reader.rs     the one Reader (used by gestures and native_controls too)
  protocol/types.rs      Kind, Style, LayoutStyle, ... (plain data)
  protocol/decode.rs     one function per opcode family
  protocol/image_probe.rs  encoded-image dimension sniffing and limits
  engine.rs              Engine, flush, commit orchestration
  engine/node.rs         Node and its helpers
  engine/model.rs        Model, Changes, apply (split into per-command helpers)
  engine/tree.rs         relink, attached, reachable, resolve_all/changed, depth, paint_order
  engine/measure.rs      trait Measure, RequireNativeMeasure, Frame
  engine/layout.rs       LayoutContext, layout_style, verify_finite
  events.rs              queue, emit, poll exports
  events/kinds.rs        named event-kind constants (the only place the numbers live)
  events/bindings.rs     physical/logical ID rebinding
  gestures.rs            model types;  gestures/wire.rs  parse;  gestures/physics.rs  swipe maths
  native_controls.rs     Widget, specs, Action
  native_controls/{wire.rs, web_policy.rs, dates.rs, script.rs}
  font_assets.rs         FontAsset validation + registry keyed by FontAsset (no Node import)
  accessibility.rs, box_geometry.rs, gradients.rs, image_fit.rs, locale.rs, plugins.rs,
  platform_view.rs, app_assets.rs, diagnostics.rs, managed_host.rs, dev_host*.rs   unchanged role
  testing.rs             cfg(any(test, feature = "dev-host")): one BatchBuilder
  platform/
    mod.rs
    apple/{mod.rs, text.rs, gradient.rs, background.rs, box_layers.rs, fonts.rs, locale.rs,
           sf_symbols.rs, kit.rs}        kit.rs = cfg type aliases (PlatformFont = UIFont | NSFont, ...)
    ios.rs      initialize, REGISTRY, impl Presenter, export
    ios/{views.rs, image.rs, style.rs, measure.rs, sync.rs, + existing files}
    macos.rs    same shape;  macos/{views.rs, text_view.rs, image.rs, style.rs, measure.rs, sync.rs, + existing}
    android.rs  Registry, impl Presenter
    android/{jni_bridge.rs, measure.rs, sync.rs, exports.rs, + existing}
    desktop/linux.rs  Registry, impl Presenter
    desktop/linux/{surface.rs, text.rs, widgets.rs, measure.rs, sync.rs, preview.rs, + existing}
    desktop/windows*  unchanged apart from impl Presenter
```

Dependency direction after the plan (each arrow is "may import"):

```
platform/* -> session -> engine -> protocol -> {font_assets, gestures, native_controls} -> events::kinds
platform/* -> {engine, accessibility, events, native_controls, gestures, font_assets, platform_view}
ffi -> session;   everything -> error
```

`events` no longer imports `gestures`/`native_controls` logic: coalescing/retention rules move behind two small functions in `events/kinds.rs` that take the kind and value. `font_assets::ensure` takes `&FontAsset`. `engine` calls `session::mark_committed` through a re-export until the engine returns a commit marker itself (not required).

Seams (traits):
- `Measure` (exists, `engine.rs:1133`): engine asks the platform for leaf sizes and style validation. Unchanged.
- `Presenter` (new, in `session.rs`), the only new trait:
  ```rust
  pub(crate) trait Presenter {
      /// Runs before commit with the already parsed batch; errors reject the batch.
      fn before_commit(&mut self, _engine: &Engine, _commands: &[Command<'_>]) -> Result<()> { Ok(()) }
      /// Runs after a successful commit and layout report.
      fn present(&mut self, engine: &mut Engine) -> Result<()>;
  }
  pub(crate) fn flush_with<P: Presenter>(
      slot: &'static std::thread::LocalKey<RefCell<Option<P>>>, bytes: &[u8]) -> Result<()>;
  ```
  `flush_with` owns the borrow checks, `engine.flush`, `report_layouts`. Adapters keep their own `present` (accessibility plan, `sync`, accessibility apply, actions). `before_commit` replaces the Android and desktop double parse; this needs `Engine::flush` split into `parse` + `commit_parsed` (same code, two entry points).
- Deliberately not added: a cross-platform "view factory" or "widget" trait. The five toolkits differ too much for it to remove code; shared behaviour stays as plain functions (`row_recycling`, `text_echo`, `cell_pool`, `accessibility::plan`, `box_geometry`, `gestures::physics`).

## 3. Work packages

14 packages in 5 waves (two more than the 6 to 12 asked for: the "no two packages touch one file in a wave" rule forces the Apple de-duplication and the crate-wide lint pass into their own waves; P13 and P14 can be given to one worker run back to back).

Rules for every package (put these in each brief):
- Work in your own git worktree branched from the merge of the previous wave. Touch only the files listed under "Owns". New files must be children of a module you own, so `lib.rs`/`platform/mod.rs` need no edit unless you own them.
- No behaviour change unless the package says so. Moves are verbatim; do not rename public items; keep every `crate::...` path other files use (add `pub(crate) use` re-exports in the module root).
- `tests.rs::public_header_declares_every_c_export` scans `src/**` for a `#[no_mangle]` line directly followed by a line containing `extern "C" fn name`. Keep that two-line shape when moving exports.
- Standard acceptance, run from `native/core` (all must pass before hand-back):
  1. `cargo fmt --check`
  2. `cargo test --locked --lib`
  3. `cargo clippy --locked --all-targets -- -D warnings`
  4. `cargo clippy --locked --all-targets --features dev-host -- -D warnings` and `cargo clippy --locked --features managed-host -- -D warnings`
  5. `cargo clippy --locked --target aarch64-linux-android -- -D warnings`
  6. `cargo clippy --locked --target aarch64-apple-ios-sim -- -D warnings`
  7. `cargo clippy --locked --target x86_64-pc-windows-msvc --features desktop,dev-host -- -D warnings`
  8. From the repo root: `bash tools/fni/test-features.sh` (managed regressions; needs the .NET 10 and 9 SDKs; required where the package says "FNI").
  Use a private `CARGO_TARGET_DIR` per worktree. If `Cargo.lock` must change, drop `--locked` once and commit the lock.
- Left to CI (cannot run here): GTK build, clippy and tests (`scripts/ci/jobs/linux.sh`, Linux runner); WinUI runtime tests (`scripts/ci/jobs/windows.sh`, Windows runner); Android APK build and device behaviour (`scripts/ci/jobs/android.sh`, needs the NDK); iOS app build for simulator (`scripts/ci/jobs/ios.sh`, macOS runner; can also run locally on this Mac); AppKit smokes (`scripts/ci/jobs/apple.sh`, macOS, can run locally); `cargo deny` (`scripts/ci/jobs/deny.sh`, or locally after `cargo install --locked cargo-deny@0.22.3`).

### Wave 1: security fixes (5 packages, parallel)

#### P1 Replace `im` with `imbl` (S1)
- Owns: `Cargo.toml`, `Cargo.lock`, `/deny.toml`, `src/engine.rs` (fallback only), `src/engine/incremental_tests.rs`.
- Change: in `Cargo.toml` replace `im = "=15.1.0"` with `im = { package = "imbl", version = "=<latest that builds on rust-version 1.85>" }` so no source file changes (the real rename to `imbl::` happens in P14). Regenerate `Cargo.lock`. Remove the four `ignore` entries and the `MPL-2.0` comment line if the licence set changes (check `imbl`'s licence; keep `MPL-2.0` allowed if it still applies). Fallback if `imbl` cannot be used (MSRV or API break): keep `im` for `HashMap` and change `special`/`observers` (`engine.rs:192,194`) to `std::sync::Arc<std::collections::BTreeSet<u32>>` with `Arc::make_mut`, then correct the `deny.toml` reason text.
- Regression test (in `engine/incremental_tests.rs`): create 2 000 `NavigationPage` nodes and 2 000 nodes with layout observers across several batches, delete every other one, assert `special`/`observers` equal a `BTreeSet` oracle and that a cloned `Model` is unaffected by later mutation.
- Acceptance: standard 1-7; `cargo tree -i im` shows nothing but `imbl`; `cargo deny --manifest-path native/core/Cargo.toml check` passes with the ignores removed (run locally if installed, else CI).
- Risks: `imbl` iteration order or hashing differs from `im` (tests that depend on `HashMap` order would show it); `imbl` needs network access to fetch; licence list.

#### P2 FFI boundary hardening (S6 part, S7)
- Owns: `src/lib.rs`, `src/ffi.rs` (new), `src/events.rs`, `src/plugins.rs`, `src/locale.rs`, `src/app_assets.rs`, `src/platform_view.rs`, `src/managed_host.rs`, `include/dotnative_core.h`.
- Change:
  - Add `ffi.rs` with `pub(crate) unsafe fn borrow_bytes<'a>(ptr: *const u8, len: usize, max: usize) -> Option<&'a [u8]>` (null, `len <= max`, `len <= isize::MAX`; zero length returns an empty slice without reading the pointer) and `pub(crate) unsafe fn write_out(buffer: *mut u8, capacity: usize, bytes: &[u8]) -> usize` (returns the required length, writes only when it fits and `buffer` is non-null). Use them in `dotnative_last_error`, `dotnative_poll_plugin`, `dotnative_current_locale`, `dotnative_send_plugin`, `dotnative_plugin_reply`, `dotnative_report_locale`, `dotnative_open_activation`, `dotnative_register_platform_view`, `dotnative_asset_open`, `dotnative_asset_exists`. `dotnative_poll_event` keeps its abort-on-null behaviour.
  - `app_assets.rs`: cap `name_len` at 4096.
  - `dotnative_open_activation`, `dotnative_report_locale`, `dotnative_current_locale`: reject when `bind_thread()` fails (`-1`/`0`/no-op as fits each signature) instead of writing to another thread's queue.
  - `bind_thread` on Android: the owner must be the thread recorded by `NativeHost.start`. Expose `pub(crate) fn claim_owner()` called from `initialize`, and make `bind_thread` return an error, without claiming, when no owner exists yet on non-test builds. Check that `dotnative_register_channel`/`dotnative_register_platform_view` are only called after initialisation in the runners (`templates/DotNative.App/Platform/**`, `native/plugins`); if any runner registers before `initialize`, keep the lazy claim on Apple targets only (where `MainThreadMarker` already proves the thread) and report it.
  - `plugins.rs`: replace `lock().unwrap()` with `lock().unwrap_or_else(PoisonError::into_inner)`.
  - Header: fix "currently 2", document return `1` of `dotnative_plugin_reply`, state that `dotnative_platform_view_create` returns a +1 retained view released by the core after `detach`, and replace the panic sentence with the truth: release builds abort on panic; `dotnative_flush` status 2 is returned for post-commit errors.
- Regression tests (unit tests beside each export): null pointer with nonzero length; zero length with dangling pointer; length above each cap; `capacity` one byte short returns the required length and consumes nothing; off-thread `dotnative_open_activation` and `dotnative_report_locale` are rejected and leave both queues empty (spawn a thread); asset name longer than 4096 returns null/0; a poisoned plugin mutex still answers.
- Acceptance: standard 1-7, FNI (step 8); the header test still passes.
- Risks: a runner that relies on lazy owner claiming; `cfg(test)` paths in `bind_thread` (`lib.rs:80-82`) must keep the multi-thread test harness working.

#### P3 Wire limits, image dimension probe, web policy (S3, S4, parser regression net)
- Owns: `src/protocol.rs`, `src/protocol/image_probe.rs` (new), `src/protocol/fuzz_tests.rs` (new), `src/native_controls.rs`.
- Change:
  - `image_probe.rs`: `pub(crate) fn dimensions(bytes: &[u8]) -> Option<(u32, u32)>` for PNG (IHDR), JPEG (SOF0-SOF15 scan, bounded loop), GIF, WebP (VP8/VP8L/VP8X), BMP; and `pub(crate) fn check(bytes) -> Result<()>` rejecting width or height above 16 384 or more than 64 megapixels with `Error::Wire("image dimensions exceed limit")`. Unknown formats pass (the platform decoder still validates). Call `check` in opcodes 10 and 25 after the length check.
  - `native_controls.rs`: `host()` returns `None` when the URL contains `\`, an ASCII control character or whitespace, or userinfo (`@` in the authority); `decide_navigation` and `bridge_allows` apply the same rule; `bridge_allows` returns true only for `http`/`https` URLs that match the allow-list (not `data:`/`about:`). Navigation to `about:`/`data:` in restricted views stays allowed. This is the one intended behaviour change: document it in the function docs.
  - `fuzz_tests.rs` (`#[cfg(test)] mod fuzz_tests;` declared in `protocol.rs`): build a corpus from valid batches covering every opcode (reuse the existing in-file test builders), then for a fixed-seed xorshift run 200 000 mutations (bit flips, length-field edits, truncation, splicing) and assert `parse` returns without panicking and never allocates more than a small multiple of the input (check `commands.len() <= bytes.len()`). Add explicit cases: count fields at `u32::MAX`, payload length past the end, 16 MiB + 1.
- Regression tests: PNG/JPEG/GIF/WebP/BMP headers at the limit (accepted) and one over (rejected) for opcodes 10 and 25, truncated headers do not panic; the URL cases `https://evil.example\@ok.example/`, `https://ok.example@evil.example/`, `https://ok.example#@evil.example`, tab/newline inside the host, `data:text/html,...` with bridge, IPv6 literal, trailing dot, uppercase scheme.
- Acceptance: standard 1-7, FNI (step 8).
- Risks: an app that legitimately shows an image above 64 MP or relies on the bridge from a `data:` document (call out in the release notes); JPEG marker scanning must be bounded by the payload.

#### P4 Android JNI and Java host hardening (S2, S5, S9, S7 Android part, S4 Java part)
- Owns: `src/platform/android.rs`, `src/platform/android/accessibility.rs`, `src/platform/android/controls.rs`, `templates/DotNative.App/Platform/Android/app/src/main/java/com/dotnative/runtime/NativeHost.java`, and the five tracked copies (`Samples/Counter`, `Samples/DatePickerDemo`, `Samples/FaliNamIgrac`, `Samples/WidgetSamples`, `comparisons/fni-slice/DotNativeSlice`, same relative path). Do not touch untracked copies under `artifacts/` or `.dotnative/dependencies/`.
- Change (Rust):
  - `Bridge::new`: resolve the node-view class once with `env.find_class("com/dotnative/runtime/NativeHost$NodeView")` (hold a `GlobalRef`), resolve `Owner::Target` methods against it, and after `M::Create` (`android.rs:743-757`) check `env.is_instance_of(view, node_view_class)`; otherwise fail the flush with `Error::Tree("NativeHost.create must return a NodeView")`.
  - `Java_..._NativeHost_locale`: add the `on_main_thread("locale")` check.
  - `Java_..._NativeHost_stop`: use `try_borrow_mut` for `REGISTRY`/`ENGINE`; if either is borrowed, log and return a nonzero status instead of panicking.
  - Font registration (`android.rs:396-414`): on any error after the direct buffer was created, `std::mem::forget` one clone of the `Arc<[u8]>` (bounded by the 64-font / 32 MiB budget in `font_assets.rs`) and add a `SAFETY` comment stating the invariant: bytes handed to Java are never freed.
  - Add `// SAFETY:` to the remaining `unsafe` blocks in the three files.
- Change (Java, apply to the template then copy the file over the five copies if they were byte-identical before; otherwise port the same hunks):
  - Bridge: stop exposing the bridge to subframes. Preferred: `androidx.webkit.WebViewCompat.addWebMessageListener` with allowed-origin rules derived from the node's host list, when `WebViewFeature.WEB_MESSAGE_LISTENER` is supported and androidx.webkit is already a dependency of the template. If it is not a dependency, do not add one: keep `addJavascriptInterface`, and inject (at document start, main frame only) a wrapper that captures the interface into a closure and deletes the global name, and in `WebMessageBridge.postMessage` require a per-page random token that only the main-frame wrapper holds. State which path was taken.
  - Images: in `decodeImage` (`NativeHost.java:786-791`) run `inJustDecodeBounds` first and throw `IllegalArgumentException("Image dimensions exceed limit")` above 16 384 px per side or 64 MP (same numbers as P3).
  - Make `create(int,int)` and `create(int,int,boolean)` `final`.
- Regression tests: the Rust side is `cfg(target_os = "android")` and cannot run under `cargo test` on the host. Move the pure helpers that can be tested (`parameter_codes`, the owner/class decision) behind `cfg(any(test, target_os = "android"))` only if that needs no new file outside the owned set; otherwise state the gap. Required evidence: standard steps 1-7 (step 5 is the Android compile), the Android CI job (APK build), and a manual/instrumented check list in the hand-back: iframe on an allowed page cannot post; main frame can; a 20 000 x 20 000 PNG is rejected without OOM; overriding `create` no longer compiles.
- Acceptance: standard 1-7; all six Java files identical where they were identical before; `python3 scripts/check-versions.py` still passes.
- Risks: no local device test; `addWebMessageListener` changes the JS API shape unless wrapped; template tests (`tests/DotNative.Template.Tests`) compare scaffold output, run them if the .NET SDK is present.

#### P5 Apple adapter hardening (S7 Apple part, S8 part, S11)
- Owns: `src/platform/ios.rs`, `src/platform/ios/text_input.rs`, `src/platform/macos.rs`.
- Change:
  - `ios/text_input.rs:15-33`: replace the four `objc_msgSend` transmutes with `msg_send!` calls (typed, encoding-checked in debug). If a selector is rejected by objc2's debug verification, keep the raw call for that selector only, with a `SAFETY` comment that names the Objective-C signature.
  - `platform/ios.rs:1436` and `platform/macos.rs:2081` (`Drop`): call `crate::platform_view::detach` for every hosted platform view before removing views.
  - `platform/ios.rs:953`: replace `.expect("platform view")` with an early return (the `NonNull` already proves non-null) and add the `SAFETY` comment "plugin contract: +1 retained UIView, see dotnative_core.h". Same for the macOS `Entry` adoption site.
  - `platform/ios.rs:179-203` (`data_image`): on a cache hit, compare the stored bytes (keep an `Arc<[u8]>` beside the image) before returning.
  - `dotnative_macos_initialize` (`macos.rs:2266`): use `try_borrow_mut` and return `-1` instead of panicking on re-entry.
- Regression tests: macOS unit test (runs on this machine) that a `Registry` drop calls the registered `detach` callback once per hosted view (register a test platform-view factory through `platform_view`); iOS code is compile-checked only (step 6), with the simulator smoke (`examples/ios_input_smoke.rs`, `scripts/ci/jobs/ios.sh`) as evidence for the text-input change.
- Acceptance: standard 1-7; `cargo test --locked --features dev-host --lib` on macOS.
- Risks: `msg_send!` argument encodings for `UITextInputTraits` setters; the image cache now keeps encoded bytes alive (bounded: 32 entries).

### Wave 2: core structure (3 packages, parallel)

#### P6 Session, error and the `Presenter` seam (A4, D1 core half, A6 part)
- Owns: `src/lib.rs`, `src/error.rs` (new), `src/session.rs` (new), `src/ffi.rs`.
- Change: move `Error`/`Result` to `error.rs`; move `ENGINE`, `OWNER`, `COMMITTED`, `initialize`, `bind_thread`, `mark_committed` to `session.rs`; move `flush_inner` and the three flush exports to `ffi.rs`. `lib.rs` keeps only module declarations and re-exports, including `pub(crate) use session::{bind_thread, mark_committed, ENGINE}` and `pub use session::initialize`, so no other file changes. Add `Presenter` and `flush_with` exactly as in section 2, plus `Error::AlreadyInitialized` returned by `initialize` (keep its `Display` text "session already initialized"; Android still matches the old variant until P11, so return the old `Error::Tree` value for now and add a `pub(crate) fn is_already_initialized(&Error) -> bool` helper that P11 switches to). `flush_with` is unused until wave 3: mark it `#[allow(dead_code)]` with a comment naming P9-P12.
- Tests: unit test `flush_with` with a fake `Presenter` and the test measurer: rejected batch leaves engine and presenter untouched and `before_commit` errors reject; re-entrant call returns `Error::Tree("reentrant ...")`; `present` runs once per successful flush.
- Acceptance: standard 1-7.
- Risks: the `cfg` ladder in `flush_inner` must stay byte-for-byte equivalent; `lib.rs` re-exports are public API for `examples/`.

#### P7 Split `engine.rs` (A1)
- Owns: `src/engine.rs`, `src/engine/*.rs` (new `node.rs`, `model.rs`, `tree.rs`, `measure.rs`, `layout.rs`; existing `incremental_tests.rs`, `perf.rs`).
- Change: verbatim moves per section 2. Then split `Model::apply` (`:233-837`) into one private method per command group (`apply_create`, `apply_text`, `apply_layout`, `apply_visual`, `apply_navigation`, `apply_fonts`, `apply_accessibility`, ...), each returning `Result<()>`; the `match` becomes a dispatcher. Split `Engine::commit` (`:1439-1866`) into `validate_changed`, `decode_backgrounds`, `needs_layout`, `build_layout`, `swap_generation` in the order the code already runs. Add `Engine::parse`/`commit_parsed` (the two halves of `flush`) for `Presenter::before_commit`; `flush` calls both. Re-export from `engine.rs` everything `lib.rs` and adapters import (`Engine, Frame, Measure, Node, RequireNativeMeasure`, `Changes`).
- Tests: no new behaviour. Add one test that `flush(bytes)` and `parse` + `commit_parsed` give identical frames and revisions for the perf fixture.
- Acceptance: standard 1-7, FNI; `wc -l src/engine.rs` under 500 and no function over about 120 lines in `engine/`.
- Risks: borrow-checker friction when the 600-line `match` is cut (locals `deleted`, `rich_changed`, `live`, `accessibility_targets` become a small `ApplyState` struct); the error-ordering of validation must not change (tests assert messages).

#### P8 Split wire and model modules; break the cycles (A3, A5, A6 part)
- Owns: `src/protocol.rs`, `src/protocol/*.rs`, `src/gestures.rs`, `src/gestures/*.rs` (new), `src/native_controls.rs`, `src/native_controls/*.rs` (new), `src/events.rs`, `src/events/*.rs` (new), `src/font_assets.rs`.
- May be run as two workers with disjoint files: 8a = `protocol*`, `font_assets.rs`; 8b = `events*`, `gestures*`, `native_controls*`.
- Change:
  - 8a: `protocol/reader.rs` (the `Reader`, `pub(crate)`), `protocol/types.rs` (all plain structs and `Kind`), `protocol/decode.rs` (one function per opcode family; the parse loop in `protocol.rs` dispatches). Remove the duplicate `dimension`/`finite` closures in opcodes 8 and 9 in favour of the `Reader` methods (keep the exact error strings: `"invalid dimension"`, `"nonfinite control value"`). `font_assets.rs`: add `pub fn ensure_asset(asset: &FontAsset, register: ...)`; `ensure(node, ..)` becomes a three-line wrapper kept until P14.
  - 8b: `events/kinds.rs` with named constants for every kind number used in `events.rs`, `gestures.rs`, `native_controls.rs` (values unchanged, `gestures::EVENT_*` and `native_controls::EVENT_*` become re-exports), plus `fn coalesces(kind, value)` and `fn retained(kind, value)` moved from `gestures.rs:229-241` so `events` stops importing `gestures`. `events/bindings.rs` for `Bindings`. `gestures/wire.rs`, `gestures/physics.rs`; `native_controls/{wire,web_policy,dates,script}.rs`. All existing `pub`/`pub(crate)` paths stay re-exported from the three roots.
- Tests: existing tests move with their code. Add a test in `events/kinds.rs` that the constants equal the literal numbers documented in `include/dotnative_core.h` and `docs/protocol.md` (read-only reference).
- Acceptance: standard 1-7, FNI; `grep -n "crate::gestures\|crate::native_controls" src/events.rs src/events/*.rs` returns nothing; no file in the owned set over about 600 lines except test modules.
- Risks: P3's `image_probe.rs`/`fuzz_tests.rs` are children of `protocol` and must stay declared; `native_controls` golden tests (`MANAGED_GOLDEN`, `:1475`) compare against managed output and must move untouched.

### Wave 3: adapters (4 packages, parallel)

Common to P9-P12: adopt `session::flush_with` (delete the hand-written pipeline), move code verbatim into the files of section 2, cut the `sync` god function into phases in the order it already runs (rebind, delete, create, configure, attach/order children, frames, post-layout), add a `// SAFETY:` comment to every `unsafe` block that is not a plain objc2/JNI/GTK binding call on the main thread and put one module-level comment "all calls below require the main thread, proven by `MainThreadMarker`" where that is the whole invariant. Replace `unwrap`/`expect` that depend on batch content with `?` and an `Error::Tree`; leave ones guarded by an invariant and say which. Call `font_assets::ensure_asset` where the file calls `ensure`. Do not edit `platform/mod.rs`, `platform/apple_*.rs`, `row_recycling.rs`, `text_echo.rs`, `cell_pool.rs`, `virtual_list_smoke.rs`.

#### P9 iOS adapter (A2, D1, S6/S8 part)
- Owns: `src/platform/ios.rs`, `src/platform/ios/**`, `examples/ios_*.rs`.
- Do not move or rename `src/platform/ios/sf_symbols.rs` (macOS includes it by path until P13).
- Specific: `ios/views.rs` (the `define_class!` controls, `ios.rs:32-178, 321-410, 757-833`), `ios/image.rs` (`:178-268`), `ios/text.rs` (`:419-570`), `ios/style.rs` (`:572-756`), `ios/measure.rs` (`:1460-1628`), `ios/sync.rs` (`:895-1458`). In `ios/navigation.rs:333-460` end the `pages` borrow before calling `setViewControllers`.
- Acceptance: standard 1-7 (step 6 is the gate); on this Mac also `cargo build --locked --release --target aarch64-apple-ios-sim` and, if a simulator is available, the `ios_smoke`/`ios_input_smoke`/`ios_controls_smoke` examples per `native/core/ios.md`; CI `ios.sh`.
- Risks: no unit tests execute iOS code; ordering inside `sync` is load-bearing (the recent child-list sync fix), so phases must be cut at existing statement boundaries only.

#### P10 macOS adapter (A2, D1, S6/S8 part)
- Owns: `src/platform/macos.rs`, `src/platform/macos/**`, `examples/desktop_*.rs` if present.
- Specific: `macos/views.rs` (`macos.rs:37-300, 473-540, 627-886`), `macos/text_view.rs` (`:301-472`), `macos/image.rs` (`:541-582`), `macos/text.rs` (`:887-1034`), `macos/style.rs` (`:1036-1258`), `macos/entry.rs` (`:1259-1397`), `macos/sync.rs` (`:1398-2097`), `macos/measure.rs` (`:2098-2261`). Keep the `#[path = "ios/sf_symbols.rs"]` line working.
- Acceptance: standard 1-7; `cargo test --locked --features dev-host --lib`; AppKit smokes from `scripts/ci/jobs/apple.sh` lines 24-30 (run locally on macOS: `cargo run --locked --features dev-host --example desktop_virtual_list_smoke` and the smokes listed there).
- Risks: 146 pedantic warnings live here but are not in scope; `transform_tests`/`font_tests` must move with their code.

#### P11 Android adapter (A2, D1, D4, A6)
- Owns: `src/platform/android.rs`, `src/platform/android/**`.
- Specific: `android/jni_bridge.rs` (`android.rs:34-357`: logcat, error conversion, `METHODS`, `Bridge`), `android/measure.rs` (`:358-519`), `android/sync.rs` (`:520-1500`), `android/exports.rs` (`:1532-1830`, every `Java_*` function; keep `#[no_mangle]` + signature shape). Implement `Presenter::before_commit` with `check_view_budget` taking the parsed commands (remove its own `protocol::parse`). Replace the string match at `:1625` with `session::is_already_initialized`.
- Acceptance: standard 1-7 with step 5 also run as `--target aarch64-linux-android --features managed-host` and `--target x86_64-linux-android`; CI `android.sh` (APK build).
- Risks: no host tests; symbol names of JNI exports must not change (`nm` on the CI artefact, or `grep -c 'Java_com_dotnative' ` before/after).

#### P12 Desktop adapters: GTK and Windows (A2, D1, D4)
- Owns: `src/platform/desktop/**`, `src/desktop_main.rs`.
- Specific: `linux/surface.rs` (the inline `mod surface`, `linux.rs:20-174`), `linux/text.rs` (`:238-353`), `linux/widgets.rs` (`:354-958`), `linux/measure.rs` (`:959-1038`), `linux/sync.rs` (`:1039-1514`), `linux/preview.rs` (`run_preview` and its smoke scenarios, `:1543-2203`; split the scenarios into named functions). Windows: implement `Presenter`, add `SAFETY` comments in `windows.rs`, `windows/winui.rs`, `windows/frame_clock.rs`; in `winui.rs:38-59` keep the transmutes but route them through one `unsafe fn symbol<T: Copy>(module, name: &CStr) -> Option<T>` with a `const` size assertion and a `SAFETY` comment naming the C# export signatures in `native/winui`. Delete `desktop::validate` (`mod.rs:93-96`) once both adapters use `flush_with` (the parse now happens once).
- Acceptance: standard 1-4 and 7 locally. GTK cannot be compiled on macOS: the worker must say so and the orchestrator must wait for CI `linux.sh` (GTK build, `cargo test --features desktop,dev-host --lib`, system-input test) and `windows.sh` before merging the wave.
- Risks: highest risk package because the GTK half is edited blind; keep it to moves plus the `flush_with` swap, and prefer running it on a Linux runner if one is available.

### Wave 4

#### P13 Shared Apple layer (D2, A7)
- Owns: `src/platform/mod.rs`, `src/platform/apple_background.rs`, `apple_box.rs`, `apple_fonts.rs`, `apple_locale.rs` (moved to `src/platform/apple/`), `src/platform/apple/**` (new), `src/platform/ios/{text.rs, style.rs, sf_symbols.rs, gestures.rs}`, `src/platform/macos/{text.rs, style.rs, gestures.rs}`, plus the `mod`/`use` lines in `platform/ios.rs` and `platform/macos.rs`.
- Change: `apple/kit.rs` with `cfg` aliases (`PlatformFont`, `PlatformColor`, `PlatformFontDescriptor`, trait/attribute constants). `apple/text.rs`: one `attributed_text`, `styled_font`, `line_break`, `text_alignment`, `max_lines` written against the aliases; where the two toolkits differ in signature (four call sites, for example `fontDescriptorWithSymbolicTraits` returning `Option` on UIKit only) use a two-line `cfg` block, not a trait. `apple/gradient.rs`: the `CALayer` gradient. `apple/sf_symbols.rs`: moved; remove the `#[path]` include. One `color()`; one `NoLayerAnimations`. Leave the swipe panels separate unless the shared part is over about 40 lines after aliasing.
- Tests: move macOS `font_tests`; add a macOS test that `styled_font` for a registered fixture font returns the same PostScript name before and after (compare with the value recorded on the pre-change commit).
- Acceptance: standard 1-7, `cargo test --locked --features dev-host --lib`, macOS smokes, iOS release build; net line count of `ios/` + `macos/` + `apple/` drops by at least 200.
- Risks: objc2 feature flags differ per target (`Cargo.toml` lists), so a shared function may need a feature that only one target enables; aliases must not leak into non-Apple builds.

### Wave 5

#### P14 Core de-duplication, lints and CI (D3, D5, A8, S8, S12)
- Owns: everything (runs alone): `Cargo.toml`, `src/**`, `examples/**`, `scripts/ci/jobs/core.sh`, `scripts/ci/jobs/{apple,android,ios,windows,linux}.sh`, `README.md`.
- Change:
  - `gestures/wire.rs` and `native_controls/wire.rs` use `protocol::reader::Reader`; delete their private readers.
  - `src/testing.rs` (`cfg(any(test, feature = "dev-host"))`): one `BatchBuilder` (`op`, `create`, `text`, `children`, `root`, `viewport`, `finish`); replace the builders listed in D5. Examples that cannot see a `pub(crate)` item keep a local 15-line copy with a comment, or the builder is exported under `dev-host`.
  - Remove `font_assets::ensure(node)`; `font_assets.rs` no longer imports `Node`. Switch `im::` paths to `imbl::` and the dependency name in `Cargo.toml`.
  - Remove `#[allow(dead_code)]` that the new module boundaries made unnecessary; where an item is used by some targets only, gate the item with the same `cfg` as its users.
  - `Cargo.toml`:
    ```toml
    [lints.rust]
    unsafe_op_in_unsafe_fn = "deny"
    [lints.clippy]
    undocumented_unsafe_blocks = "deny"
    multiple_unsafe_ops_per_block = "allow"
    cast_possible_truncation = "warn"   # promote to deny per module as they are cleaned
    cast_sign_loss = "warn"
    cast_possible_wrap = "warn"
    unwrap_used = "warn"
    ```
    Then fix or annotate until `-D warnings` passes: every remaining `unsafe` gets a `SAFETY` comment; wire-facing casts in `protocol/`, `engine/`, `ffi.rs`, `events/`, `plugins.rs` use `try_from`/`From`; adapters may carry a file-level `#![allow(clippy::cast_possible_truncation, clippy::unwrap_used)]` with a one-line reason; tests get `#![allow(clippy::unwrap_used)]`.
  - CI: add to `scripts/ci/jobs/core.sh` `cargo clippy --locked --manifest-path native/core/Cargo.toml --all-targets -- -D warnings`; add the matching `--target`/`--features` clippy line to `apple.sh`, `ios.sh`, `android.sh`, `windows.sh`, `linux.sh`.
- Acceptance: standard 1-8; `grep -rn "unsafe" src | wc -l` against `grep -rn "SAFETY" src | wc -l` shows every block documented (the lint enforces it); `cargo deny check` in CI.
- Risks: the lint pass touches adapter files; keep those edits to comments and `allow` attributes. GTK lint results only appear on the Linux runner.

## 4. Waves

| Wave | Packages (parallel inside the wave) | Gate before the next wave |
|---|---|---|
| 1 Security | P1 deps, P2 FFI, P3 wire + web policy, P4 Android JNI + Java, P5 Apple hardening | merge all five; standard acceptance on the merge; CI green on Android, iOS, Linux, Windows, `cargo deny` |
| 2 Core structure | P6 session/`Presenter`, P7 engine split, P8 wire/model split (8a, 8b) | merge; standard acceptance + FNI |
| 3 Adapters | P9 iOS, P10 macOS, P11 Android, P12 desktop | merge; CI green on every platform job (P12 depends on it entirely) |
| 4 Apple shared | P13 | standard acceptance, macOS smokes, iOS build |
| 5 Finish | P14 | everything, including the new CI clippy steps |

Order constraints: P6 before P9-P12 (`flush_with`), P7 before P9-P12 (`parse`/`commit_parsed`), P8 before P9-P12 (`ensure_asset`, event constants), P3 before P8 (same files), P4 before P11, P5 before P9/P10, P9 and P10 before P13, everything before P14.

## 5. Finding to package map

| Finding | Package |
|---|---|
| S1 | P1 |
| S2 | P4 |
| S3 | P3 |
| S4 | P3 (core), P4 (Java defence in depth) |
| S5 | P4 |
| S6 | P2 (contract text, plugin mutex), P4 (`stop`), P5 (macOS init), P9-P12 (adapter `unwrap`s and borrows) |
| S7 | P2, P4 (locale thread), P5 (detach on drop, adoption sites) |
| S8 | P5 (iOS transmutes), P9-P12 (comments), P14 (lints) |
| S9 | P4 |
| S10 | none (accepted; documented) |
| S11 | P5 |
| S12 | P14 |
| A1 | P7; A2: P9-P12; A3: P6, P8, P14; A4: P6; A5: P8; A6: P6, P8, P11; A7: P13; A8: P14 |
| D1 | P6 + P9-P12; D2: P13; D3: P8, P14; D4: P7, P11, P12; D5: P14 |

## 6. Open points for the user

1. P4 edits `NativeHost.java` in the template and five sample copies, which is outside "Rust core" but is where S2 and half of S4 live. If Java is out of bounds, S2 stays open.
2. P3 changes behaviour on purpose: images above 16 384 px per side or 64 MP are rejected, and `data:`/`about:` documents lose bridge access in restricted web views. Confirm the limits.
3. S6: the plan keeps `panic = "abort"` and corrects the documentation. The alternative (unwind + `catch_unwind` on every export) costs binary size and leaves UIKit/JNI state undefined after a caught panic, so it is not proposed.
4. S10 (unauthenticated dev-host fallback) is left as is.
5. I could not run `cargo deny`/`cargo audit` locally; the advisory IDs come from `deny.toml`.

## 7. Decisions (2026-12-11)

All findings are to be fixed and the five open points are accepted:
1. P4 edits `NativeHost.java` in the template and every tracked copy.
2. Image limits: 16 384 px per side, 64 MP. `data:`/`about:` documents lose bridge access in restricted web views.
3. `panic = "abort"` stays; the header text is corrected.
4. The dev-host unauthenticated loopback fallback stays, with a clear warning in the log line and in the docs (P2 owns the header/README wording, P14 the final docs pass).
5. P12 waits for Linux and Windows CI.

Additional requirement: no file stays a god file. Aim for files that do one thing, roughly under 500 lines where that makes sense, without splitting for its own sake. This applies to every split package (P7 to P13) and to `tests.rs` (P14 splits it by topic under `src/tests/`).

Line numbers in this document refer to commit `3c925ca`; later commits on `main` shift them slightly.

## 8. Status

Packages P1 to P14 have landed on the integration branch. P14 added the crate lint policy
(`[lints]` in `native/core/Cargo.toml`), SAFETY comments on every `unsafe` block,
`-D warnings` clippy in the core, apple, ios, android, windows and linux CI scripts,
a refreshed `native/skia-layout/Cargo.lock`, `Error::AlreadyInitialized` returned by
`session::initialize`, and the README layout section.

Left open: `cargo deny` was not run locally; the GTK, WinUI and Android APK paths are only
type-checked locally (CI covers the link and runtime steps); S10 (dev-host fallback) stays
as decided in section 7.
