# Local changes to Taffy 0.11.0

Source: crates.io `taffy` 0.11.0 (MIT), without `examples`.

- `src/compute/flexbox.rs`, `determine_available_space`: a column with a max width and no known width offers its
  children at most that width. Upstream 0.11.0 measured wrapping text on wider lines and kept the one-line height after
  clamping the width, so later lines were clipped.
- `src/tree/cache.rs`, `Cache::get`: a size measured for a min-content question no longer answers a later question with
  that known width. UILabel answers min-content with one unwrapped line, so a clamped container kept the one-line height.

Taffy 0.12.x and 0.13.0 fix this through a new cache key, but the cost doubles with every nested column. 0.17.0 is
correct and fast but changes other layout behavior. Remove this copy when the core moves to it.
Regression tests: `text_wrapped_by_an_ancestor_max_width_*`, `nested_*` and `random_max_width_*` in `native/core/src/tests/layout_extended.rs`.
