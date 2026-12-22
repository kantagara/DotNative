# DotNative core — Steps 3–4

`src/lib.rs` exports the requested synchronous C ABI. `src/protocol.rs` reads
unaligned packed bytes with explicit little-endian conversion. `src/engine.rs`
owns the UI model, persistent Taffy IDs and calculated logical frames.

Build and verify:

```sh
cargo test --manifest-path native/core/Cargo.toml
cargo clippy --manifest-path native/core/Cargo.toml --all-targets -- -D warnings
cargo build --manifest-path native/core/Cargo.toml --release
```

The crate pins the published Taffy 0.17.0 and commits Cargo.lock. Only the
Flexbox, grid and std features are enabled. `engine/layout_tree.rs` implements
Taffy's [low-level tree traits](https://docs.rs/taffy/0.17.0/taffy/#low-level-api)
instead of using `TaffyTree`. Layout recurses once per level, and `TaffyTree`
needs more than 1 MB of stack for the deepest accepted tree (256 levels), which
is all that some main threads have. No UI serialization framework is used.

## Ownership and validation

The parser borrows strings during parsing and copies retained text into `Arc<str>`
while constructing the candidate model. No input slices or pointers survive flush.
Every field read is bounded; fixed-array conversions occur only after exact-sized
reads. Header/version/count/length, opcodes, kinds, UTF-8 and finite numeric fields
are checked before semantic validation. Node references, ordered hierarchy, depth,
reachability, cycles, unique parents and deletion ordering are validated before
committing state. IDs must increase across batches, even after deletion.

`Engine::flush` returns a Rust Result and leaves its committed model, layout tree
and ID mapping unchanged if validation or measurement fails. The global C ABI
cannot report an error with its void return type: it logs and aborts. Unwinding is
caught in debug builds, and release uses panic=abort. Native memory validity is a
caller precondition; checking pointer provenance from an arbitrary address is
impossible. The public C header documents the boundary.

The global FFI engine binds to its first calling thread and rejects other threads
and reentrant access. On iOS, the runner calls `platform::ios::initialize(host, mtm)` before any C#
flush. The iOS entry path checks `MainThreadMarker::new()` and uses the actual
OS main thread. Other platforms currently enforce thread affinity only.
There is one process-lifetime FFI session; no reset API is exposed yet.
Independent Rust-owned Engine values can be used in unit tests.

## Preview host (`dev-host` feature)

The `dev-host` feature drives the loopback preview client. When
`DOTNATIVE_PREVIEW_TOKEN` is not set it falls back to an unauthenticated
loopback connection, which any local process can use. Never enable `dev-host` in
release builds. `dotnative run` supplies the token and authenticates the host.

## Layout and native measurement

Root width/height match the supplied viewport. VStack is a flex column; children
stretch horizontally, use intrinsic vertical size and do not shrink. Overflow is
allowed (scrolling requires a later scroll/list node). Taffy owns padding and
frames; frames are relative to the parent. Pixel rounding is disabled so the
platform can apply the correct display scale. Background/radius/foreground are
retained for the later presentation adapter.

`Measure` receives the owned Node plus the known dimensions and available space of
its content. Taffy 0.17 reports the known dimensions of the whole box, so the
engine subtracts the padding first. Return a finite, nonnegative content size
excluding protocol padding. The
AppKit and Android adapters opt into `Measure::width_only_text_measurement` for
Text and Button. AppKit uses the cell's intrinsic size at the effective width.
Android measures with an unspecified height. Height-only
changes can reuse that answer. Known width and height are applied to each
request after the cache lookup. Other adapters keep the complete constraint
pair as their cache key by default. Opt in only if available height never
affects the measurement and known width has the same effect on wrapping as
the equivalent definite width.

The iOS adapter wraps Text using UILabel and renders Button titles on one line.
Font sizes are explicit points; Dynamic Type and external font-metric change
notifications are not implemented. Measurement must not mutate visible UI before commit. A changed text
or style dirties the Taffy node; viewport and hierarchy changes also invalidate
layout through Taffy's APIs. Calculated frames are checked for numeric overflow.

