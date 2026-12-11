use super::*;

// The `downcast_ref(..).unwrap()` calls follow the node kind that built `extra` in `Entry::new`.
impl Registry {
    /// Applies the node's direction, appearance and control state to its views.
    pub(super) fn configure_entry(&self, id: u32, n: &Node) {
        // `create_entry` inserted this entry just before.
        let e = &self.entries[&id];
        if let Some(scroll) = e
            .extra
            .as_ref()
            .and_then(|v| v.downcast_ref::<scroll::NativeScroll>())
        {
            scroll.begin_update();
        }
        if self
            .applied
            .get(&id)
            .is_none_or(|o| o.resolved_flow != n.resolved_flow)
        {
            // Natural alignment, switches, sliders and text editing follow
            // the node's resolved direction rather than the app default.
            let direction: isize = if n.is_rtl() { 1 } else { 0 };
            let views = [
                Some(&*e.view),
                e.label.as_deref().map(|v| &***v),
                e.button.as_deref().map(|v| &***v),
                e.extra.as_deref(),
            ];
            for view in views.into_iter().flatten() {
                // SAFETY: `view` is a live NSView and `setUserInterfaceLayoutDirection:` takes one
                //         NSInteger, the type of `direction`.
                unsafe {
                    let _: () = msg_send![view, setUserInterfaceLayoutDirection: direction];
                }
            }
        }
        if self.applied.get(&id).is_none_or(|o| {
            o.text != n.text
                || o.style != n.style
                || o.typography != n.typography
                || o.resolved_flow != n.resolved_flow
                || o.extended_layout != n.extended_layout
                || o.padding() != n.padding()
                || o.control != n.control
                || o.image != n.image
                || o.image_tint != n.image_tint
                || o.widget != n.widget
        }) {
            // Native controls inherit their appearance from the surface
            // they are drawn on, which may differ from the window theme.
            // Transparent wrappers keep inheriting their parent's choice.
            let [r, g, b, alpha] = n.style.background;
            let appearance = (alpha == 255)
                .then(|| {
                    let light = 299 * r as u32 + 587 * g as u32 + 114 * b as u32 >= 128_000;
                    // SAFETY: `NSAppearanceNameAqua` and `NSAppearanceNameDarkAqua` are immutable
                    //         AppKit string constants that are valid for the process lifetime.
                    objc2_app_kit::NSAppearance::appearanceNamed(unsafe {
                        if light {
                            objc2_app_kit::NSAppearanceNameAqua
                        } else {
                            objc2_app_kit::NSAppearanceNameDarkAqua
                        }
                    })
                })
                .flatten();
            if e.view.appearance().as_deref() != appearance.as_deref() {
                e.view.setAppearance(appearance.as_deref());
            }
            if let Some(layer) = e.view.layer() {
                layer.setBackgroundColor(Some(&color(n.style.background).CGColor()));
                layer.setCornerRadius(n.style.radius as f64);
                layer.setMasksToBounds(true);
            }
            if let Some(v) = &e.label {
                configure_label(v, n);
            }
            if let Some(v) = &e.button {
                configure_button(v, n);
            }
            if let Some(v) = &e.extra {
                match n.kind {
                    Kind::RadioButton => configure_radio(v.downcast_ref::<NSButton>().unwrap(), n),
                    Kind::TextField => match &e.text_view {
                        Some(text) => text.configure(n),
                        None => {
                            configure_field(v.downcast_ref::<NSTextField>().unwrap(), n, Some(id))
                        }
                    },
                    Kind::BottomNavigationBar => {
                        configure_segments(v.downcast_ref::<objc2_app_kit::NSControl>().unwrap(), n)
                    }
                    Kind::Switch => v
                        .downcast_ref::<NSSwitch>()
                        .unwrap()
                        .setState(if n.control.value != 0. { 1 } else { 0 }),
                    Kind::Slider => {
                        let slider = v.downcast_ref::<NSSlider>().unwrap();
                        slider.setMinValue(n.control.minimum as f64);
                        slider.setMaxValue(n.control.maximum as f64);
                        slider.setDoubleValue(n.control.value as f64);
                    }
                    Kind::Image | Kind::Icon => {
                        let image = v.downcast_ref::<NSImageView>().unwrap();
                        // Measurement validates decodable images; a fixed-size node may skip
                        // measurement, so an undecodable payload renders empty instead of aborting.
                        image.setImage(decoded_image(n).ok().as_deref());
                        image.setContentTintColor(
                            n.image_tint
                                .or_else(|| (n.kind == Kind::Icon).then_some(n.style.foreground))
                                .map(color)
                                .as_deref(),
                        );
                        image.setImageScaling(if n.kind == Kind::Image {
                            NSImageScaling::ScaleAxesIndependently
                        } else {
                            NSImageScaling::ScaleProportionallyUpOrDown
                        });
                    }
                    Kind::Picker | Kind::DatePicker | Kind::WebView => {
                        controls::configure(v, id, n)
                    }
                    _ => (),
                }
            }
        }
    }
}
