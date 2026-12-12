use super::*;

impl Registry {
    /// Window theme and the toolbar that follows the active navigation header.
    pub(super) fn sync_window_chrome(&mut self, engine: &Engine) {
        if let Some(window) = self.host.window() {
            // Window chrome (including the toolbar) lives outside the sidebar
            // view hierarchy and must follow the application's requested theme.
            let mode = engine.node(engine.root()).and_then(|root| match root.kind {
                Kind::Navigation => Some(root.control.focus_revision),
                Kind::DesktopNavigation => Some(root.desktop_navigation.theme),
                _ => engine
                    .window_navigation()
                    .map(|navigation| navigation.control.focus_revision),
            });
            if let Some(mode) = mode {
                let appearance = match mode {
                    // SAFETY: `NSAppearanceNameAqua` is an immutable AppKit string constant that is
                    //         valid for the process lifetime.
                    1 => objc2_app_kit::NSAppearance::appearanceNamed(unsafe {
                        objc2_app_kit::NSAppearanceNameAqua
                    }),
                    // SAFETY: `NSAppearanceNameDarkAqua` is an immutable AppKit string constant
                    //         that is valid for the process lifetime.
                    2 => objc2_app_kit::NSAppearance::appearanceNamed(unsafe {
                        objc2_app_kit::NSAppearanceNameDarkAqua
                    }),
                    _ => None,
                };
                if window.appearance().as_deref() != appearance.as_deref() {
                    window.setAppearance(appearance.as_deref());
                }
            }
            // Only headers can be the active one; `index.headers` lists them. The
            // lowest id wins when nested navigations show several.
            let header = self
                .index
                .headers
                .iter()
                .copied()
                .filter(|id| navigation::active_descendant(engine, *id))
                .min()
                .and_then(|id| Some((id, engine.node(id)?)));
            match header {
                Some((id, node)) if node.header.visible => {
                    if self.toolbar.is_none()
                        || self.applied.get(&id).is_none_or(|old| {
                            !std::ptr::eq(&**old, node)
                                && ({ old.text != node.text || old.header != node.header })
                        })
                    {
                        let bar = toolbar::NativeToolbar::make(id, node, self.mtm);
                        window.setTitle(&NSString::from_str(&node.text));
                        window.setToolbarStyle(objc2_app_kit::NSWindowToolbarStyle::Unified);
                        window.setToolbar(Some(&bar));
                        self.toolbar = Some(bar);
                    }
                }
                _ if self.toolbar.is_some() => {
                    window.setToolbar(None);
                    self.toolbar = None;
                }
                _ => (),
            }
        }
    }
}
