//! Real GTK smoke scenarios run by `dotnative-desktop --smoke` on CI. Each
//! function is one scenario and prints a `PASS` line the CI job greps for.
use super::measure::NativeMeasurer;
use super::text::attributes;
use super::widgets::{header, native_control};
use super::{flush, smoke_controls, smoke_pixels, REGISTRY};
use crate::{AvailableSpace, Measure, Size};
use gtk::{prelude::*, subclass::prelude::*};
use std::{cell::Cell, rc::Rc};

/// Runs every scenario in order after the initial create/layout flush.
pub(super) fn run(host: &gtk::Fixed, viewport: &gtk::Overlay, window: &gtk::Window) {
    initial_flush();
    header_theme_colors();
    viewport_shrinks(viewport);
    font_faces();
    style_apply_and_reset();
    rich_text();
    let button = button_pressed_events();
    exhausted_content_space();
    button_background();
    click_and_update(&button);
    smoke_pixels::rendered_pixels(window);
    smoke_controls::control_events(host, window);
    smoke_controls::text_echo(host);
    super::sync::smoke_selection(host);
    smoke_controls::bottom_navigation_fallback();
}
fn initial_flush() {
    flush(&crate::platform::desktop::smoke_commands()).expect("desktop smoke flush");
    crate::platform::desktop::verify_unsupported_batch_is_atomic(flush);
}
fn header_theme_colors() {
    let mut themed_header =
        crate::session::ENGINE.with(|e| e.borrow().as_ref().unwrap().node(2).unwrap().clone());
    themed_header.text = "Theme header".into();
    themed_header.header.visible = true;
    themed_header.header.can_pop = true;
    themed_header.header.back_visible = true;
    themed_header.header.actions = vec!["Action".into()];
    for dark in [true, false, true, false] {
        let ink = if dark { 255 } else { 0 };
        themed_header.style.foreground = [ink, ink, ink, 255];
        let bar = header(&themed_header, 0);
        fn check_ink(widget: &gtk::Widget, ink: u8) {
            #[allow(deprecated)]
            let color = widget.style_context().color();
            assert!(
                (color.red() - ink as f32 / 255.).abs() < 0.01,
                "GTK header theme ink"
            );
            assert!(color.alpha() > 0.99, "GTK header invisible ink");
            let mut child = widget.first_child();
            while let Some(current) = child {
                check_ink(&current, ink);
                child = current.next_sibling();
            }
        }
        check_ink(bar.upcast_ref(), ink);
    }
    println!("PASS GTK explicit header theme colors cover title, actions and back icon");
}
fn viewport_shrinks(viewport: &gtk::Overlay) {
    assert_eq!(
        viewport.measure(gtk::Orientation::Vertical, -1).0,
        0,
        "Absolute layout must not lock the window to its previous viewport height"
    );
    println!("PASS GTK viewport can shrink independently of absolute child frames");
}
fn font_faces() {
    // Original variable fixture verifies registration and real Pango shaping.
    let mut font_node =
        crate::session::ENGINE.with(|e| e.borrow().as_ref().unwrap().node(2).unwrap().clone());
    font_node.font_asset = Some(
        crate::font_assets::FontAsset::new(
            "DotNativeTest",
            include_bytes!("../../../../tests/fixtures/DotNativeTest.ttf"),
        )
        .unwrap(),
    );
    font_node.typography.family = std::sync::Arc::from("DotNativeTest");
    font_node.text = std::sync::Arc::from("AAAA");
    crate::platform::desktop::font_assets_linux::register(&font_node).expect("font registration");
    let text = gtk::Label::new(None);
    text.set_text(&font_node.text);
    text.set_attributes(Some(&attributes(&font_node)));
    let narrow = text.layout().pixel_size().0;
    font_node.font_axes = std::sync::Arc::from([(*b"wdth", 200.)]);
    text.set_attributes(Some(&attributes(&font_node)));
    let wide = text.layout().pixel_size().0;
    assert!(
        wide > narrow * 3 / 2,
        "variable font must change native measurement: {narrow} -> {wide}"
    );
    font_node.font_axes = std::sync::Arc::from([]);
    text.set_attributes(Some(&attributes(&font_node)));
    assert_eq!(text.layout().pixel_size().0, narrow);
    font_node.font_asset = Some(
        crate::font_assets::FontAsset::new(
            "DotNativeTest",
            include_bytes!("../../../../tests/fixtures/DotNativeTest-Bold.ttf"),
        )
        .unwrap(),
    );
    crate::platform::desktop::font_assets_linux::register(&font_node)
        .expect("bold face registration");
    font_node.typography.weight = 700;
    text.set_attributes(Some(&attributes(&font_node)));
    assert!(text.layout().pixel_size().0 > narrow * 14 / 10);
    font_node.typography.weight = 400;
    text.set_attributes(Some(&attributes(&font_node)));
    assert_eq!(text.layout().pixel_size().0, narrow);
    println!("PASS GTK font family faces, variable width shaping and reset");
}
fn style_apply_and_reset() {
    for styled in [true, false] {
        flush(&crate::platform::desktop::smoke_styles(styled)).expect("native style apply/reset");
        REGISTRY.with(|registry| {
            let registry = registry.borrow();
            assert_eq!(
                registry.as_ref().unwrap().entries[&3]
                    .control
                    .as_ref()
                    .unwrap()
                    .is_sensitive(),
                !styled
            );
            let entry = &registry.as_ref().unwrap().entries[&2];
            assert_eq!(
                entry.surface.imp().decoration.get().corners.is_some(),
                styled
            );
            assert_eq!(
                entry.surface.imp().decoration.get().borders[0].is_some(),
                styled
            );
            assert!((entry.surface.opacity() - if styled { 0.6 } else { 1. }).abs() < 0.01);
            let label = entry
                .control
                .as_ref()
                .unwrap()
                .downcast_ref::<gtk::Label>()
                .unwrap();
            assert_eq!(
                registry.as_ref().unwrap().entries[&1]
                    .surface
                    .imp()
                    .gradient
                    .borrow()
                    .is_some(),
                styled
            );
            assert_eq!(
                registry.as_ref().unwrap().entries[&1]
                    .content
                    .last_child()
                    .as_ref(),
                Some(
                    registry.as_ref().unwrap().entries[&if styled { 2 } else { 3 }]
                        .surface
                        .upcast_ref()
                )
            );
            assert_eq!(label.lines(), if styled { 2 } else { -1 });
            assert_eq!(label.xalign(), if styled { 0.5 } else { 0. });
        });
    }
    println!("PASS GTK native opacity, typography, gradient reset and identity");
}
fn rich_text() {
    let text_height = || {
        REGISTRY.with(|r| {
            r.borrow().as_ref().unwrap().entries[&2]
                .control
                .as_ref()
                .unwrap()
                .measure(gtk::Orientation::Vertical, -1)
                .1
        })
    };
    let plain_height = text_height();
    flush(&crate::platform::desktop::smoke_rich(true)).expect("rich text apply");
    assert!(
        text_height() > plain_height,
        "rich font participates in native measurement"
    );
    flush(&crate::platform::desktop::smoke_rich(false)).expect("rich text reset");
    assert_eq!(text_height(), plain_height);
    println!("PASS GTK rich text native measurement and reset");
}
fn button_pressed_events() -> gtk::Button {
    let button = REGISTRY.with(|r| {
        r.borrow().as_ref().unwrap().entries[&3]
            .control
            .clone()
            .unwrap()
            .downcast::<gtk::Button>()
            .unwrap()
    });
    let mut event = [0u8; 64];
    while crate::events::dotnative_poll_click() != 0 {}
    button.set_state_flags(gtk::StateFlags::ACTIVE, false);
    assert_eq!(
        // SAFETY: `event` is a writable buffer of `event.len()` bytes for this call.
        unsafe { crate::events::dotnative_poll_event(event.as_mut_ptr(), event.len()) },
        16
    );
    assert_eq!(u32::from_le_bytes(event[4..8].try_into().unwrap()), 7);
    assert_eq!(f32::from_le_bytes(event[8..12].try_into().unwrap()), 1.);
    button.unset_state_flags(gtk::StateFlags::ACTIVE);
    assert_eq!(
        // SAFETY: `event` is a writable buffer of `event.len()` bytes for this call.
        unsafe { crate::events::dotnative_poll_event(event.as_mut_ptr(), event.len()) },
        16
    );
    assert_eq!(f32::from_le_bytes(event[8..12].try_into().unwrap()), 0.);
    println!("PASS GTK native button pressed state events and disabled reset");
    button
}
fn exhausted_content_space() {
    let constrained = NativeMeasurer::default()
        .measure(
            &crate::session::ENGINE.with(|e| e.borrow().as_ref().unwrap().node(3).unwrap().clone()),
            Size {
                width: Some(-12.),
                height: Some(-4.),
            },
            Size {
                width: AvailableSpace::Definite(0.),
                height: AvailableSpace::Definite(0.),
            },
        )
        .expect("GTK measurement with exhausted content space");
    assert_eq!(
        constrained,
        Size {
            width: 0.,
            height: 0.
        }
    );
    println!("PASS GTK exhausted content space is clamped before native measurement");
}
fn button_background() {
    // A flat GtkButton still has hover/active theme fills unless explicitly
    // reset. Only the DotNative surface should paint those backgrounds.
    let button_node =
        crate::session::ENGINE.with(|e| e.borrow().as_ref().unwrap().node(3).unwrap().clone());
    let custom = native_control(&button_node, 0, Rc::new(Cell::new(true)))
        .unwrap()
        .unwrap();
    for state in [gtk::StateFlags::PRELIGHT, gtk::StateFlags::ACTIVE] {
        custom.set_state_flags(state, true);
        let snapshot = gtk::Snapshot::new();
        #[allow(deprecated)]
        snapshot.render_background(&custom.style_context(), 0., 0., 100., 40.);
        assert!(
            snapshot.to_node().is_none(),
            "GTK painted a second button background"
        );
    }
    println!("PASS GTK button hover/pressed background belongs to DotNative");
}
fn click_and_update(button: &gtk::Button) {
    button.emit_clicked();
    assert_eq!(crate::events::dotnative_poll_click(), 3);
    flush(&crate::platform::desktop::smoke_commands_update()).expect("desktop smoke update");
    REGISTRY.with(|r| {
        let r = r.borrow();
        let r = r.as_ref().unwrap();
        assert_eq!(
            r.entries[&2]
                .control
                .clone()
                .unwrap()
                .downcast::<gtk::Label>()
                .unwrap()
                .text(),
            "Count: 1"
        );
        assert!(!r.entries.contains_key(&3));
    });
}
