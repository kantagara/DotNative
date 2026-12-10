//! Controlled text fields echo every native edit back through managed state.
//! When the user types faster than that round-trip, an older echo arrives after
//! the field already holds newer text. Writing it back loses keystrokes and
//! moves the caret. `TextEcho` recognizes those stale echoes, and defers all
//! writes while an input method is composing. GTK keeps one per widget; UIKit
//! and AppKit use the per-node registry below. The WinUI bridge and the
//! Android host mirror this policy (`RendererBridge.cs`, `NativeHost.java`).
use std::collections::VecDeque;
#[cfg(any(test, target_os = "ios", target_os = "macos"))]
use std::{cell::RefCell, collections::HashMap};

/// Bounded: coalesced event queues may drop intermediate echoes entirely.
const MAX_PENDING: usize = 32;

#[derive(Debug, Default)]
pub(crate) struct TextEcho {
    pending: VecDeque<String>,
    composing: bool,
}

impl TextEcho {
    /// Record a value the native control reported to managed code.
    pub(crate) fn emitted(&mut self, text: &str) {
        if self.pending.back().is_some_and(|last| last == text) {
            return;
        }
        if self.pending.len() == MAX_PENDING {
            self.pending.pop_front();
        }
        self.pending.push_back(text.to_owned());
    }

    #[cfg_attr(not(target_os = "linux"), allow(dead_code))]
    pub(crate) fn set_composing(&mut self, composing: bool) {
        self.composing = composing;
    }

    #[cfg_attr(not(test), allow(dead_code))]
    pub(crate) fn composing(&self) -> bool {
        self.composing
    }

    /// Whether managed `incoming` text should replace the native `current` text.
    pub(crate) fn should_apply(&mut self, current: &str, incoming: &str) -> bool {
        if incoming == current {
            // Managed state caught up with the native control.
            self.pending.clear();
            return false;
        }
        if self.composing {
            // Never replace marked text; the composition commit re-emits.
            return false;
        }
        if let Some(index) = self.pending.iter().position(|text| text == incoming) {
            if index + 1 < self.pending.len() {
                // An older echo of our own edit: newer native text is in flight.
                self.pending.drain(..=index);
                return false;
            }
        }
        // A programmatic change (or a managed rejection/transformation).
        self.pending.clear();
        true
    }
}

#[cfg(any(test, target_os = "ios", target_os = "macos"))]
thread_local! {
    static FIELDS: RefCell<HashMap<u32, TextEcho>> = RefCell::new(HashMap::new());
}

/// Record text a native field (identified by its node id) reported to managed code.
#[cfg(any(test, target_os = "ios", target_os = "macos"))]
pub(crate) fn record(id: u32, text: &str) {
    FIELDS.with(|fields| fields.borrow_mut().entry(id).or_default().emitted(text));
}

/// Whether managed `incoming` text should replace the field's `current` text.
/// Callers skip this entirely while an input method is composing.
#[cfg(any(test, target_os = "ios", target_os = "macos"))]
pub(crate) fn should_apply_for(id: u32, current: &str, incoming: &str) -> bool {
    FIELDS.with(|fields| {
        fields
            .borrow_mut()
            .entry(id)
            .or_default()
            .should_apply(current, incoming)
    })
}

/// Clamp a caret/selection (in characters) to a replacement text.
#[cfg_attr(not(target_os = "linux"), allow(dead_code))]
pub(crate) fn clamp_selection(start: i32, end: i32, length: i32) -> (i32, i32) {
    let length = length.max(0);
    let (start, end) = (start.min(end), start.max(end));
    (start.clamp(0, length), end.clamp(0, length))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn registry_keeps_fields_apart() {
        record(1, "a");
        record(1, "ab");
        record(2, "x");
        assert!(!should_apply_for(1, "ab", "a"), "stale echo for field 1");
        assert!(
            should_apply_for(2, "xy", "z"),
            "programmatic change for field 2"
        );
        assert!(!should_apply_for(1, "ab", "ab"));
    }

    #[test]
    fn stale_echoes_do_not_overwrite_newer_native_text() {
        let mut echo = TextEcho::default();
        echo.emitted("a");
        echo.emitted("ab");
        echo.emitted("abc");
        assert!(!echo.should_apply("abc", "a"));
        assert!(!echo.should_apply("abc", "ab"));
        assert!(!echo.should_apply("abc", "abc"));
        // Programmatic reset after the round-trip settled.
        assert!(echo.should_apply("abc", ""));
    }

    #[test]
    fn managed_rejection_and_transformation_apply() {
        let mut echo = TextEcho::default();
        echo.emitted("ab");
        // Managed kept the previous value (max length): not one of our echoes.
        assert!(echo.should_apply("ab", "a"));
        echo.emitted("aB");
        // Managed transforms to upper case.
        assert!(echo.should_apply("aB", "AB"));
    }

    #[test]
    fn coalesced_echo_clears_pending() {
        let mut echo = TextEcho::default();
        echo.emitted("x");
        echo.emitted("xy");
        assert!(!echo.should_apply("xy", "xy"));
        // "x" is no longer pending, so an explicit later "x" applies.
        assert!(echo.should_apply("xy", "x"));
    }

    #[test]
    fn composition_defers_writes() {
        let mut echo = TextEcho::default();
        echo.set_composing(true);
        assert!(echo.composing());
        assert!(!echo.should_apply("か", "programmatic"));
        echo.set_composing(false);
        assert!(echo.should_apply("か", "programmatic"));
    }

    #[test]
    fn pending_is_bounded() {
        let mut echo = TextEcho::default();
        for i in 0..100 {
            echo.emitted(&i.to_string());
        }
        assert_eq!(echo.pending.len(), MAX_PENDING);
        assert!(echo.should_apply("99", "0"));
    }

    #[test]
    fn selection_is_clamped() {
        assert_eq!(clamp_selection(5, 2, 3), (2, 3));
        assert_eq!(clamp_selection(-1, 10, 4), (0, 4));
        assert_eq!(clamp_selection(1, 1, 0), (0, 0));
    }
}
