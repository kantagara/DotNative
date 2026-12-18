//! Event kind numbers of the native event envelope (`dotnative_poll_event`).
//! Values are wire constants shared with `NativeEventKind` in managed code,
//! `include/dotnative_core.h` and `docs/protocol.md`; never renumber.
// Wire value table: each adapter and the tests use a subset of the kinds.
#![allow(dead_code)]

pub const EVENT_CLICK: u32 = 1;
pub const EVENT_TEXT_CHANGED: u32 = 2;
pub const EVENT_VALUE_CHANGED: u32 = 3;
pub const EVENT_FOCUS_CHANGED: u32 = 4;
pub const EVENT_NAVIGATION_SHOWN: u32 = 5;
pub const EVENT_NAVIGATION_STARTED: u32 = 6;
pub const EVENT_PRESSED_CHANGED: u32 = 7;
pub const EVENT_HOVER_CHANGED: u32 = 8;
pub const EVENT_TEXT_SUBMITTED: u32 = 9;
pub const EVENT_SCROLL_CHANGED: u32 = 10;
pub const EVENT_LAYOUT_MEASURED: u32 = 11;
pub const EVENT_SCROLL_TAPPED: u32 = 12;
pub const EVENT_SCROLL_DRAGGING_CHANGED: u32 = 13;
pub const EVENT_SCROLL_FLING: u32 = 14;
pub const EVENT_OPEN_URI: u32 = 20;
pub const EVENT_OPEN_NOTIFICATION: u32 = 21;
pub const EVENT_ACCESSIBILITY_ACTIVATE: u32 = 30;
pub const EVENT_ACCESSIBILITY_INCREMENT: u32 = 31;
pub const EVENT_ACCESSIBILITY_DECREMENT: u32 = 32;
pub const EVENT_ACCESSIBILITY_CUSTOM_ACTION: u32 = 33;
pub const EVENT_ACCESSIBILITY_FOCUS_CHANGED: u32 = 34;
pub const EVENT_BACK_REQUESTED: u32 = 35;
pub const EVENT_MODAL_DISMISS_REQUESTED: u32 = 36;
pub const EVENT_MODAL_DISMISSED: u32 = 37;
pub const EVENT_MODAL_PRESENTED: u32 = 38;
pub const EVENT_MODAL_DETENT_CHANGED: u32 = 39;

/// Gesture event kinds (re-exported by the gestures module).
pub const EVENT_TAP: u32 = 40;
pub const EVENT_LONG_PRESS: u32 = 41;
pub const EVENT_PAN: u32 = 42;
pub const EVENT_PINCH: u32 = 43;
pub const EVENT_ROTATION: u32 = 44;
pub const EVENT_SWIPE: u32 = 45;
pub const EVENT_ACTION: u32 = 46;

/// Native control event kinds (re-exported by the native_controls module). Picker selection
/// uses `EVENT_VALUE_CHANGED`.
pub const EVENT_DATE_CHANGED: u32 = 47;
pub const EVENT_WEB_STARTED: u32 = 48;
pub const EVENT_WEB_FINISHED: u32 = 49;
pub const EVENT_WEB_FAILED: u32 = 50;
pub const EVENT_WEB_URL: u32 = 51;
pub const EVENT_WEB_BLOCKED: u32 = 52;
pub const EVENT_WEB_SCRIPT: u32 = 53;
pub const EVENT_WEB_MESSAGE: u32 = 54;
pub const EVENT_DIALOG: u32 = 55;

/// Locale reports. Value is 1 (LTR) or 2 (RTL); text is the newline-separated
/// list `locale\npreferred-1\npreferred-2...` of BCP-47 tags.
pub const EVENT_LOCALE_CHANGED: u32 = 56;

/// Gesture phase carried in the event value for continuous reports.
pub const PHASE_CHANGED: f32 = 2.;

/// True for continuous "changed" reports that may replace an older queued one.
pub(crate) fn coalesces(kind: u32, value: f32) -> bool {
    matches!(kind, EVENT_PAN | EVENT_PINCH | EVENT_ROTATION) && value == PHASE_CHANGED
}

