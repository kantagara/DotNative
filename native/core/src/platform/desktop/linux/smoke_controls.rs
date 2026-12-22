//! Smoke scenarios for native control events, text echo and bottom navigation.
use super::configure::configure_control;
use super::measure::NativeMeasurer;
use super::widgets::native_control;
use crate::{Kind, Measure};
use gtk::prelude::*;
use std::{cell::Cell, rc::Rc};

pub(super) fn control_events(host: &gtk::Fixed, window: &gtk::Window) {
    for kind in [
        Kind::RadioButton,
        Kind::Switch,
        Kind::Slider,
        Kind::TextField,
    ] {
        let mut node = crate::session::ENGINE
            .with(|engine| engine.borrow().as_ref().unwrap().node(2).unwrap().clone());
        node.kind = kind;
        let control = native_control(&node, 900, Rc::new(Cell::new(false)))
            .unwrap()
            .unwrap();
        host.put(&control, 0., 0.);
        gtk::prelude::GtkWindowExt::set_focus(window, None::<&gtk::Widget>);
        while crate::events::dotnative_poll_click() != 0 {}
        assert!(control.grab_focus());
        crate::platform::desktop::expect_state(900, 4, 1.);
        gtk::prelude::GtkWindowExt::set_focus(window, None::<&gtk::Widget>);
        crate::platform::desktop::expect_state(900, 4, 0.);
        let controllers = control.observe_controllers();
        let motion = (0..controllers.n_items())
            .find_map(|i| {
                controllers
                    .item(i)
                    .unwrap()
                    .downcast::<gtk::EventControllerMotion>()
                    .ok()
            })
            .expect("hover controller");
        motion.emit_by_name::<()>("enter", &[&0f64, &0f64]);
        crate::platform::desktop::expect_state(900, 8, 1.);
        motion.emit_by_name::<()>("leave", &[]);
        crate::platform::desktop::expect_state(900, 8, 0.);
        if kind == Kind::RadioButton {
            let click = (0..controllers.n_items())
                .find_map(|i| {
                    controllers
                        .item(i)
                        .unwrap()
                        .downcast::<gtk::GestureClick>()
                        .ok()
                        .filter(|c| c.name().as_deref() == Some("dotnative-radio-press"))
                })
                .unwrap();
            for end in ["released", "stopped", "cancel"] {
                click.emit_by_name::<()>("pressed", &[&1i32, &0f64, &0f64]);
                crate::platform::desktop::expect_state(900, 7, 1.);
                if end == "released" {
                    click.emit_by_name::<()>(end, &[&1i32, &0f64, &0f64]);
                } else if end == "cancel" {
                    click.emit_by_name::<()>(end, &[&None::<gtk::gdk::EventSequence>]);
                } else {
                    click.emit_by_name::<()>(end, &[]);
                }
                crate::platform::desktop::expect_state(900, 7, 0.);
            }
            click.emit_by_name::<()>("pressed", &[&1i32, &0f64, &0f64]);
            crate::platform::desktop::expect_state(900, 7, 1.);
            control.set_sensitive(false);
            crate::platform::desktop::expect_state(900, 7, 0.);
            control.set_sensitive(true);
            let keys = (0..controllers.n_items())
                .find_map(|i| {
                    controllers
                        .item(i)
                        .unwrap()
                        .downcast::<gtk::EventControllerKey>()
                        .ok()
                        .filter(|c| c.name().as_deref() == Some("dotnative-radio-key-press"))
                })
                .unwrap();
            let key = gtk::gdk::Key::space;
            let modifiers = gtk::gdk::ModifierType::empty();
            let consumed = keys.emit_by_name::<bool>("key-pressed", &[&key, &0u32, &modifiers]);
            assert!(
                !consumed,
                "state observer must not consume native activation"
            );
            crate::platform::desktop::expect_state(900, 7, 1.);
            keys.emit_by_name::<()>("key-released", &[&key, &0u32, &modifiers]);
            crate::platform::desktop::expect_state(900, 7, 0.);
        }
        host.remove(&control);
    }
    println!("PASS GTK control focus/hover and radio pressed/reset events");
}
pub(super) fn text_echo(host: &gtk::Fixed) {
    // Controlled text: stale managed echoes must not overwrite newer typing,
    // programmatic writes keep the caret, and options never reject a batch.
    let mut text_node = crate::session::ENGINE
        .with(|engine| engine.borrow().as_ref().unwrap().node(2).unwrap().clone());
    text_node.kind = Kind::TextField;
    text_node.text = std::sync::Arc::from("");
    let control = native_control(&text_node, 901, Rc::new(Cell::new(false)))
        .unwrap()
        .unwrap();
    host.put(&control, 0., 0.);
    let field = control.downcast_ref::<gtk::Entry>().unwrap();
    let mut caret = 0;
    for key in ["a", "b", "c"] {
        field.insert_text(key, &mut caret);
    }
    assert_eq!(field.text(), "abc");
    for stale in ["a", "ab", "abc"] {
        text_node.text = std::sync::Arc::from(stale);
        configure_control(&control, &text_node);
        assert_eq!(field.text(), "abc", "stale echo {stale} overwrote typing");
    }
    field.set_position(1);
    text_node.text = std::sync::Arc::from("xyzw");
    configure_control(&control, &text_node);
    assert_eq!(field.text(), "xyzw");
    assert_eq!(field.position(), 1, "programmatic write moved the caret");
    text_node.text_input.flags = 1;
    text_node.text_input.placeholder_color = Some([255, 0, 0, 255]);
    NativeMeasurer::default()
        .validate_style(&text_node)
        .expect("text input options must not reject");
    configure_control(&control, &text_node);
    assert!(!field.property::<bool>("visibility"));
    assert_eq!(field.input_purpose(), gtk::InputPurpose::Password);
    while crate::events::dotnative_poll_click() != 0 {}
    field.emit_activate();
    crate::platform::desktop::expect_state(901, 9, 0.);
    host.remove(&control);
    text_node.text_input.flags = 2;
    text_node.text = std::sync::Arc::from("Ćao\nGTK");
    let suppress = Rc::new(Cell::new(false));
    let editor = native_control(&text_node, 902, suppress.clone())
        .unwrap()
        .unwrap();
    host.put(&editor, 0., 0.);
    let buffer = super::text_input::text_view(&editor).unwrap().buffer();
    assert_eq!(buffer.line_count(), 2);
    buffer.insert(&mut buffer.end_iter(), "\nβ");
    assert_eq!(buffer.line_count(), 3);
    suppress.set(true);
    text_node.text = std::sync::Arc::from("a\nb");
    configure_control(&editor, &text_node);
    assert_eq!(buffer.line_count(), 2);
    host.remove(&editor);
    while crate::events::dotnative_poll_click() != 0 {}
    println!("PASS GTK multiline TextView input and programmatic updates");
    println!("PASS GTK text echo guard, caret preservation, password and submit");
}
pub(super) fn bottom_navigation_fallback() {
    let mut tabs = crate::session::ENGINE
        .with(|engine| engine.borrow().as_ref().unwrap().node(2).unwrap().clone());
    tabs.kind = Kind::BottomNavigationBar;
    tabs.bottom_navigation = crate::protocol::BottomNavigation {
        selected: 0,
        items: vec![
            (0, "Home".into()),
            (1, "Search".into()),
            (9, "Other".into()),
        ],
    };
    let bar = native_control(&tabs, 902, Rc::new(Cell::new(false)))
        .unwrap()
        .unwrap();
    let second = bar
        .first_child()
        .and_then(|first| first.next_sibling())
        .and_downcast::<gtk::Button>()
        .unwrap();
    second.emit_clicked();
    crate::platform::desktop::expect_state(902, 3, 1.);
    let mut icon = crate::session::ENGINE
        .with(|engine| engine.borrow().as_ref().unwrap().node(2).unwrap().clone());
    icon.kind = Kind::Icon;
    icon.text = std::sync::Arc::from("not-an-icon");
    assert!(native_control(&icon, 0, Rc::new(Cell::new(true))).is_ok());
    println!("PASS GTK bottom navigation fallback and unknown icon placeholder");
}