`RequireNativeMeasure`, used by the non-iOS default FFI instance, explicitly errors when
intrinsic leaf measurement is requested. It does not generate dummy typography.
On non-iOS platforms, container-only trees work before platform initialization.
The iOS FFI path requires explicit host initialization for every kind of tree. Rust tests inject known
fixture sizes to verify layout; those fixtures are excluded from release builds.

## Performance scope

The engine retains native-facing IDs and Taffy's cached layout between batches.
For transactional validation it currently clones the model, Taffy tree and ID map
per batch, then commits by swapping them. Text payloads are shared in Arc storage.
This is an O(n) memory/validation baseline, not a claimed zero-overhead engine.
Consecutive postorder deletes are validated against one reachable-node set and
unlinked in one pass, avoiding a full tree scan for each deleted node. Adversarial
batches that alternate deletion runs with hierarchy edits can still repeat scans.

Before targeting large active UI trees, replace whole-tree transactional clones
with a validated operation plan/undo journal.
Native list virtualization in Step 5 should keep only visible cells in layout.
The 16 MiB batch, 100k node and 256-depth limits bound basic resource use; the C ABI
is a trusted in-process boundary, not a parser service for arbitrary remote input.

The iOS objc2 implementation and Simulator checks are described in
[ios.md](ios.md). JNI, event callbacks, camera and lists remain unimplemented.
iOS device artifacts cross-compile; real-device execution, application packaging
and C# NativeAOT static linking still require a runner.

## Layout of the crate

Dependencies point one way: `platform/*` -> `session` -> `engine` -> `protocol` ->
{`font_assets`, `gestures`, `native_controls`} -> `events::kinds`. Lower layers never
import upper ones.

| Module | Role |
| --- | --- |
| `ffi`, `events`, `plugins`, `locale`, `app_assets`, `platform_view` | C exports; every pointer is validated here |
| `session` | process-lifetime engine, owner-thread check, `Presenter` and `flush_with` |
| `engine` | node model, incremental apply, Taffy layout, accessibility tree |
| `protocol` | bounded little-endian reader and decoders (`protocol/reader.rs`) |
| `platform/{macos,ios,android,desktop}` | adapters that implement `Presenter`/`Measure` |
| `dev_host*`, `managed_host`, `desktop_main` | host entry points behind features |
| `testing`, `tests/` | shared fixtures and cross-module tests |

The seam between engine and adapters is `session::Presenter`: `flush_with(&dyn
Presenter, bytes)` decodes and validates a batch, commits the model, then asks the
presenter to apply it. Errors before the commit point leave engine and native views
unchanged. Tests drive `flush_with` with a fake presenter and need no UI toolkit.

Security limits live next to the code that enforces them: `protocol::MAX_BYTES`,
`engine::{MAX_NODES, MAX_DEPTH}`, `events::{MAX_QUEUED_EVENTS, MAX_EVENT_TEXT}`,
`protocol/image_probe.rs` (16 384 px per side, 64 MP), `native_controls/wire.rs`
(picker items, hosts, URL length) and `locale.rs` (tags).

## Lint policy

`Cargo.toml` sets `[lints]`; CI runs `cargo clippy -- -D warnings` for every target.

- `unsafe_op_in_unsafe_fn` and `clippy::undocumented_unsafe_blocks` are denied: each
  `unsafe` block needs a `// SAFETY:` comment directly above the `unsafe` line that
  names the invariant and who upholds it. `// SAFETY: UNVERIFIED - ...` marks an
  invariant that could not be established.
- `cast_possible_truncation`, `cast_sign_loss`, `cast_possible_wrap` and `unwrap_used`
  warn. Wire-facing code uses `try_from`/`From` and returns the module's error;
  platform adapters, host entry points, tests and examples carry a file-level allow
  with a reason (toolkit geometry and handles; invariants documented in place).