/// Discrete gestures and began/ended/cancelled phases are never shed.
pub(crate) fn retained(kind: u32, value: f32) -> bool {
    match kind {
        EVENT_TAP | EVENT_LONG_PRESS | EVENT_SWIPE | EVENT_ACTION => true,
        EVENT_PAN | EVENT_PINCH | EVENT_ROTATION => value != PHASE_CHANGED,
        _ => false,
    }
}

#[cfg(test)]
#[allow(
    clippy::unwrap_used,
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss
)]
mod tests {
    use super::*;

    const HEADER: &str = include_str!("../../include/dotnative_core.h");
    const PROTOCOL: &str = include_str!("../../../../docs/protocol.md");

    #[test]
    fn constants_match_the_documented_numbers() {
        // The header documents click, activation and locale kinds.
        assert!(HEADER.contains("click event (kind 1)"));
        assert!(HEADER.contains("kind 20 = open URI, 21 = open notification"));
        assert!(HEADER.contains("event kind 56"));
        assert_eq!(
            (EVENT_CLICK, EVENT_OPEN_URI, EVENT_OPEN_NOTIFICATION),
            (1, 20, 21)
        );
        assert_eq!(EVENT_LOCALE_CHANGED, 56);

        // docs/protocol.md names the rest together with their numbers.
        for (text, kind) in [
            ("Event kind 3 reports", EVENT_VALUE_CHANGED),
            (
                "Native event kind 9 (`TextSubmitted`)",
                EVENT_TEXT_SUBMITTED,
            ),
            ("**10 ScrollChanged**", EVENT_SCROLL_CHANGED),
            ("**11 LayoutMeasured**", EVENT_LAYOUT_MEASURED),
            ("**30 AccessibilityActivate**", EVENT_ACCESSIBILITY_ACTIVATE),
            (
                "**31 AccessibilityIncrement**",
                EVENT_ACCESSIBILITY_INCREMENT,
            ),
            ("**35 BackRequested**", EVENT_BACK_REQUESTED),
            ("**47 DateChanged**", EVENT_DATE_CHANGED),
            ("Event 56 `LocaleChanged`", EVENT_LOCALE_CHANGED),
        ] {
            assert!(PROTOCOL.contains(text), "docs/protocol.md lost {text:?}");
            let number: u32 = text
                .split(|c: char| !c.is_ascii_digit())
                .find(|part| !part.is_empty())
                .unwrap()
                .parse()
                .unwrap();
            assert_eq!(number, kind, "{text}");
        }
        // Documented ranges: accessibility 30-34, navigation/modal 35-39,
        // gestures 40-46, native controls 47-55.
        assert!(PROTOCOL.contains("Events 35–38 are not shed"));
        assert!(PROTOCOL.contains("event kinds 40–46"));
        assert_eq!(EVENT_ACCESSIBILITY_FOCUS_CHANGED, 34);
        assert_eq!(
            [
                EVENT_BACK_REQUESTED,
                EVENT_MODAL_DISMISS_REQUESTED,
                EVENT_MODAL_DISMISSED,
                EVENT_MODAL_PRESENTED,
                EVENT_MODAL_DETENT_CHANGED
            ],
            [35, 36, 37, 38, 39]
        );
        assert_eq!((EVENT_TAP, EVENT_ACTION), (40, 46));
        assert_eq!((EVENT_DATE_CHANGED, EVENT_DIALOG), (47, 55));
    }

    #[test]
    fn queue_shedding_rules() {
        assert!(coalesces(EVENT_PAN, PHASE_CHANGED));
        assert!(!coalesces(EVENT_PAN, 1.));
        assert!(!coalesces(EVENT_TAP, PHASE_CHANGED));
        assert!(retained(EVENT_TAP, 1.));
        assert!(retained(EVENT_PINCH, 3.));
        assert!(!retained(EVENT_PINCH, PHASE_CHANGED));
        assert!(!retained(EVENT_CLICK, 0.));
    }
}
