use super::*;

/// Tells each plugin that its hosted view is going away. `Registry::drop` calls
/// this before the views are removed so plugins release per-node state.
fn detach_hosted<'a>(
    views: impl Iterator<Item = (u32, &'a str, *const std::ffi::c_void)>,
    mut detach: impl FnMut(u32, &str, *const std::ffi::c_void),
) {
    for (id, type_name, view) in views {
        detach(id, type_name, view);
    }
}
impl Drop for Registry {
    fn drop(&mut self) {
        for sheet in self.sheets.values() {
            if sheet.is_presented() {
                sheet.end(false);
            }
        }
        if self.toolbar.is_some() {
            if let Some(window) = self.host.window() {
                window.setToolbar(None);
            }
        }
        detach_hosted(
            self.entries
                .iter()
                .chain(self.parked.iter())
                .filter_map(|(id, e)| {
                    let view = e.extra.as_ref().filter(|_| !e.hosted_type.is_empty())?;
                    Some((*id, e.hosted_type.as_str(), Retained::as_ptr(view).cast()))
                }),
            crate::platform_view::detach,
        );
        for e in self.entries.values().chain(self.parked.values()) {
            e.view.removeFromSuperview();
        }
    }
}
#[cfg(test)]
mod detach_tests {
    // Registering a factory (`dotnative_register_platform_view`) and building a
    // `Registry` both require the OS main thread, which cargo's test threads are
    // not, so this exercises the helper `Registry::drop` uses, with a counting
    // callback in place of `platform_view::detach`.
    #[test]
    fn detach_hosted_calls_back_once_per_view() {
        let (a, b) = (1u8, 2u8);
        let mut seen = Vec::new();
        super::detach_hosted(
            [
                (7, "one", std::ptr::from_ref(&a).cast()),
                (9, "two", std::ptr::from_ref(&b).cast()),
            ]
            .into_iter(),
            |id, name, view| seen.push((id, name.to_string(), view as usize)),
        );
        assert_eq!(
            seen,
            [
                (7, "one".to_string(), std::ptr::from_ref(&a) as usize),
                (9, "two".to_string(), std::ptr::from_ref(&b) as usize)
            ]
        );
    }
}
