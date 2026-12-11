use super::*;

// The `extra` unwraps below follow the node kind: a TextField without a text view holds an NSTextField.
impl Registry {
    /// Makes sure node `id` has an entry, swapping its text editor or hosted
    /// platform view when the node needs a different one. Returns false when a
    /// hosted view could not be adopted, which skips configuring this node.
    pub(super) fn create_entry(&mut self, id: u32, n: &Node) -> bool {
        let e = self
            .entries
            .entry(id)
            .or_insert_with(|| Entry::new(id, n, self.mtm));
        if n.kind == Kind::TextField && e.text_view.is_some() != n.text_input.multiline() {
            // Only reachable through row recycling; the protocol forbids
            // changing multiline mode on a live node.
            e.install_text_input(id, n, self.mtm);
            // Force a full style and frame pass for the new editor.
            self.applied.remove(&id);
            self.frames.remove(&id);
        }
        if n.kind == Kind::TextField
            && e.text_view.is_none()
            && self
                .applied
                .get(&id)
                .is_some_and(|old| old.text_input.password())
                != n.text_input.password()
        {
            let old = e
                .extra
                .as_ref()
                .unwrap()
                .downcast_ref::<NSTextField>()
                .unwrap();
            let focused = old.currentEditor().is_some();
            let frame = old.frame();
            let window = old.window();
            if focused {
                if let Some(window) = &window {
                    window.makeFirstResponder(None);
                }
            }
            let field = if n.text_input.password() {
                Retained::into_super(objc2_app_kit::NSSecureTextField::initWithFrame(
                    objc2_app_kit::NSSecureTextField::alloc(self.mtm),
                    frame,
                ))
            } else {
                NativeField::make(id, self.mtm)
            };
            field.setFrame(frame);
            configure_field(&field, n, Some(id));
            old.removeFromSuperview();
            e.field_events = Some(FieldEvents::attach(id, &field, self.mtm));
            e.view.addSubview(&field);
            if focused {
                if let Some(window) = &window {
                    window.makeFirstResponder(Some(&field));
                }
            }
            e.extra = Some(Retained::into_super(Retained::into_super(field)));
        }
        if n.kind == Kind::PlatformView && e.hosted_type != n.platform_view.as_ref() {
            e.release_platform_view(id);
            e.hosted_type = n.platform_view.to_string();
            if let Some(pointer) = crate::platform_view::create(id, n.platform_view.as_ref()) {
                // SAFETY: plugin contract: create returns a +1 retained NSView (dotnative_core.h); the NonNull proves it is non-null.
                let Some(child) =
                    (unsafe { Retained::<NSView>::from_raw(pointer.as_ptr().cast()) })
                else {
                    return false;
                };
                child.setAutoresizingMask(
                    objc2_app_kit::NSAutoresizingMaskOptions::ViewWidthSizable
                        | objc2_app_kit::NSAutoresizingMaskOptions::ViewHeightSizable,
                );
                e.view.addSubview(&child);
                e.extra = Some(child);
            }
        }
        true
    }
}
