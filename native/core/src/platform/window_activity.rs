//! Desktop hosts sample the top-level window before each UI pump, after
//! startup. Never re-enter managed code from a native focus or size callback.
#[derive(Default)]
pub(super) struct WindowActivity {
    last: Option<i32>,
}

impl WindowActivity {
    // Wire values match ApplicationActivity. Stopping belongs to app::stop.
    pub(super) fn changed(&mut self, visible: bool, minimized: bool, active: bool) -> Option<i32> {
        // WinUI keeps its HWND hidden until the first committed tree. Treating
        // that startup interval as a minimize can suspend initial loading.
        if !visible && !minimized && self.last.is_none() {
            return None;
        }
        let value = if minimized || !visible {
            2 // Background
        } else if active {
            0 // Active
        } else {
            1 // Inactive
        };
        (self.last.replace(value) != Some(value)).then_some(value)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn first_present_activation_and_repeated_frames() {
        let mut window = WindowActivity::default();
        assert_eq!(window.changed(false, false, false), None);
        assert_eq!(window.changed(true, false, true), Some(0));
        assert_eq!(window.changed(true, false, true), None);
        assert_eq!(window.changed(true, false, false), Some(1));
        assert_eq!(window.changed(true, false, true), Some(0));
    }

    #[test]
    fn minimize_hide_and_restore_use_observed_focus() {
        let mut window = WindowActivity::default();
        assert_eq!(window.changed(true, false, false), Some(1));
        assert_eq!(window.changed(true, true, true), Some(2));
        assert_eq!(window.changed(false, false, false), None);
        assert_eq!(window.changed(true, false, false), Some(1));
        assert_eq!(window.changed(false, false, false), Some(2));
        assert_eq!(window.changed(true, false, true), Some(0));
    }
}
